using System;
using System.Diagnostics;
using System.Threading;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Timer-based keepalive scheduler (zero dedicated polling threads).
    /// Invokes a resend/heartbeat callback after idle intervals and guarantees no overlapping callbacks or post-dispose firing.
    /// </summary>
    internal sealed class KeepaliveScheduler : IDisposable
    {
        private readonly object _sync = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly int _intervalMs;
        private readonly Action _callback;
        private Timer _timer;
        private long _lastActivityMs;
        private int _inCallback;
        private bool _running;
        private bool _disposed;

        public KeepaliveScheduler(string name, int intervalMs, Action callback)
        {
            _intervalMs = Math.Max(100, intervalMs);
            _callback = callback ?? throw new ArgumentNullException("callback");
        }

        public void Touch()
        {
            lock (_sync)
            {
                _lastActivityMs = _clock.ElapsedMilliseconds;
                if (_running && !_disposed && _timer != null)
                {
                    try { _timer.Change(_intervalMs, Timeout.Infinite); } catch { }
                }
            }
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_disposed || _running) return;
                _running = true;
                _lastActivityMs = _clock.ElapsedMilliseconds;
                if (_timer == null)
                    _timer = new Timer(OnTimerTick, null, _intervalMs, Timeout.Infinite);
                else
                    try { _timer.Change(_intervalMs, Timeout.Infinite); } catch { }
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                _running = false;
                if (_timer != null)
                {
                    try { _timer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }
            }
        }

        private void OnTimerTick(object state)
        {
            if (Interlocked.CompareExchange(ref _inCallback, 1, 0) != 0)
                return;

            try
            {
                long remaining;
                lock (_sync)
                {
                    if (_disposed || !_running) return;
                    long elapsed = _clock.ElapsedMilliseconds - _lastActivityMs;
                    remaining = _intervalMs - elapsed;
                    if (remaining > 10)
                    {
                        try { _timer.Change((int)remaining, Timeout.Infinite); } catch { }
                        return;
                    }
                }

                try
                {
                    _callback();
                }
                catch { }

                lock (_sync)
                {
                    if (!_disposed && _running && _timer != null)
                    {
                        _lastActivityMs = _clock.ElapsedMilliseconds;
                        try { _timer.Change(_intervalMs, Timeout.Infinite); } catch { }
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _inCallback, 0);
            }
        }

        public void Dispose()
        {
            Timer t;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _running = false;
                t = _timer;
                _timer = null;
            }
            if (t != null)
            {
                try { t.Dispose(); } catch { }
            }
        }
    }
}
