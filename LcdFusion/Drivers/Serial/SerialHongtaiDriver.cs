using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for Hongtai / Jungle Leopard (33C3:7788) and MAJESTY / TZMRIT 9.16" (33C3:7792).
    /// 2,000,000 baud (2 Mbaud), framed 55 AA <len_u16le> <cmd> <data> <sum_u16le>, JPEG <= 80 KB (cmd 0x11), 1.0s keepalive.
    /// </summary>
    internal sealed class SerialHongtaiDriver : SerialPanelBase, IRefreshableDriver, IDynamicPanelDriver
    {
        public event Action PanelChanged;
        public const ushort VendorId = 0x33C3;
        public const ushort FamilyPid = 0x7788;
        public const ushort MajestyPid = 0x7792;
        // 16-bit header length field = 1 (cmd) + 4 (u32 len) + jpeg.Length <= 65535 => max JPEG 65530 bytes.
        private const int MaxJpegBytes = 65530;

        private static readonly byte[] ResetSeq = { 0xFF, 0xD9, 0xFF, 0xD9, 0x00, 0x00, 0x00, 0x00 };
        private static readonly byte[] PictureTrailer = { 0xFF, 0xD9, 0xFF, 0xD9 };
        private static readonly Regex WidthRegex = new Regex("\"width\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HeightRegex = new Regex("\"height\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly bool _isMajesty;
        private byte[] _pictureBuf;
        private int _lastPictureLen;

        public SerialHongtaiDriver(string screenKey, string portName, string serialNumber, bool isMajesty, int width = 462, int height = 1920, Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-hongtai", (isMajesty ? "MAJESTY 9.16\"" : "Hongtai LCD") + " (" + portName + ")", portName, serialNumber, width, height,
                new DriverCapabilities
                {
                    SupportsHardwareBrightness = !isMajesty,
                    SupportsSoftwareBrightness = isMajesty,
                    SupportsPartialUpdates = false,
                    SupportsScreenOff = false,
                    DefaultFps = 15,
                    StreamIntervalMs = 66
                }, transportFactory)
        {
            _isMajesty = isMajesty;
        }

        public int RefreshIntervalMs { get { return 1000; } }

        protected override int BaudRate { get { return 2000000; } }
        protected override bool UseRtsCts { get { return false; } }

        internal static byte[] BuildCommandFrame(byte cmd, byte[] data)
        {
            int dataLen = data != null ? data.Length : 0;
            int bodyLen = 1 + dataLen; // cmd + data
            byte[] frame = new byte[2 + 2 + bodyLen + 2];
            frame[0] = 0x55;
            frame[1] = 0xAA;
            frame[2] = (byte)(bodyLen & 0xFF);
            frame[3] = (byte)((bodyLen >> 8) & 0xFF);
            frame[4] = cmd;
            if (dataLen > 0)
                Buffer.BlockCopy(data, 0, frame, 5, dataLen);

            int sum = 0;
            for (int i = 0; i < 4 + bodyLen; i++)
                sum += frame[i];
            frame[4 + bodyLen] = (byte)(sum & 0xFF);
            frame[5 + bodyLen] = (byte)((sum >> 8) & 0xFF);
            return frame;
        }

        internal static byte[] BuildPictureFrame(byte[] jpeg)
        {
            if (jpeg == null || jpeg.Length == 0 || jpeg.Length > MaxJpegBytes)
                throw new ArgumentException("Hongtai JPEG payload must be 1.." + MaxJpegBytes + " bytes.", "jpeg");
            // cmd 0x11 + <jpeg_len_u32le> + <jpeg> + <sum_u16le> + FF D9 FF D9
            int payloadLen = 4 + jpeg.Length;
            int headerAndBodyLen = 5 + payloadLen;
            byte[] packet = new byte[headerAndBodyLen + 2 + PictureTrailer.Length];
            packet[0] = 0x55;
            packet[1] = 0xAA;
            int lenField = 1 + payloadLen;
            packet[2] = (byte)(lenField & 0xFF);
            packet[3] = (byte)((lenField >> 8) & 0xFF);
            packet[4] = 0x11;
            packet[5] = (byte)(jpeg.Length & 0xFF);
            packet[6] = (byte)((jpeg.Length >> 8) & 0xFF);
            packet[7] = (byte)((jpeg.Length >> 16) & 0xFF);
            packet[8] = (byte)((jpeg.Length >> 24) & 0xFF);
            Buffer.BlockCopy(jpeg, 0, packet, 9, jpeg.Length);

            int sum = 0;
            for (int i = 0; i < headerAndBodyLen; i++) sum += packet[i];

            packet[headerAndBodyLen] = (byte)(sum & 0xFF);
            packet[headerAndBodyLen + 1] = (byte)((sum >> 8) & 0xFF);
            Buffer.BlockCopy(PictureTrailer, 0, packet, headerAndBodyLen + 2, PictureTrailer.Length);
            return packet;
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            port.Write(ResetSeq, 0, ResetSeq.Length);
            byte[] probe = BuildCommandFrame(0x06, null);
            port.Write(probe, 0, probe.Length);
            byte[] reply = new byte[512];
            int n = port.Read(reply, 0, reply.Length, 1000);
            if (n > 0)
            {
                string text = Encoding.UTF8.GetString(reply, 0, n);
                Match wm = WidthRegex.Match(text);
                Match hm = HeightRegex.Match(text);
                int w, h;
                if (wm.Success && hm.Success && int.TryParse(wm.Groups[1].Value, out w) && int.TryParse(hm.Groups[1].Value, out h) && w > 0 && h > 0)
                {
                    bool changed = NativeWidth != w || NativeHeight != h;
                    NativeWidth = w;
                    NativeHeight = h;
                    if (changed)
                    {
                        Action handler = PanelChanged;
                        if (handler != null) { try { handler(); } catch { } }
                    }
                }
            }

            if (_isMajesty)
            {
                // MAJESTY keeps hardware backlight at 95 and dims in software pixels.
                byte[] bl = BuildCommandFrame(0x03, new byte[] { 95 });
                port.Write(bl, 0, bl.Length);
                byte[] init15 = BuildCommandFrame(0x15, new byte[] { 0x00, 0x03 });
                port.Write(init15, 0, init15.Length);
                port.Read(reply, 0, 64, 1500);
            }
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent)
        {
            if (_isMajesty) return;
            byte level = (byte)Math.Max(0, Math.Min(100, percent));
            byte[] cmd = BuildCommandFrame(0x03, new byte[] { level });
            port.Write(cmd, 0, cmd.Length);
        }

        private int BuildPictureFrameInto(byte[] jpeg)
        {
            if (jpeg == null || jpeg.Length == 0 || jpeg.Length > MaxJpegBytes)
                throw new ArgumentException("Hongtai JPEG payload must be 1.." + MaxJpegBytes + " bytes.", "jpeg");
            int payloadLen = 4 + jpeg.Length;
            int headerAndBodyLen = 5 + payloadLen;
            int totalLen = headerAndBodyLen + 2 + PictureTrailer.Length;
            if (_pictureBuf == null || _pictureBuf.Length < totalLen)
                _pictureBuf = new byte[totalLen];

            byte[] packet = _pictureBuf;
            packet[0] = 0x55;
            packet[1] = 0xAA;
            int lenField = 1 + payloadLen;
            packet[2] = (byte)(lenField & 0xFF);
            packet[3] = (byte)((lenField >> 8) & 0xFF);
            packet[4] = 0x11;
            packet[5] = (byte)(jpeg.Length & 0xFF);
            packet[6] = (byte)((jpeg.Length >> 8) & 0xFF);
            packet[7] = (byte)((jpeg.Length >> 16) & 0xFF);
            packet[8] = (byte)((jpeg.Length >> 24) & 0xFF);
            Buffer.BlockCopy(jpeg, 0, packet, 9, jpeg.Length);

            int sum = 0;
            for (int i = 0; i < headerAndBodyLen; i++) sum += packet[i];

            packet[headerAndBodyLen] = (byte)(sum & 0xFF);
            packet[headerAndBodyLen + 1] = (byte)((sum >> 8) & 0xFF);
            Buffer.BlockCopy(PictureTrailer, 0, packet, headerAndBodyLen + 2, PictureTrailer.Length);
            return totalLen;
        }

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            byte[] jpeg = ImageEncoders.EncodeJpeg(bgra, width, height, MaxJpegBytes, 90);
            int pktLen = BuildPictureFrameInto(jpeg);
            port.Write(_pictureBuf, 0, pktLen);
            _lastPictureLen = pktLen;
        }

        public DirectSendResult RefreshCurrentFrame()
        {
            if (Disposed) return new DirectSendResult(false, "Driver disposed.");
            lock (Sync)
            {
                if (Disposed || _pictureBuf == null || _lastPictureLen <= 0)
                    return new DirectSendResult(true, DisplayName + " idle.");
                try
                {
                    EnsureOpenLocked();
                    Port.Write(_pictureBuf, 0, _lastPictureLen);
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        public override void Stop()
        {
            lock (Sync)
            {
                _lastPictureLen = 0;
                if (Port != null && Port.IsOpen && Initialized)
                {
                    try
                    {
                        byte[] closeCmd = BuildCommandFrame(0x21, null);
                        Port.Write(closeCmd, 0, closeCmd.Length);
                    }
                    catch { }
                }
            }
            base.Stop();
        }

        public override void Dispose()
        {
            base.Dispose();
        }
    }

    internal sealed class SerialHongtaiFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-hongtai"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort || c.Vid != SerialHongtaiDriver.VendorId) continue;
                if (c.Pid != SerialHongtaiDriver.FamilyPid && c.Pid != SerialHongtaiDriver.MajestyPid) continue;

                bool isMajesty = c.Pid == SerialHongtaiDriver.MajestyPid;
                string key = "serial-hongtai:" + c.PortName;
                string port = c.PortName;
                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = (isMajesty ? "MAJESTY 9.16\"" : "Hongtai LCD") + " (" + port + ")",
                    HardwareId = string.Format("33C3:{0:X4}", c.Pid),
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    Product = ProductCatalog.FindByModelId(isMajesty ? "majesty-9.16" : "hongtai-1920x462"),
                    CreateDriver = () => new SerialHongtaiDriver(key, port, sn, isMajesty)
                };
            }
        }
    }
}
