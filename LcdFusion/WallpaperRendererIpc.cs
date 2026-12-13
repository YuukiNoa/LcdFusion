using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace LcdFusion
{
    internal static class WallpaperIpcProtocol
    {
        public const uint Magic = 0x4C434457; // "LCDW"
        public const uint Version = 1;
        public const int HeaderSize = 64;

        public const int OffsetMagic = 0;
        public const int OffsetVersion = 4;
        public const int OffsetWidth = 8;
        public const int OffsetHeight = 12;
        public const int OffsetStride = 16;
        public const int OffsetActiveSlot = 20;
        public const int OffsetFrameSeq = 24;
        public const int OffsetState = 32;

        public const uint StateInit = 0;
        public const uint StateRunning = 1;
        public const uint StatePaused = 2;
        public const uint StateError = 3;

        public static long CalculateMappingSize(int width, int height)
        {
            long slotBytes = (long)width * 4L * (long)height;
            return HeaderSize + slotBytes * 2L;
        }
    }

    // Ensures every spawned renderer child process is automatically terminated if LcdFusion exits or crashes.
    internal sealed class ChildProcessJob : IDisposable
    {
        private static readonly Lazy<ChildProcessJob> _shared = new Lazy<ChildProcessJob>(() => new ChildProcessJob());
        public static ChildProcessJob Shared { get { return _shared.Value; } }

        private IntPtr _handle;

        private ChildProcessJob()
        {
            _handle = CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero) return;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            IntPtr ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, ptr, false);
                SetInformationJobObject(_handle, JobObjectExtendedLimitInformation, ptr, (uint)length);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public void Attach(Process process)
        {
            if (_handle == IntPtr.Zero || process == null) return;
            try { AssignProcessToJobObject(_handle, process.Handle); } catch { }
        }

        public void Attach(IntPtr processHandle)
        {
            if (_handle == IntPtr.Zero || processHandle == IntPtr.Zero) return;
            try { AssignProcessToJobObject(_handle, processHandle); } catch { }
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }

        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }

    // Security helpers for cross-integrity IPC (High host -> Medium renderer) and
    // authentic Shell-token de-elevation via explorer.exe when LcdFusion runs elevated under UAC.
    internal static class RendererSecurity
    {
        public const uint IntegrityLowRid = 0x1000;
        public const uint IntegrityMediumRid = 0x2000;
        public const uint IntegrityHighRid = 0x3000;

        private const int TokenIntegrityLevel = 25;
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
        private const uint TOKEN_DUPLICATE = 0x0002;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
        private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
        private const int SecurityImpersonation = 2;
        private const int TokenPrimary = 1;

        private const int SE_KERNEL_OBJECT = 6;
        private const uint LABEL_SECURITY_INFORMATION = 0x00000010;
        private const uint SDDL_REVISION_1 = 1;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);
        private const uint PAGE_READWRITE = 0x04;
        private const int ERROR_ALREADY_EXISTS = 183;

        public static uint GetCurrentProcessIntegrityRid()
        {
            IntPtr hToken;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out hToken))
                return IntegrityMediumRid;
            try
            {
                return GetTokenIntegrityRid(hToken);
            }
            finally
            {
                CloseHandle(hToken);
            }
        }

        public static uint GetTokenIntegrityRid(IntPtr hToken)
        {
            uint len = 0;
            GetTokenInformation(hToken, TokenIntegrityLevel, IntPtr.Zero, 0, out len);
            if (len == 0) return IntegrityMediumRid;

            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetTokenInformation(hToken, TokenIntegrityLevel, buf, len, out len))
                    return IntegrityMediumRid;
                var tml = (TOKEN_MANDATORY_LABEL)Marshal.PtrToStructure(buf, typeof(TOKEN_MANDATORY_LABEL));
                if (tml.Label.Sid == IntPtr.Zero) return IntegrityMediumRid;
                IntPtr countPtr = GetSidSubAuthorityCount(tml.Label.Sid);
                if (countPtr == IntPtr.Zero) return IntegrityMediumRid;
                byte count = Marshal.ReadByte(countPtr);
                if (count == 0) return IntegrityMediumRid;
                IntPtr ridPtr = GetSidSubAuthority(tml.Label.Sid, (uint)(count - 1));
                return ridPtr == IntPtr.Zero ? IntegrityMediumRid : (uint)Marshal.ReadInt32(ridPtr);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        // Builds the atomic SDDL securing the shared memory section:
        // Administrators/SYSTEM get Full Access (GA), current user gets Read/Write (GRGW),
        // and Medium Mandatory Level (NO_WRITE_UP) allows de-elevated Medium-IL renderer children to open it.
        internal static string BuildSharedMemorySddl(string userSid, bool includeMediumLabel)
        {
            string dacl = !string.IsNullOrEmpty(userSid)
                ? "D:(A;;GA;;;BA)(A;;GA;;;SY)(A;;GRGW;;;" + userSid + ")"
                : "D:(A;;GA;;;BA)(A;;GA;;;SY)";
            return includeMediumLabel ? (dacl + "S:(ML;;NW;;;ME)") : dacl;
        }

        // Atomically creates a named page-file-backed section with both DACL and Medium Mandatory Label
        // applied at kernel creation time (zero TOCTOU window), then transfers sole handle ownership to MemoryMappedFile.
        public static MemoryMappedFile CreateSecuredSharedMemory(string name, long size)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("Shared memory name is required.", nameof(name));
            if (size <= 0) throw new ArgumentOutOfRangeException(nameof(size));

            string userSid = null;
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id != null && id.User != null)
                        userSid = id.User.Value;
                }
            }
            catch { }

            bool includeMediumLabel = GetCurrentProcessIntegrityRid() >= IntegrityMediumRid;
            string sddl = BuildSharedMemorySddl(userSid, includeMediumLabel);

            IntPtr pSD = IntPtr.Zero;
            IntPtr hMap = IntPtr.Zero;
            try
            {
                uint sdSize;
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, out pSD, out sdSize))
                {
                    int sdErr = Marshal.GetLastWin32Error();
                    throw new Win32Exception(sdErr, "ConvertStringSecurityDescriptorToSecurityDescriptorW failed (err=" + sdErr + ").");
                }

                var sa = new SECURITY_ATTRIBUTES
                {
                    nLength = (uint)Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                    lpSecurityDescriptor = pSD,
                    bInheritHandle = false
                };

                uint sizeHigh = (uint)((ulong)size >> 32);
                uint sizeLow = (uint)((ulong)size & 0xFFFFFFFFUL);
                hMap = CreateFileMappingW(INVALID_HANDLE_VALUE, ref sa, PAGE_READWRITE, sizeHigh, sizeLow, name);
                int lastErr = Marshal.GetLastWin32Error();

                if (hMap == IntPtr.Zero)
                    throw new Win32Exception(lastErr, "CreateFileMappingW failed for '" + name + "' (err=" + lastErr + ").");

                if (lastErr == ERROR_ALREADY_EXISTS)
                    throw new IOException("Shared memory segment already exists: " + name);

                return MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite, HandleInheritability.None);
            }
            finally
            {
                if (hMap != IntPtr.Zero) CloseHandle(hMap);
                if (pSD != IntPtr.Zero) LocalFree(pSD);
            }
        }

        // Scopes IPC named pipes for cross-integrity (High -> Medium) access when running elevated.
        // When not elevated, returns null to preserve default/sandbox inherited ACEs.
        public static PipeSecurity CreatePipeSecurity()
        {
            if (GetCurrentProcessIntegrityRid() < IntegrityHighRid)
                return null;
            try
            {
                var sec = new PipeSecurity();
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    if (id != null && id.User != null)
                        sec.AddAccessRule(new PipeAccessRule(
                            id.User,
                            PipeAccessRights.ReadWrite | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize,
                            AccessControlType.Allow));
                }
                sec.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                sec.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                return sec;
            }
            catch
            {
                return null;
            }
        }

        // Stamps Medium Mandatory Level (NO_WRITE_UP) onto a High-IL host's kernel object (section or named pipe)
        // so a de-elevated Medium-IL renderer child process can open and communicate through it.
        public static bool ApplyMediumMandatoryLabelIfElevated(SafeHandle handle)
        {
            if (handle == null || handle.IsInvalid || handle.IsClosed) return false;
            if (GetCurrentProcessIntegrityRid() <= IntegrityMediumRid) return true;

            IntPtr pSD;
            uint sdSize;
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("S:(ML;;NW;;;ME)", SDDL_REVISION_1, out pSD, out sdSize))
                return false;

            bool refAdded = false;
            try
            {
                bool present, defaulted;
                IntPtr pSacl;
                if (!GetSecurityDescriptorSacl(pSD, out present, out pSacl, out defaulted) || !present)
                    return false;

                handle.DangerousAddRef(ref refAdded);
                uint err = SetSecurityInfo(
                    handle.DangerousGetHandle(),
                    SE_KERNEL_OBJECT,
                    LABEL_SECURITY_INFORMATION,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    pSacl);
                return err == 0;
            }
            finally
            {
                if (refAdded) handle.DangerousRelease();
                LocalFree(pSD);
            }
        }

        // Duplicates the interactive shell (explorer.exe) Medium-Integrity primary token so the child
        // process retains the authentic interactive Logon SID (access to WinSta0\Default without 0xC0000142).
        public static bool TryDuplicateShellMediumToken(out IntPtr primaryToken)
        {
            primaryToken = IntPtr.Zero;
            IntPtr hwnd = GetShellWindow();
            if (hwnd == IntPtr.Zero)
            {
                AppLogger.Warn("RendererSec", "TryDuplicateShellMediumToken: GetShellWindow() returned 0 (" + AppLogger.DescribeSessionContext() + ")");
                return false;
            }

            uint shellPid = 0;
            GetWindowThreadProcessId(hwnd, out shellPid);
            if (shellPid == 0)
            {
                AppLogger.Warn("RendererSec", "TryDuplicateShellMediumToken: shellPid=0 for hwnd=0x" + hwnd.ToInt64().ToString("X"));
                return false;
            }

            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, shellPid);
            if (hProc == IntPtr.Zero)
                hProc = OpenProcess(PROCESS_QUERY_INFORMATION, false, shellPid);
            if (hProc == IntPtr.Zero)
            {
                AppLogger.Warn("RendererSec", "TryDuplicateShellMediumToken: OpenProcess failed for shellPid=" + shellPid + " err=" + Marshal.GetLastWin32Error());
                return false;
            }

            IntPtr hShellToken = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(hProc, TOKEN_DUPLICATE | TOKEN_QUERY, out hShellToken))
                {
                    AppLogger.Warn("RendererSec", "TryDuplicateShellMediumToken: OpenProcessToken failed shellPid=" + shellPid + " err=" + Marshal.GetLastWin32Error());
                    return false;
                }

                // Only de-elevate when explorer.exe is genuinely running at Medium Integrity.
                uint shellIl = GetTokenIntegrityRid(hShellToken);
                if (shellIl != IntegrityMediumRid)
                {
                    AppLogger.Warn("RendererSec", "TryDuplicateShellMediumToken: shellPid=" + shellPid + " integrity=" + AppLogger.FormatIntegrity(shellIl) + " (expected Medium)");
                    return false;
                }

                uint desired = TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID;
                if (!DuplicateTokenEx(hShellToken, desired, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out primaryToken))
                {
                    AppLogger.Warn("RendererSec", "TryDuplicateShellMediumToken: DuplicateTokenEx failed err=" + Marshal.GetLastWin32Error());
                    return false;
                }

                AppLogger.Info("RendererSec", "TryDuplicateShellMediumToken: OK shellPid=" + shellPid + " hwnd=0x" + hwnd.ToInt64().ToString("X"));
                return primaryToken != IntPtr.Zero;
            }
            finally
            {
                if (hShellToken != IntPtr.Zero) CloseHandle(hShellToken);
                CloseHandle(hProc);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public uint nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SID_AND_ATTRIBUTES
        {
            public IntPtr Sid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_MANDATORY_LABEL
        {
            public SID_AND_ATTRIBUTES Label;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileMappingW(
            IntPtr hFile,
            ref SECURITY_ATTRIBUTES lpFileMappingAttributes,
            uint flProtect,
            uint dwMaximumSizeHigh,
            uint dwMaximumSizeLow,
            string lpName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken,
            uint dwDesiredAccess,
            IntPtr lpTokenAttributes,
            int ImpersonationLevel,
            int TokenType,
            out IntPtr phNewToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass, IntPtr TokenInformation, uint TokenInformationLength, out uint ReturnLength);

        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthorityCount(IntPtr pSid);

        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string StringSecurityDescriptor, uint StringSDRevision, out IntPtr SecurityDescriptor, out uint SecurityDescriptorSize);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetSecurityDescriptorSacl(IntPtr pSecurityDescriptor, out bool lpbSaclPresent, out IntPtr pSacl, out bool lpbSaclDefaulted);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern uint SetSecurityInfo(IntPtr handle, int ObjectType, uint SecurityInfo, IntPtr psidOwner, IntPtr psidGroup, IntPtr pDacl, IntPtr pSacl);
    }

    // Unified child process handle wrapper supporting both:
    //  1) De-elevated Medium-Integrity launch via explorer.exe token + CreateProcessWithTokenW + named pipes (--ipc-pipe)
    //  2) Standard Process.Start (--ipc over stdin/stdout)
    internal sealed class RendererChildProcess : IDisposable
    {
        private sealed class SafeNativeProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public SafeNativeProcessHandle(IntPtr handle) : base(true)
            {
                SetHandle(handle);
            }

            protected override bool ReleaseHandle()
            {
                return CloseHandle(handle);
            }
        }

        private const int IpcPipeBufferSize = 65536;
        private static readonly int HostPid = SafeGetCurrentPid();
        private static int _pipeCounter;

        private Process _managedProcess;
        private SafeNativeProcessHandle _nativeProcessHandle;
        private NamedPipeServerStream _pipeIn;
        private NamedPipeServerStream _pipeOut;
        private int _pid;
        private volatile bool _disposed;

        private static int SafeGetCurrentPid()
        {
            try { using (Process p = Process.GetCurrentProcess()) return p.Id; }
            catch { return 0; }
        }

        public StreamWriter Stdin { get; private set; }
        public StreamReader Stdout { get; private set; }
        public StreamReader Stderr { get; private set; }
        public int ProcessId { get { return _pid; } }
        public bool IsDeElevated { get; private set; }
        public string LaunchMode { get; private set; }

        private RendererChildProcess() { }

        public static RendererChildProcess Start(string exePath, string arguments, string workingDir)
        {
            uint prevErrorMode = 0;
            bool changedErrorMode = SetThreadErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX, out prevErrorMode);
            try
            {
                if (RendererSecurity.GetCurrentProcessIntegrityRid() >= RendererSecurity.IntegrityHighRid)
                {
                    RendererChildProcess deElevated;
                    if (TryStartDeElevatedWithPipes(exePath, workingDir, out deElevated))
                        return deElevated;

                    AppLogger.Warn("RendererLaunch", "De-elevated launch failed; falling back to elevated StartStandard (" + AppLogger.DescribeSessionContext() + ")");
                    RendererChildProcess fallback = StartStandard(exePath, arguments, workingDir);
                    fallback.LaunchMode = "standard-fallback";
                    return fallback;
                }

                return StartStandard(exePath, arguments, workingDir);
            }
            finally
            {
                if (changedErrorMode) SetThreadErrorMode(prevErrorMode, out prevErrorMode);
            }
        }

        // Helper for testing the --ipc-pipe named-pipe transport directly without requiring UAC elevation.
        internal static RendererChildProcess StartStandardWithNamedPipes(string exePath, string workingDir)
        {
            NamedPipeServerStream pipeIn = null;
            NamedPipeServerStream pipeOut = null;
            Process proc = null;
            try
            {
                string pipeBase = CreateIpcPipePair(out pipeIn, out pipeOut);
                IAsyncResult arIn = pipeIn.BeginWaitForConnection(null, null);
                IAsyncResult arOut = pipeOut.BeginWaitForConnection(null, null);

                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--ipc-pipe " + pipeBase,
                    WorkingDirectory = workingDir ?? "",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    StandardErrorEncoding = Encoding.UTF8
                };

                proc = Process.Start(psi);
                if (proc == null) throw new InvalidOperationException("Failed to start wallpaper renderer process.");
                ChildProcessJob.Shared.Attach(proc);

                if (!WaitForPipesOrExit(arIn, arOut, () => proc.HasExited, 3000))
                    throw new TimeoutException("Renderer did not connect to IPC named pipes.");

                pipeIn.EndWaitForConnection(arIn);
                pipeOut.EndWaitForConnection(arOut);

                var child = new RendererChildProcess
                {
                    _managedProcess = proc,
                    _pipeIn = pipeIn,
                    _pipeOut = pipeOut,
                    _pid = proc.Id,
                    IsDeElevated = false,
                    LaunchMode = "standard-pipe",
                    Stdin = new StreamWriter(pipeIn, new UTF8Encoding(false)) { AutoFlush = true },
                    Stdout = new StreamReader(pipeOut, Encoding.UTF8, false),
                    Stderr = proc.StandardError
                };
                proc = null; pipeIn = null; pipeOut = null;
                return child;
            }
            finally
            {
                if (proc != null)
                {
                    try { if (!proc.HasExited) proc.Kill(); } catch { }
                    try { proc.Dispose(); } catch { }
                }
                if (pipeIn != null) { try { pipeIn.Dispose(); } catch { } }
                if (pipeOut != null) { try { pipeOut.Dispose(); } catch { } }
            }
        }

        private static RendererChildProcess StartStandard(string exePath, string arguments, string workingDir)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = workingDir ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            Process proc = Process.Start(psi);
            if (proc == null) throw new InvalidOperationException("Failed to start wallpaper renderer process.");

            ChildProcessJob.Shared.Attach(proc);

            var child = new RendererChildProcess
            {
                _managedProcess = proc,
                _pid = proc.Id,
                IsDeElevated = false,
                LaunchMode = "standard",
                Stdin = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true },
                Stdout = proc.StandardOutput,
                Stderr = proc.StandardError
            };
            return child;
        }

        private static string CreateIpcPipePair(out NamedPipeServerStream pipeIn, out NamedPipeServerStream pipeOut)
        {
            int seq = Interlocked.Increment(ref _pipeCounter);
            string pipeBase = string.Format("LcdFusion_WpeCtl_{0}_{1}", HostPid, seq);
            PipeSecurity sec = RendererSecurity.CreatePipeSecurity();

            pipeIn = sec != null
                ? NamedPipeServerStreamAcl.Create(pipeBase + "_in", PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, IpcPipeBufferSize, IpcPipeBufferSize, sec)
                : new NamedPipeServerStream(pipeBase + "_in", PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, IpcPipeBufferSize, IpcPipeBufferSize);
            RendererSecurity.ApplyMediumMandatoryLabelIfElevated(pipeIn.SafePipeHandle);

            try
            {
                pipeOut = sec != null
                    ? NamedPipeServerStreamAcl.Create(pipeBase + "_out", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, IpcPipeBufferSize, IpcPipeBufferSize, sec)
                    : new NamedPipeServerStream(pipeBase + "_out", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, IpcPipeBufferSize, IpcPipeBufferSize);
                RendererSecurity.ApplyMediumMandatoryLabelIfElevated(pipeOut.SafePipeHandle);
            }
            catch
            {
                pipeIn.Dispose();
                pipeIn = null;
                throw;
            }

            return pipeBase;
        }

        private static bool WaitForPipesOrExit(IAsyncResult arIn, IAsyncResult arOut, Func<bool> hasExited, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            WaitHandle whIn = arIn.AsyncWaitHandle;
            WaitHandle whOut = arOut.AsyncWaitHandle;
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (arIn.IsCompleted && arOut.IsCompleted) return true;
                if (hasExited()) return false;
                int remain = (int)Math.Max(1, Math.Min(50, timeoutMs - sw.ElapsedMilliseconds));
                if (!arIn.IsCompleted) whIn.WaitOne(remain);
                else if (!arOut.IsCompleted) whOut.WaitOne(remain);
            }
            return arIn.IsCompleted && arOut.IsCompleted;
        }

        private static bool TryStartDeElevatedWithPipes(string exePath, string workingDir, out RendererChildProcess child)
        {
            child = null;
            IntPtr token;
            if (!RendererSecurity.TryDuplicateShellMediumToken(out token))
                return false;

            IntPtr envBlock = IntPtr.Zero;
            NamedPipeServerStream pipeIn = null;
            NamedPipeServerStream pipeOut = null;
            var pi = new PROCESS_INFORMATION();

            try
            {
                string pipeBase = CreateIpcPipePair(out pipeIn, out pipeOut);
                IAsyncResult arIn = pipeIn.BeginWaitForConnection(null, null);
                IAsyncResult arOut = pipeOut.BeginWaitForConnection(null, null);

                uint flags = CREATE_NO_WINDOW | CREATE_SUSPENDED;
                if (CreateEnvironmentBlock(out envBlock, token, false) && envBlock != IntPtr.Zero)
                    flags |= CREATE_UNICODE_ENVIRONMENT;
                else
                    envBlock = IntPtr.Zero;

                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                si.lpDesktop = @"winsta0\default";

                var cmdLine = new StringBuilder(string.Format("\"{0}\" --ipc-pipe {1}", exePath, pipeBase));
                bool ok = CreateProcessWithTokenW(
                    token,
                    0,
                    exePath,
                    cmdLine,
                    flags,
                    envBlock,
                    string.IsNullOrEmpty(workingDir) ? null : workingDir,
                    ref si,
                    out pi);

                if (!ok || pi.hProcess == IntPtr.Zero)
                {
                    AppLogger.Warn("RendererLaunch", "CreateProcessWithTokenW failed err=" + Marshal.GetLastWin32Error() + " exe='" + exePath + "'");
                    return false;
                }

                // Attach suspended child to the kill-on-close Job Object before executing user code.
                ChildProcessJob.Shared.Attach(pi.hProcess);
                ResumeThread(pi.hThread);
                CloseHandle(pi.hThread);
                pi.hThread = IntPtr.Zero;

                var connectSw = Stopwatch.StartNew();
                if (!WaitForPipesOrExit(arIn, arOut, () => WaitForSingleObject(pi.hProcess, 0) == WAIT_OBJECT_0, 3000))
                {
                    bool exited = WaitForSingleObject(pi.hProcess, 0) == WAIT_OBJECT_0;
                    uint exitCode = 0;
                    if (exited) GetExitCodeProcess(pi.hProcess, out exitCode);
                    AppLogger.Warn("RendererLaunch", string.Format(
                        "De-elevated pipe connect failed: childPid={0} pipeBase={1} elapsedMs={2} exited={3} exitCode=0x{4:X} inDone={5} outDone={6}",
                        pi.dwProcessId, pipeBase, connectSw.ElapsedMilliseconds, exited, exitCode, arIn.IsCompleted, arOut.IsCompleted));
                    try { TerminateProcess(pi.hProcess, 1); } catch { }
                    CloseHandle(pi.hProcess);
                    pi.hProcess = IntPtr.Zero;
                    return false;
                }

                pipeIn.EndWaitForConnection(arIn);
                pipeOut.EndWaitForConnection(arOut);
                AppLogger.Info("RendererLaunch", string.Format(
                    "De-elevated child connected: childPid={0} pipeBase={1} connectMs={2}",
                    pi.dwProcessId, pipeBase, connectSw.ElapsedMilliseconds));

                child = new RendererChildProcess
                {
                    _nativeProcessHandle = new SafeNativeProcessHandle(pi.hProcess),
                    _pipeIn = pipeIn,
                    _pipeOut = pipeOut,
                    _pid = (int)pi.dwProcessId,
                    IsDeElevated = true,
                    LaunchMode = "de-elevated-pipe",
                    Stdin = new StreamWriter(pipeIn, new UTF8Encoding(false)) { AutoFlush = true },
                    Stdout = new StreamReader(pipeOut, Encoding.UTF8, false),
                    Stderr = null
                };
                pi.hProcess = IntPtr.Zero;
                pipeIn = null;
                pipeOut = null;
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error("RendererLaunch", "TryStartDeElevatedWithPipes exception", ex);
                if (pi.hProcess != IntPtr.Zero)
                {
                    try { TerminateProcess(pi.hProcess, 1); } catch { }
                    CloseHandle(pi.hProcess);
                }
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                return false;
            }
            finally
            {
                if (pipeIn != null) { try { pipeIn.Dispose(); } catch { } }
                if (pipeOut != null) { try { pipeOut.Dispose(); } catch { } }
                if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        public bool HasExited
        {
            get
            {
                if (_disposed) return true;
                Process mp = _managedProcess;
                if (mp != null)
                {
                    try { return mp.HasExited; }
                    catch { return true; }
                }
                SafeNativeProcessHandle h = _nativeProcessHandle;
                if (h != null && !h.IsInvalid && !h.IsClosed)
                {
                    bool added = false;
                    try
                    {
                        h.DangerousAddRef(ref added);
                        if (added)
                            return WaitForSingleObject(h.DangerousGetHandle(), 0) == WAIT_OBJECT_0;
                    }
                    catch { return true; }
                    finally
                    {
                        if (added) h.DangerousRelease();
                    }
                }
                return true;
            }
        }

        public int ExitCode
        {
            get
            {
                Process mp = _managedProcess;
                if (mp != null)
                {
                    try { return mp.ExitCode; }
                    catch { return -1; }
                }
                SafeNativeProcessHandle h = _nativeProcessHandle;
                if (h != null && !h.IsInvalid && !h.IsClosed)
                {
                    bool added = false;
                    try
                    {
                        h.DangerousAddRef(ref added);
                        uint code;
                        if (added && GetExitCodeProcess(h.DangerousGetHandle(), out code))
                            return unchecked((int)code);
                    }
                    catch { }
                    finally
                    {
                        if (added) h.DangerousRelease();
                    }
                }
                return -1;
            }
        }

        public bool WaitForExit(int timeoutMs)
        {
            Process mp = _managedProcess;
            if (mp != null)
            {
                try { return mp.WaitForExit(timeoutMs); }
                catch { return true; }
            }
            SafeNativeProcessHandle h = _nativeProcessHandle;
            if (h != null && !h.IsInvalid && !h.IsClosed)
            {
                bool added = false;
                try
                {
                    h.DangerousAddRef(ref added);
                    if (added)
                        return WaitForSingleObject(h.DangerousGetHandle(), (uint)Math.Max(0, timeoutMs)) == WAIT_OBJECT_0;
                }
                catch { return true; }
                finally
                {
                    if (added) h.DangerousRelease();
                }
            }
            return true;
        }

        public void Kill()
        {
            Process mp = _managedProcess;
            if (mp != null)
            {
                try { if (!mp.HasExited) mp.Kill(); } catch { }
                return;
            }
            SafeNativeProcessHandle h = _nativeProcessHandle;
            if (h != null && !h.IsInvalid && !h.IsClosed)
            {
                bool added = false;
                try
                {
                    h.DangerousAddRef(ref added);
                    if (added) TerminateProcess(h.DangerousGetHandle(), 1);
                }
                catch { }
                finally
                {
                    if (added) h.DangerousRelease();
                }
            }
        }

        public void CloseStdin()
        {
            try { if (Stdin != null) Stdin.Dispose(); } catch { }
            Stdin = null;
            try { if (_pipeIn != null) _pipeIn.Dispose(); } catch { }
            _pipeIn = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            CloseStdin();
            try { if (Stdout != null) Stdout.Dispose(); } catch { }
            Stdout = null;
            try { if (_pipeOut != null) _pipeOut.Dispose(); } catch { }
            _pipeOut = null;
            try { if (Stderr != null) Stderr.Dispose(); } catch { }
            Stderr = null;

            Process mp = Interlocked.Exchange(ref _managedProcess, null);
            if (mp != null)
            {
                try { mp.Dispose(); } catch { }
            }
            SafeNativeProcessHandle h = Interlocked.Exchange(ref _nativeProcessHandle, null);
            if (h != null)
            {
                try { h.Dispose(); } catch { }
            }
        }

        private const uint SEM_FAILCRITICALERRORS = 0x0001;
        private const uint SEM_NOGPFAULTERRORBOX = 0x0002;
        private const uint CREATE_SUSPENDED = 0x00000004;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const uint WAIT_OBJECT_0 = 0x00000000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetThreadErrorMode(uint dwNewMode, out uint lpOldMode);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessWithTokenW(
            IntPtr hToken,
            uint dwLogonFlags,
            string lpApplicationName,
            StringBuilder lpCommandLine,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }

    // Manages one out-of-process offscreen Wallpaper Engine renderer and reads its BGRA frames via shared memory.
    internal sealed class WallpaperFrameSource : IBackgroundSource
    {
        private static int _shmCounter;

        private const int MaxConsecutiveRestarts = 3;
        private static readonly int[] RestartBackoffMs = { 1000, 3000, 8000 };
        private const int HealthyResetMs = 15000;
        private const int StartupStallTimeoutMs = 20000;

        private readonly object _sync = new object();
        private readonly string _rendererExe;
        private readonly string _wallpaperDir;
        private readonly string _assetsDir;
        private readonly string _screenTag;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Stopwatch _healthyWatch = new Stopwatch();
        private readonly Dictionary<string, object> _properties = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, object> _gpuSelection;
        private Dictionary<string, object> _lastSensors;

        private sealed class CommandPipeQueue
        {
            private const int MaxQueuedCommands = 64;
            private readonly object _qLock = new object();
            private readonly Queue<KeyValuePair<string, string>> _queue = new Queue<KeyValuePair<string, string>>(16);
            private readonly AutoResetEvent _wake = new AutoResetEvent(false);
            private volatile bool _closed;

            public void Enqueue(string cmdName, string line)
            {
                if (_closed || string.IsNullOrEmpty(line)) return;
                lock (_qLock)
                {
                    if (_closed) return;
                    bool isSensors = string.Equals(cmdName, "sensors", StringComparison.OrdinalIgnoreCase);
                    if (isSensors && _queue.Count > 0)
                    {
                        // Coalesce stale pending sensor updates so periodic telemetry never backs up the queue.
                        var filtered = new Queue<KeyValuePair<string, string>>(_queue.Count + 1);
                        while (_queue.Count > 0)
                        {
                            var item = _queue.Dequeue();
                            if (!string.Equals(item.Key, "sensors", StringComparison.OrdinalIgnoreCase))
                                filtered.Enqueue(item);
                        }
                        while (filtered.Count > 0)
                            _queue.Enqueue(filtered.Dequeue());
                    }
                    while (_queue.Count >= MaxQueuedCommands)
                        _queue.Dequeue();
                    _queue.Enqueue(new KeyValuePair<string, string>(cmdName ?? "", line));
                }
                try { _wake.Set(); } catch (ObjectDisposedException) { }
            }

            public void CloseAndEnqueueQuit()
            {
                lock (_qLock)
                {
                    if (_closed) return;
                    _queue.Clear();
                    _queue.Enqueue(new KeyValuePair<string, string>("quit", "{\"cmd\":\"quit\"}"));
                    _closed = true;
                }
                try { _wake.Set(); } catch (ObjectDisposedException) { }
            }

            public void Close()
            {
                lock (_qLock)
                {
                    if (_closed) return;
                    _closed = true;
                    _queue.Clear();
                }
                try { _wake.Set(); } catch (ObjectDisposedException) { }
            }

            public bool TryDequeueOrWait(out string cmdName, out string line)
            {
                while (true)
                {
                    lock (_qLock)
                    {
                        if (_queue.Count > 0)
                        {
                            var item = _queue.Dequeue();
                            cmdName = item.Key;
                            line = item.Value;
                            return true;
                        }
                        if (_closed)
                        {
                            cmdName = null;
                            line = null;
                            return false;
                        }
                    }
                    try { _wake.WaitOne(); }
                    catch (ObjectDisposedException)
                    {
                        cmdName = null;
                        line = null;
                        return false;
                    }
                }
            }

            public void DisposeWaitHandle()
            {
                try { _wake.Dispose(); } catch { }
            }
        }

        private RendererChildProcess _child;
        private CommandPipeQueue _cmdQueue;
        private Thread _stdinWriterThread;
        private Thread _stdoutReaderThread;
        private Thread _stderrReaderThread;
        private int _generation;

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private string _shmName = "";
        private volatile int _width;
        private volatile int _height;
        private volatile int _logicalWidth;
        private volatile int _logicalHeight;
        private volatile int _fps;
        private FitMode _fit = FitMode.Fill;
        private volatile bool _paused;
        private volatile bool _disposed;
        private int _restarting;

        private long _lastSeqLong;
        private ulong _lastSeq
        {
            get { return unchecked((ulong)Interlocked.Read(ref _lastSeqLong)); }
            set { Interlocked.Exchange(ref _lastSeqLong, unchecked((long)value)); }
        }
        private ulong _bitmapSeq;
        private bool _hasFrame;
        private byte[] _stagingBytes;
        private Bitmap _frameBitmap;

        private volatile string _lastError;
        private volatile string _lastErrorCode;
        private volatile string _backendName = "";
        private volatile string _activeGpuName = "";
        private volatile bool _isDeElevated;
        private volatile string _launchMode = "";

        private bool _readyReceived;
        private bool _fatalProtocolError;
        private bool _pendingRestart;
        private bool _restartExhausted;
        private long _nextRestartMs;
        private int _consecutiveCrashes;
        private int _totalRestarts;

        private long _childStartedAtMs;
        private bool _stallWarnLogged;
        private bool _firstFrameLogged;
        private bool _nonBlackFrameLogged;
        private bool _blackStreakWarnLogged;
        private bool _firstSensorsLogged;

        public WallpaperFrameSource(ScreenId screen, string rendererExe, string wallpaperDir, string assetsDir, int width, int height, int fps, Dictionary<string, object> initialProps = null, Dictionary<string, object> gpuSelection = null, FitMode initialFit = FitMode.Fill, int logicalWidth = 0, int logicalHeight = 0)
            : this(screen.ToString(), rendererExe, wallpaperDir, assetsDir, width, height, fps, initialProps, gpuSelection, initialFit, logicalWidth, logicalHeight)
        {
        }

        public WallpaperFrameSource(string screenTag, string rendererExe, string wallpaperDir, string assetsDir, int width, int height, int fps, Dictionary<string, object> initialProps = null, Dictionary<string, object> gpuSelection = null, FitMode initialFit = FitMode.Fill, int logicalWidth = 0, int logicalHeight = 0)
        {
            _screenTag = string.IsNullOrWhiteSpace(screenTag) ? "Screen" : screenTag.Trim();
            _rendererExe = rendererExe ?? "";
            _wallpaperDir = wallpaperDir ?? "";
            _assetsDir = assetsDir ?? "";
            _width = ClampDim(width);
            _height = ClampDim(height);
            _logicalWidth = logicalWidth > 0 ? ClampDim(logicalWidth) : _width;
            _logicalHeight = logicalHeight > 0 ? ClampDim(logicalHeight) : _height;
            _fps = ClampFps(fps);
            _fit = initialFit;
            if (gpuSelection != null && gpuSelection.Count > 0)
                _gpuSelection = new Dictionary<string, object>(gpuSelection);

            if (initialProps != null)
            {
                foreach (KeyValuePair<string, object> kv in initialProps)
                    if (!string.IsNullOrEmpty(kv.Key)) _properties[kv.Key] = kv.Value;
            }

            if (string.IsNullOrWhiteSpace(_rendererExe) || !File.Exists(_rendererExe))
                throw new FileNotFoundException("External wallpaper renderer executable not found.", _rendererExe);

            if (string.IsNullOrWhiteSpace(_wallpaperDir) || !Directory.Exists(_wallpaperDir))
                throw new DirectoryNotFoundException("Wallpaper directory not found: " + _wallpaperDir);

            lock (_sync)
            {
                StartChildAndLoadLocked();
            }
        }

        public bool IsAnimated { get { return true; } }
        public ulong FrameSequence { get { return _lastSeq; } }
        public string StatusError { get { return _lastError; } }
        public string StatusErrorCode { get { return _lastErrorCode; } }
        public string BackendName { get { return _backendName; } }
        public string ActiveGpuName { get { return _activeGpuName; } }
        public ulong LastFrameSequence { get { return _lastSeq; } }
        public int RenderWidth { get { return _width; } }
        public int RenderHeight { get { return _height; } }
        public int LogicalWidth { get { return _logicalWidth; } }
        public int LogicalHeight { get { return _logicalHeight; } }
        public bool IsDeElevated { get { return _isDeElevated; } }
        public string LaunchMode { get { return _launchMode; } }
        public int RestartCount { get { lock (_sync) { return _totalRestarts; } } }
        public bool IsRestartExhausted { get { lock (_sync) { return _restartExhausted; } } }
        public int ProcessId
        {
            get
            {
                lock (_sync)
                {
                    return (_child != null && !_child.HasExited) ? _child.ProcessId : 0;
                }
            }
        }

        public bool HasPendingFrame
        {
            get
            {
                lock (_sync)
                {
                    if (_disposed || _view == null) return false;
                    ulong seq = ReadShmUInt64Locked(WallpaperIpcProtocol.OffsetFrameSeq);
                    return seq > 0 && seq != _lastSeq;
                }
            }
        }

        public void Advance(int deltaMs)
        {
            lock (_sync)
            {
                if (_disposed) return;

                if (_child != null && _child.HasExited)
                {
                    HandleUnexpectedExitLocked();
                }

                if (_child != null && !_paused && _lastSeq == 0)
                {
                    long elapsedMs = _clock.ElapsedMilliseconds - _childStartedAtMs;
                    if (!_stallWarnLogged && elapsedMs >= 10000)
                    {
                        _stallWarnLogged = true;
                        ulong shmSeq = 0;
                        uint shmState = 0;
                        if (_view != null)
                        {
                            try
                            {
                                shmSeq = ReadShmUInt64Locked(WallpaperIpcProtocol.OffsetFrameSeq);
                                shmState = ReadShmUInt32Locked(WallpaperIpcProtocol.OffsetState);
                            }
                            catch { }
                        }
                        AppLogger.Warn("WpeIpc:" + _screenTag, string.Format(
                            "STALL 10s with 0 frames! gen={0} childPid={1} mode={2} ready={3} fatal={4} errCode='{5}' err='{6}' hasExited={7} shmSeq={8} shmState={9} ctx=({10})",
                            _generation, _child.ProcessId, _launchMode, _readyReceived, _fatalProtocolError,
                            _lastErrorCode ?? "", _lastError ?? "", _child.HasExited, shmSeq, shmState,
                            AppLogger.DescribeSessionContext()));
                    }

                    if (!_fatalProtocolError && elapsedMs >= StartupStallTimeoutMs)
                    {
                        ulong shmSeq = 0;
                        if (_view != null)
                        {
                            try
                            {
                                shmSeq = ReadShmUInt64Locked(WallpaperIpcProtocol.OffsetFrameSeq);
                            }
                            catch { }
                        }
                        if (shmSeq == 0)
                        {
                            int hungPid = _child.ProcessId;
                            AppLogger.Error("WpeIpc:" + _screenTag, string.Format(
                                "WATCHDOG: Child hung >{0}ms with 0 frames (gen={1} pid={2} ready={3} errCode='{4}'). Killing and scheduling restart.",
                                StartupStallTimeoutMs, _generation, hungPid, _readyReceived, _lastErrorCode ?? ""));
                            KillAndDetachChildLocked();
                            ScheduleOrExhaustRestartLocked(-2, "Renderer startup timeout");
                        }
                    }
                }

                // If the restarted renderer stays healthy and delivers frames long enough, reset crash streak.
                if (_child != null && _readyReceived && _consecutiveCrashes > 0 &&
                    _healthyWatch.IsRunning && _healthyWatch.ElapsedMilliseconds >= HealthyResetMs)
                {
                    _consecutiveCrashes = 0;
                }

                bool triggerRestart = false;
                if (_pendingRestart && !_paused && !_fatalProtocolError && _clock.ElapsedMilliseconds >= _nextRestartMs &&
                    Interlocked.CompareExchange(ref _restarting, 1, 0) == 0)
                {
                    _pendingRestart = false;
                    triggerRestart = true;
                }
                if (!triggerRestart) return;
            }

            // Spawn restarting child process on ThreadPool OFF _sync and OFF ContentEngine's render loop!
            System.Threading.Tasks.Task.Run(delegate
            {
                try
                {
                    StartChildAsync();
                }
                finally
                {
                    Volatile.Write(ref _restarting, 0);
                }
            });
        }

        private void StartChildAsync()
        {
            string exe;
            string workDir;
            lock (_sync)
            {
                if (_disposed) return;
                exe = _rendererExe;
                workDir = Path.GetDirectoryName(exe) ?? "";
            }

            RendererChildProcess child = null;
            try
            {
                child = RendererChildProcess.Start(exe, "--ipc", workDir);
                lock (_sync)
                {
                    if (_disposed)
                    {
                        try { child.Kill(); child.Dispose(); } catch { }
                        return;
                    }
                    AttachStartedChildAndLoadLocked(child);
                    child = null;
                    _totalRestarts++;
                }
            }
            catch (Exception ex)
            {
                if (child != null) { try { child.Kill(); child.Dispose(); } catch { } }
                lock (_sync)
                {
                    if (!_disposed)
                        ScheduleOrExhaustRestartLocked(-1, ex.Message);
                }
            }
        }

        public void EnsureSizeAndFps(int width, int height, int fps, FitMode fit = FitMode.Fill, int logicalWidth = 0, int logicalHeight = 0)
        {
            int w = ClampDim(width);
            int h = ClampDim(height);
            int lw = logicalWidth > 0 ? ClampDim(logicalWidth) : w;
            int lh = logicalHeight > 0 ? ClampDim(logicalHeight) : h;
            int f = ClampFps(fps);
            if (_disposed) return;
            if (w == _width && h == _height && lw == _logicalWidth && lh == _logicalHeight && f == _fps && fit == _fit) return;

            lock (_sync)
            {
                if (_disposed) return;
                if (w == _width && h == _height && lw == _logicalWidth && lh == _logicalHeight && f == _fps && fit == _fit) return;

                bool sizeChanged = (w != _width || h != _height);
                _width = w;
                _height = h;
                _logicalWidth = lw;
                _logicalHeight = lh;
                _fps = f;
                _fit = fit;

                if (_child == null || _child.HasExited)
                {
                    // Child is restarting or stopped; new dimensions will be applied when it reloads.
                    return;
                }

                MemoryMappedFile oldMmf = null;
                MemoryMappedViewAccessor oldView = null;
                if (sizeChanged)
                {
                    oldMmf = _mmf;
                    oldView = _view;
                    CreateSharedMemoryLocked(w, h);
                    _lastSeq = 0;
                    _bitmapSeq = 0;
                    _childStartedAtMs = _clock.ElapsedMilliseconds;
                    _stallWarnLogged = false;
                }

                var cmd = new Dictionary<string, object>
                {
                    { "cmd", "resize" },
                    { "width", w },
                    { "height", h },
                    { "logicalWidth", lw },
                    { "logicalHeight", lh },
                    { "fps", f },
                    { "fit", FitModeToWire(fit) }
                };
                // Only send "shm" when dimensions changed; sending "shm" on FPS/fit-only updates causes
                // wpe-renderer to reopen SHM and reset frameSeq = 0 unnecessarily.
                if (sizeChanged)
                    cmd["shm"] = _shmName;

                SendCommandLocked(cmd);

                if (sizeChanged)
                    DisposeMapping(oldMmf, oldView);
            }
        }

        private static string FitModeToWire(FitMode fit)
        {
            if (fit == FitMode.Fit) return "fit";
            if (fit == FitMode.Stretch) return "stretch";
            return "fill";
        }

        public void SetPaused(bool paused)
        {
            if (_disposed || _paused == paused) return;
            lock (_sync)
            {
                if (_disposed || _paused == paused) return;
                _paused = paused;
                if (!paused && _lastSeq == 0)
                {
                    _childStartedAtMs = _clock.ElapsedMilliseconds;
                    _stallWarnLogged = false;
                }
                if (_child != null && !_child.HasExited)
                {
                    SendCommandLocked(new Dictionary<string, object>
                    {
                        { "cmd", "pause" },
                        { "value", paused }
                    });
                }
            }
        }

        public void SetProperties(Dictionary<string, object> values)
        {
            if (values == null || values.Count == 0) return;
            lock (_sync)
            {
                if (_disposed) return;
                var copy = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, object> kv in values)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    _properties[kv.Key] = kv.Value;
                    copy[kv.Key] = kv.Value;
                }
                if (copy.Count > 0 && _child != null && !_child.HasExited)
                {
                    SendCommandLocked(new Dictionary<string, object>
                    {
                        { "cmd", "props" },
                        { "values", copy }
                    });
                }
            }
        }

        public void SetSensors(Dictionary<string, object> data, string preSerializedCommandLine = null)
        {
            if (data == null || data.Count == 0) return;
            lock (_sync)
            {
                if (_disposed) return;
                _lastSensors = data;
                if (_child != null && !_child.HasExited)
                {
                    if (!string.IsNullOrEmpty(preSerializedCommandLine))
                    {
                        SendRawCommandLocked("sensors", preSerializedCommandLine);
                    }
                    else
                    {
                        SendCommandLocked(new Dictionary<string, object>
                        {
                            { "cmd", "sensors" },
                            { "data", data }
                        });
                    }
                }
            }
        }

        private unsafe ulong ReadShmUInt64Locked(int offset)
        {
            if (_disposed || _view == null) return 0UL;
            byte* basePtr = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
            try
            {
                if (basePtr == null) return 0UL;
                return Volatile.Read(ref *(ulong*)(basePtr + offset));
            }
            finally
            {
                if (basePtr != null)
                    _view.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }

        private unsafe uint ReadShmUInt32Locked(int offset)
        {
            if (_disposed || _view == null) return 0u;
            byte* basePtr = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
            try
            {
                if (basePtr == null) return 0u;
                return Volatile.Read(ref *(uint*)(basePtr + offset));
            }
            finally
            {
                if (basePtr != null)
                    _view.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }

        private unsafe bool TryReadConsistentShmLocked(ref byte[] dest, out int outW, out int outH, out ulong outSeq)
        {
            outW = 0; outH = 0; outSeq = 0;
            if (_disposed || _view == null) return false;

            byte* basePtr = null;
            _view.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
            try
            {
                if (basePtr == null) return false;

                uint magic = Volatile.Read(ref *(uint*)(basePtr + WallpaperIpcProtocol.OffsetMagic));
                if (magic != WallpaperIpcProtocol.Magic) return false;

                int w = (int)Volatile.Read(ref *(uint*)(basePtr + WallpaperIpcProtocol.OffsetWidth));
                int h = (int)Volatile.Read(ref *(uint*)(basePtr + WallpaperIpcProtocol.OffsetHeight));
                int stride = (int)Volatile.Read(ref *(uint*)(basePtr + WallpaperIpcProtocol.OffsetStride));
                if (w != _width || h != _height || stride != w * 4 || w <= 0 || h <= 0) return false;

                int slotBytes = stride * h;
                if (dest == null || dest.Length != slotBytes)
                    dest = new byte[slotBytes];

                for (int attempt = 0; attempt < 3; attempt++)
                {
                    ulong seqBefore = Volatile.Read(ref *(ulong*)(basePtr + WallpaperIpcProtocol.OffsetFrameSeq));
                    if (seqBefore == 0) return false;

                    uint slot = Volatile.Read(ref *(uint*)(basePtr + WallpaperIpcProtocol.OffsetActiveSlot)) & 1u;
                    long offset = WallpaperIpcProtocol.HeaderSize + (long)slot * slotBytes;
                    fixed (byte* pDst = dest)
                    {
                        Buffer.MemoryCopy(basePtr + offset, pDst, slotBytes, slotBytes);
                    }
                    Thread.MemoryBarrier();

                    ulong seqAfter = Volatile.Read(ref *(ulong*)(basePtr + WallpaperIpcProtocol.OffsetFrameSeq));
                    if (seqAfter == seqBefore)
                    {
                        outW = w;
                        outH = h;
                        outSeq = seqBefore;
                        return true;
                    }
                }
                // All 3 seqlock attempts saw concurrent writer wrap; drop torn frame and retry next tick.
                return false;
            }
            finally
            {
                if (basePtr != null)
                    _view.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }

        /// <summary>
        /// Zero-GDI+ fast-path: copies the latest SHM frame directly into caller's BGRA buffer (skipping _stagingBytes + GDI+ Bitmap).
        /// Returns true if a valid frame is present in dst (either newly copied or already matching callerSeq).
        /// </summary>
        public bool TryCopyDirectBgra(ref byte[] dst, int expectedW, int expectedH, ref ulong callerSeq)
        {
            lock (_sync)
            {
                if (_disposed || _view == null || expectedW != _width || expectedH != _height) return false;

                ulong seq = ReadShmUInt64Locked(WallpaperIpcProtocol.OffsetFrameSeq);
                int slotBytes = expectedW * expectedH * 4;
                if (seq == 0) return false;

                if (seq == callerSeq && callerSeq != 0 && dst != null && dst.Length == slotBytes)
                    return true;

                int w, h;
                ulong copiedSeq;
                if (!TryReadConsistentShmLocked(ref dst, out w, out h, out copiedSeq))
                    return callerSeq != 0 && dst != null && dst.Length == slotBytes;

                callerSeq = copiedSeq;
                _lastSeq = copiedSeq;
                _hasFrame = true;
                LogBlackFrameDiagnosticsLocked(dst, w, h, w * 4, copiedSeq);
                return true;
            }
        }

        public Image AcquireFrame()
        {
            lock (_sync)
            {
                if (_disposed || _view == null) return _hasFrame ? _frameBitmap : null;

                ulong seqCheck = ReadShmUInt64Locked(WallpaperIpcProtocol.OffsetFrameSeq);
                if (seqCheck == 0 || (seqCheck == _bitmapSeq && _bitmapSeq != 0 && _hasFrame && _frameBitmap != null))
                    return _hasFrame ? _frameBitmap : null;

                int w, h;
                ulong seq;
                if (!TryReadConsistentShmLocked(ref _stagingBytes, out w, out h, out seq))
                    return _hasFrame ? _frameBitmap : null;

                int stride = w * 4;
                int slotBytes = stride * h;

                if (_frameBitmap == null || _frameBitmap.Width != w || _frameBitmap.Height != h)
                {
                    if (_frameBitmap != null) { try { _frameBitmap.Dispose(); } catch { } }
                    _frameBitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                }

                Rectangle rect = new Rectangle(0, 0, w, h);
                BitmapData data = _frameBitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    if (data.Stride == stride)
                    {
                        Marshal.Copy(_stagingBytes, 0, data.Scan0, slotBytes);
                    }
                    else
                    {
                        for (int y = 0; y < h; y++)
                            Marshal.Copy(_stagingBytes, y * stride, IntPtr.Add(data.Scan0, y * data.Stride), stride);
                    }
                }
                finally
                {
                    _frameBitmap.UnlockBits(data);
                }

                _bitmapSeq = seq;
                _lastSeq = seq;
                _hasFrame = true;
                LogBlackFrameDiagnosticsLocked(_stagingBytes, w, h, stride, seq);
                return _frameBitmap;
            }
        }

        private void LogBlackFrameDiagnosticsLocked(byte[] bgra, int w, int h, int stride, ulong seq)
        {
            if (!_firstFrameLogged || (!_nonBlackFrameLogged && !_blackStreakWarnLogged))
            {
                int maxRgb;
                int avgLuma;
                bool allBlack = SampleBgraBlackCheck(bgra, w, h, stride, out maxRgb, out avgLuma);
                long elapsed = _clock.ElapsedMilliseconds - _childStartedAtMs;
                if (!_firstFrameLogged)
                {
                    _firstFrameLogged = true;
                    AppLogger.Info("WpeFrame:" + _screenTag, string.Format(
                        "First SHM frame gen={0} pid={1} seq={2} size={3}x{4} allBlack={5} maxRgb={6} avgLuma={7} elapsedMs={8}",
                        _generation, _child != null ? _child.ProcessId : 0, seq, w, h, allBlack, maxRgb, avgLuma, elapsed));
                }
                if (!allBlack)
                {
                    _nonBlackFrameLogged = true;
                    AppLogger.Info("WpeFrame:" + _screenTag, string.Format(
                        "First NON-BLACK SHM frame gen={0} pid={1} seq={2} maxRgb={3} avgLuma={4} elapsedMs={5}",
                        _generation, _child != null ? _child.ProcessId : 0, seq, maxRgb, avgLuma, elapsed));
                }
                else if (!_blackStreakWarnLogged && elapsed >= 10000)
                {
                    _blackStreakWarnLogged = true;
                    AppLogger.Warn("WpeFrame:" + _screenTag, string.Format(
                        "STILL ALL-BLACK SHM frames after 10s! gen={0} pid={1} seq={2} maxRgb={3} avgLuma={4} ctx=({5})",
                        _generation, _child != null ? _child.ProcessId : 0, seq, maxRgb, avgLuma,
                        AppLogger.DescribeSessionContext()));
                }
            }
        }

        private static bool SampleBgraBlackCheck(byte[] bgra, int w, int h, int stride, out int maxRgb, out int avgLuma)
        {
            maxRgb = 0;
            avgLuma = 0;
            if (bgra == null || w <= 0 || h <= 0) return true;
            const int grid = 8;
            long lumaSum = 0;
            int samples = 0;
            for (int gy = 0; gy < grid; gy++)
            {
                int y = (gy * h) / grid + (h / (grid * 2));
                if (y >= h) y = h - 1;
                int row = y * stride;
                for (int gx = 0; gx < grid; gx++)
                {
                    int x = (gx * w) / grid + (w / (grid * 2));
                    if (x >= w) x = w - 1;
                    int idx = row + x * 4;
                    if (idx + 2 >= bgra.Length) continue;
                    int b = bgra[idx];
                    int g = bgra[idx + 1];
                    int r = bgra[idx + 2];
                    int m = Math.Max(r, Math.Max(g, b));
                    if (m > maxRgb) maxRgb = m;
                    lumaSum += (r * 77 + g * 150 + b * 29) >> 8;
                    samples++;
                }
            }
            avgLuma = samples > 0 ? (int)(lumaSum / samples) : 0;
            return maxRgb <= 4;
        }

        public void MarkFrameConsumed()
        {
            // _lastSeq is updated directly inside AcquireFrame when pixels are copied.
        }

        private void StartChildAndLoadLocked()
        {
            string workDir = Path.GetDirectoryName(_rendererExe) ?? "";
            RendererChildProcess child = RendererChildProcess.Start(_rendererExe, "--ipc", workDir);
            AttachStartedChildAndLoadLocked(child);
        }

        private void AttachStartedChildAndLoadLocked(RendererChildProcess child)
        {
            MemoryMappedFile oldMmf = _mmf;
            MemoryMappedViewAccessor oldView = _view;
            CreateSharedMemoryLocked(_width, _height);
            DisposeMapping(oldMmf, oldView);
            _lastSeq = 0;
            _bitmapSeq = 0;
            _readyReceived = false;
            _healthyWatch.Reset();
            _childStartedAtMs = _clock.ElapsedMilliseconds;
            _stallWarnLogged = false;
            _firstFrameLogged = false;
            _nonBlackFrameLogged = false;
            _blackStreakWarnLogged = false;
            _firstSensorsLogged = false;

            int gen = ++_generation;
            _child = child;
            if (_cmdQueue != null) _cmdQueue.Close();
            var cmdQueue = new CommandPipeQueue();
            _cmdQueue = cmdQueue;
            _isDeElevated = child.IsDeElevated;
            _launchMode = child.LaunchMode;
            AppLogger.Info("WpeIpc:" + _screenTag, string.Format(
                "Started child gen={0} pid={1} mode={2} deElevated={3} size={4}x{5} logical={6}x{7} fps={8} fit={9} paused={10} shm='{11}' dir='{12}'",
                gen, child.ProcessId, child.LaunchMode, child.IsDeElevated, _width, _height, _logicalWidth, _logicalHeight, _fps, _fit, _paused, _shmName, _wallpaperDir));

            var writerThread = new Thread(() => WriteStdinLoop(child, gen, cmdQueue))
            {
                IsBackground = true,
                Name = "WPE-Stdin-" + _screenTag + "-" + gen
            };
            _stdinWriterThread = writerThread;
            writerThread.Start();

            var stdoutThread = new Thread(() => ReadStdoutLoop(child, gen))
            {
                IsBackground = true,
                Name = "WPE-Stdout-" + _screenTag + "-" + gen
            };
            _stdoutReaderThread = stdoutThread;
            stdoutThread.Start();

            if (child.Stderr != null)
            {
                var stderrThread = new Thread(() => ReadStderrLoop(child, gen))
                {
                    IsBackground = true,
                    Name = "WPE-Stderr-" + _screenTag + "-" + gen
                };
                _stderrReaderThread = stderrThread;
                stderrThread.Start();
            }
            else
            {
                _stderrReaderThread = null;
            }

            var loadCmd = new Dictionary<string, object>
            {
                { "cmd", "load" },
                { "dir", _wallpaperDir },
                { "assets", _assetsDir },
                { "width", _width },
                { "height", _height },
                { "logicalWidth", _logicalWidth },
                { "logicalHeight", _logicalHeight },
                { "fps", _fps },
                { "fit", FitModeToWire(_fit) },
                { "shm", _shmName }
            };
            if (_properties.Count > 0)
            {
                loadCmd["props"] = new Dictionary<string, object>(_properties, StringComparer.OrdinalIgnoreCase);
            }
            if (_gpuSelection != null && _gpuSelection.Count > 0)
            {
                loadCmd["gpu"] = new Dictionary<string, object>(_gpuSelection);
            }
            SendCommandLocked(loadCmd);

            if (_paused)
            {
                SendCommandLocked(new Dictionary<string, object>
                {
                    { "cmd", "pause" },
                    { "value", true }
                });
            }
            if (_lastSensors != null && _lastSensors.Count > 0)
            {
                SendCommandLocked(new Dictionary<string, object>
                {
                    { "cmd", "sensors" },
                    { "data", _lastSensors }
                });
            }
        }

        private void KillAndDetachChildLocked()
        {
            RendererChildProcess child = _child;
            _child = null;
            CommandPipeQueue queue = _cmdQueue;
            _cmdQueue = null;
            _stdinWriterThread = null;
            _stdoutReaderThread = null;
            _stderrReaderThread = null;
            _readyReceived = false;
            _healthyWatch.Reset();
            if (queue != null) queue.Close();
            if (child != null)
            {
                try { child.Kill(); } catch { }
                try { child.Dispose(); } catch { }
            }
        }

        private void HandleUnexpectedExitLocked()
        {
            if (_disposed || _child == null) return;
            int pid = _child.ProcessId;
            int exitCode = _child.ExitCode;
            AppLogger.Warn("WpeIpc:" + _screenTag, string.Format(
                "Child exited unexpectedly: gen={0} pid={1} exitCode={2} (0x{2:X}) fatal={3} ready={4} lastSeq={5}",
                _generation, pid, exitCode, _fatalProtocolError, _readyReceived, _lastSeq));
            CommandPipeQueue queue = _cmdQueue;
            _cmdQueue = null;
            _stdinWriterThread = null;
            _stdoutReaderThread = null;
            _stderrReaderThread = null;
            if (queue != null) queue.Close();
            try { _child.Dispose(); } catch { }
            _child = null;
            _readyReceived = false;
            _healthyWatch.Reset();

            if (_fatalProtocolError)
            {
                // Keep the original protocol error (e.g. UNSUPPORTED_TYPE) without restarting.
                return;
            }

            ScheduleOrExhaustRestartLocked(exitCode, null);
        }

        private void ScheduleOrExhaustRestartLocked(int exitCode, string extraError)
        {
            if (_consecutiveCrashes < MaxConsecutiveRestarts)
            {
                _consecutiveCrashes++;
                int delayMs = RestartBackoffMs[Math.Min(_consecutiveCrashes - 1, RestartBackoffMs.Length - 1)];
                _pendingRestart = true;
                _nextRestartMs = _clock.ElapsedMilliseconds + delayMs;
                _lastErrorCode = "RENDERER_RESTARTING";
                _lastError = Loc.T("err.wpeRestarting", exitCode, _consecutiveCrashes, MaxConsecutiveRestarts);
                AppLogger.Warn("WpeIpc:" + _screenTag, string.Format(
                    "Scheduling restart {0}/{1} in {2}ms (exitCode={3}, extra='{4}')",
                    _consecutiveCrashes, MaxConsecutiveRestarts, delayMs, exitCode, extraError ?? ""));
            }
            else
            {
                _pendingRestart = false;
                _restartExhausted = true;
                _lastErrorCode = "RENDERER_CRASHED";
                _lastError = string.IsNullOrEmpty(extraError)
                    ? Loc.T("err.wpeCrashed", exitCode, MaxConsecutiveRestarts)
                    : Loc.T("err.wpeCrashed", exitCode, MaxConsecutiveRestarts) + " (" + extraError + ")";
                AppLogger.Error("WpeIpc:" + _screenTag, "Restart exhausted after " + MaxConsecutiveRestarts + " crashes: " + _lastError);
            }
        }

        private static string SanitizeShmTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return "scr";
            var sb = new StringBuilder(Math.Min(24, tag.Length));
            for (int i = 0; i < tag.Length && sb.Length < 24; i++)
            {
                char c = tag[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                    sb.Append(c);
                else
                    sb.Append('_');
            }
            return sb.Length > 0 ? sb.ToString() : "scr";
        }

        private static readonly int CurrentHostPid = GetHostPid();

        private static int GetHostPid()
        {
            try { using (Process p = Process.GetCurrentProcess()) return p.Id; }
            catch { return 0; }
        }

        private void CreateSharedMemoryLocked(int width, int height)
        {
            int seq = Interlocked.Increment(ref _shmCounter);
            string newName = string.Format(@"Local\LcdFusion_Wpe_{0}_{1}_{2}", CurrentHostPid, SanitizeShmTag(_screenTag), seq);

            long size = WallpaperIpcProtocol.CalculateMappingSize(width, height);
            MemoryMappedFile newMmf = null;
            MemoryMappedViewAccessor newView = null;
            try
            {
                newMmf = RendererSecurity.CreateSecuredSharedMemory(newName, size);
                newView = newMmf.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);

                newView.Write(WallpaperIpcProtocol.OffsetMagic, WallpaperIpcProtocol.Magic);
                newView.Write(WallpaperIpcProtocol.OffsetVersion, WallpaperIpcProtocol.Version);
                newView.Write(WallpaperIpcProtocol.OffsetWidth, (uint)width);
                newView.Write(WallpaperIpcProtocol.OffsetHeight, (uint)height);
                newView.Write(WallpaperIpcProtocol.OffsetStride, (uint)(width * 4));
                newView.Write(WallpaperIpcProtocol.OffsetActiveSlot, 0u);
                newView.Write(WallpaperIpcProtocol.OffsetFrameSeq, 0UL);
                newView.Write(WallpaperIpcProtocol.OffsetState, WallpaperIpcProtocol.StateInit);
                Thread.MemoryBarrier();

                _shmName = newName;
                _mmf = newMmf;
                _view = newView;
                newMmf = null;
                newView = null;
            }
            finally
            {
                DisposeMapping(newMmf, newView);
            }
        }

        private void SendCommandLocked(Dictionary<string, object> payload)
        {
            object cmdObj;
            string cmdName = (payload != null && payload.TryGetValue("cmd", out cmdObj) && cmdObj != null) ? Convert.ToString(cmdObj) : "";
            string line;
            try { line = JsonSerializer.Serialize(payload); }
            catch (Exception ex) { AppLogger.Error("WpeIpc:" + _screenTag, "Serialize command failed", ex); return; }
            SendRawCommandLocked(cmdName, line);
        }

        private void SendRawCommandLocked(string cmdName, string line)
        {
            if (_child == null || _cmdQueue == null || _child.HasExited) return;
            _cmdQueue.Enqueue(cmdName, line);
        }

        private void WriteStdinLoop(RendererChildProcess child, int generation, CommandPipeQueue queue)
        {
            try
            {
                string cmdName, line;
                while (queue.TryDequeueOrWait(out cmdName, out line))
                {
                    StreamWriter writer = child.Stdin;
                    if (writer == null || child.HasExited) break;
                    if (!string.Equals(cmdName, "sensors", StringComparison.OrdinalIgnoreCase))
                    {
                        AppLogger.Info("WpeIpc:" + _screenTag, "TX[pid=" + child.ProcessId + "] " + line);
                    }
                    else if (!_firstSensorsLogged)
                    {
                        _firstSensorsLogged = true;
                        AppLogger.Info("WpeIpc:" + _screenTag, "TX[pid=" + child.ProcessId + "] first sensors payload sent");
                    }
                    writer.WriteLine(line);
                }
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    AppLogger.Error("WpeIpc:" + _screenTag, "WriteStdinLoop failed", ex);
                    lock (_sync)
                    {
                        if (!_disposed && generation == _generation && ReferenceEquals(_child, child) &&
                            !_fatalProtocolError && !_pendingRestart)
                        {
                            _lastErrorCode = "IPC_WRITE_ERROR";
                            _lastError = "Renderer IPC error: " + ex.Message;
                            KillAndDetachChildLocked();
                            ScheduleOrExhaustRestartLocked(-4, _lastError);
                        }
                    }
                }
            }
            finally
            {
                queue.DisposeWaitHandle();
            }
        }

        private void ReadStdoutLoop(RendererChildProcess child, int generation)
        {
            try
            {
                StreamReader reader = child.Stdout;
                string line;
                while (!_disposed && reader != null && (line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    HandleEventLine(line, generation);
                }
            }
            catch { }

            // Detect unexpected EOF / crash promptly without holding _sync across WaitForExit(150).
            if (!_disposed && !child.HasExited)
                try { child.WaitForExit(150); } catch { }

            lock (_sync)
            {
                if (!_disposed && generation == _generation && ReferenceEquals(_child, child) && child.HasExited)
                    HandleUnexpectedExitLocked();
            }
        }

        private void ReadStderrLoop(RendererChildProcess child, int generation)
        {
            try
            {
                StreamReader reader = child.Stderr;
                string line;
                while (!_disposed && reader != null && (line = reader.ReadLine()) != null)
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        AppLogger.Warn("WpeStderr:" + _screenTag, "[pid=" + child.ProcessId + "] " + line);
                }
            }
            catch { }
        }

        private static bool TryGetJsonString(JsonElement obj, string name, out string value)
        {
            JsonElement prop;
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out prop))
            {
                switch (prop.ValueKind)
                {
                    case JsonValueKind.String:
                        value = prop.GetString();
                        return value != null;
                    case JsonValueKind.Number:
                        value = prop.GetRawText();
                        return true;
                    case JsonValueKind.True:
                        value = "true";
                        return true;
                    case JsonValueKind.False:
                        value = "false";
                        return true;
                }
            }
            value = null;
            return false;
        }

        private void HandleEventLine(string line, int generation)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(line))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return;
                    string ev;
                    if (!TryGetJsonString(root, "event", out ev)) return;

                    lock (_sync)
                    {
                        if (_disposed || generation != _generation) return;

                        if (string.Equals(ev, "ready", StringComparison.OrdinalIgnoreCase))
                        {
                            _lastError = null;
                            _lastErrorCode = null;
                            _fatalProtocolError = false;
                            _readyReceived = true;
                            _healthyWatch.Restart();
                            string backend;
                            if (TryGetJsonString(root, "backend", out backend))
                                _backendName = backend;
                            string gpu;
                            if (TryGetJsonString(root, "gpu", out gpu))
                                _activeGpuName = gpu;
                            AppLogger.Info("WpeIpc:" + _screenTag, string.Format(
                                "RX ready: gen={0} pid={1} backend='{2}' gpu='{3}' elapsedMs={4}",
                                generation, _child != null ? _child.ProcessId : 0, _backendName, _activeGpuName,
                                _clock.ElapsedMilliseconds - _childStartedAtMs));
                            if (_lastSensors != null && _lastSensors.Count > 0 && _child != null && !_child.HasExited)
                            {
                                SendCommandLocked(new Dictionary<string, object>
                                {
                                    { "cmd", "sensors" },
                                    { "data", _lastSensors }
                                });
                            }
                        }
                        else if (string.Equals(ev, "error", StringComparison.OrdinalIgnoreCase))
                        {
                            string code;
                            if (!TryGetJsonString(root, "code", out code))
                                code = "RENDERER_ERROR";
                            string msg;
                            if (!TryGetJsonString(root, "message", out msg))
                                msg = "Unknown renderer error";
                            _lastErrorCode = code;
                            _lastError = msg;

                            bool nonRec = IsNonRecoverableErrorCode(code);
                            AppLogger.Error("WpeIpc:" + _screenTag, string.Format(
                                "RX error: gen={0} pid={1} code='{2}' nonRecoverable={3} message='{4}'",
                                generation, _child != null ? _child.ProcessId : 0, code, nonRec, msg));

                            if (nonRec)
                            {
                                _fatalProtocolError = true;
                                _pendingRestart = false;
                            }
                            else if (!_readyReceived && !_pendingRestart && !_restartExhausted)
                            {
                                // Transient startup/load failure (e.g. cold-boot timeout or GPU/SHM hiccup):
                                // child stays alive on `continue;` in IPC loop, so recycle it with backoff.
                                AppLogger.Warn("WpeIpc:" + _screenTag, "Recycling child after transient load error: " + code);
                                KillAndDetachChildLocked();
                                ScheduleOrExhaustRestartLocked(-3, code + ": " + msg);
                            }
                        }
                        else if (string.Equals(ev, "status", StringComparison.OrdinalIgnoreCase))
                        {
                            string st;
                            if (!TryGetJsonString(root, "state", out st)) st = "";
                            AppLogger.Info("WpeIpc:" + _screenTag, "RX status: gen=" + generation + " pid=" + (_child != null ? _child.ProcessId : 0) + " state=" + st);
                        }
                        else if (string.Equals(ev, "log", StringComparison.OrdinalIgnoreCase))
                        {
                            string lvl;
                            if (!TryGetJsonString(root, "level", out lvl)) lvl = "INFO";
                            string msg;
                            if (!TryGetJsonString(root, "message", out msg)) msg = "";
                            string cat = "WpeChild:" + _screenTag + ":" + (_child != null ? _child.ProcessId : 0);
                            if (string.Equals(lvl, "ERROR", StringComparison.OrdinalIgnoreCase)) AppLogger.Error(cat, msg);
                            else if (string.Equals(lvl, "WARN", StringComparison.OrdinalIgnoreCase)) AppLogger.Warn(cat, msg);
                            else AppLogger.Info(cat, msg);
                        }
                    }
                }
            }
            catch { }
        }

        private static bool IsNonRecoverableErrorCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return false;
            return string.Equals(code, "UNSUPPORTED_TYPE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "WEBVIEW2_NOT_FOUND", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            RendererChildProcess child;
            CommandPipeQueue queue;
            Thread writerThread;
            Thread stdoutThread;
            Thread stderrThread;
            MemoryMappedFile mmf;
            MemoryMappedViewAccessor view;
            Bitmap bmp;

            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _pendingRestart = false;

                child = _child;
                _child = null;
                queue = _cmdQueue;
                _cmdQueue = null;
                writerThread = _stdinWriterThread;
                _stdinWriterThread = null;
                stdoutThread = _stdoutReaderThread;
                _stdoutReaderThread = null;
                stderrThread = _stderrReaderThread;
                _stderrReaderThread = null;
                mmf = _mmf;
                view = _view;
                _mmf = null;
                _view = null;
                bmp = _frameBitmap;
                _frameBitmap = null;
                _stagingBytes = null;
            }

            // Perform blocking quit/WaitForExit(400)/Kill strictly OUTSIDE _sync so engine/UI locks are never held.
            if (queue != null)
            {
                if (child != null && !child.HasExited)
                    queue.CloseAndEnqueueQuit();
                else
                    queue.Close();
            }

            if (writerThread != null && writerThread != Thread.CurrentThread)
            {
                try { writerThread.Join(150); } catch { }
            }

            if (child != null)
            {
                // Close stdin and wait/kill child first so stdout/stderr reach natural EOF before stream disposal.
                child.CloseStdin();

                try
                {
                    if (!child.HasExited && !child.WaitForExit(400))
                        child.Kill();
                }
                catch { }

                if (stdoutThread != null && stdoutThread != Thread.CurrentThread)
                {
                    try { stdoutThread.Join(150); } catch { }
                }
                if (stderrThread != null && stderrThread != Thread.CurrentThread)
                {
                    try { stderrThread.Join(150); } catch { }
                }

                try { child.Dispose(); } catch { }
            }

            DisposeMapping(mmf, view);
            if (bmp != null) { try { bmp.Dispose(); } catch { } }
        }

        private static void DisposeMapping(MemoryMappedFile mmf, MemoryMappedViewAccessor view)
        {
            try { if (view != null) view.Dispose(); } catch { }
            try { if (mmf != null) mmf.Dispose(); } catch { }
        }

        private static int ClampDim(int value)
        {
            if (value < 64) return 64;
            if (value > 2048) return 2048;
            return value;
        }

        private static int ClampFps(int fps)
        {
            if (fps < 1) return 1;
            if (fps > 60) return 60;
            return fps;
        }
    }
}
