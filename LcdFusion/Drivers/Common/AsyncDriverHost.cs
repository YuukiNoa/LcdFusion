using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Decouples any synchronous ILcdDriver from ContentEngine's render loop via a dedicated
    /// background worker thread with double-buffered latest-frame handoff and exponential disconnect backoff.
    /// Ensures a slow, blocking, or unplugged USB/HID/Serial display never stalls other displays or UI previews.
    /// Drivers implementing <see cref="IRefreshableDriver"/> are kept alive between frames by periodic
    /// <see cref="IRefreshableDriver.RefreshCurrentFrame"/> calls once streaming has started.
    /// </summary>
    internal sealed class AsyncDriverHost : ILcdDriver, IDynamicPanelDriver
    {
        private static readonly int[] BackoffScheduleMs = { 500, 1000, 2000, 5000 };
        private const int StopJoinTimeoutMs = 3500;

        private readonly ILcdDriver _inner;
        private readonly IRefreshableDriver _refreshable;
        private readonly object _sync = new object();
        // Serializes every call into _inner so a superseded (timed-out) worker and a new worker,
        // or a caller-thread Stop/Dispose, never touch the driver's native handles concurrently.
        private readonly object _ioLock = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private Thread _worker;
        private volatile int _generation;
        private volatile bool _stopRequested;
        private volatile bool _disposed;
        private int _disposeFlag;
        private bool _disposeInnerOnExit;

        // Latest-frame handoff (BGRA double-buffer guarded by _inFlightBgra, or owned cloned Bitmap).
        private byte[] _slotA;
        private byte[] _slotB;
        private byte[] _inFlightBgra;
        private byte[] _pendingBgra;
        private int _pendingW;
        private int _pendingH;
        private Rectangle? _pendingDirty;
        private bool _hasPendingBgra;

        private Bitmap _pendingBitmap;
        private bool _hasPendingBitmap;

        private int _pendingBrightness = -1;
        private int _applyingBrightness = -1;
        private int _brightnessApplyToken;
        private bool _pendingScreenOff;
        private bool _hasSentFrame;
        private bool _immediateRefresh;
        private long _lastRefreshMs;

        private DirectSendResult _lastResult;
        private int _consecutiveFailures;
        private long _nextRetryMs;

        public event Action PanelChanged;

        public AsyncDriverHost(ILcdDriver inner)
        {
            if (inner == null) throw new ArgumentNullException("inner");
            _inner = inner;
            _refreshable = inner as IRefreshableDriver;
            _lastResult = new DirectSendResult(true, inner.DisplayName + " ready.");

            var dyn = inner as IDynamicPanelDriver;
            if (dyn != null)
                dyn.PanelChanged += OnInnerPanelChanged;
        }

        private void OnInnerPanelChanged()
        {
            Action handler = PanelChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        public ILcdDriver Inner { get { return _inner; } }

        public bool TryGetCapability<T>(out T capability) where T : class
        {
            capability = _inner as T;
            if (capability != null) return true;
            var nested = _inner as AsyncDriverHost;
            if (nested != null) return nested.TryGetCapability(out capability);
            return false;
        }

        public string ScreenKey { get { return _inner.ScreenKey; } }
        public string ProtocolId { get { return _inner.ProtocolId; } }
        public string DisplayName { get { return _inner.DisplayName; } }
        public string SerialNumber { get { return _inner.SerialNumber; } }
        public int NativeWidth { get { return _inner.NativeWidth; } }
        public int NativeHeight { get { return _inner.NativeHeight; } }
        public DriverCapabilities Capabilities { get { return _inner.Capabilities; } }
        public bool IsConnected { get { return !_disposed && _inner.IsConnected; } }

        public int Brightness
        {
            get
            {
                lock (_sync)
                {
                    if (_pendingBrightness >= 0) return _pendingBrightness;
                    if (_applyingBrightness >= 0) return _applyingBrightness;
                }
                return _inner.Brightness;
            }
        }

        private bool IsWorkerRunningLocked()
        {
            return _worker != null && _worker.IsAlive;
        }

        private bool IsWorkerActiveLocked()
        {
            return _worker != null && _worker.IsAlive && !_stopRequested;
        }

        public void SetBrightness(int percent)
        {
            if (_disposed) return;
            int clamped = Math.Max(0, Math.Min(100, percent));
            bool viaWorker;
            int applyToken = 0;
            lock (_sync)
            {
                if (_disposed) return;
                viaWorker = IsWorkerActiveLocked();
                if (viaWorker)
                {
                    // Worker applies it (and immediately re-pushes for software-brightness drivers).
                    _pendingBrightness = clamped;
                }
                else
                {
                    // Applied directly below: nothing queued for a later worker to replay,
                    // and _applyingBrightness keeps Brightness consistent until _inner updates.
                    _pendingBrightness = -1;
                    _applyingBrightness = clamped;
                    applyToken = unchecked(++_brightnessApplyToken);
                }
            }
            if (viaWorker)
            {
                SignalWake();
                return;
            }
            // Worker not running: apply directly (software brightness is just stored; no frame to re-push).
            try
            {
                lock (_ioLock)
                {
                    try { _inner.SetBrightness(clamped); } catch { }
                }
            }
            finally
            {
                lock (_sync)
                {
                    if (_brightnessApplyToken == applyToken)
                        _applyingBrightness = -1;
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            int needed = width * height * 4;
            if (bgra.Length < needed)
                return new DirectSendResult(false, "BGRA buffer too small.");

            DirectSendResult snapshot;
            lock (_sync)
            {
                if (_disposed) return new DirectSendResult(false, "Driver disposed.");
                EnsureWorkerStartedLocked();

                // Write into whichever slot is NOT currently in-flight inside _inner.PushBgra,
                // preventing producer overwrites while the worker thread is encoding/transmitting.
                bool useA = !ReferenceEquals(_inFlightBgra, _slotA);
                byte[] dst = useA ? _slotA : _slotB;
                if (dst == null || dst.Length != needed)
                {
                    dst = new byte[needed];
                    if (useA) _slotA = dst;
                    else _slotB = dst;
                }
                Buffer.BlockCopy(bgra, 0, dst, 0, needed);

                _pendingBgra = dst;
                _pendingW = width;
                _pendingH = height;
                _pendingDirty = dirtyRect;
                _hasPendingBgra = true;

                if (_pendingBitmap != null)
                {
                    try { _pendingBitmap.Dispose(); } catch { }
                    _pendingBitmap = null;
                    _hasPendingBitmap = false;
                }

                snapshot = _lastResult;
            }
            SignalWake();
            return snapshot;
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bmp == null) return new DirectSendResult(false, "Invalid bitmap.");

            // Clone into an owned copy so ContentEngine can immediately reuse/dispose its canvas bitmap.
            Bitmap owned = null;
            try
            {
                owned = bmp.Clone(new Rectangle(0, 0, bmp.Width, bmp.Height), PixelFormat.Format32bppPArgb);
            }
            catch (Exception ex)
            {
                return new DirectSendResult(false, "Bitmap clone failed: " + ex.Message);
            }

            DirectSendResult snapshot;
            lock (_sync)
            {
                if (_disposed)
                {
                    owned.Dispose();
                    return new DirectSendResult(false, "Driver disposed.");
                }
                EnsureWorkerStartedLocked();

                if (_pendingBitmap != null)
                {
                    try { _pendingBitmap.Dispose(); } catch { }
                }
                _pendingBitmap = owned;
                _hasPendingBitmap = true;
                _hasPendingBgra = false;

                snapshot = _lastResult;
            }
            SignalWake();
            return snapshot;
        }

        public void ScreenOff()
        {
            if (_disposed) return;
            bool viaWorker;
            lock (_sync)
            {
                if (_disposed) return;
                _hasSentFrame = false;
                _immediateRefresh = false;
                _hasPendingBgra = false;
                if (_pendingBitmap != null)
                {
                    try { _pendingBitmap.Dispose(); } catch { }
                    _pendingBitmap = null;
                    _hasPendingBitmap = false;
                }
                viaWorker = IsWorkerActiveLocked();
                // Only queue for the worker; when applied directly below it must not be replayed
                // by a worker started later (that would tear down a freshly re-initialized session).
                _pendingScreenOff = viaWorker;
            }
            if (viaWorker)
            {
                SignalWake();
                return;
            }
            lock (_ioLock)
            {
                try { _inner.ScreenOff(); } catch { }
            }
        }

        public void Stop()
        {
            Thread t;
            lock (_sync)
            {
                _stopRequested = true;
                _hasSentFrame = false;
                _immediateRefresh = false;
                _lastRefreshMs = 0;
                _hasPendingBgra = false;
                _pendingScreenOff = false;
                if (_pendingBitmap != null)
                {
                    try { _pendingBitmap.Dispose(); } catch { }
                    _pendingBitmap = null;
                    _hasPendingBitmap = false;
                }
                _consecutiveFailures = 0;
                _nextRetryMs = 0;
                t = _worker;
            }
            SignalWake();

            if (t != null && t == Thread.CurrentThread)
            {
                // Called re-entrantly from the worker (e.g. a PanelChanged handler). The worker loop
                // observes _stopRequested and stops the inner driver on its own exit path.
                return;
            }

            bool workerExited = true;
            if (t != null)
            {
                try { workerExited = t.Join(StopJoinTimeoutMs); } catch { workerExited = !t.IsAlive; }
            }

            // If the worker is still blocked inside USB I/O, do not touch the driver from this thread:
            // the worker's exit path stops (and, after Dispose, disposes) the inner driver itself.
            if (!workerExited) return;

            lock (_ioLock)
            {
                try { _inner.Stop(); } catch { }
            }
        }

        private void SignalWake()
        {
            try { _wake.Set(); } catch (ObjectDisposedException) { } catch { }
        }

        private bool SupportsSoftwareBrightness()
        {
            DriverCapabilities caps = _inner.Capabilities;
            return caps != null && caps.SupportsSoftwareBrightness;
        }

        private void RecordSendResult(
            int myGen,
            DirectSendResult res,
            bool isPush,
            long referenceMs,
            byte[] failedBgra,
            int failedW,
            int failedH,
            ref Bitmap failedBmp)
        {
            if (res == null)
                res = new DirectSendResult(false, "Driver returned null result.");

            long now = _clock.ElapsedMilliseconds;
            lock (_sync)
            {
                if (myGen != _generation) return;
                _lastResult = res;
                if (res.Success)
                {
                    _consecutiveFailures = 0;
                    _nextRetryMs = 0;
                    if (isPush && !_pendingScreenOff && !_stopRequested && !_disposed)
                    {
                        _hasSentFrame = true;
                    }
                    _lastRefreshMs = referenceMs;
                }
                else
                {
                    int idx = Math.Min(_consecutiveFailures, BackoffScheduleMs.Length - 1);
                    _consecutiveFailures++;
                    _nextRetryMs = now + BackoffScheduleMs[idx];

                    bool active = !_pendingScreenOff && !_stopRequested && !_disposed;
                    if (active)
                    {
                        if (isPush && !_hasPendingBgra && !_hasPendingBitmap)
                        {
                            // Retain the failed frame so static scenes retry automatically after backoff
                            // (e.g. once Myth.Cool/TRCC closes or a transient USB error clears).
                            if (failedBmp != null)
                            {
                                _pendingBitmap = failedBmp;
                                _hasPendingBitmap = true;
                                failedBmp = null;
                            }
                            else if (failedBgra != null)
                            {
                                _pendingBgra = failedBgra;
                                _pendingW = failedW;
                                _pendingH = failedH;
                                _pendingDirty = null;
                                _hasPendingBgra = true;
                            }
                        }
                        else if (!isPush && _hasSentFrame)
                        {
                            _immediateRefresh = true;
                        }
                    }
                }
            }
        }

        private void EnsureWorkerStartedLocked()
        {
            // A worker that is alive but has been asked to stop (e.g. Stop() timed out while it was
            // blocked in I/O) is superseded: bump the generation so it exits without stopping the new
            // session, and start a fresh worker. _ioLock keeps their driver calls from overlapping.
            if (IsWorkerRunningLocked() && !_stopRequested) return;
            _stopRequested = false;
            int gen = unchecked(_generation + 1);
            _generation = gen;
            _worker = new Thread(() => WorkerLoop(gen))
            {
                IsBackground = true,
                Name = "LCD Driver " + ScreenKey
            };
            _worker.Start();
        }

        private void WorkerLoop(int myGen)
        {
            while (!_stopRequested && !_disposed && myGen == _generation)
            {
                int brToApply = -1;
                int brApplyToken = 0;
                bool doScreenOff = false;
                bool doRefresh = false;
                byte[] bgra = null;
                int w = 0, h = 0;
                Rectangle? dirty = null;
                Bitmap bmp = null;
                long waitMs = 250;

                // Read inner driver metadata outside _sync to avoid lock ordering issues.
                bool supportsSwBrightness = SupportsSoftwareBrightness();
                int refreshIntervalMs = _refreshable != null ? Math.Max(10, _refreshable.RefreshIntervalMs) : 0;

                lock (_sync)
                {
                    if (_stopRequested || _disposed || myGen != _generation) break;

                    if (_pendingScreenOff)
                    {
                        doScreenOff = true;
                        _pendingScreenOff = false;
                        _hasSentFrame = false;
                        _immediateRefresh = false;
                    }
                    if (_pendingBrightness >= 0)
                    {
                        brToApply = _pendingBrightness;
                        _pendingBrightness = -1;
                        _applyingBrightness = brToApply;
                        brApplyToken = unchecked(++_brightnessApplyToken);
                    }

                    long now = _clock.ElapsedMilliseconds;
                    bool inBackoff = _nextRetryMs > 0 && now < _nextRetryMs;

                    if (!doScreenOff && !inBackoff)
                    {
                        if (_hasPendingBitmap && _pendingBitmap != null)
                        {
                            bmp = _pendingBitmap;
                            _pendingBitmap = null;
                            _hasPendingBitmap = false;
                            _immediateRefresh = false;
                        }
                        else if (_hasPendingBgra && _pendingBgra != null)
                        {
                            bgra = _pendingBgra;
                            _inFlightBgra = bgra;
                            w = _pendingW;
                            h = _pendingH;
                            dirty = _pendingDirty;
                            _hasPendingBgra = false;
                            _immediateRefresh = false;
                        }
                        else if (_refreshable != null && _hasSentFrame)
                        {
                            if (_immediateRefresh || (brToApply >= 0 && supportsSwBrightness))
                            {
                                doRefresh = true;
                                _immediateRefresh = false;
                            }
                            else
                            {
                                long dueMs = _lastRefreshMs + refreshIntervalMs;
                                if (now >= dueMs)
                                {
                                    doRefresh = true;
                                }
                                else
                                {
                                    waitMs = Math.Max(1, Math.Min(int.MaxValue, dueMs - now));
                                }
                            }
                        }
                    }
                    else if (!doScreenOff && inBackoff)
                    {
                        if (brToApply >= 0 && _refreshable != null && _hasSentFrame && supportsSwBrightness)
                        {
                            _immediateRefresh = true;
                        }
                        if (_hasPendingBitmap || _hasPendingBgra || (_refreshable != null && _hasSentFrame))
                        {
                            waitMs = Math.Max(10, Math.Min(500, _nextRetryMs - now));
                        }
                    }
                }

                if (brToApply >= 0)
                {
                    try
                    {
                        lock (_ioLock)
                        {
                            try { _inner.SetBrightness(brToApply); } catch { }
                        }
                    }
                    finally
                    {
                        lock (_sync)
                        {
                            if (_brightnessApplyToken == brApplyToken)
                                _applyingBrightness = -1;
                        }
                    }
                }

                if (doScreenOff)
                {
                    lock (_ioLock)
                    {
                        try { _inner.ScreenOff(); } catch { }
                    }
                    continue;
                }

                if (bmp != null || bgra != null)
                {
                    DirectSendResult res;
                    try
                    {
                        try
                        {
                            lock (_ioLock)
                            {
                                res = bmp != null
                                    ? _inner.PushBitmap(bmp)
                                    : _inner.PushBgra(bgra, w, h, dirty);
                            }
                        }
                        catch (Exception ex)
                        {
                            res = new DirectSendResult(false, ex.Message);
                        }

                        RecordSendResult(myGen, res, true, _clock.ElapsedMilliseconds, bgra, w, h, ref bmp);
                    }
                    finally
                    {
                        if (bgra != null)
                        {
                            lock (_sync)
                            {
                                if (ReferenceEquals(_inFlightBgra, bgra))
                                    _inFlightBgra = null;
                            }
                        }
                        if (bmp != null)
                        {
                            try { bmp.Dispose(); } catch { }
                        }
                    }
                    continue;
                }

                if (doRefresh)
                {
                    long opStartMs = _clock.ElapsedMilliseconds;
                    DirectSendResult res;
                    try
                    {
                        lock (_ioLock)
                        {
                            res = _refreshable.RefreshCurrentFrame();
                        }
                    }
                    catch (Exception ex)
                    {
                        res = new DirectSendResult(false, ex.Message);
                    }

                    Bitmap noBmp = null;
                    RecordSendResult(myGen, res, false, opStartMs, null, 0, 0, ref noBmp);
                    continue;
                }

                try { _wake.WaitOne((int)waitMs); } catch { break; }
            }

            ExitWorker(myGen);
        }

        private void ExitWorker(int myGen)
        {
            // A superseded worker leaves the driver alone: the newer worker owns the session.
            bool current = myGen == _generation;
            if (current)
            {
                lock (_ioLock)
                {
                    try { _inner.Stop(); } catch { }
                }
            }

            bool disposeInner;
            lock (_sync)
            {
                if (_worker == Thread.CurrentThread) _worker = null;
                disposeInner = myGen == _generation && _disposeInnerOnExit;
                if (disposeInner) _disposeInnerOnExit = false;
            }

            if (disposeInner)
                DisposeInnerResources();
        }

        private void DisposeInnerResources()
        {
            lock (_ioLock)
            {
                try { _inner.Dispose(); } catch { }
            }
            try { _wake.Dispose(); } catch { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeFlag, 1) != 0) return;
            _disposed = true;
            var dyn = _inner as IDynamicPanelDriver;
            if (dyn != null)
                dyn.PanelChanged -= OnInnerPanelChanged;
            PanelChanged = null;
            Stop();

            bool disposeNow;
            lock (_sync)
            {
                // If the worker is still alive (blocked in I/O, or Dispose was called from the worker
                // itself), hand inner disposal to its exit path to avoid a use-after-free of native handles.
                disposeNow = !IsWorkerRunningLocked();
                if (!disposeNow) _disposeInnerOnExit = true;
            }

            if (disposeNow)
                DisposeInnerResources();
        }
    }
}
