using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Serial
{
    /// <summary>
    /// Clean-room driver for JONSBO DS916 9.16" ("HLVMAX" firmware, 33C3:F101, 462x1920).
    /// 115200 baud no flow control, F0 A5 5A 0F handshake, raw baseline JPEG (<= 256 KB), 0.5s keepalive resend.
    /// </summary>
    internal sealed class SerialJonsboDs916Driver : SerialPanelBase
    {
        public const ushort VendorId = 0x33C3;
        public const ushort ProductId = 0xF101;
        private const int MaxJpegBytes = 256 * 1024;

        private static readonly byte[] HandshakePacket = { 0xF0, 0xA5, 0x5A, 0x0F };
        private readonly KeepaliveScheduler _keepalive;
        private byte[] _lastJpeg;

        public SerialJonsboDs916Driver(string screenKey, string portName, string serialNumber = "", Func<ISerialTransport> transportFactory = null)
            : base(screenKey, "serial-jonsbo", "JONSBO DS916 (" + portName + ")", portName, serialNumber, 462, 1920,
                new DriverCapabilities
                {
                    SupportsHardwareBrightness = false,
                    SupportsSoftwareBrightness = true,
                    SupportsPartialUpdates = false,
                    SupportsScreenOff = false,
                    DefaultFps = 12,
                    StreamIntervalMs = 83
                }, transportFactory)
        {
            _keepalive = new KeepaliveScheduler("Ds916Keepalive", 500, ResendLastJpeg);
        }

        protected override bool UseRtsCts { get { return false; } }

        internal static byte[] BuildHandshake()
        {
            return (byte[])HandshakePacket.Clone();
        }

        protected override void OnInitialize(ISerialTransport port)
        {
            port.Write(HandshakePacket, 0, HandshakePacket.Length);
            byte[] reply = new byte[32];
            int n = port.Read(reply, 0, reply.Length, 1000);
            if (n > 0)
            {
                string ascii = Encoding.ASCII.GetString(reply, 0, n);
                if (ascii.IndexOf("462*1920", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    NativeWidth = 462;
                    NativeHeight = 1920;
                }
            }
        }

        protected override void OnSetHardwareBrightness(ISerialTransport port, int percent) { }

        protected override void OnSendRegion(ISerialTransport port, byte[] bgra, int width, int height, Rectangle region)
        {
            byte[] jpeg = ImageEncoders.EncodeJpeg(bgra, width, height, MaxJpegBytes, 90);
            port.Write(jpeg, 0, jpeg.Length);
            _lastJpeg = jpeg;
            _keepalive.Touch();
            _keepalive.Start();
        }

        private void ResendLastJpeg()
        {
            lock (Sync)
            {
                if (Disposed || Port == null || !Port.IsOpen || _lastJpeg == null) return;
                try { Port.Write(_lastJpeg, 0, _lastJpeg.Length); } catch { }
            }
        }

        public override void Stop()
        {
            _keepalive.Stop();
            base.Stop();
        }

        public override void Dispose()
        {
            _keepalive.Dispose();
            base.Dispose();
        }
    }

    internal sealed class SerialJonsboDs916Factory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "serial-jonsbo"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (!c.IsSerialPort || c.Vid != SerialJonsboDs916Driver.VendorId || c.Pid != SerialJonsboDs916Driver.ProductId)
                    continue;

                string key = "serial-jonsbo:" + c.PortName;
                string port = c.PortName;
                string sn = c.UsbSerial;
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "JONSBO DS916 (" + port + ")",
                    HardwareId = "33C3:F101",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    PortName = port,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    Product = ProductCatalog.FindByModelId("jonsbo-ds916"),
                    CreateDriver = () => new SerialJonsboDs916Driver(key, port, sn)
                };
            }
        }
    }
}
