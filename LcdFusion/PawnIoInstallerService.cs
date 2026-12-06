using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace LcdFusion
{
    internal sealed class PawnIoInstallResult
    {
        public bool Success;
        public bool RebootRequired;
        public bool AlreadyInstalled;
        public int ExitCode;
        public string ErrorMessage = "";
    }

    // Checks, downloads, verifies, and silently installs the official signed PawnIO driver
    // used by LibreHardwareMonitorLib 0.9.6+ for CPU temperature/power sensors.
    internal static class PawnIoInstallerService
    {
        public const string OfficialDownloadUrl =
            "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";
        public const string OfficialHomepageUrl = "https://pawnio.eu/";

        private const int DownloadTimeoutMs = 60000;
        private const int InstallTimeoutMs = 120000;
        private const long MinInstallerBytes = 100 * 1024;

        private static int _installing;

        public static bool IsInstalling
        {
            get { return Volatile.Read(ref _installing) != 0; }
        }

        public static bool IsInstalled()
        {
            try
            {
                return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled;
            }
            catch
            {
                return false;
            }
        }

        public static string GetInstalledVersionString()
        {
            try
            {
                if (!LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled) return "";
                Version v = LibreHardwareMonitor.PawnIo.PawnIo.Version;
                return v != null ? v.ToString() : "";
            }
            catch
            {
                return "";
            }
        }

        public static Task<PawnIoInstallResult> DownloadAndInstallAsync()
        {
            if (IsInstalled())
                return Task.FromResult(new PawnIoInstallResult { Success = true, AlreadyInstalled = true });

            if (Interlocked.CompareExchange(ref _installing, 1, 0) != 0)
                return Task.FromResult(new PawnIoInstallResult { Success = false, ErrorMessage = "Installation already in progress." });

            return Task.Run(DownloadAndInstallCore);
        }

        private static PawnIoInstallResult DownloadAndInstallCore()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "LcdFusion");
            string tmpPath = Path.Combine(tempDir, "PawnIO_setup.exe.tmp");
            string exePath = Path.Combine(tempDir, "PawnIO_setup.exe");

            try
            {
                Directory.CreateDirectory(tempDir);
                TryDelete(tmpPath);
                TryDelete(exePath);

                AppLogger.Info("PawnIO", "Downloading official PawnIO installer from " + OfficialDownloadUrl);
                DownloadFile(OfficialDownloadUrl, tmpPath);

                FileInfo fi = new FileInfo(tmpPath);
                if (!fi.Exists || fi.Length < MinInstallerBytes)
                    throw new IOException("Downloaded installer file is incomplete (" + (fi.Exists ? fi.Length : 0) + " bytes).");

                VerifyAuthenticodePresent(tmpPath);

                File.Move(tmpPath, exePath);
                AppLogger.Info("PawnIO", "Download verified (" + fi.Length + " bytes). Running silent install...");

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "-install -silent",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = tempDir
                };

                int exitCode;
                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                        throw new InvalidOperationException("Failed to start PawnIO_setup.exe.");
                    if (!proc.WaitForExit(InstallTimeoutMs))
                    {
                        try { proc.Kill(); } catch { }
                        throw new TimeoutException("PawnIO installer timed out.");
                    }
                    exitCode = proc.ExitCode;
                }

                AppLogger.Info("PawnIO", "PawnIO_setup.exe exited with code " + exitCode + ".");

                if (exitCode == 0 || exitCode == 3010)
                {
                    // Reset LHM Computer so the next sensor poll picks up the newly installed driver.
                    SensorService.Close();
                    return new PawnIoInstallResult
                    {
                        Success = true,
                        RebootRequired = exitCode == 3010,
                        ExitCode = exitCode
                    };
                }

                return new PawnIoInstallResult
                {
                    Success = false,
                    ExitCode = exitCode,
                    ErrorMessage = "Installer exited with code " + exitCode + "."
                };
            }
            catch (Exception ex)
            {
                AppLogger.Error("PawnIO", "Failed to download or install PawnIO", ex);
                return new PawnIoInstallResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
            finally
            {
                TryDelete(tmpPath);
                TryDelete(exePath);
                Volatile.Write(ref _installing, 0);
            }
        }

        private static void DownloadFile(string url, string destinationPath)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 10;
            req.Timeout = DownloadTimeoutMs;
            req.ReadWriteTimeout = DownloadTimeoutMs;
            req.UserAgent = "LcdFusion";

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            {
                if (resp.StatusCode != HttpStatusCode.OK)
                    throw new IOException("HTTP " + (int)resp.StatusCode + " " + resp.StatusDescription);

                using (Stream input = resp.GetResponseStream())
                using (FileStream output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    if (input == null) throw new IOException("Empty HTTP response stream.");
                    input.CopyTo(output);
                }
            }
        }

        private static void VerifyAuthenticodePresent(string filePath)
        {
            // Ensures we didn't download an HTML error page or unsigned binary.
            using (X509Certificate cert = X509Certificate.CreateFromSignedFile(filePath))
            {
                if (cert == null || string.IsNullOrEmpty(cert.Subject))
                    throw new InvalidOperationException("Downloaded installer has no valid digital signature.");
                AppLogger.Info("PawnIO", "Installer signature subject: " + cert.Subject);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }
}
