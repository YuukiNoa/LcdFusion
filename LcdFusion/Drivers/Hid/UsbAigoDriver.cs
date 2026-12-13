using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Hid
{
    /// <summary>
    /// Clean-room native Windows HID driver for AIGO Xingcanchen 9.16" case screen (1D6B:0103, product contains "AIGO").
    /// Uses 1024-byte native Windows HID reports (no Zadig), 5A/5B byte-stuffed HTTP-like control commands,
    /// 24-byte unescaped picture headers + <= 1000B JPEG chunks, and 5.0s STATE heartbeat.
    /// </summary>
    internal sealed class UsbAigoDriver : ILcdDriver, IRefreshableDriver
    {
        public const ushort VendorId = 0x1D6B;
        public const ushort ProductId = 0x0103;
        private const int ReportSize = 1024;
        private const int ChunkPayloadSize = 1000;
        private const int ChunkHeaderSize = 24;
        private const int MaxJpegBytes = 512 * 1024;

        private readonly object _sync = new object();
        private readonly Func<IHidTransport> _hidFactory;
        private readonly byte[] _reportBuf = new byte[ReportSize];
        private readonly byte[] _replyBuf = new byte[ReportSize];
        private byte[] _brightnessBuf;
        private IHidTransport _hid;
        private bool _initialized;
        private bool _disposed;
        private int _seqNumber = 1;
        private int _brightness = 100;

        public UsbAigoDriver(string screenKey, string serialNumber = "", Func<IHidTransport> hidFactory = null)
        {
            ScreenKey = screenKey;
            SerialNumber = serialNumber ?? "";
            _hidFactory = hidFactory ?? (() => WinHidTransport.Open(VendorId, ProductId, ReportSize, "AIGO", SerialNumber));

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
        public string ProtocolId { get { return "usb-aigo"; } }
        public string DisplayName { get { return "AIGO Xingcanchen 9.16\""; } }
        public string SerialNumber { get; }
        public int NativeWidth { get { return 462; } }
        public int NativeHeight { get { return 1920; } }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { IHidTransport h = _hid; return !_disposed && h != null && h.IsOpen; } }
        public int Brightness { get { return _brightness; } }
        public int RefreshIntervalMs { get { return 5000; } }

        internal static byte[] ByteStuff(byte[] raw)
        {
            using (var ms = new MemoryStream(raw.Length + 16))
            {
                for (int i = 0; i < raw.Length; i++)
                {
                    if (raw[i] == 0x5A) { ms.WriteByte(0x5B); ms.WriteByte(0x01); }
                    else if (raw[i] == 0x5B) { ms.WriteByte(0x5B); ms.WriteByte(0x02); }
                    else ms.WriteByte(raw[i]);
                }
                return ms.ToArray();
            }
        }

        internal static byte[] BuildControlReport(string methodLine, string jsonBody, int seqNumber)
        {
            string body = jsonBody ?? "";
            string text = methodLine + "\r\n" +
                          "SeqNumber:" + seqNumber + "\r\n" +
                          "Content-Length:" + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" +
                          body;
            byte[] textBytes = Encoding.UTF8.GetBytes(text);
            int innerLen = textBytes.Length;
            byte[] inner = new byte[2 + innerLen + 1];
            inner[0] = (byte)(innerLen >> 8);
            inner[1] = (byte)(innerLen & 0xFF);
            Buffer.BlockCopy(textBytes, 0, inner, 2, innerLen);

            int sum = 0;
            for (int i = 0; i < 2 + innerLen; i++) sum += inner[i];
            inner[2 + innerLen] = (byte)(sum & 0xFF);

            byte[] stuffed = ByteStuff(inner);
            if (stuffed.Length > ReportSize - 2)
                throw new InvalidOperationException("AIGO control report exceeds 1024-byte HID report size (" + stuffed.Length + " bytes).");
            byte[] report = new byte[ReportSize];
            report[0] = 0x5A;
            Buffer.BlockCopy(stuffed, 0, report, 1, stuffed.Length);
            report[1 + stuffed.Length] = 0x5A;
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
                int lenField = take + 21;
                byte[] report = new byte[ReportSize];
                report[0] = 0x5C;
                report[1] = (byte)(lenField >> 8);
                report[2] = (byte)(lenField & 0xFF);
                report[3] = 0x34;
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
                    byte[] jpeg = ImageEncoders.EncodeJpeg(src, width, height, MaxJpegBytes, 85);
                    WriteJpegReportsLocked(jpeg);
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        private void WriteJpegReportsLocked(byte[] jpeg)
        {
            byte[] report = _reportBuf;
            int totalChunks = Math.Max(1, (jpeg.Length + ChunkPayloadSize - 1) / ChunkPayloadSize);
            for (int idx = 0; idx < totalChunks; idx++)
            {
                int off = idx * ChunkPayloadSize;
                int take = Math.Min(ChunkPayloadSize, jpeg.Length - off);
                int lenField = take + 21;
                Array.Clear(report, 0, ChunkHeaderSize);
                report[0] = 0x5C;
                report[1] = (byte)(lenField >> 8);
                report[2] = (byte)(lenField & 0xFF);
                report[3] = 0x34;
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

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return new DirectSendResult(false, "Use PushBgra for AIGO.");
        }

        private void EnsureInitializedLocked()
        {
            if (_hid != null && _hid.IsOpen && _initialized) return;
            ResetLocked();
            _hid = _hidFactory();
            SendControlLocked("POST power 1", "{\"event\":\"resume\"}");
            Thread.Sleep(100);
            SendControlLocked("POST conn 1", "");
            SendControlLocked("STATE all 1", "{\"heartbeat\":1}");
            SendControlLocked("POST realtimeDisplay 1", "{\"enable\":true}");
            _initialized = true;
        }

        private void SendControlLocked(string method, string json)
        {
            byte[] report = BuildControlReport(method, json, _seqNumber++);
            _hid.WriteReport(report, 0, report.Length, 2000);
            _hid.ReadReport(_replyBuf, 0, _replyBuf.Length, 1000);
        }

        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            lock (_sync)
            {
                if (_disposed || _hid == null || !_hid.IsOpen || !_initialized)
                    return new DirectSendResult(true, DisplayName + " idle.");
                try
                {
                    SendControlLocked("STATE all 1", "{\"heartbeat\":1}");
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

    internal sealed class UsbAigoFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-aigo"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbAigoDriver.VendorId || c.Pid != UsbAigoDriver.ProductId) continue;
                if (c.ProductString.IndexOf("AIGO", StringComparison.OrdinalIgnoreCase) < 0) continue;

                string key = "usb-aigo:" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
                if (!seen.Add(key)) continue;

                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "AIGO Xingcanchen 9.16\"",
                    HardwareId = "1D6B:0103",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = ProductCatalog.FindByModelId("aigo-xingcanchen"),
                    CreateDriver = () => new UsbAigoDriver(key, sn)
                };
            }
        }
    }
}
