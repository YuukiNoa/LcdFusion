using System;
using System.Diagnostics;
using System.Threading;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Lightweight background keepalive scheduler that invokes a resend/heartbeat callback after idle intervals.
    /// </summary>
    internal sealed class KeepaliveScheduler : IDisposable
    {
        private readonly object _sync = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly int _intervalMs;
        private readonly Action _callback;
        private readonly string _name;
        private Thread _thread;
        private long _lastActivityMs;
        private volatile bool _running;

        public KeepaliveScheduler(string name, int intervalMs, Action callback)
        {
            _name = name ?? "LcdKeepalive";
            _intervalMs = Math.Max(100, intervalMs);
            _callback = callback ?? throw new ArgumentNullException("callback");
        }

        public void Touch()
        {
            lock (_sync)
            {
                _lastActivityMs = _clock.ElapsedMilliseconds;
            }
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_running) return;
                _running = true;
                _lastActivityMs = _clock.ElapsedMilliseconds;
                _thread = new Thread(Run) { IsBackground = true, Name = _name };
                _thread.Start();
            }
        }

        public void Stop()
        {
            Thread t;
            lock (_sync)
            {
                _running = false;
                t = _thread;
                _thread = null;
            }
            if (t != null && t != Thread.CurrentThread)
            {
                try { t.Join(1000); } catch { }
            }
        }

        private void Run()
        {
            int pollMs = Math.Max(50, Math.Min(200, _intervalMs / 4));
            while (_running)
            {
                Thread.Sleep(pollMs);
                if (!_running) break;

                bool due;
                lock (_sync)
                {
                    due = (_clock.ElapsedMilliseconds - _lastActivityMs) >= _intervalMs;
                }
                if (due)
                {
                    try
                    {
                        _callback();
                    }
                    catch { }
                    Touch();
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
