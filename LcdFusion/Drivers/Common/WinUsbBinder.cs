using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Built-in zero-Zadig WinUSB driver binder using Windows in-box winusb.inf + pnputil.exe.
    /// Used exclusively for devices whose firmware lacks MS OS descriptors (e.g., Waveshare 2.8" udisp 303A:2986/2987).
    /// </summary>
    internal static class WinUsbBinder
    {
        private static readonly Regex VidPidRegex = new Regex(@"([0-9A-F]{4}):([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool TryBindWinUsb(string hardwareIdOrVidPid, out string message)
        {
            Match m = VidPidRegex.Match(hardwareIdOrVidPid ?? "");
            if (!m.Success)
            {
                message = "Invalid USB VID:PID format: " + hardwareIdOrVidPid;
                return false;
            }

            string vid = m.Groups[1].Value.ToUpperInvariant();
            string pid = m.Groups[2].Value.ToUpperInvariant();
            string tempDir = Path.Combine(Path.GetTempPath(), "LcdFusion_WinUsb_" + vid + "_" + pid);
            string infPath = Path.Combine(tempDir, "lcdfusion_winusb_" + vid + "_" + pid + ".inf");

            try
            {
                Directory.CreateDirectory(tempDir);
                string infContent = BuildWinUsbInf(vid, pid);
                File.WriteAllText(infPath, infContent);

                var psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe"),
                    Arguments = "/add-driver \"" + infPath + "\" /install",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        message = "Failed to launch pnputil.exe.";
                        return false;
                    }
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(30000);

                    if (proc.ExitCode == 0 || proc.ExitCode == 259 || proc.ExitCode == 3010)
                    {
                        message = string.Format("WinUSB bound successfully for USB\\VID_{0}&PID_{1}. Replug device if not immediately active.", vid, pid);
                        return true;
                    }

                    message = string.Format("pnputil exited with code {0}: {1} {2}", proc.ExitCode, stdout.Trim(), stderr.Trim());
                    return false;
                }
            }
            catch (Exception ex)
            {
                message = "WinUSB binding failed: " + ex.Message;
                return false;
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        internal static string BuildWinUsbInf(string vid, string pid)
        {
            string guid = "{88BAE032-5A81-49F0-BC3D-A4FF138216D6}";
            string ifaceGuid = "{A5DCBF10-6530-11D2-901F-00C04FB951ED}";
            return
                "[Version]\r\n" +
                "Signature=\"$Windows NT$\"\r\n" +
                "Class=USBDevice\r\n" +
                "ClassGUID=" + guid + "\r\n" +
                "Provider=%ProviderName%\r\n" +
                "DriverVer=01/01/2026,1.0.0.0\r\n\r\n" +
                "[Manufacturer]\r\n" +
                "%ProviderName%=Models,NTamd64\r\n\r\n" +
                "[Models.NTamd64]\r\n" +
                "%DeviceName%=USB_Install, USB\\VID_" + vid + "&PID_" + pid + "\r\n\r\n" +
                "[USB_Install]\r\n" +
                "Include=winusb.inf\r\n" +
                "Needs=WINUSB.NT\r\n\r\n" +
                "[USB_Install.Services]\r\n" +
                "Include=winusb.inf\r\n" +
                "Needs=WINUSB.NT.Services\r\n\r\n" +
                "[USB_Install.HW]\r\n" +
                "AddReg=Dev_AddReg\r\n\r\n" +
                "[Dev_AddReg]\r\n" +
                "HKR,,DeviceInterfaceGUIDs,0x10000,\"" + ifaceGuid + "\"\r\n\r\n" +
                "[Strings]\r\n" +
                "ProviderName=\"LcdFusion\"\r\n" +
                "DeviceName=\"LcdFusion USB Display (" + vid + ":" + pid + ")\"\r\n";
        }
    }
}
