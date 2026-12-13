using System;
using System.Collections.Generic;
using System.Drawing;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for WeAct Studio Display FS V1 (1A86:FE0C; SN prefix "AD" = 0.96" 80x160, "AB" = 3.5" 320x480).
    /// Commands terminated with 0x0A, 16-bit little-endian coordinates, RGB565 little-endian pixels.
    /// </summary>
    internal sealed class SerialWeActDriver : SerialPanelBase
    {
        public const ushort VendorId = 0x1A86;
        public const ushort ProductId = 0xFE0C;

        private const byte CmdOrientation = 0x02;
        private const byte CmdBrightness = 0x03;
        private const byte CmdDisplayBitmap = 0x05;
        private const byte Terminator = 0x0A;

        public SerialWeActDriver(string screenKey, string portName, string serialNumber, int width, int height, bool isExperimental = false, Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-weact", "WeAct " + width + "x" + height + " (" + portName + ")", portName, serialNumber, width, height,
                new DriverCapabilities
                {
                    SupportsHardwareBrightness = true,
                    SupportsSoftwareBrightness = false,
                    SupportsHardwareRotation = true,
                    SupportsPartialUpdates = true,
                    SupportsScreenOff = true,
                    IsExperimental = isExperimental,
                    DefaultFps = 15,
                    StreamIntervalMs = 66
                }, transportFactory)
        {
        }

        internal static byte[] BuildBrightnessCommand(int level0To255, int fadeMs = 100)
        {
            return new byte[]
            {
                CmdBrightness,
                (byte)Math.Max(0, Math.Min(255, level0To255)),
                (byte)(fadeMs & 0xFF),
                (byte)((fadeMs >> 8) & 0xFF),
                Terminator
            };
        }

        internal static byte[] BuildBitmapCommand(int x0, int y0, int x1, int y1)
        {
            return new byte[]
            {
                CmdDisplayBitmap,
                (byte)(x0 & 0xFF), (byte)((x0 >> 8) & 0xFF),
                (byte)(y0 & 0xFF), (byte)((y0 >> 8) & 0xFF),
                (byte)(x1 & 0xFF), (byte)((x1 >> 8) & 0xFF),
                (byte)(y1 & 0xFF), (byte)((y1 >> 8) & 0xFF),
                Terminator
            };
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            byte[] ori = new byte[] { CmdOrientation, 0x00, Terminator };
            port.Write(ori, 0, ori.Length);
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent)
        {
            int level = (int)Math.Round(Math.Max(0, Math.Min(100, percent)) * 2.55);
            byte[] cmd = BuildBrightnessCommand(level);
            port.Write(cmd, 0, cmd.Length);
        }

        private byte[] _pixelBuf;

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            byte[] hdr = BuildBitmapCommand(region.X, region.Y, region.X + region.Width - 1, region.Y + region.Height - 1);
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
            byte[] cmd = BuildBrightnessCommand(0, 0);
            port.Write(cmd, 0, cmd.Length);
        }
    }

    internal sealed class SerialWeActFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-weact"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort || c.Vid != SerialWeActDriver.VendorId || c.Pid != SerialWeActDriver.ProductId)
                    continue;

                bool isSmall = !string.IsNullOrEmpty(c.UsbSerial) && c.UsbSerial.StartsWith("AD", StringComparison.OrdinalIgnoreCase);
                int w = isSmall ? 80 : 320;
                int h = isSmall ? 160 : 480;
                string modelId = isSmall ? "weact-0.96" : "weact-3.5";
                string key = "serial-weact:" + c.PortName;
                string port = c.PortName;
                string sn = c.UsbSerial;

                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = (isSmall ? "WeAct 0.96\"" : "WeAct 3.5\"") + " (" + port + ")",
                    HardwareId = "1A86:FE0C",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    IsExperimental = !isSmall,
                    Product = ProductCatalog.FindByModelId(modelId),
                    CreateDriver = () => new SerialWeActDriver(key, port, sn, w, h, !isSmall)
                };
            }
        }
    }
}
