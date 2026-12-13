using System;
using System.Collections.Generic;
using System.Drawing;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for Kipye Qiye rev.D 3.5" (454D:4E41).
    /// Big-endian (x0, x1, y0, y1) window command + 64-byte pixel packets (0x50 prefix + 63B RGB565 BE).
    /// </summary>
    internal sealed class SerialKipyeRevDDriver : SerialPanelBase
    {
        public const ushort VendorId = 0x454D;
        public const ushort ProductId = 0x4E41;

        public SerialKipyeRevDDriver(string screenKey, string portName, string serialNumber = "", Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-d", "Kipye 3.5\" (" + portName + ")", portName, serialNumber, 320, 480,
                new DriverCapabilities
                {
                    SupportsHardwareBrightness = true,
                    SupportsSoftwareBrightness = false,
                    SupportsPartialUpdates = true,
                    SupportsScreenOff = true,
                    IsExperimental = true,
                    DefaultFps = 10,
                    StreamIntervalMs = 100
                }, transportFactory)
        {
        }

        internal static byte[] BuildWindowCommand(int x0, int y0, int x1, int y1)
        {
            return new byte[]
            {
                0x57,
                (byte)(x0 >> 8), (byte)(x0 & 0xFF),
                (byte)(x1 >> 8), (byte)(x1 & 0xFF),
                (byte)(y0 >> 8), (byte)(y0 & 0xFF),
                (byte)(y1 >> 8), (byte)(y1 & 0xFF),
                0x00
            };
        }

        internal static List<byte[]> PacketizePixels(byte[] rgb565Be)
        {
            var packets = new List<byte[]>();
            const int payloadSize = 63;
            for (int off = 0; off < rgb565Be.Length; off += payloadSize)
            {
                int take = Math.Min(payloadSize, rgb565Be.Length - off);
                byte[] pkt = new byte[1 + take];
                pkt[0] = 0x50;
                Buffer.BlockCopy(rgb565Be, off, pkt, 1, take);
                packets.Add(pkt);
            }
            return packets;
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            // Kipye rev.D does not require a special handshake beyond opening RTS/CTS.
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent)
        {
            int level = (int)Math.Round(Math.Max(0, Math.Min(100, percent)) * 5.0); // 0..500
            byte[] cmd = new byte[] { 0x42, (byte)(level >> 8), (byte)(level & 0xFF) };
            // Protocol expects brightness command sent twice.
            port.Write(cmd, 0, cmd.Length);
            port.Write(cmd, 0, cmd.Length);
        }

        private byte[] _pixelBuf;
        private byte[] _txBuffer;

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            byte[] win = BuildWindowCommand(region.X, region.Y, region.X + region.Width - 1, region.Y + region.Height - 1);
            port.Write(win, 0, win.Length);

            int needed = region.Width * region.Height * 2;
            if (_pixelBuf == null || _pixelBuf.Length < needed)
                _pixelBuf = new byte[needed];
            int pixelBytes = PixelEncoders.ToRgb565Into(bgra, width, height, bigEndian: true, _pixelBuf, 0, region);
            // Coalesce all 64-byte (0x50 + 63B) packets into one contiguous buffer -> 1 SerialPort.Write instead of ~4,877 syscalls.
            const int payloadSize = 63;
            int chunks = (pixelBytes + payloadSize - 1) / payloadSize;
            int totalBytes = pixelBytes + chunks;
            if (_txBuffer == null || _txBuffer.Length < totalBytes)
                _txBuffer = new byte[totalBytes];

            int dst = 0;
            for (int off = 0; off < pixelBytes; off += payloadSize)
            {
                int take = Math.Min(payloadSize, pixelBytes - off);
                _txBuffer[dst++] = 0x50;
                Buffer.BlockCopy(_pixelBuf, off, _txBuffer, dst, take);
                dst += take;
            }
            if (dst > 0)
                port.Write(_txBuffer, 0, dst);
        }

        protected override void OnScreenOff(ISerialTransport port)
        {
            OnSetHardwareBrightness(port, 0);
        }
    }

    internal sealed class SerialKipyeRevDFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-d"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort || c.Vid != SerialKipyeRevDDriver.VendorId || c.Pid != SerialKipyeRevDDriver.ProductId)
                    continue;

                string key = "serial-d:" + c.PortName;
                string port = c.PortName;
                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "Kipye 3.5\" (" + port + ")",
                    HardwareId = "454D:4E41",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = ProductCatalog.FindByModelId("kipye-3.5"),
                    CreateDriver = () => new SerialKipyeRevDDriver(key, port, sn)
                };
            }
        }
    }
}
