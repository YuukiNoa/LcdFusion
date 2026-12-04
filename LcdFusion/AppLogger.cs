using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LcdFusion
{
    // Lightweight, thread-safe file logger writing to %APPDATA%\LcdFusion\logs\lcdfusion.log
    // with automatic size rotation (5 MB). Never throws into caller code.
    internal static class AppLogger
    {
        private const long MaxLogBytes = 5L * 1024L * 1024L;
        private static readonly object Sync = new object();
        private static readonly int CurrentPid = SafePid();
        private static readonly string _logsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LcdFusion",
            "logs");
        private static readonly string _logPath = Path.Combine(_logsDir, "lcdfusion.log");
        private static readonly string _prevLogPath = Path.Combine(_logsDir, "lcdfusion.prev.log");
        private static bool _dirEnsured;

        public static string LogsDirectory { get { return _logsDir; } }
        public static string LogFilePath { get { return _logPath; } }

        public static void Info(string category, string message)
        {
            Write("INFO", category, message);
        }

        public static void Warn(string category, string message)
        {
            Write("WARN", category, message);
        }

        public static void Error(string category, string message, Exception ex = null)
        {
            if (ex != null)
            {
                string detail = ex.GetType().Name + ": " + ex.Message;
                if (ex.InnerException != null)
                    detail += " | Inner=" + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message;
                Write("ERROR", category, string.IsNullOrEmpty(message) ? detail : (message + " | " + detail));
            }
            else
            {
                Write("ERROR", category, message);
            }
        }

        public static string GetInputDesktopName()
        {
            IntPtr hDesk = IntPtr.Zero;
            try
            {
                hDesk = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
                if (hDesk == IntPtr.Zero)
                    return "<open-failed err=" + Marshal.GetLastWin32Error() + ">";

                uint needed = 0;
                GetUserObjectInformationW(hDesk, UOI_NAME, IntPtr.Zero, 0, out needed);
                if (needed == 0 || needed > 1024)
                    return "<name-err=" + Marshal.GetLastWin32Error() + ">";

                IntPtr buf = Marshal.AllocHGlobal((int)needed);
                try
                {
                    if (!GetUserObjectInformationW(hDesk, UOI_NAME, buf, needed, out needed))
                        return "<query-failed err=" + Marshal.GetLastWin32Error() + ">";
                    return Marshal.PtrToStringUni(buf) ?? "<null>";
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            catch (Exception ex)
            {
                return "<ex:" + ex.GetType().Name + ">";
            }
            finally
            {
                if (hDesk != IntPtr.Zero) CloseDesktop(hDesk);
            }
        }

        public static string FormatIntegrity(uint rid)
        {
            if (rid >= 0x4000) return "System(0x" + rid.ToString("X") + ")";
            if (rid >= 0x3000) return "High(0x" + rid.ToString("X") + ")";
            if (rid >= 0x2000) return "Medium(0x" + rid.ToString("X") + ")";
            if (rid >= 0x1000) return "Low(0x" + rid.ToString("X") + ")";
            return "0x" + rid.ToString("X");
        }

        public static string DescribeSessionContext()
        {
            try
            {
                int sessionId = -1;
                try { sessionId = Process.GetCurrentProcess().SessionId; } catch { }
                uint rid = RendererSecurity.GetCurrentProcessIntegrityRid();
                string inputDesk = GetInputDesktopName();
                IntPtr shellHwnd = GetShellWindow();
                uint shellPid = 0;
                if (shellHwnd != IntPtr.Zero)
                    GetWindowThreadProcessId(shellHwnd, out shellPid);
                return string.Format(
                    "session={0} il={1} inputDesktop={2} shellHwnd=0x{3:X} shellPid={4}",
                    sessionId,
                    FormatIntegrity(rid),
                    inputDesk,
                    shellHwnd.ToInt64(),
                    shellPid);
            }
            catch (Exception ex)
            {
                return "sessionCtxError=" + ex.Message;
            }
        }

        private static void Write(string level, string category, string message)
        {
            try
            {
                string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                int tid = Thread.CurrentThread.ManagedThreadId;
                string cat = string.IsNullOrEmpty(category) ? "App" : category;
                string line = string.Format("{0} [PID:{1} T:{2:D2}] [{3}] [{4}] {5}{6}",
                    ts, CurrentPid, tid, level, cat, message ?? "", Environment.NewLine);

                lock (Sync)
                {
                    if (!_dirEnsured)
                    {
                        Directory.CreateDirectory(_logsDir);
                        _dirEnsured = true;
                    }
                    RotateIfNeededLocked();
                    File.AppendAllText(_logPath, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // Never break application execution due to logging I/O issues.
            }
        }

        private static void RotateIfNeededLocked()
        {
            try
            {
                if (!File.Exists(_logPath)) return;
                var fi = new FileInfo(_logPath);
                if (fi.Length < MaxLogBytes) return;
                if (File.Exists(_prevLogPath)) File.Delete(_prevLogPath);
                File.Move(_logPath, _prevLogPath);
            }
            catch { }
        }

        private static int SafePid()
        {
            try { return Process.GetCurrentProcess().Id; }
            catch { return 0; }
        }

        private const uint DESKTOP_READOBJECTS = 0x0001;
        private const int UOI_NAME = 2;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex, IntPtr pvInfo, uint nLength, out uint lpnLengthNeeded);

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    }
}
