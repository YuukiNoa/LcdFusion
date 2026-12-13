using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for XuanFang rev.B / Flagship 3.5" (1A86:5722, SN "2017-2-25").
    /// 10-byte framed commands (C1 <cmd> ... C1), 16-bit big-endian coordinates, RGB565 big-endian.
    /// </summary>
    internal sealed class SerialXuanFangRevBDriver : SerialPanelBase
    {
        public const ushort VendorId = 0x1A86;
        public const ushort ProductId = 0x5722;
        public const string SerialSignature = "2017-2-25";

        private const byte FrameMark = 0xC1;
        private const byte CmdHello = 0xCA;
        private const byte CmdScreenOnOff = 0xC3;
        private const byte CmdBrightness = 0xCE;
        private const byte CmdDisplayBitmap = 0xC5;

        public SerialXuanFangRevBDriver(string screenKey, string portName, string serialNumber = SerialSignature, Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-b", "XuanFang 3.5\" (" + portName + ")", portName, serialNumber, 320, 480,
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

        internal static byte[] BuildCommand(byte cmd, int a = 0, int b = 0, int c = 0, int d = 0)
        {
            byte[] buf = new byte[10];
            buf[0] = FrameMark;
            buf[1] = cmd;
            buf[2] = (byte)(a >> 8);
            buf[3] = (byte)(a & 0xFF);
            buf[4] = (byte)(b >> 8);
            buf[5] = (byte)(b & 0xFF);
            buf[6] = (byte)(c >> 8);
            buf[7] = (byte)(c & 0xFF);
            buf[8] = (byte)(d & 0xFF);
            buf[9] = FrameMark;
            return buf;
        }

        internal static byte[] BuildBitmapHeader(int x0, int y0, int x1, int y1)
        {
            byte[] buf = new byte[10];
            buf[0] = FrameMark;
            buf[1] = CmdDisplayBitmap;
            buf[2] = (byte)(x0 >> 8);
            buf[3] = (byte)(x0 & 0xFF);
            buf[4] = (byte)(y0 >> 8);
            buf[5] = (byte)(y0 & 0xFF);
            buf[6] = (byte)(x1 >> 8);
            buf[7] = (byte)(x1 & 0xFF);
            buf[8] = (byte)(y1 >> 8);
            buf[9] = (byte)(y1 & 0xFF);
            return buf;
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            byte[] hello = BuildCommand(CmdHello);
            port.Write(hello, 0, hello.Length);
            byte[] reply = new byte[10];
            port.Read(reply, 0, reply.Length, 500);
            byte[] onCmd = BuildCommand(CmdScreenOnOff, 1);
            port.Write(onCmd, 0, onCmd.Length);
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent)
        {
            int level = (int)Math.Round(Math.Max(0, Math.Min(100, percent)) * 2.55);
            byte[] cmd = BuildCommand(CmdBrightness, level);
            port.Write(cmd, 0, cmd.Length);
        }

        private byte[] _pixelBuf;

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            byte[] hdr = BuildBitmapHeader(region.X, region.Y, region.X + region.Width - 1, region.Y + region.Height - 1);
            port.Write(hdr, 0, hdr.Length);
            int needed = region.Width * region.Height * 2;
            if (_pixelBuf == null || _pixelBuf.Length < needed)
                _pixelBuf = new byte[needed];
            int written = PixelEncoders.ToRgb565Into(bgra, width, height, bigEndian: true, _pixelBuf, 0, region);
            if (written > 0)
                port.Write(_pixelBuf, 0, written);
            Thread.Sleep(50);
        }

        protected override void OnScreenOff(ISerialTransport port)
        {
            byte[] offCmd = BuildCommand(CmdScreenOnOff, 0);
            port.Write(offCmd, 0, offCmd.Length);
        }
    }

    internal sealed class SerialXuanFangRevBFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-b"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort || c.Vid != SerialXuanFangRevBDriver.VendorId || c.Pid != SerialXuanFangRevBDriver.ProductId)
                    continue;
                if (!string.Equals(c.UsbSerial, SerialXuanFangRevBDriver.SerialSignature, StringComparison.OrdinalIgnoreCase))
                    continue;

                string key = "serial-b:" + c.PortName;
                string port = c.PortName;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "XuanFang 3.5\" (" + port + ")",
                    HardwareId = "1A86:5722",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = c.UsbSerial,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = true,
                    Product = ProductCatalog.FindByModelId("xuanfang-3.5"),
                    CreateDriver = () => new SerialXuanFangRevBDriver(key, port)
                };
            }
        }
    }
}
