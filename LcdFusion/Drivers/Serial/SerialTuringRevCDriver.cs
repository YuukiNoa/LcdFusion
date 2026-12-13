using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for Turing rev.C (V0.x: 2.1" 480x480, 5" 480x800, 8.8" 480x1920).
    /// Handles 250-byte block padding (249B chunks + 0x00 separator), HELLO probe, BGRA full-frame and partial updates,
    /// 250-byte boundary split workaround, and needReSend resync.
    /// </summary>
    internal sealed class SerialTuringRevCDriver : SerialPanelBase, IDynamicPanelDriver
    {
        public event Action PanelChanged;
        public const ushort SleepVid = 0x1A86;
        public const ushort SleepPid = 0xCA21;
        public const ushort AwakeVid1 = 0x0525;
        public const ushort AwakePid1 = 0xA4A7;
        public const ushort AwakeVid2 = 0x1D6B;
        public const ushort AwakePid2 = 0x0121;
        public const ushort AwakePid3 = 0x0106;

        private const int BlockSize = 250;
        private const int ChunkPayload = 249;

        public SerialTuringRevCDriver(string screenKey, string portName, string serialNumber, int width, int height, Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-c", "Turing rev.C " + width + "x" + height + " (" + portName + ")", portName, serialNumber, width, height,
                new DriverCapabilities
                {
                    SupportsHardwareBrightness = true,
                    SupportsSoftwareBrightness = false,
                    SupportsPartialUpdates = true,
                    SupportsScreenOff = true,
                    DefaultFps = 10,
                    StreamIntervalMs = 100
                }, transportFactory)
        {
        }

        /// <summary>
        /// Packs a Turing rev.C message into 250-byte blocks (every 249 bytes followed by 0x00 separator, padded to 250B).
        /// </summary>
        internal static byte[] Pack250Blocks(byte[] message)
        {
            if (message == null || message.Length == 0) return new byte[BlockSize];
            int blockCount = (message.Length + ChunkPayload - 1) / ChunkPayload;
            byte[] packed = new byte[blockCount * BlockSize];
            int srcOff = 0;
            for (int b = 0; b < blockCount; b++)
            {
                int copy = Math.Min(ChunkPayload, message.Length - srcOff);
                Buffer.BlockCopy(message, srcOff, packed, b * BlockSize, copy);
                packed[b * BlockSize + ChunkPayload] = 0x00;
                srcOff += copy;
            }
            return packed;
        }

        internal static byte[] BuildHelloPacket()
        {
            byte[] msg = new byte[10];
            msg[0] = 0x01;
            msg[1] = 0xEF;
            msg[2] = 0x69;
            msg[8] = 0xC5;
            msg[9] = 0xD3;
            return Pack250Blocks(msg);
        }

        internal static byte[] BuildBrightnessPacket(int level0To255)
        {
            byte[] msg = new byte[10];
            msg[0] = 0x7B;
            msg[1] = 0xEF;
            msg[2] = 0x69;
            msg[3] = (byte)Math.Max(0, Math.Min(255, level0To255));
            msg[8] = 0xC5;
            msg[9] = 0xD3;
            return Pack250Blocks(msg);
        }

        internal static byte[] BuildFullFramePacket(byte[] bgra, int width, int height)
        {
            int pixelBytes = width * height * 4;
            byte[] msg = new byte[10 + pixelBytes + 2];
            msg[0] = 0x2C;
            msg[1] = 0xEF;
            msg[2] = 0x69;
            msg[3] = (byte)((pixelBytes >> 24) & 0xFF);
            msg[4] = (byte)((pixelBytes >> 16) & 0xFF);
            msg[5] = (byte)((pixelBytes >> 8) & 0xFF);
            msg[6] = (byte)(pixelBytes & 0xFF);
            msg[8] = 0xC5;
            msg[9] = 0xD3;
            Buffer.BlockCopy(bgra, 0, msg, 10, pixelBytes);
            msg[10 + pixelBytes] = 0xEF;
            msg[10 + pixelBytes + 1] = 0x69;
            return Pack250Blocks(msg);
        }

        internal static byte[] BuildPartialBoxPacket(byte[] bgra, int width, int height, Rectangle region)
        {
            using (var ms = new MemoryStream())
            {
                byte[] hdr = new byte[10];
                hdr[0] = 0x2D;
                hdr[1] = 0xEF;
                hdr[2] = 0x69;
                hdr[8] = 0xC5;
                hdr[9] = 0xD3;
                ms.Write(hdr, 0, hdr.Length);

                for (int y = region.Y; y < region.Y + region.Height; y++)
                {
                    int fbOffset = (y * width + region.X) * 4;
                    int rowBytes = region.Width * 4;
                    // Row offset (4B BE) + row byte count (2B BE) + BGRA pixels
                    ms.WriteByte((byte)((fbOffset >> 24) & 0xFF));
                    ms.WriteByte((byte)((fbOffset >> 16) & 0xFF));
                    ms.WriteByte((byte)((fbOffset >> 8) & 0xFF));
                    ms.WriteByte((byte)(fbOffset & 0xFF));
                    ms.WriteByte((byte)((rowBytes >> 8) & 0xFF));
                    ms.WriteByte((byte)(rowBytes & 0xFF));
                    ms.Write(bgra, fbOffset, rowBytes);
                }

                // Boundary workaround: avoid landing the 2-byte trailer EF 69 across a 249-byte chunk boundary.
                // When (payloadLen + 2) % 249 == 1, EF sits at byte 248 and 69 at byte 249 (split by the 0x00 chunk terminator).
                // Emit one redundant 1-pixel record BEFORE EF 69 (+10 bytes), shifting % 249 from 1 to 11 safely.
                if (((int)ms.Length + 2) % ChunkPayload == 1 && region.Width > 0 && region.Height > 0)
                {
                    int fbOffset = (region.Y * width + region.X) * 4;
                    ms.WriteByte((byte)((fbOffset >> 24) & 0xFF));
                    ms.WriteByte((byte)((fbOffset >> 16) & 0xFF));
                    ms.WriteByte((byte)((fbOffset >> 8) & 0xFF));
                    ms.WriteByte((byte)(fbOffset & 0xFF));
                    ms.WriteByte(0x00);
                    ms.WriteByte(0x04);
                    ms.Write(bgra, fbOffset, 4);
                }

                // Trailer EF 69
                ms.WriteByte(0xEF);
                ms.WriteByte(0x69);

                return Pack250Blocks(ms.ToArray());
            }
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            byte[] hello = BuildHelloPacket();
            port.Write(hello, 0, hello.Length);
            byte[] reply = new byte[64];
            int n = port.Read(reply, 0, reply.Length, 1000);
            if (n > 0)
            {
                int prevW = NativeWidth, prevH = NativeHeight;
                string text = Encoding.ASCII.GetString(reply, 0, n);
                if (text.IndexOf("chs_5inch", StringComparison.OrdinalIgnoreCase) >= 0) { NativeWidth = 480; NativeHeight = 800; }
                else if (text.IndexOf("chs_88inch", StringComparison.OrdinalIgnoreCase) >= 0) { NativeWidth = 480; NativeHeight = 1920; }
                else if (text.IndexOf("chs_21inch", StringComparison.OrdinalIgnoreCase) >= 0) { NativeWidth = 480; NativeHeight = 480; }
                if (NativeWidth != prevW || NativeHeight != prevH)
                {
                    Action handler = PanelChanged;
                    if (handler != null) { try { handler(); } catch { } }
                }
            }
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent)
        {
            int level = (int)Math.Round(Math.Max(0, Math.Min(100, percent)) * 2.55);
            byte[] pkt = BuildBrightnessPacket(level);
            port.Write(pkt, 0, pkt.Length);
        }

        private byte[] _rawBuf;
        private byte[] _packedBuf;
        private readonly byte[] _statusBuf = new byte[64];

        private static int Pack250BlocksInto(byte[] message, int messageLen, ref byte[] packed)
        {
            if (message == null || messageLen <= 0)
            {
                if (packed == null || packed.Length < BlockSize)
                    packed = new byte[BlockSize];
                Array.Clear(packed, 0, BlockSize);
                return BlockSize;
            }
            int blockCount = (messageLen + ChunkPayload - 1) / ChunkPayload;
            int totalLen = blockCount * BlockSize;
            if (packed == null || packed.Length < totalLen)
                packed = new byte[totalLen];

            int srcOff = 0;
            for (int b = 0; b < blockCount; b++)
            {
                int dstOff = b * BlockSize;
                int copy = Math.Min(ChunkPayload, messageLen - srcOff);
                Buffer.BlockCopy(message, srcOff, packed, dstOff, copy);
                if (copy < ChunkPayload)
                    Array.Clear(packed, dstOff + copy, ChunkPayload - copy);
                packed[dstOff + ChunkPayload] = 0x00;
                srcOff += copy;
            }
            return totalLen;
        }

        private int BuildFullFramePacked(byte[] bgra, int width, int height)
        {
            int pixelBytes = width * height * 4;
            int msgLen = 10 + pixelBytes + 2;
            if (_rawBuf == null || _rawBuf.Length < msgLen)
                _rawBuf = new byte[msgLen];

            byte[] msg = _rawBuf;
            Array.Clear(msg, 0, 10);
            msg[0] = 0x2C;
            msg[1] = 0xEF;
            msg[2] = 0x69;
            msg[3] = (byte)((pixelBytes >> 24) & 0xFF);
            msg[4] = (byte)((pixelBytes >> 16) & 0xFF);
            msg[5] = (byte)((pixelBytes >> 8) & 0xFF);
            msg[6] = (byte)(pixelBytes & 0xFF);
            msg[8] = 0xC5;
            msg[9] = 0xD3;
            Buffer.BlockCopy(bgra, 0, msg, 10, pixelBytes);
            msg[10 + pixelBytes] = 0xEF;
            msg[10 + pixelBytes + 1] = 0x69;
            return Pack250BlocksInto(msg, msgLen, ref _packedBuf);
        }

        private int BuildPartialBoxPacked(byte[] bgra, int width, int height, Rectangle region)
        {
            int rowBytes = region.Width * 4;
            int maxMsgLen = 10 + region.Height * (6 + rowBytes) + 10 + 2;
            if (_rawBuf == null || _rawBuf.Length < maxMsgLen)
                _rawBuf = new byte[maxMsgLen];

            byte[] msg = _rawBuf;
            Array.Clear(msg, 0, 10);
            msg[0] = 0x2D;
            msg[1] = 0xEF;
            msg[2] = 0x69;
            msg[8] = 0xC5;
            msg[9] = 0xD3;
            int pos = 10;

            for (int y = region.Y; y < region.Y + region.Height; y++)
            {
                int fbOffset = (y * width + region.X) * 4;
                msg[pos++] = (byte)((fbOffset >> 24) & 0xFF);
                msg[pos++] = (byte)((fbOffset >> 16) & 0xFF);
                msg[pos++] = (byte)((fbOffset >> 8) & 0xFF);
                msg[pos++] = (byte)(fbOffset & 0xFF);
                msg[pos++] = (byte)((rowBytes >> 8) & 0xFF);
                msg[pos++] = (byte)(rowBytes & 0xFF);
                Buffer.BlockCopy(bgra, fbOffset, msg, pos, rowBytes);
                pos += rowBytes;
            }

            if ((pos + 2) % ChunkPayload == 1 && region.Width > 0 && region.Height > 0)
            {
                int fbOffset = (region.Y * width + region.X) * 4;
                msg[pos++] = (byte)((fbOffset >> 24) & 0xFF);
                msg[pos++] = (byte)((fbOffset >> 16) & 0xFF);
                msg[pos++] = (byte)((fbOffset >> 8) & 0xFF);
                msg[pos++] = (byte)(fbOffset & 0xFF);
                msg[pos++] = 0x00;
                msg[pos++] = 0x04;
                Buffer.BlockCopy(bgra, fbOffset, msg, pos, 4);
                pos += 4;
            }

            msg[pos++] = 0xEF;
            msg[pos++] = 0x69;
            return Pack250BlocksInto(msg, pos, ref _packedBuf);
        }

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            bool isFull = region.X == 0 && region.Y == 0 && region.Width == width && region.Height == height;
            int pktLen = isFull
                ? BuildFullFramePacked(bgra, width, height)
                : BuildPartialBoxPacked(bgra, width, height, region);
            port.Write(_packedBuf, 0, pktLen);

            // Check optional status reply with short timeout (runs on AsyncDriverHost worker thread).
            int n = port.Read(_statusBuf, 0, _statusBuf.Length, 15);
            if (n > 0)
            {
                string s = Encoding.ASCII.GetString(_statusBuf, 0, n);
                if (s.IndexOf("needReSend:1", StringComparison.OrdinalIgnoreCase) >= 0)
                    DirtyTracker.Reset();
            }
        }

        protected override void OnScreenOff(ISerialTransport port)
        {
            OnSetHardwareBrightness(port, 0);
        }
    }

    internal sealed class SerialTuringRevCFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-c"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort) continue;

                bool isSleep = c.Vid == SerialTuringRevCDriver.SleepVid && c.Pid == SerialTuringRevCDriver.SleepPid;
                bool isAwake = (c.Vid == SerialTuringRevCDriver.AwakeVid1 && c.Pid == SerialTuringRevCDriver.AwakePid1) ||
                               (c.Vid == SerialTuringRevCDriver.AwakeVid2 && (c.Pid == SerialTuringRevCDriver.AwakePid2 || c.Pid == SerialTuringRevCDriver.AwakePid3) &&
                                string.Equals(c.UsbSerial, "20080411", StringComparison.OrdinalIgnoreCase));
                if (!isSleep && !isAwake) continue;

                int w = 480, h = 1920;
                string modelId = "turing-8.8";
                if (c.UsbSerial.IndexOf("CT21", StringComparison.OrdinalIgnoreCase) >= 0) { w = 480; h = 480; modelId = "turing-2.1"; }
                else if (c.UsbSerial.IndexOf("USB7", StringComparison.OrdinalIgnoreCase) >= 0) { w = 480; h = 800; modelId = "turing-5"; }

                string key = "serial-c:" + c.PortName;
                string port = c.PortName;
                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "Turing rev.C (" + port + ")",
                    HardwareId = string.Format("{0:X4}:{1:X4}", c.Vid, c.Pid),
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    Product = ProductCatalog.FindByModelId(modelId),
                    CreateDriver = () => new SerialTuringRevCDriver(key, port, sn, w, h)
                };
            }
        }
    }
}
