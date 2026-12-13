using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LcdFusion
{
    // Lightweight, thread-safe asynchronous file logger writing to %APPDATA%\LcdFusion\logs\lcdfusion.log
    // via a single background writer thread with persistent file handle and automatic 5 MB rotation.
    // Never blocks UI/render/USB threads on disk I/O and never throws into caller code.
    internal static class AppLogger
    {
        private const long MaxLogBytes = 5L * 1024L * 1024L;
        private const int QueueCapacity = 2048;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly int CurrentPid = SafePid();
        private static readonly string _logsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LcdFusion",
            "logs");
        private static readonly string _logPath = Path.Combine(_logsDir, "lcdfusion.log");
        private static readonly string _prevLogPath = Path.Combine(_logsDir, "lcdfusion.prev.log");

        private static readonly object WriterInitLock = new object();
        private static readonly BlockingCollection<string> Queue = new BlockingCollection<string>(QueueCapacity);
        private static readonly ManualResetEventSlim FlushDone = new ManualResetEventSlim(true);
        private static volatile bool _writerStarted;
        private static volatile bool _stopped;
        private static Thread _writerThread;
        private static int _droppedCount;

        static AppLogger()
        {
            AppDomain.CurrentDomain.ProcessExit += delegate { FlushAndStop(); };
        }

        public static string LogsDirectory { get { return _logsDir; } }
        public static string LogFilePath { get { return _logPath; } }

        public static void Info(string category, string message)
        {
            Enqueue("INFO", category, message, urgentFlush: false);
        }

        public static void Warn(string category, string message)
        {
            Enqueue("WARN", category, message, urgentFlush: false);
        }

        public static void Error(string category, string message, Exception ex = null)
        {
            if (ex != null)
            {
                string detail = FormatException(ex);
                Enqueue("ERROR", category, string.IsNullOrEmpty(message) ? detail : (message + " | " + detail), urgentFlush: true);
            }
            else
            {
                Enqueue("ERROR", category, message, urgentFlush: true);
            }
        }

        internal static string FormatException(Exception ex)
        {
            if (ex == null) return "";
            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "{0} (0x{1:X8}): {2}", ex.GetType().FullName, ex.HResult, ex.Message);
            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                sb.AppendLine();
                sb.Append(ex.StackTrace);
            }
            var agg = ex as AggregateException;
            if (agg != null && agg.InnerExceptions != null && agg.InnerExceptions.Count > 0)
            {
                for (int i = 0; i < agg.InnerExceptions.Count; i++)
                {
                    sb.AppendLine();
                    sb.AppendFormat(CultureInfo.InvariantCulture, "  --- Inner[{0}] --- ", i);
                    sb.Append(FormatException(agg.InnerExceptions[i]));
                }
            }
            else if (ex.InnerException != null)
            {
                sb.AppendLine();
                sb.Append("  --- Inner --- ");
                sb.Append(FormatException(ex.InnerException));
            }
            return sb.ToString();
        }

        public static void Flush(int timeoutMs = 1500)
        {
            if (_stopped || !_writerStarted) return;
            try
            {
                FlushDone.Reset();
                if (Queue.TryAdd(FlushSentinel))
                    FlushDone.Wait(timeoutMs);
            }
            catch { }
        }

        public static void FlushAndStop()
        {
            if (_stopped) return;
            Thread t;
            lock (WriterInitLock)
            {
                if (_stopped) return;
                _stopped = true;
                t = _writerThread;
            }
            try { Queue.CompleteAdding(); } catch { }
            if (t != null && t != Thread.CurrentThread)
            {
                try { t.Join(2000); } catch { }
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
            if (rid >= 0x4000) return "System(0x" + rid.ToString("X", CultureInfo.InvariantCulture) + ")";
            if (rid >= 0x3000) return "High(0x" + rid.ToString("X", CultureInfo.InvariantCulture) + ")";
            if (rid >= 0x2000) return "Medium(0x" + rid.ToString("X", CultureInfo.InvariantCulture) + ")";
            if (rid >= 0x1000) return "Low(0x" + rid.ToString("X", CultureInfo.InvariantCulture) + ")";
            return "0x" + rid.ToString("X", CultureInfo.InvariantCulture);
        }

        public static string DescribeSessionContext()
        {
            try
            {
                int sessionId = -1;
                try
                {
                    using (Process p = Process.GetCurrentProcess())
                        sessionId = p.SessionId;
                }
                catch { }
                uint rid = RendererSecurity.GetCurrentProcessIntegrityRid();
                string inputDesk = GetInputDesktopName();
                IntPtr shellHwnd = GetShellWindow();
                uint shellPid = 0;
                if (shellHwnd != IntPtr.Zero)
                    GetWindowThreadProcessId(shellHwnd, out shellPid);
                return string.Format(
                    CultureInfo.InvariantCulture,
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

        private const string FlushSentinel = "\0__FLUSH__";

        private static void EnsureWriterStarted()
        {
            if (_writerStarted || _stopped) return;
            lock (WriterInitLock)
            {
                if (_writerStarted || _stopped) return;
                _writerStarted = true;
                _writerThread = new Thread(WriterLoop)
                {
                    IsBackground = true,
                    Priority = ThreadPriority.BelowNormal,
                    Name = "LCD Fusion Logger"
                };
                _writerThread.Start();
            }
        }

        private static void Enqueue(string level, string category, string message, bool urgentFlush)
        {
            try
            {
                if (_stopped) return;
                EnsureWriterStarted();

                string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                int tid = Thread.CurrentThread.ManagedThreadId;
                string cat = string.IsNullOrEmpty(category) ? "App" : category;
                string line = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} [PID:{1} T:{2:D2}] [{3}] [{4}] {5}{6}",
                    ts, CurrentPid, tid, level, cat, message ?? "", Environment.NewLine);

                if (!Queue.TryAdd(line))
                {
                    Interlocked.Increment(ref _droppedCount);
                    return;
                }
                if (urgentFlush)
                    Queue.TryAdd(FlushSentinel);
            }
            catch { }
        }

        private static void WriterLoop()
        {
            StreamWriter writer = null;
            long currentBytes = 0;
            bool dirEnsured = false;
            long lastFlushTicks = Stopwatch.GetTimestamp();
            long flushIntervalTicks = Stopwatch.Frequency / 2; // flush at least every 500ms when idle

            try
            {
                while (!Queue.IsCompleted)
                {
                    string item;
                    bool gotItem;
                    try
                    {
                        gotItem = Queue.TryTake(out item, 500);
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }

                    if (!gotItem)
                    {
                        if (writer != null)
                        {
                            try { writer.Flush(); } catch { }
                            lastFlushTicks = Stopwatch.GetTimestamp();
                        }
                        continue;
                    }

                    if (ReferenceEquals(item, FlushSentinel) || item == FlushSentinel)
                    {
                        if (writer != null)
                        {
                            try { writer.Flush(); } catch { }
                            lastFlushTicks = Stopwatch.GetTimestamp();
                        }
                        FlushDone.Set();
                        continue;
                    }

                    try
                    {
                        if (!dirEnsured)
                        {
                            Directory.CreateDirectory(_logsDir);
                            dirEnsured = true;
                        }

                        if (writer == null)
                            writer = OpenWriter(out currentBytes);

                        int dropped = Interlocked.Exchange(ref _droppedCount, 0);
                        if (dropped > 0)
                        {
                            string dropNote = string.Format(
                                CultureInfo.InvariantCulture,
                                "{0} [PID:{1}] [WARN] [AppLogger] Dropped {2} log entries due to queue saturation.{3}",
                                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                                CurrentPid, dropped, Environment.NewLine);
                            writer.Write(dropNote);
                            currentBytes += Utf8NoBom.GetByteCount(dropNote);
                        }

                        writer.Write(item);
                        currentBytes += Utf8NoBom.GetByteCount(item);

                        if (currentBytes >= MaxLogBytes)
                        {
                            CloseWriter(ref writer);
                            RotateLogFiles();
                            writer = OpenWriter(out currentBytes);
                        }
                        else if (Queue.Count == 0 || (Stopwatch.GetTimestamp() - lastFlushTicks) >= flushIntervalTicks)
                        {
                            writer.Flush();
                            lastFlushTicks = Stopwatch.GetTimestamp();
                        }
                    }
                    catch
                    {
                        CloseWriter(ref writer);
                    }
                }
            }
            finally
            {
                CloseWriter(ref writer);
                FlushDone.Set();
            }
        }

        private static StreamWriter OpenWriter(out long length)
        {
            var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096);
            length = fs.Length;
            return new StreamWriter(fs, Utf8NoBom, 4096);
        }

        private static void CloseWriter(ref StreamWriter writer)
        {
            if (writer == null) return;
            try { writer.Flush(); } catch { }
            try { writer.Dispose(); } catch { }
            writer = null;
        }

        private static void RotateLogFiles()
        {
            try
            {
                if (!File.Exists(_logPath)) return;
                string tmpPrev = _prevLogPath + ".tmp";
                try
                {
                    if (File.Exists(tmpPrev)) File.Delete(tmpPrev);
                    File.Move(_logPath, tmpPrev);
                    if (File.Exists(_prevLogPath)) File.Delete(_prevLogPath);
                    File.Move(tmpPrev, _prevLogPath);
                }
                catch
                {
                    // Fallback: if log is held by another viewer, keep it bounded via copy + truncate.
                    try
                    {
                        File.Copy(_logPath, _prevLogPath, overwrite: true);
                        using (var fs = new FileStream(_logPath, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite)) { }
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static int SafePid()
        {
            try
            {
                using (Process p = Process.GetCurrentProcess())
                    return p.Id;
            }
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
