using System;
using System.IO;
using HidSharp;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Native Windows HID transport powered by HidSharp (uses Windows in-box hidusb.sys; no Zadig required).
    /// Reuses TX/RX report buffers under _ioLock to eliminate per-report allocations (6,000+/sec).
    /// </summary>
    internal sealed class WinHidTransport : IHidTransport
    {
        private readonly object _ioLock = new object();
        private HidStream _stream;
        private int _outputReportLen;
        private int _inputReportLen;
        private int _featureReportLen;
        private byte[] _txBuf;
        private byte[] _rxBuf;
        private byte[] _featBuf;
        private volatile bool _disposed;

        public bool IsOpen
        {
            get
            {
                HidStream s = _stream;
                return !_disposed && s != null;
            }
        }

        public int OutputReportLength { get { return _outputReportLen; } }
        public int InputReportLength { get { return _inputReportLen; } }

        public static WinHidTransport Open(ushort vid, ushort pid, int minOutputBytes = 0, string productContains = null, string serialNumber = null)
        {
            HidDevice selected = null;
            bool requireSerial = !string.IsNullOrEmpty(serialNumber);
            foreach (HidDevice dev in DeviceList.Local.GetHidDevices(vid, pid))
            {
                // HidSharp's GetMaxOutputReportLength includes the 1-byte Report ID prefix.
                if (minOutputBytes > 0 && dev.GetMaxOutputReportLength() < minOutputBytes)
                    continue;
                if (!string.IsNullOrEmpty(productContains))
                {
                    string prod = "";
                    try { prod = dev.GetProductName() ?? ""; } catch { }
                    if (prod.IndexOf(productContains, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                if (requireSerial)
                {
                    string sn = "";
                    try { sn = dev.GetSerialNumber() ?? ""; } catch { }
                    if (string.Equals(sn, serialNumber, StringComparison.OrdinalIgnoreCase))
                    {
                        selected = dev;
                        break;
                    }
                    continue;
                }
                selected = dev;
                break;
            }

            if (selected == null)
            {
                string detail = requireSerial ? string.Format(" (serial '{0}')", serialNumber) : "";
                throw new IOException(string.Format("HID device {0:X4}:{1:X4}{2} not found.", vid, pid, detail));
            }

            HidStream stream;
            if (!selected.TryOpen(out stream) || stream == null)
                throw new IOException(string.Format("Failed to open HID device {0:X4}:{1:X4}.", vid, pid));

            int outLen = selected.GetMaxOutputReportLength();
            int inLen = selected.GetMaxInputReportLength();
            int featLen = selected.GetMaxFeatureReportLength();
            return new WinHidTransport
            {
                _stream = stream,
                _outputReportLen = outLen,
                _inputReportLen = inLen,
                _featureReportLen = featLen,
                _txBuf = new byte[Math.Max(outLen, 65)],
                _rxBuf = new byte[Math.Max(inLen, 65)],
                _featBuf = new byte[Math.Max(featLen, 65)]
            };
        }

        public void WriteReport(byte[] payload, int offset, int length, int timeoutMs = 2000)
        {
            if (payload == null) throw new ArgumentNullException("payload");
            lock (_ioLock)
            {
                EnsureOpen();
                _stream.WriteTimeout = timeoutMs;
                int reportSize = _outputReportLen > 0 ? _outputReportLen : (length + 1);
                if (_txBuf == null || _txBuf.Length < reportSize)
                    _txBuf = new byte[reportSize];
                Array.Clear(_txBuf, 0, reportSize);
                _txBuf[0] = 0x00; // Report ID 0 for devices without explicit report IDs
                int copy = Math.Min(length, reportSize - 1);
                if (copy > 0)
                    Buffer.BlockCopy(payload, offset, _txBuf, 1, copy);
                _stream.Write(_txBuf, 0, reportSize);
            }
        }

        public int ReadReport(byte[] buffer, int offset, int length, int timeoutMs = 2000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            lock (_ioLock)
            {
                EnsureOpen();
                _stream.ReadTimeout = timeoutMs;
                int rawLen = _inputReportLen > 0 ? _inputReportLen : (length + 1);
                if (_rxBuf == null || _rxBuf.Length < rawLen)
                    _rxBuf = new byte[rawLen];
                int n;
                try
                {
                    n = _stream.Read(_rxBuf, 0, rawLen);
                }
                catch (TimeoutException)
                {
                    return 0;
                }
                if (n <= 1) return 0;
                int payloadLen = Math.Min(n - 1, length);
                Buffer.BlockCopy(_rxBuf, 1, buffer, offset, payloadLen);
                return payloadLen;
            }
        }

        public void SetFeature(byte[] report, int length)
        {
            if (report == null) throw new ArgumentNullException("report");
            lock (_ioLock)
            {
                EnsureOpen();
                int featSize = _featureReportLen > 0 ? _featureReportLen : (length + 1);
                if (_featBuf == null || _featBuf.Length != featSize)
                    _featBuf = new byte[featSize];
                Array.Clear(_featBuf, 0, featSize);
                _featBuf[0] = 0x00;
                int copy = Math.Min(length, featSize - 1);
                if (copy > 0)
                    Buffer.BlockCopy(report, 0, _featBuf, 1, copy);
                _stream.SetFeature(_featBuf);
            }
        }

        public int GetFeature(byte[] buffer, int length)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            lock (_ioLock)
            {
                EnsureOpen();
                int featSize = _featureReportLen > 0 ? _featureReportLen : (length + 1);
                if (_featBuf == null || _featBuf.Length != featSize)
                    _featBuf = new byte[featSize];
                Array.Clear(_featBuf, 0, featSize);
                _featBuf[0] = 0x00;
                _stream.GetFeature(_featBuf);
                int copy = Math.Min(length, featSize - 1);
                Buffer.BlockCopy(_featBuf, 1, buffer, 0, copy);
                return copy;
            }
        }

        private void EnsureOpen()
        {
            if (_disposed || _stream == null)
                throw new IOException("HID transport is closed.");
        }

        public void Dispose()
        {
            lock (_ioLock)
            {
                if (_disposed) return;
                _disposed = true;
                try { if (_stream != null) _stream.Dispose(); } catch { }
                _stream = null;
            }
        }
    }
}
