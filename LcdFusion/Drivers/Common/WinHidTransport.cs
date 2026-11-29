using System;
using System.IO;
using HidSharp;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Native Windows HID transport powered by HidSharp (uses Windows in-box hidusb.sys; no Zadig required).
    /// Transparently handles Report ID 0x00 prefixing and stripping.
    /// </summary>
    internal sealed class WinHidTransport : IHidTransport
    {
        private readonly object _ioLock = new object();
        private HidStream _stream;
        private int _outputReportLen;
        private int _inputReportLen;
        private bool _disposed;

        public bool IsOpen
        {
            get { return !_disposed && _stream != null; }
        }

        public int OutputReportLength { get { return _outputReportLen; } }
        public int InputReportLength { get { return _inputReportLen; } }

        public static WinHidTransport Open(ushort vid, ushort pid, int minOutputBytes = 0, string productContains = null)
        {
            HidDevice selected = null;
            foreach (HidDevice dev in DeviceList.Local.GetHidDevices(vid, pid))
            {
                if (minOutputBytes > 0 && dev.GetMaxOutputReportLength() < minOutputBytes)
                    continue;
                if (!string.IsNullOrEmpty(productContains))
                {
                    string prod = "";
                    try { prod = dev.GetProductName() ?? ""; } catch { }
                    if (prod.IndexOf(productContains, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                selected = dev;
                break;
            }

            if (selected == null)
                throw new IOException(string.Format("HID device {0:X4}:{1:X4} not found.", vid, pid));

            HidStream stream;
            if (!selected.TryOpen(out stream) || stream == null)
                throw new IOException(string.Format("Failed to open HID device {0:X4}:{1:X4}.", vid, pid));

            return new WinHidTransport
            {
                _stream = stream,
                _outputReportLen = selected.GetMaxOutputReportLength(),
                _inputReportLen = selected.GetMaxInputReportLength()
            };
        }

        public void WriteReport(byte[] payload, int offset, int length, int timeoutMs = 2000)
        {
            if (payload == null) throw new ArgumentNullException("payload");
            lock (_ioLock)
            {
                EnsureOpen();
                _stream.WriteTimeout = timeoutMs;
                int reportSize = Math.Max(_outputReportLen, length + 1);
                byte[] report = new byte[reportSize];
                report[0] = 0x00; // Report ID 0 for devices without explicit report IDs
                int copy = Math.Min(length, reportSize - 1);
                Buffer.BlockCopy(payload, offset, report, 1, copy);
                _stream.Write(report, 0, reportSize);
            }
        }

        public int ReadReport(byte[] buffer, int offset, int length, int timeoutMs = 2000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            lock (_ioLock)
            {
                EnsureOpen();
                _stream.ReadTimeout = timeoutMs;
                int rawLen = Math.Max(_inputReportLen, length + 1);
                byte[] raw = new byte[rawLen];
                int n;
                try
                {
                    n = _stream.Read(raw, 0, rawLen);
                }
                catch (TimeoutException)
                {
                    return 0;
                }
                if (n <= 1) return 0;
                int payloadLen = Math.Min(n - 1, length);
                Buffer.BlockCopy(raw, 1, buffer, offset, payloadLen);
                return payloadLen;
            }
        }

        public void SetFeature(byte[] report, int length)
        {
            if (report == null) throw new ArgumentNullException("report");
            lock (_ioLock)
            {
                EnsureOpen();
                byte[] buf = new byte[length + 1];
                buf[0] = 0x00;
                Buffer.BlockCopy(report, 0, buf, 1, length);
                _stream.SetFeature(buf);
            }
        }

        public int GetFeature(byte[] buffer, int length)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            lock (_ioLock)
            {
                EnsureOpen();
                byte[] buf = new byte[length + 1];
                buf[0] = 0x00;
                _stream.GetFeature(buf);
                int copy = Math.Min(length, buf.Length - 1);
                Buffer.BlockCopy(buf, 1, buffer, 0, copy);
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
