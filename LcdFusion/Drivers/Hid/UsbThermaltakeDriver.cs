using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Hid
{
    /// <summary>
    /// Clean-room native Windows HID driver for Thermaltake 6" LCD / TOUGHLIQUID Ultra (264A:2347, 720x1480).
    /// 1024-byte HID reports: HTTP-like CRLF control commands framed as 5A 00 <len+5> <text> <sum_u8> 5A 00,
    /// and JPEG frames chunked into 1000-byte slices with 24-byte header (5C 03 FD 00 <total_u16be> <idx_u16be> 01 ...).
    /// </summary>
    internal sealed class UsbThermaltakeDriver : ILcdDriver, IRefreshableDriver
    {
        public const ushort VendorId = 0x264A;
        public const ushort ProductId = 0x2347;
        private const int ReportSize = 1024;
        private const int ChunkPayloadSize = 1000;
        private const int ChunkHeaderSize = 24;

        private readonly object _sync = new object();
        private readonly Func<IHidTransport> _hidFactory;
        private readonly byte[] _reportBuf = new byte[ReportSize];
        private readonly byte[] _replyBuf = new byte[ReportSize];
        private byte[] _brightnessBuf;
        private IHidTransport _hid;
        private byte[] _lastJpeg;
        private bool _initialized;
        private bool _disposed;
        private int _seqNumber = 1;
        private int _brightness = 100;

        public UsbThermaltakeDriver(string screenKey, string serialNumber = "", Func<IHidTransport> hidFactory = null)
        {
            ScreenKey = screenKey;
            SerialNumber = serialNumber ?? "";
            _hidFactory = hidFactory ?? (() => WinHidTransport.Open(VendorId, ProductId, ReportSize, null, SerialNumber));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = false,
                SupportsSoftwareBrightness = true,
                SupportsPartialUpdates = false,
                SupportsScreenOff = false,
                IsExperimental = true,
                DefaultFps = 15,
                StreamIntervalMs = 66
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-thermaltake"; } }
        public string DisplayName { get { return "Thermaltake 6\" LCD"; } }
        public string SerialNumber { get; }
        public int NativeWidth { get { return 720; } }
        public int NativeHeight { get { return 1480; } }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { IHidTransport h = _hid; return !_disposed && h != null && h.IsOpen; } }
        public int Brightness { get { return _brightness; } }
        public int RefreshIntervalMs { get { return 1000; } }

        internal static byte[] BuildControlReport(string methodLine, string jsonBody, int seqNumber)
        {
            string body = jsonBody ?? "";
            string text = methodLine + "\r\n" +
                          "SeqNumber:" + seqNumber + "\r\n" +
                          "Date:" + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" +
                          "Content-Length:" + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" +
                          body;
            byte[] textBytes = Encoding.UTF8.GetBytes(text);
            int copyLen = Math.Min(textBytes.Length, ReportSize - 6);
            int totalLen = copyLen + 5;
            byte[] report = new byte[ReportSize];
            report[0] = 0x5A;
            report[1] = 0x00;
            report[2] = (byte)(totalLen & 0xFF);
            if (copyLen > 0)
                Buffer.BlockCopy(textBytes, 0, report, 3, copyLen);

            int sum = 0;
            for (int i = 0; i < 3 + copyLen; i++) sum += report[i];
            int endIdx = 3 + copyLen;
            report[endIdx] = (byte)(sum & 0xFF);
            report[endIdx + 1] = 0x5A;
            report[endIdx + 2] = 0x00;
            return report;
        }

        internal static List<byte[]> BuildJpegReports(byte[] jpeg)
        {
            var reports = new List<byte[]>();
            int totalChunks = Math.Max(1, (jpeg.Length + ChunkPayloadSize - 1) / ChunkPayloadSize);
            for (int idx = 0; idx < totalChunks; idx++)
            {
                int off = idx * ChunkPayloadSize;
                int take = Math.Min(ChunkPayloadSize, jpeg.Length - off);
                byte[] report = new byte[ReportSize];
                report[0] = 0x5C;
                report[1] = 0x03;
                report[2] = 0xFD;
                report[3] = 0x00;
                report[4] = (byte)(totalChunks >> 8);
                report[5] = (byte)(totalChunks & 0xFF);
                report[6] = (byte)(idx >> 8);
                report[7] = (byte)(idx & 0xFF);
                report[8] = 0x01;
                if (take > 0)
                    Buffer.BlockCopy(jpeg, off, report, ChunkHeaderSize, take);
                reports.Add(report);
            }
            return reports;
        }

        public void SetBrightness(int percent)
        {
            _brightness = Math.Max(0, Math.Min(100, percent));
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            lock (_sync)
            {
                try
                {
                    EnsureInitializedLocked();
                    byte[] src = bgra;
                    int br = _brightness;
                    if (br < 100)
                    {
                        int needed = width * height * 4;
                        if (_brightnessBuf == null || _brightnessBuf.Length < needed)
                            _brightnessBuf = new byte[needed];
                        PixelEncoders.ApplyBrightnessInto(bgra, _brightnessBuf, needed, br);
                        src = _brightnessBuf;
                    }
                    byte[] jpeg = ImageEncoders.EncodeJpeg(src, width, height, 512 * 1024, 90);
                    SendJpegLocked(jpeg);
                    _lastJpeg = jpeg;
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return new DirectSendResult(false, "Use PushBgra for Thermaltake.");
        }

        private void EnsureInitializedLocked()
        {
            if (_hid != null && _hid.IsOpen && _initialized) return;
            ResetLocked();
            _hid = _hidFactory();
            SendControlLocked("POST conn 1", "");
            SendControlLocked("POST realtimeDisplay 1", "{\"enable\":true}");
            _initialized = true;
        }

        private void SendControlLocked(string method, string json)
        {
            byte[] report = BuildControlReport(method, json, _seqNumber++);
            _hid.WriteReport(report, 0, report.Length, 2000);
            _hid.ReadReport(_replyBuf, 0, _replyBuf.Length, 1000);
        }

        private void SendJpegLocked(byte[] jpeg)
        {
            byte[] report = _reportBuf;
            int totalChunks = Math.Max(1, (jpeg.Length + ChunkPayloadSize - 1) / ChunkPayloadSize);
            for (int idx = 0; idx < totalChunks; idx++)
            {
                int off = idx * ChunkPayloadSize;
                int take = Math.Min(ChunkPayloadSize, jpeg.Length - off);
                Array.Clear(report, 0, ChunkHeaderSize);
                report[0] = 0x5C;
                report[1] = 0x03;
                report[2] = 0xFD;
                report[3] = 0x00;
                report[4] = (byte)(totalChunks >> 8);
                report[5] = (byte)(totalChunks & 0xFF);
                report[6] = (byte)(idx >> 8);
                report[7] = (byte)(idx & 0xFF);
                report[8] = 0x01;
                if (take > 0)
                    Buffer.BlockCopy(jpeg, off, report, ChunkHeaderSize, take);
                if (take < ChunkPayloadSize)
                    Array.Clear(report, ChunkHeaderSize + take, ChunkPayloadSize - take);
                _hid.WriteReport(report, 0, ReportSize, 2000);
            }
        }

        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            lock (_sync)
            {
                if (_disposed || _lastJpeg == null)
                    return new DirectSendResult(true, DisplayName + " idle.");
                try
                {
                    EnsureInitializedLocked();
                    SendJpegLocked(_lastJpeg);
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        public void ScreenOff() { }

        public void Stop()
        {
            lock (_sync)
            {
                _lastJpeg = null;
                if (_hid != null && _hid.IsOpen && _initialized)
                {
                    try { SendControlLocked("POST realtimeDisplay 1", "{\"enable\":false}"); } catch { }
                }
                ResetLocked();
            }
        }

        private void ResetLocked()
        {
            _initialized = false;
            if (_hid != null) { try { _hid.Dispose(); } catch { } _hid = null; }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    internal sealed class UsbThermaltakeFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-thermaltake"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbThermaltakeDriver.VendorId || c.Pid != UsbThermaltakeDriver.ProductId) continue;
                string key = "usb-thermaltake:" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
                if (!seen.Add(key)) continue;

                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "Thermaltake 6\" LCD",
                    HardwareId = "264A:2347",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = ProductCatalog.FindByModelId("thermaltake-lcd-6"),
                    CreateDriver = () => new UsbThermaltakeDriver(key, sn)
                };
            }
        }
    }
}
