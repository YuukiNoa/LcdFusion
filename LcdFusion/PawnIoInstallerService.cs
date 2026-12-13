using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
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

    // Checks, downloads, cryptographically verifies (WinVerifyTrust + EKU/publisher), and silently
    // installs the official signed PawnIO driver from an Admin-only ACL staging directory.
    internal static class PawnIoInstallerService
    {
        public const string OfficialDownloadUrl =
            "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe";
        public const string OfficialHomepageUrl = "https://pawnio.eu/";

        private const int DownloadTimeoutMs = 60000;
        private const int InstallTimeoutMs = 120000;
        private const int MaxRedirects = 10;
        private const long MinInstallerBytes = 100 * 1024;
        private const long MaxInstallerBytes = 50L * 1024L * 1024L;
        private const string CodeSigningOid = "1.3.6.1.5.5.7.3.3";

        private static readonly HttpClient DownloadClient = CreateDownloadClient();

        private static HttpClient CreateDownloadClient()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromMilliseconds(DownloadTimeoutMs),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };
            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("LcdFusion");
            return client;
        }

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

        internal static string CreateProtectedStagingDirectory(string purpose)
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string appRoot = Path.Combine(programData, "LcdFusion");
            string stagingRoot = Path.Combine(appRoot, "Staging");

            EnsureNotReparsePoint(appRoot);
            Directory.CreateDirectory(appRoot);
            EnsureNotReparsePoint(stagingRoot);
            Directory.CreateDirectory(stagingRoot);

            DirectorySecurity sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            string uniqueDir = Path.Combine(stagingRoot, (purpose ?? "tmp") + "_" + Guid.NewGuid().ToString("N"));
            FileSystemAclExtensions.CreateDirectory(sec, uniqueDir);
            EnsureNotReparsePoint(uniqueDir);
            return uniqueDir;
        }

        private static void EnsureNotReparsePoint(string path)
        {
            if (Directory.Exists(path))
            {
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Refusing to use reparse point path: " + path);
            }
        }

        private static PawnIoInstallResult DownloadAndInstallCore()
        {
            string stagingDir = null;
            try
            {
                stagingDir = CreateProtectedStagingDirectory("pawnio");
                string exePath = Path.Combine(stagingDir, "PawnIO_setup.exe");

                AppLogger.Info("PawnIO", "Downloading official PawnIO installer from " + OfficialDownloadUrl);
                long bytes = DownloadFileHttps(OfficialDownloadUrl, exePath);
                if (bytes < MinInstallerBytes)
                    throw new IOException("Downloaded installer file is incomplete (" + bytes + " bytes).");

                VerifyAuthenticodeTrusted(exePath);
                AppLogger.Info("PawnIO", "Authenticode signature verified (" + bytes + " bytes). Running silent install...");

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "-install -silent",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory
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
                    SensorService.Close();
                    bool reboot = exitCode == 3010;
                    if (!reboot && !IsInstalled())
                    {
                        AppLogger.Warn("PawnIO", "Installer returned 0 but PawnIO.IsInstalled is still false; reboot may be required.");
                    }
                    return new PawnIoInstallResult
                    {
                        Success = true,
                        RebootRequired = reboot,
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
                TryDeleteDirectory(stagingDir);
                Volatile.Write(ref _installing, 0);
            }
        }

        private static bool IsRedirectStatus(HttpStatusCode code)
        {
            return code == HttpStatusCode.MovedPermanently ||
                   code == HttpStatusCode.Found ||
                   code == HttpStatusCode.SeeOther ||
                   code == HttpStatusCode.TemporaryRedirect ||
                   code == HttpStatusCode.PermanentRedirect;
        }

        private static long DownloadFileHttps(string url, string destinationPath)
        {
            Uri currentUri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out currentUri) ||
                !string.Equals(currentUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Refused non-HTTPS download URL: " + url);
            }

            using (var cts = new CancellationTokenSource(DownloadTimeoutMs))
            {
                try
                {
                    for (int hop = 0; hop <= MaxRedirects; hop++)
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Get, currentUri))
                        using (HttpResponseMessage resp = DownloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).GetAwaiter().GetResult())
                        {
                            if (IsRedirectStatus(resp.StatusCode))
                            {
                                if (hop >= MaxRedirects)
                                    throw new IOException("Too many HTTP redirects (exceeded " + MaxRedirects + ").");

                                Uri location = resp.Headers.Location;
                                if (location == null)
                                    throw new IOException("HTTP " + (int)resp.StatusCode + " redirect missing Location header.");

                                Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                                if (!string.Equals(nextUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidOperationException("Refused non-HTTPS redirect target: " + nextUri);

                                currentUri = nextUri;
                                continue;
                            }

                            if (resp.StatusCode != HttpStatusCode.OK)
                                throw new IOException("HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);

                            long? contentLength = resp.Content.Headers.ContentLength;
                            if (contentLength.HasValue && contentLength.Value > MaxInstallerBytes)
                                throw new IOException("Installer exceeds maximum permitted size (" + contentLength.Value + " bytes).");

                            using (Stream input = resp.Content.ReadAsStreamAsync(cts.Token).GetAwaiter().GetResult())
                            using (FileStream output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                byte[] buffer = new byte[65536];
                                long total = 0;
                                int read;
                                while ((read = input.ReadAsync(buffer, 0, buffer.Length, cts.Token).GetAwaiter().GetResult()) > 0)
                                {
                                    total += read;
                                    if (total > MaxInstallerBytes)
                                        throw new IOException("Installer stream exceeded maximum permitted size.");
                                    output.Write(buffer, 0, read);
                                }
                                output.Flush(true);
                                return total;
                            }
                        }
                    }

                    throw new IOException("Too many HTTP redirects.");
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    throw new TimeoutException("PawnIO installer download timed out after " + (DownloadTimeoutMs / 1000) + "s.");
                }
            }
        }

        internal static void VerifyAuthenticodeTrusted(string filePath)
        {
            // 1) Cryptographically verify PE digest, Authenticode signature, certificate chain, and revocation via WinVerifyTrust.
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)),
                    pcwszFilePath = filePath,
                    hFile = fs.SafeFileHandle.DangerousGetHandle(),
                    pgKnownSubject = IntPtr.Zero
                };

                IntPtr pFileInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)));
                bool structMarshaled = false;
                try
                {
                    Marshal.StructureToPtr(fileInfo, pFileInfo, false);
                    structMarshaled = true;
                    var trustData = new WINTRUST_DATA
                    {
                        cbStruct = (uint)Marshal.SizeOf(typeof(WINTRUST_DATA)),
                        pPolicyCallbackData = IntPtr.Zero,
                        pSIPClientData = IntPtr.Zero,
                        dwUIChoice = WTD_UI_NONE,
                        fdwRevocationChecks = WTD_REVOKE_WHOLECHAIN,
                        dwUnionChoice = WTD_CHOICE_FILE,
                        pFile = pFileInfo,
                        dwStateAction = WTD_STATEACTION_VERIFY,
                        hWVTStateData = IntPtr.Zero,
                        pwszURLReference = IntPtr.Zero,
                        dwProvFlags = WTD_REVOCATION_CHECK_CHAIN,
                        dwUIContext = 0
                    };

                    Guid action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
                    int status = WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
                    try
                    {
                        if (status != 0)
                        {
                            throw new InvalidOperationException(
                                string.Format("Authenticode trust verification failed (WinVerifyTrust=0x{0:X8}).", status));
                        }
                    }
                    finally
                    {
                        trustData.dwStateAction = WTD_STATEACTION_CLOSE;
                        WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
                    }
                }
                finally
                {
                    if (structMarshaled)
                        Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFileInfo);
                    Marshal.FreeHGlobal(pFileInfo);
                }
            }

            // 2) Inspect the verified signer certificate: require valid code-signing EKU and expected official PawnIO publisher.
            using (X509Certificate baseCert = X509Certificate.CreateFromSignedFile(filePath))
            using (var cert = new X509Certificate2(baseCert))
            {
                if (string.IsNullOrEmpty(cert.Subject))
                    throw new InvalidOperationException("Verified installer certificate has empty subject.");

                bool hasCodeSigningEku = false;
                foreach (X509Extension ext in cert.Extensions)
                {
                    var eku = ext as X509EnhancedKeyUsageExtension;
                    if (eku == null) continue;
                    foreach (Oid oid in eku.EnhancedKeyUsages)
                    {
                        if (string.Equals(oid.Value, CodeSigningOid, StringComparison.Ordinal))
                        {
                            hasCodeSigningEku = true;
                            break;
                        }
                    }
                }
                if (!hasCodeSigningEku)
                    throw new InvalidOperationException("Installer certificate lacks Code Signing EKU.");

                string subj = cert.Subject;
                bool knownPublisher =
                    subj.IndexOf("namazso", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    subj.IndexOf("PawnIO", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    subj.IndexOf("SignPath", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    subj.IndexOf("Open Source Developer", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!knownPublisher)
                    throw new InvalidOperationException("Unexpected PawnIO installer publisher: " + subj);

                AppLogger.Info("PawnIO", "Verified signer: subject=\"" + subj + "\" thumbprint=" + cert.Thumbprint);
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch { }
        }

        private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        private const uint WTD_UI_NONE = 2;
        private const uint WTD_REVOKE_WHOLECHAIN = 1;
        private const uint WTD_CHOICE_FILE = 1;
        private const uint WTD_STATEACTION_VERIFY = 1;
        private const uint WTD_STATEACTION_CLOSE = 2;
        private const uint WTD_REVOCATION_CHECK_CHAIN = 0x00000040;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);
    }
}
