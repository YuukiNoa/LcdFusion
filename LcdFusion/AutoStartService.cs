using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Xml;

namespace LcdFusion
{
    // Launch-at-logon via a Scheduled Task with highest privileges. Because LCD Fusion
    // runs elevated (sensor driver), a plain HKCU\Run entry would be blocked by UAC at
    // logon; importing explicit Task Scheduler XML avoids battery-kill and 72h timeout defaults.
    internal static class AutoStartService
    {
        private const string TaskName = "LCDFusionAutostart";
        private const int ProcessTimeoutMs = 8000;

        private static string SchtasksPath
        {
            get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); }
        }

        internal static string ExePath()
        {
            string procPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(procPath)) return Path.GetFullPath(procPath);
            using (Process p = Process.GetCurrentProcess())
            {
                string mainMod = p.MainModule != null ? p.MainModule.FileName : null;
                if (!string.IsNullOrEmpty(mainMod)) return Path.GetFullPath(mainMod);
            }
            throw new InvalidOperationException("Unable to determine current executable path.");
        }

        public static bool IsEnabled()
        {
            try
            {
                string stdout, stderr;
                int code = Run("/Query /TN \"" + TaskName + "\" /XML", out stdout, out stderr);
                if (code != 0 || string.IsNullOrWhiteSpace(stdout)) return false;

                return IsTaskXmlMatchingExe(stdout, ExePath());
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AutoStart", "IsEnabled failed: " + ex.Message);
                return false;
            }
        }

        internal static bool IsTaskXmlMatchingExe(string xmlContent, string expectedExePath)
        {
            if (string.IsNullOrWhiteSpace(xmlContent) || string.IsNullOrEmpty(expectedExePath)) return false;
            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                var doc = new XmlDocument();
                using (var sr = new StringReader(xmlContent))
                using (var xr = XmlReader.Create(sr, settings))
                {
                    doc.Load(xr);
                }

                XmlNamespaceManager nsm = new XmlNamespaceManager(doc.NameTable);
                nsm.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");

                XmlNode enabledNode = doc.SelectSingleNode("//t:Settings/t:Enabled", nsm);
                if (enabledNode != null && string.Equals(enabledNode.InnerText.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                    return false;

                XmlNode cmdNode = doc.SelectSingleNode("//t:Actions/t:Exec/t:Command", nsm);
                if (cmdNode == null) return false;
                string cmd = cmdNode.InnerText.Trim().Trim('"');
                if (string.IsNullOrEmpty(cmd)) return false;
                return string.Equals(Path.GetFullPath(cmd), Path.GetFullPath(expectedExePath), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static string BuildTaskXml(string exePath, string userSid)
        {
            string fullExe = Path.GetFullPath(exePath);
            string workDir = Path.GetDirectoryName(fullExe) ?? Environment.SystemDirectory;
            string escExe = SecurityElement.Escape(fullExe);
            string escDir = SecurityElement.Escape(workDir);
            string escUser = SecurityElement.Escape(userSid ?? "");

            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            if (!string.IsNullOrEmpty(escUser))
                sb.AppendLine("      <UserId>" + escUser + "</UserId>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            if (!string.IsNullOrEmpty(escUser))
                sb.AppendLine("      <UserId>" + escUser + "</UserId>");
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <AllowHardTerminate>false</AllowHardTerminate>");
            sb.AppendLine("    <StartWhenAvailable>true</StartWhenAvailable>");
            sb.AppendLine("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>");
            sb.AppendLine("    <AllowStartOnDemand>true</AllowStartOnDemand>");
            sb.AppendLine("    <Enabled>true</Enabled>");
            sb.AppendLine("    <Hidden>false</Hidden>");
            sb.AppendLine("    <RunOnlyIfIdle>false</RunOnlyIfIdle>");
            sb.AppendLine("    <WakeToRun>false</WakeToRun>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <Priority>7</Priority>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine("      <Command>\"" + escExe + "\"</Command>");
            sb.AppendLine("      <WorkingDirectory>" + escDir + "</WorkingDirectory>");
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        public static bool Enable()
        {
            string stagingDir = null;
            try
            {
                string exe = ExePath();
                string userSid = "";
                try
                {
                    using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    {
                        if (id != null && id.User != null) userSid = id.User.Value;
                    }
                }
                catch { }

                stagingDir = PawnIoInstallerService.CreateProtectedStagingDirectory("autostart");
                string xmlPath = Path.Combine(stagingDir, "task.xml");
                File.WriteAllText(xmlPath, BuildTaskXml(exe, userSid), Encoding.Unicode);

                string stdout, stderr;
                int code = Run("/Create /F /TN \"" + TaskName + "\" /XML \"" + xmlPath + "\"", out stdout, out stderr);
                if (code != 0)
                {
                    AppLogger.Warn("AutoStart", "schtasks /Create failed (" + code + "): " + (stderr + " " + stdout).Trim());
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("AutoStart", "Enable failed", ex);
                return false;
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(stagingDir) && Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
            }
        }

        public static bool Disable()
        {
            try
            {
                string stdout, stderr;
                int code = Run("/Delete /F /TN \"" + TaskName + "\"", out stdout, out stderr);
                if (code != 0)
                {
                    AppLogger.Warn("AutoStart", "schtasks /Delete exited with " + code + ": " + (stderr + " " + stdout).Trim());
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("AutoStart", "Disable failed", ex);
                return false;
            }
        }

        private static int Run(string arguments, out string stdout, out string stderr)
        {
            var outBuf = new StringBuilder();
            var errBuf = new StringBuilder();

            ProcessStartInfo psi = new ProcessStartInfo(SchtasksPath, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Environment.SystemDirectory
            };

            using (Process p = Process.Start(psi))
            {
                if (p == null)
                {
                    stdout = "";
                    stderr = "Failed to start schtasks.exe";
                    return -1;
                }

                p.OutputDataReceived += delegate (object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (outBuf) outBuf.AppendLine(e.Data);
                };
                p.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (errBuf) errBuf.AppendLine(e.Data);
                };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                if (!p.WaitForExit(ProcessTimeoutMs))
                {
                    try { p.Kill(); } catch { }
                    lock (outBuf) stdout = outBuf.ToString();
                    stderr = "schtasks timed out after " + ProcessTimeoutMs + " ms";
                    return -1;
                }

                // Flush async stream readers after exit.
                p.WaitForExit();
                lock (outBuf) stdout = outBuf.ToString();
                lock (errBuf) stderr = errBuf.ToString();
                return p.ExitCode;
            }
        }
    }
}
