using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Clean-room driver for Lian Li Universal Screen 8.8"/9.2" & HydroShift II LCD/OLED (1CBE:A088/A092/A034/A068).
    /// Reuses TURZX DES-CBC 512-byte command framing, JPEG <= 512 KB (cmd 101), standby clock sync (cmd 51 on 8.8"), and queue polling (cmd 122).
    /// </summary>
    internal sealed class UsbLianLiDriver : ILcdDriver
    {
        public const ushort VendorId = 0x1CBE;
        private const int MaxJpegBytes = 512 * 1024;

        private const byte CmdSync = 10;
        private const byte CmdBrightness = 14;
        private const byte CmdSetFps = 15;
        private const byte CmdSetClock = 51;
        private const byte CmdStopClock = 52;
        private const byte CmdJpeg = 101;
        private const byte CmdPng = 102;
        private const byte CmdQueueDepth = 122;
        private const byte CmdStopMedia = 123;

        private readonly object _sync = new object();
        private readonly ushort _pid;
        private readonly Func<IUsbBulkTransport> _transportFactory;
        private IUsbBulkTransport _usb;
        private bool _initialized;
        private int _brightness = 100;

        public UsbLianLiDriver(string screenKey, LcdProduct product, string serialNumber = "", Func<IUsbBulkTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            _pid = product.Pid;
            DisplayName = product.Model;
            SerialNumber = serialNumber ?? "";
            NativeWidth = product.Width;
            NativeHeight = product.Height;
            _transportFactory = transportFactory ?? (() => UsbBulkTransport.Open(VendorId, _pid, 0, SerialNumber));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = true,
                SupportsSoftwareBrightness = false,
                SupportsPartialUpdates = false,
                SupportsScreenOff = true,
                IsExperimental = product.IsExperimental,
                DefaultFps = 30,
                StreamIntervalMs = 33
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-lianli"; } }
        public string DisplayName { get; }
        public string SerialNumber { get; }
        public int NativeWidth { get; }
        public int NativeHeight { get; }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { return _usb != null && _usb.IsOpen; } }
        public int Brightness { get { return _brightness; } }

        public void SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (_sync)
            {
                _brightness = clamped;
                if (_usb != null && _usb.IsOpen && _initialized)
                {
                    try { SendBrightnessLocked(clamped); } catch { }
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
                    byte[] jpeg = ImageEncoders.EncodeJpeg(bgra, width, height, MaxJpegBytes, 92);
                    byte[] reply = TurzxPacketTransport.SendCommand(_usb, CmdJpeg, TurzxPacketTransport.PutU32Le((uint)jpeg.Length), jpeg);

                    int depth = (reply != null && reply.Length > 8) ? reply[8] : 0;
                    int polls = 0;
                    while (depth > 3 && polls++ < 10)
                    {
                        Thread.Sleep(15);
                        byte[] q = TurzxPacketTransport.SendCommand(_usb, CmdQueueDepth);
                        depth = (q != null && q.Length > 8) ? q[8] : 0;
                    }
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
            return new DirectSendResult(false, "Use PushBgra for Lian Li.");
        }

        private void EnsureInitializedLocked()
        {
            if (_usb != null && _usb.IsOpen && _initialized) return;
            ResetLocked();
            _usb = _transportFactory();

            TurzxPacketTransport.SendCommand(_usb, CmdSync);
            TurzxPacketTransport.SendCommand(_usb, CmdStopMedia);

            if (_pid == 0xA088)
            {
                // Sync standby clock on Universal Screen 8.8"
                DateTime now = DateTime.Now;
                byte[] clockArgs = new byte[]
                {
                    0x02,
                    (byte)(now.Year & 0xFF), (byte)((now.Year >> 8) & 0xFF),
                    (byte)now.Month, (byte)now.Day,
                    (byte)now.Hour, (byte)now.Minute, (byte)now.Second
                };
                TurzxPacketTransport.SendCommand(_usb, CmdSetClock, clockArgs);
            }

            TurzxPacketTransport.SendCommand(_usb, CmdStopClock);
            byte[] clearPng = ImageEncoders.CreateTransparentRgbaPng(NativeWidth, NativeHeight);
            TurzxPacketTransport.SendCommand(_usb, CmdPng, TurzxPacketTransport.PutU32Le((uint)clearPng.Length), clearPng);
            TurzxPacketTransport.SendCommand(_usb, CmdSetFps, TurzxPacketTransport.PutU32Le(30));
            SendBrightnessLocked(_brightness);
            _initialized = true;
        }

        private void SendBrightnessLocked(int percent)
        {
            uint hw = (uint)Math.Round(Math.Max(0, Math.Min(100, percent)) * 1.02);
            TurzxPacketTransport.SendCommand(_usb, CmdBrightness, TurzxPacketTransport.PutU32Le(hw));
        }

        public void ScreenOff()
        {
            lock (_sync)
            {
                if (_usb != null && _usb.IsOpen && _initialized)
                {
                    try { SendBrightnessLocked(0); } catch { }
                }
            }
        }

        public void Stop()
        {
            lock (_sync) { ResetLocked(); }
        }

        private void ResetLocked()
        {
            _initialized = false;
            if (_usb != null) { try { _usb.Dispose(); } catch { } _usb = null; }
        }

        public void Dispose() { Stop(); }
    }

    internal sealed class UsbLianLiFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-lianli"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbLianLiDriver.VendorId) continue;
                LcdProduct prod = ProductCatalog.Find(c.Vid, c.Pid);
                if (prod == null || !string.Equals(prod.Protocol, ProtocolId, StringComparison.OrdinalIgnoreCase))
                    continue;

                string key = "usb-lianli:" + c.Pid.ToString("X4") + ":" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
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
                    IsExperimental = prod.IsExperimental,
                    Product = prod,
                    CreateDriver = () => new UsbLianLiDriver(key, prod, sn)
                };
            }
        }
    }
}
