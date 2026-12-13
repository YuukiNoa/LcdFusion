using System;
using System.Collections.Generic;
using System.Drawing;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for Turing rev.A / UsbPCMonitor (CH552T, 1A86:5722).
    /// 6-byte bit-packed commands, RGB565 little-endian, inverted brightness (0 brightest .. 255 darkest).
    /// </summary>
    internal sealed class SerialTuringRevADriver : SerialPanelBase
    {
        public const ushort VendorId = 0x1A86;
        public const ushort ProductId = 0x5722;

        private const byte CmdScreenOff = 108;
        private const byte CmdScreenOn = 109;
        private const byte CmdSetBrightness = 110;
        private const byte CmdSetOrientation = 121;
        private const byte CmdDisplayBitmap = 197;

        public SerialTuringRevADriver(string screenKey, string portName, string serialNumber, int width = 320, int height = 480, Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-a", "Turing rev.A (" + portName + ")", portName, serialNumber, width, height,
                new DriverCapabilities
                {
                    SupportsHardwareBrightness = true,
                    SupportsSoftwareBrightness = false,
                    SupportsHardwareRotation = true,
                    SupportsPartialUpdates = true,
                    SupportsScreenOff = true,
                    DefaultFps = 12,
                    StreamIntervalMs = 83
                }, transportFactory)
        {
        }

        internal static byte[] BuildCommand(byte cmd, int x, int y, int ex, int ey)
        {
            byte[] buf = new byte[6];
            buf[0] = (byte)(x >> 2);
            buf[1] = (byte)(((x & 3) << 6) | (y >> 4));
            buf[2] = (byte)(((y & 15) << 4) | (ex >> 6));
            buf[3] = (byte)(((ex & 63) << 2) | (ey >> 8));
            buf[4] = (byte)(ey & 0xFF);
            buf[5] = cmd;
            return buf;
        }

        internal static byte[] BuildOrientationCommand(byte orientation, int width, int height)
        {
            byte[] buf = new byte[16];
            buf[0] = 0;
            buf[1] = 0;
            buf[2] = 0;
            buf[3] = 0;
            buf[4] = 0;
            buf[5] = CmdSetOrientation;
            buf[6] = (byte)(orientation + 100);
            buf[7] = (byte)(width >> 8);
            buf[8] = (byte)(width & 0xFF);
            buf[9] = (byte)(height >> 8);
            buf[10] = (byte)(height & 0xFF);
            return buf;
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            byte[] onCmd = BuildCommand(CmdScreenOn, 0, 0, 0, 0);
            port.Write(onCmd, 0, onCmd.Length);
            byte[] ori = BuildOrientationCommand(0, NativeWidth, NativeHeight);
            port.Write(ori, 0, ori.Length);
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent)
        {
            int level = 255 - (int)Math.Round(Math.Max(0, Math.Min(100, percent)) * 2.55);
            byte[] cmd = BuildCommand(CmdSetBrightness, level, 0, 0, 0);
            port.Write(cmd, 0, cmd.Length);
        }

        private byte[] _pixelBuf;

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            int ex = region.X + region.Width - 1;
            int ey = region.Y + region.Height - 1;
            byte[] hdr = BuildCommand(CmdDisplayBitmap, region.X, region.Y, ex, ey);
            port.Write(hdr, 0, hdr.Length);

            int needed = region.Width * region.Height * 2;
            if (_pixelBuf == null || _pixelBuf.Length < needed)
                _pixelBuf = new byte[needed];
            int written = PixelEncoders.ToRgb565Into(bgra, width, height, bigEndian: false, _pixelBuf, 0, region);
            if (written > 0)
                port.Write(_pixelBuf, 0, written);
        }

        protected override void OnScreenOff(ISerialTransport port)
        {
            byte[] offCmd = BuildCommand(CmdScreenOff, 0, 0, 0, 0);
            port.Write(offCmd, 0, offCmd.Length);
        }
    }

    internal sealed class SerialTuringRevAFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-a"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort || c.Vid != SerialTuringRevADriver.VendorId || c.Pid != SerialTuringRevADriver.ProductId)
                    continue;
                // XuanFang rev.B shares 1A86:5722 with serial "2017-2-25"
                if (string.Equals(c.UsbSerial, "2017-2-25", StringComparison.OrdinalIgnoreCase))
                    continue;

                string key = "serial-a:" + c.PortName;
                string port = c.PortName;
                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "Turing 3.5\" (" + port + ")",
                    HardwareId = "1A86:5722",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    Product = ProductCatalog.FindByModelId("turing-3.5"),
                    CreateDriver = () => new SerialTuringRevADriver(key, port, sn)
                };
            }
        }
    }
}
