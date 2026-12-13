using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Clean-room driver for BeadaPanel (NXElec, 4E58:1001, 12 models).
    /// Status-Link (Bulk OUT 0x02 / IN 0x82) queries model/resolution and sets backlight;
    /// Panel-Link (Bulk OUT 0x01) streams raw RGB565 little-endian frames with 1.0s keepalive.
    /// </summary>
    internal sealed class UsbBeadaPanelDriver : ILcdDriver, IRefreshableDriver, IDynamicPanelDriver
    {
        public event Action PanelChanged;
        public const ushort VendorId = 0x4E58;
        public const ushort ProductId = 0x1001;
        public const byte EpPanelOut = 0x01;
        public const byte EpStatusOut = 0x02;
        public const byte EpStatusIn = 0x82;

        private readonly object _sync = new object();
        private readonly Func<IUsbBulkTransport> _transportFactory;
        private IUsbBulkTransport _usb;
        private byte[] _lastRgb565;
        private int _lastRgb565Len;
        private bool _initialized;
        private bool _streamStarted;
        private bool _disposed;
        private int _brightness = 100;
        private int _maxBacklight = 100;
        private byte _protocolVersion = 2;

        public UsbBeadaPanelDriver(string screenKey, string serialNumber = "", int width = 480, int height = 800, Func<IUsbBulkTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            SerialNumber = serialNumber ?? "";
            NativeWidth = width;
            NativeHeight = height;
            DisplayName = "BeadaPanel";
            _transportFactory = transportFactory ?? (() => UsbBulkTransport.Open(VendorId, ProductId, 0, SerialNumber));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = true,
                SupportsSoftwareBrightness = false,
                SupportsPartialUpdates = false,
                SupportsScreenOff = true,
                IsExperimental = true,
                DefaultFps = 25,
                StreamIntervalMs = 40
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-beada"; } }
        public string DisplayName { get; private set; }
        public string SerialNumber { get; }
        public int NativeWidth { get; private set; }
        public int NativeHeight { get; private set; }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { IUsbBulkTransport u = _usb; return !_disposed && u != null && u.IsOpen; } }
        public int Brightness { get { return _brightness; } }
        public int RefreshIntervalMs { get { return 1000; } }

        internal static ushort ComputeOnesComplementChecksum(byte[] data, int offset, int length)
        {
            uint sum = 0;
            int i = offset;
            int end = offset + length;
            while (i + 1 < end)
            {
                sum += (uint)(data[i] | (data[i + 1] << 8));
                i += 2;
            }
            if (i < end) sum += data[i];
            while ((sum >> 16) != 0)
                sum = (sum & 0xFFFF) + (sum >> 16);
            return (ushort)(~sum & 0xFFFF);
        }

        internal static byte[] BuildStatusLinkPacket(byte type, byte[] payload = null)
        {
            int payloadLen = payload != null ? payload.Length : 0;
            byte[] pkt = new byte[20 + payloadLen];
            byte[] magic = Encoding.ASCII.GetBytes("STATUS-LINK");
            Buffer.BlockCopy(magic, 0, pkt, 0, magic.Length);
            pkt[12] = type;
            pkt[14] = (byte)(payloadLen & 0xFF);
            pkt[15] = (byte)((payloadLen >> 8) & 0xFF);
            if (payloadLen > 0)
                Buffer.BlockCopy(payload, 0, pkt, 20, payloadLen);

            ushort csum = ComputeOnesComplementChecksum(pkt, 0, pkt.Length);
            pkt[18] = (byte)(csum & 0xFF);
            pkt[19] = (byte)((csum >> 8) & 0xFF);
            return pkt;
        }

        internal static byte[] BuildPanelLinkTag(byte tagType, int width, int height)
        {
            byte[] tag = new byte[270];
            byte[] magic = Encoding.ASCII.GetBytes("PANEL-LINK");
            Buffer.BlockCopy(magic, 0, tag, 0, magic.Length);
            tag[10] = tagType;

            string caps = string.Format("video/x-raw, format=RGB16, width={0}, height={1}, framerate=0/1", width, height);
            byte[] capsBytes = Encoding.ASCII.GetBytes(caps);
            Buffer.BlockCopy(capsBytes, 0, tag, 14, Math.Min(capsBytes.Length, 250));

            ushort csum = ComputeOnesComplementChecksum(tag, 0, tag.Length);
            tag[12] = (byte)(csum & 0xFF);
            tag[13] = (byte)((csum >> 8) & 0xFF);
            return tag;
        }

        public void SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (_sync)
            {
                _brightness = clamped;
                if (_usb != null && _usb.IsOpen && _initialized)
                {
                    try { SendBacklightLocked(clamped); } catch { }
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            bool panelChanged = false;
            DirectSendResult result;
            lock (_sync)
            {
                if (_disposed) return new DirectSendResult(false, "Driver disposed.");
                try
                {
                    int prevW = NativeWidth, prevH = NativeHeight;
                    EnsureInitializedLocked();
                    if (NativeWidth != prevW || NativeHeight != prevH)
                        panelChanged = true;

                    // Prevent Panel-Link pixel stream desync if probed panel resolution differs from caller frame.
                    if (width != NativeWidth || height != NativeHeight)
                    {
                        result = new DirectSendResult(true, DisplayName + " resolution synced.");
                    }
                    else
                    {
                        int needed = width * height * 2;
                        if (_lastRgb565 == null || _lastRgb565.Length != needed)
                            _lastRgb565 = new byte[needed];
                        PixelEncoders.ToRgb565Into(bgra, width, height, bigEndian: false, _lastRgb565, 0);
                        _lastRgb565Len = needed;
                        _usb.WriteBulk(EpPanelOut, _lastRgb565, 0, needed, 3000);
                        result = new DirectSendResult(true, DisplayName + " active.");
                    }
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    result = new DirectSendResult(false, ex.Message);
                }
            }
            if (panelChanged)
            {
                Action handler = PanelChanged;
                if (handler != null) { try { handler(); } catch { } }
            }
            return result;
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return new DirectSendResult(false, "Use PushBgra for BeadaPanel.");
        }

        private void EnsureInitializedLocked()
        {
            if (_usb != null && _usb.IsOpen && _initialized) return;
            ResetLocked();
            _usb = _transportFactory();

            // Query Status-Link Type 1 (panel info: 80-byte reply)
            byte[] infoReq = BuildStatusLinkPacket(1);
            _usb.WriteBulk(EpStatusOut, infoReq, 0, infoReq.Length, 2000);
            byte[] infoReply = new byte[80];
            int n = _usb.ReadBulk(EpStatusIn, infoReply, 0, infoReply.Length, 2000);
            if (n >= 40)
            {
                _protocolVersion = infoReply[20] >= 2 ? (byte)2 : (byte)1;
                int w = infoReply[24] | (infoReply[25] << 8);
                int h = infoReply[26] | (infoReply[27] << 8);
                if (w >= 80 && w <= 2560 && h >= 80 && h <= 2560)
                {
                    NativeWidth = w;
                    NativeHeight = h;
                }
                int maxBl = infoReply[28] | (infoReply[29] << 8);
                if (maxBl > 0 && maxBl <= 1000) _maxBacklight = maxBl;
                DisplayName = "BeadaPanel (" + NativeWidth + "x" + NativeHeight + ")";
            }

            SendBacklightLocked(_brightness);

            // Start Panel-Link stream (type 5 for v2+, type 1 for v1)
            byte startType = _protocolVersion >= 2 ? (byte)5 : (byte)1;
            byte[] startTag = BuildPanelLinkTag(startType, NativeWidth, NativeHeight);
            _usb.WriteBulk(EpPanelOut, startTag, 0, startTag.Length, 2000);
            _streamStarted = true;
            _initialized = true;
        }

        private void SendBacklightLocked(int percent)
        {
            ushort val = (ushort)Math.Round(Math.Max(0, Math.Min(100, percent)) / 100.0 * _maxBacklight);
            byte[] bl = BuildStatusLinkPacket(3, new byte[] { (byte)(val & 0xFF), (byte)(val >> 8) });
            _usb.WriteBulk(EpStatusOut, bl, 0, bl.Length, 2000);
        }

        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            lock (_sync)
            {
                if (_disposed || _lastRgb565 == null || _lastRgb565Len <= 0)
                    return new DirectSendResult(true, DisplayName + " idle.");
                try
                {
                    EnsureInitializedLocked();
                    _usb.WriteBulk(EpPanelOut, _lastRgb565, 0, _lastRgb565Len, 2000);
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        public void ScreenOff()
        {
            SetBrightness(0);
        }

        public void Stop()
        {
            lock (_sync)
            {
                _lastRgb565Len = 0;
                if (_usb != null && _usb.IsOpen && _streamStarted)
                {
                    try
                    {
                        byte endType = _protocolVersion >= 2 ? (byte)6 : (byte)2;
                        byte[] endTag = BuildPanelLinkTag(endType, NativeWidth, NativeHeight);
                        _usb.WriteBulk(EpPanelOut, endTag, 0, endTag.Length, 1000);
                    }
                    catch { }
                }
                ResetLocked();
            }
        }

        private void ResetLocked()
        {
            _initialized = false;
            _streamStarted = false;
            if (_usb != null) { try { _usb.Dispose(); } catch { } _usb = null; }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    internal sealed class UsbBeadaPanelFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-beada"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbBeadaPanelDriver.VendorId || c.Pid != UsbBeadaPanelDriver.ProductId) continue;
                string key = "usb-beada:" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
                if (!seen.Add(key)) continue;

                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "BeadaPanel",
                    HardwareId = "4E58:1001",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = ProductCatalog.FindByModelId("beadapanel-5"),
                    CreateDriver = () => new UsbBeadaPanelDriver(key, sn)
                };
            }
        }
    }
}
