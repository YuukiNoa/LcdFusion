using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Hid
{
    /// <summary>
    /// Clean-room hybrid Bulk + HID driver for NZXT Kraken LCD coolers (1E71:3008/300E/3012/3014).
    /// Interface 1: 64-byte native Windows HID control commands (filtering unsolicited 75 01 status reports).
    /// Interface 0: WinUSB Bulk OUT 0x02 for pixel data (20-byte magic header + RGBA or RGB565 BE).
    /// </summary>
    internal sealed class UsbNzxtKrakenDriver : ILcdDriver
    {
        public const ushort VendorId = 0x1E71;
        public const byte BulkEpOut = 0x02;
        private const int HidReportSize = 64;
        private static readonly byte[] BulkMagic = { 0x12, 0xFA, 0x01, 0xE8, 0xAB, 0xCD, 0xEF, 0x98, 0x76, 0x54, 0x32, 0x10 };

        private readonly object _sync = new object();
        private readonly ushort _pid;
        private readonly bool _isKrakenZ;
        private readonly Func<IHidTransport> _hidFactory;
        private readonly Func<IUsbBulkTransport> _bulkFactory;
        private readonly byte[] _hidTxBuf = new byte[HidReportSize];
        private readonly byte[] _hidRxBuf = new byte[HidReportSize];
        private readonly byte[] _bulkHdrBuf = new byte[20];
        private byte[] _rgbaBuf;
        private IHidTransport _hid;
        private IUsbBulkTransport _bulk;
        private bool _initialized;
        private int _brightness = 100;
        private byte _activeBucket;

        public UsbNzxtKrakenDriver(string screenKey, LcdProduct product, string serialNumber = "", Func<IHidTransport> hidFactory = null, Func<IUsbBulkTransport> bulkFactory = null)
        {
            ScreenKey = screenKey;
            _pid = product.Pid;
            _isKrakenZ = (_pid == 0x3008);
            DisplayName = product.Model;
            SerialNumber = serialNumber ?? "";
            NativeWidth = product.Width;
            NativeHeight = product.Height;
            _hidFactory = hidFactory ?? (() => WinHidTransport.Open(VendorId, _pid, HidReportSize, null, SerialNumber));
            _bulkFactory = bulkFactory ?? (() => UsbBulkTransport.Open(VendorId, _pid, 0, SerialNumber));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = true,
                SupportsSoftwareBrightness = false,
                SupportsPartialUpdates = false,
                SupportsScreenOff = true,
                IsExperimental = true,
                DefaultFps = 15,
                StreamIntervalMs = 66
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-nzxt"; } }
        public string DisplayName { get; }
        public string SerialNumber { get; }
        public int NativeWidth { get; }
        public int NativeHeight { get; }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { return _hid != null && _hid.IsOpen && _bulk != null && _bulk.IsOpen; } }
        public int Brightness { get { return _brightness; } }

        internal static byte[] BuildBulkHeader(int payloadBytes, byte kind = 0x02)
        {
            byte[] hdr = new byte[20];
            Buffer.BlockCopy(BulkMagic, 0, hdr, 0, BulkMagic.Length);
            hdr[12] = kind;
            hdr[16] = (byte)(payloadBytes & 0xFF);
            hdr[17] = (byte)((payloadBytes >> 8) & 0xFF);
            hdr[18] = (byte)((payloadBytes >> 16) & 0xFF);
            hdr[19] = (byte)((payloadBytes >> 24) & 0xFF);
            return hdr;
        }

        internal static byte[] BuildHidCommand(params byte[] prefix)
        {
            byte[] pkt = new byte[HidReportSize];
            int copy = Math.Min(prefix.Length, HidReportSize);
            Buffer.BlockCopy(prefix, 0, pkt, 0, copy);
            return pkt;
        }

        public void SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (_sync)
            {
                _brightness = clamped;
                if (_hid != null && _hid.IsOpen && _initialized)
                {
                    try { SendHidCmdLocked(0x30, 0x02, 0x01, (byte)clamped, 0x00, 0x00, 0x01); } catch { }
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            lock (_sync)
            {
                try
                {
                    EnsureInitializedLocked();
                    int needed = width * height * 4;
                    if (_rgbaBuf == null || _rgbaBuf.Length < needed)
                        _rgbaBuf = new byte[needed];
                    ConvertBgraToRgbaZeroAlpha(bgra, _rgbaBuf, width * height);
                    UploadBucketLocked(_rgbaBuf, needed);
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
            return new DirectSendResult(false, "Use PushBgra for NZXT Kraken.");
        }

        private void EnsureInitializedLocked()
        {
            if (_hid != null && _hid.IsOpen && _bulk != null && _bulk.IsOpen && _initialized) return;
            ResetLocked();
            _hid = _hidFactory();
            _bulk = _bulkFactory();

            // Query current LCD config & set brightness
            SendHidCmdLocked(0x30, 0x01);
            SendHidCmdLocked(0x30, 0x02, 0x01, (byte)_brightness, 0x00, 0x00, 0x01);
            _activeBucket = 0;
            _initialized = true;
        }

        private static unsafe void ConvertBgraToRgbaZeroAlpha(byte[] bgra, byte[] dst, int pixelCount)
        {
            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = dst)
            {
                byte* s = pSrc;
                byte* d = pDst;
                for (int i = 0; i < pixelCount; i++)
                {
                    d[0] = s[2];
                    d[1] = s[1];
                    d[2] = s[0];
                    d[3] = 0;
                    s += 4;
                    d += 4;
                }
            }
        }

        private void UploadBucketLocked(byte[] pixels, int pixelBytes)
        {
            byte bucket = _activeBucket;
            ushort memKb = bucket == 0 ? (ushort)0 : (ushort)12160;
            ushort sizeKb = (ushort)((pixelBytes + 1023) / 1024);

            // Double-buffered bucket sequence: 36 03 -> 32 02 (delete) -> 32 01 (create) -> 36 01 (arm) -> bulk -> 36 02 -> 38 01 04 <bucket>
            SendHidCmdLocked(0x36, 0x03);
            SendHidCmdLocked(0x32, 0x02, bucket);
            SendHidCmdLocked(0x32, 0x01, bucket, (byte)(bucket + 1),
                (byte)(memKb & 0xFF), (byte)(memKb >> 8),
                (byte)(sizeKb & 0xFF), (byte)(sizeKb >> 8), 0x01);
            SendHidCmdLocked(0x36, 0x01, bucket);

            Array.Clear(_bulkHdrBuf, 0, _bulkHdrBuf.Length);
            Buffer.BlockCopy(BulkMagic, 0, _bulkHdrBuf, 0, BulkMagic.Length);
            _bulkHdrBuf[12] = 0x02;
            _bulkHdrBuf[16] = (byte)(pixelBytes & 0xFF);
            _bulkHdrBuf[17] = (byte)((pixelBytes >> 8) & 0xFF);
            _bulkHdrBuf[18] = (byte)((pixelBytes >> 16) & 0xFF);
            _bulkHdrBuf[19] = (byte)((pixelBytes >> 24) & 0xFF);
            _bulk.WriteBulk(BulkEpOut, _bulkHdrBuf, 0, _bulkHdrBuf.Length, 2000);

            int chunkSize = _isKrakenZ ? 512 : 2 * 1024 * 1024;
            for (int off = 0; off < pixelBytes; off += chunkSize)
            {
                int take = Math.Min(chunkSize, pixelBytes - off);
                _bulk.WriteBulk(BulkEpOut, pixels, off, take, 3000);
            }

            SendHidCmdLocked(0x36, 0x02);
            Thread.Sleep(50);
            SendHidCmdLocked(0x38, 0x01, 0x04, bucket);
            _activeBucket = (byte)(bucket == 0 ? 1 : 0);
        }

        private byte[] SendHidCmdLocked(params byte[] cmd)
        {
            Array.Clear(_hidTxBuf, 0, HidReportSize);
            int copy = Math.Min(cmd.Length, HidReportSize);
            if (copy > 0)
                Buffer.BlockCopy(cmd, 0, _hidTxBuf, 0, copy);
            _hid.WriteReport(_hidTxBuf, 0, HidReportSize, 1000);

            // Read response, skipping unsolicited 75 01 cooler status reports
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int n = _hid.ReadReport(_hidRxBuf, 0, HidReportSize, 500);
                if (n <= 0) break;
                if (n >= 2 && _hidRxBuf[0] == 0x75 && _hidRxBuf[1] == 0x01) continue;
                return _hidRxBuf;
            }
            return _hidRxBuf;
        }

        public void ScreenOff()
        {
            lock (_sync)
            {
                if (_hid != null && _hid.IsOpen && _initialized)
                {
                    try
                    {
                        SendHidCmdLocked(0x30, 0x02, 0x01, 0x00, 0x00, 0x00, 0x01);
                        SendHidCmdLocked(0x38, 0x01, 0x02, 0x00); // Restore liquid temp mode
                    }
                    catch { }
                }
            }
        }

        public void Stop()
        {
            ScreenOff();
            lock (_sync) { ResetLocked(); }
        }

        private void ResetLocked()
        {
            _initialized = false;
            if (_hid != null) { try { _hid.Dispose(); } catch { } _hid = null; }
            if (_bulk != null) { try { _bulk.Dispose(); } catch { } _bulk = null; }
        }

        public void Dispose() { Stop(); }
    }

    internal sealed class UsbNzxtKrakenFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-nzxt"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbNzxtKrakenDriver.VendorId) continue;
                LcdProduct prod = ProductCatalog.Find(c.Vid, c.Pid);
                if (prod == null || !string.Equals(prod.Protocol, ProtocolId, StringComparison.OrdinalIgnoreCase))
                    continue;

                string key = "usb-nzxt:" + c.Pid.ToString("X4") + ":" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
                if (!seen.Add(key)) continue;

                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = prod.Model,
                    HardwareId = string.Format("{0:X4}:{1:X4}", c.Vid, c.Pid),
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = prod,
                    CreateDriver = () => new UsbNzxtKrakenDriver(key, prod, sn)
                };
            }
        }
    }
}
