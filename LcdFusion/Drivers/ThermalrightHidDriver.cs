using System;
using System.Collections.Generic;
using System.Drawing;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers
{
    /// <summary>
    /// Clean-room native Windows HID driver for Thermalright Trofeo Vision 6.86" (0416:5302, 480x1280).
    /// Uses 512-byte HID reports with DA DB DC DD magic header and whole JPEG payloads (no Zadig required).
    /// </summary>
    internal sealed class ThermalrightHidDriver : ILcdDriver, IRefreshableDriver
    {
        public const ushort VendorId = 0x0416;
        public const ushort ProductId = 0x5302;
        private const int ReportSize = 512;
        private const int HeaderSize = 20;
        private const int FirstChunkPayload = ReportSize - HeaderSize; // 492 bytes
        private const int MaxJpegBytes = 230 * 1024;

        private readonly object _sync = new object();
        private readonly Func<IHidTransport> _transportFactory;
        private readonly byte[] _reportBuf = new byte[ReportSize];
        private IHidTransport _hid;
        private byte[] _brightnessBuf;
        private byte[] _lastJpeg;
        private int _brightness = 100;
        private bool _probed;
        private bool _disposed;

        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = true,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = false,
            SupportsScreenOff = false,
            IsExperimental = true,
            DefaultFps = 15,
            StreamIntervalMs = 66,
            PreferredInput = FrameInputFormat.Bgra32
        };

        public ThermalrightHidDriver(string screenKey, string serialNumber = "", Func<IHidTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            SerialNumber = serialNumber ?? "";
            _transportFactory = transportFactory ?? (() => WinHidTransport.Open(VendorId, ProductId, ReportSize, null, SerialNumber));
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "thermalright-hid-jpeg"; } }
        public string DisplayName { get { return "Thermalright 6.86\" HID"; } }
        public string SerialNumber { get; }
        public int NativeWidth { get { return 480; } }
        public int NativeHeight { get { return 1280; } }
        public DriverCapabilities Capabilities { get { return _caps; } }
        public bool IsConnected { get { IHidTransport h = _hid; return !_disposed && h != null && h.IsOpen; } }
        public int Brightness { get { return _brightness; } }
        public int RefreshIntervalMs { get { return 1000; } }

        public void SetBrightness(int percent)
        {
            _brightness = Math.Max(0, Math.Min(100, percent));
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            try
            {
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
                byte[] jpeg = ImageEncoders.EncodeJpeg(src, width, height, MaxJpegBytes, 90);
                SendJpeg(jpeg);
                return new DirectSendResult(true, "Thermalright HID active.");
            }
            catch (Exception ex)
            {
                lock (_sync) { ResetTransport(); }
                return new DirectSendResult(false, ex.Message);
            }
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bmp == null) return new DirectSendResult(false, "Invalid bitmap.");
            try
            {
                byte[] jpeg;
                if (_brightness < 100)
                {
                    int w = bmp.Width, h = bmp.Height;
                    int needed = w * h * 4;
                    if (_brightnessBuf == null || _brightnessBuf.Length < needed)
                        _brightnessBuf = new byte[needed];
                    var bd = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        for (int y = 0; y < h; y++)
                            System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), _brightnessBuf, y * w * 4, w * 4);
                    }
                    finally { bmp.UnlockBits(bd); }
                    PixelEncoders.ApplyBrightnessInto(_brightnessBuf, _brightnessBuf, needed, _brightness);
                    jpeg = ImageEncoders.EncodeJpeg(_brightnessBuf, w, h, MaxJpegBytes, 90);
                }
                else
                {
                    jpeg = ImageEncoders.EncodeJpeg(bmp, MaxJpegBytes, 90);
                }
                SendJpeg(jpeg);
                return new DirectSendResult(true, "Thermalright HID active.");
            }
            catch (Exception ex)
            {
                lock (_sync) { ResetTransport(); }
                return new DirectSendResult(false, ex.Message);
            }
        }

        internal static byte[] BuildProbePacket()
        {
            byte[] pkt = new byte[ReportSize];
            pkt[0] = 0xDA;
            pkt[1] = 0xDB;
            pkt[2] = 0xDC;
            pkt[3] = 0xDD;
            pkt[12] = 0x01;
            return pkt;
        }

        internal static List<byte[]> BuildFramePackets(byte[] jpeg, int width, int height)
        {
            var packets = new List<byte[]>();
            byte[] first = new byte[ReportSize];
            first[0] = 0xDA;
            first[1] = 0xDB;
            first[2] = 0xDC;
            first[3] = 0xDD;
            first[4] = 0x02;
            first[8] = (byte)(width & 0xFF);
            first[9] = (byte)((width >> 8) & 0xFF);
            first[10] = (byte)(height & 0xFF);
            first[11] = (byte)((height >> 8) & 0xFF);
            first[12] = 0x02;
            first[16] = (byte)(jpeg.Length & 0xFF);
            first[17] = (byte)((jpeg.Length >> 8) & 0xFF);
            first[18] = (byte)((jpeg.Length >> 16) & 0xFF);
            first[19] = (byte)((jpeg.Length >> 24) & 0xFF);

            int firstCopy = Math.Min(FirstChunkPayload, jpeg.Length);
            Buffer.BlockCopy(jpeg, 0, first, HeaderSize, firstCopy);
            packets.Add(first);

            int offset = firstCopy;
            while (offset < jpeg.Length)
            {
                byte[] chunk = new byte[ReportSize];
                int take = Math.Min(ReportSize, jpeg.Length - offset);
                Buffer.BlockCopy(jpeg, offset, chunk, 0, take);
                packets.Add(chunk);
                offset += take;
            }
            return packets;
        }

        private void WriteJpegReportsLocked(byte[] jpeg, int timeoutMs)
        {
            byte[] buf = _reportBuf;
            Array.Clear(buf, 0, ReportSize);
            buf[0] = 0xDA;
            buf[1] = 0xDB;
            buf[2] = 0xDC;
            buf[3] = 0xDD;
            buf[4] = 0x02;
            buf[8] = (byte)(NativeWidth & 0xFF);
            buf[9] = (byte)((NativeWidth >> 8) & 0xFF);
            buf[10] = (byte)(NativeHeight & 0xFF);
            buf[11] = (byte)((NativeHeight >> 8) & 0xFF);
            buf[12] = 0x02;
            buf[16] = (byte)(jpeg.Length & 0xFF);
            buf[17] = (byte)((jpeg.Length >> 8) & 0xFF);
            buf[18] = (byte)((jpeg.Length >> 16) & 0xFF);
            buf[19] = (byte)((jpeg.Length >> 24) & 0xFF);

            int firstCopy = Math.Min(FirstChunkPayload, jpeg.Length);
            if (firstCopy > 0)
                Buffer.BlockCopy(jpeg, 0, buf, HeaderSize, firstCopy);
            _hid.WriteReport(buf, 0, ReportSize, timeoutMs);

            int offset = firstCopy;
            while (offset < jpeg.Length)
            {
                int take = Math.Min(ReportSize, jpeg.Length - offset);
                Buffer.BlockCopy(jpeg, offset, buf, 0, take);
                if (take < ReportSize)
                    Array.Clear(buf, take, ReportSize - take);
                _hid.WriteReport(buf, 0, ReportSize, timeoutMs);
                offset += take;
            }
        }

        private void SendJpeg(byte[] jpeg)
        {
            lock (_sync)
            {
                EnsureOpen();
                WriteJpegReportsLocked(jpeg, 2000);
                _lastJpeg = jpeg;
            }
        }

        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            lock (_sync)
            {
                if (_disposed || _lastJpeg == null)
                    return new DirectSendResult(true, "Thermalright HID idle.");
                try
                {
                    EnsureOpen();
                    WriteJpegReportsLocked(_lastJpeg, 1000);
                    return new DirectSendResult(true, "Thermalright HID active.");
                }
                catch (Exception ex)
                {
                    ResetTransport();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        private void EnsureOpen()
        {
            if (_hid != null && _hid.IsOpen && _probed) return;
            ResetTransport();
            _hid = _transportFactory();
            byte[] probe = BuildProbePacket();
            _hid.WriteReport(probe, 0, probe.Length, 2000);
            byte[] reply = new byte[ReportSize];
            _hid.ReadReport(reply, 0, reply.Length, 1000);
            _probed = true;
        }

        private void ResetTransport()
        {
            _probed = false;
            if (_hid != null)
            {
                try { _hid.Dispose(); } catch { }
                _hid = null;
            }
        }

        public void ScreenOff() { }

        public void Stop()
        {
            lock (_sync)
            {
                _lastJpeg = null;
                ResetTransport();
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    internal sealed class ThermalrightHidDriverFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "thermalright-hid-jpeg"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != ThermalrightHidDriver.VendorId || c.Pid != ThermalrightHidDriver.ProductId) continue;
                string key = "thermalright-hid:" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
                if (!seen.Add(key)) continue;

                string serial = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "Thermalright 6.86\" HID",
                    HardwareId = "0416:5302",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = serial,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = ProductCatalog.FindByModelId("thermalright-trofeo-6.86"),
                    CreateDriver = () => new ThermalrightHidDriver(key, serial)
                };
            }
        }
    }
}
