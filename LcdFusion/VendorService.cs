using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace LcdFusion
{
    internal static class VendorService
    {
        public const string MythCoolExe = @"C:\Program Files (x86)\Myth.Cool\MythCool.exe";
        public const string MythCoolLauncher = @"C:\Program Files (x86)\Myth.Cool\MythCoolLauncher.exe";
        public const string TrccExe = @"C:\Program Files\TRCCCAP\TRCC.exe";

        private const long CacheTtlMs = 3000;
        private static readonly Stopwatch CacheClock = Stopwatch.StartNew();
        private static readonly object CacheSync = new object();
        private static long _lastScanMs = -CacheTtlMs;
        private static bool _mythRunning;
        private static bool _trccRunning;

        public static bool IsMythCoolRunning(bool forceRefresh = false)
        {
            RefreshSnapshotIfNeeded(forceRefresh);
            lock (CacheSync) { return _mythRunning; }
        }

        public static bool IsTrccRunning(bool forceRefresh = false)
        {
            RefreshSnapshotIfNeeded(forceRefresh);
            lock (CacheSync) { return _trccRunning; }
        }

        private static void RefreshSnapshotIfNeeded(bool forceRefresh)
        {
            long now = CacheClock.ElapsedMilliseconds;
            lock (CacheSync)
            {
                if (!forceRefresh && now - _lastScanMs < CacheTtlMs)
                    return;
            }

            bool myth = false;
            bool trcc = false;
            ScanConflictingProcesses(out myth, out trcc);

            lock (CacheSync)
            {
                _mythRunning = myth;
                _trccRunning = trcc;
                _lastScanMs = CacheClock.ElapsedMilliseconds;
            }
        }

        // Single Win32 Toolhelp32 snapshot checks all 4 vendor processes in one pass instead of 4x Process.GetProcessesByName().
        private static void ScanConflictingProcesses(out bool myth, out bool trcc)
        {
            myth = false;
            trcc = false;
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1))
                return;

            try
            {
                var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (!Process32FirstW(snap, ref entry)) return;

                do
                {
                    string exe = entry.szExeFile;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        if (!myth && string.Equals(exe, "MythCool.exe", StringComparison.OrdinalIgnoreCase))
                            myth = true;
                        else if (!trcc &&
                            (string.Equals(exe, "TRCC.exe", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(exe, "USBLCD.exe", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(exe, "USBLCDNEW.exe", StringComparison.OrdinalIgnoreCase)))
                            trcc = true;

                        if (myth && trcc) break;
                    }
                }
                while (Process32NextW(snap, ref entry));
            }
            catch { }
            finally
            {
                CloseHandle(snap);
            }
        }

        public static bool LaunchMythCool()
        {
            return Launch(File.Exists(MythCoolLauncher) ? MythCoolLauncher : MythCoolExe);
        }

        public static bool LaunchTrcc()
        {
            return Launch(TrccExe);
        }

        public static bool StopConflictingSoftware()
        {
            try
            {
                if (!IsMythCoolRunning(true) && !IsTrccRunning(true)) return true;
                var info = new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
                    "/F /IM MythCool.exe /IM TRCC.exe /IM USBLCD.exe /IM USBLCDNEW.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory
                };
                using (var process = Process.Start(info))
                {
                    if (process == null) return false;
                    if (!process.WaitForExit(8000))
                    {
                        try { process.Kill(); } catch { }
                    }
                }
                System.Threading.Thread.Sleep(500);
                return !IsMythCoolRunning(true) && !IsTrccRunning(true);
            }
            catch { return false; }
        }

        public static string VersionOf(string path)
        {
            try
            {
                if (!File.Exists(path)) return "non installato";
                return FileVersionInfo.GetVersionInfo(path).FileVersion ?? "installato";
            }
            catch { return "installato"; }
        }

        private static bool Launch(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using (Process p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }))
                {
                    return p != null;
                }
            }
            catch { return false; }
        }

        private const uint TH32CS_SNAPPROCESS = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
