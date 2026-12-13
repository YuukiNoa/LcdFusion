using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Clean-room driver for Turing / TURZX V1.x USB displays & JONSBO TF3-360SC pump (1CBE:0016..0123).
    /// Supports 50 fps H.264 Annex B video streaming via Windows Media Foundation (cmd 121) with queue flow control (cmd 122),
    /// decoder hang recovery (cmd 11), and automatic fallback to JPEG/PNG mode (cmd 101/102).
    /// </summary>
    internal sealed class UsbTurzxDriver : ILcdDriver
    {
        public const ushort VendorId = 0x1CBE;
        private const int MaxH264BlockSize = 202752;
        private const int MaxJpegBytes = 1024 * 1024;

        private const byte CmdSync = 10;
        private const byte CmdReboot = 11;
        private const byte CmdBrightness = 14;
        private const byte CmdSetFps = 15;
        private const byte CmdSetBlockSize = 17;
        private const byte CmdJpeg = 101;
        private const byte CmdPng = 102;
        private const byte CmdPlay = 110;
        private const byte CmdStopPlay = 111;
        private const byte CmdPrepareVideo = 112;
        private const byte CmdH264Block = 121;
        private const byte CmdQueueDepth = 122;

        private readonly object _sync = new object();
        private readonly ushort _pid;
        private readonly bool _jpegOnly;
        private readonly bool _fullRangeYuv;
        private readonly Func<IUsbBulkTransport> _transportFactory;
        private IUsbBulkTransport _usb;
        private MfH264Encoder _h264;
        private bool _videoModeActive;
        private bool _initialized;
        private bool _disposed;
        private int _brightness = 100;
        private int _blocksSent;
        private int _consecutiveQueueStalls;

        public UsbTurzxDriver(string screenKey, LcdProduct product, string serialNumber = "", Func<IUsbBulkTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            _pid = product.Pid;
            DisplayName = product.Model;
            SerialNumber = serialNumber ?? "";
            NativeWidth = product.Width;
            NativeHeight = product.Height;
            _jpegOnly = (product.Pid == 0x0050); // 5.2" takes JPEG stills only
            _fullRangeYuv = (product.Pid == 0x0092 || product.Pid == 0x0123); // 9.2" & 12.3" expect BT.601 full range
            _transportFactory = transportFactory ?? (() => UsbBulkTransport.Open(VendorId, _pid, 0, SerialNumber));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = true,
                SupportsSoftwareBrightness = false,
                SupportsPartialUpdates = false,
                SupportsScreenOff = true,
                DefaultFps = _jpegOnly ? 12 : 50,
                StreamIntervalMs = _jpegOnly ? 83 : 20
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-turing"; } }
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
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            lock (_sync)
            {
                try
                {
                    EnsureInitializedLocked();
                    if (_videoModeActive && _h264 != null)
                        SendH264FrameLocked(bgra);
                    else
                        SendJpegFrameLocked(bgra, width, height);
                    return new DirectSendResult(true, DisplayName + (_videoModeActive ? " (H.264 50fps)" : " (JPEG)"));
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
            return new DirectSendResult(false, "Use PushBgra for TURZX USB.");
        }

        private void EnsureInitializedLocked()
        {
            if (_usb != null && _usb.IsOpen && _initialized) return;
            ResetLocked();
            _usb = _transportFactory();

            // Base sync + clear PNG overlay
            TurzxPacketTransport.SendCommand(_usb, CmdSync);
            SendBrightnessLocked(_brightness);

            if (!_jpegOnly)
            {
                bool encoderReady = false;
                try
                {
                    _h264 = new MfH264Encoder(NativeWidth, NativeHeight, fps: 50, bitrateBps: 10000000, fullRange: _fullRangeYuv);
                    encoderReady = true;
                }
                catch
                {
                    // Fallback gracefully to JPEG mode only if Media Foundation MFT is unavailable.
                    if (_h264 != null) { _h264.Dispose(); _h264 = null; }
                    _videoModeActive = false;
                }

                if (encoderReady)
                {
                    // Let USB I/O errors propagate cleanly so transient glitches reconnect in H.264 instead of silently degrading to JPEG.
                    InitVideoSequenceLocked();
                    _videoModeActive = true;
                    _initialized = true;
                    return;
                }
            }

            // Still JPEG init: clear PNG layer with transparent RGBA PNG
            byte[] clearPng = ImageEncoders.CreateTransparentRgbaPng(NativeWidth, NativeHeight);
            TurzxPacketTransport.SendCommand(_usb, CmdPng, TurzxPacketTransport.PutU32Le((uint)clearPng.Length), clearPng);
            _initialized = true;
        }

        private void InitVideoSequenceLocked()
        {
            // Required TURZX V1.x H.264 sequence: 10 -> 110 (clip name) -> 111 -> 112 -> 14 -> 102 (transparent PNG) -> 15 (fps=60) -> 17 (block size)
            byte[] clipName = Encoding.ASCII.GetBytes("live.h264");
            TurzxPacketTransport.SendCommand(_usb, CmdPlay, clipName);
            TurzxPacketTransport.SendCommand(_usb, CmdStopPlay);
            TurzxPacketTransport.SendCommand(_usb, CmdPrepareVideo);
            byte[] clearPng = ImageEncoders.CreateTransparentRgbaPng(NativeWidth, NativeHeight);
            TurzxPacketTransport.SendCommand(_usb, CmdPng, TurzxPacketTransport.PutU32Le((uint)clearPng.Length), clearPng);
            TurzxPacketTransport.SendCommand(_usb, CmdSetFps, TurzxPacketTransport.PutU32Le(50));
            TurzxPacketTransport.SendCommand(_usb, CmdSetBlockSize, TurzxPacketTransport.PutU32Le(MaxH264BlockSize));
            _blocksSent = 0;
            _consecutiveQueueStalls = 0;
        }

        private void SendH264FrameLocked(byte[] bgra)
        {
            byte[] annexB = _h264.EncodeBgraFrame(bgra, forceKeyFrame: _blocksSent == 0);
            if (annexB == null || annexB.Length == 0) return;

            List<byte[]> blocks = MfH264Encoder.SplitAnnexBBlocks(annexB, MaxH264BlockSize);
            for (int i = 0; i < blocks.Count; i++)
            {
                byte[] block = blocks[i];
                TurzxPacketTransport.SendCommand(_usb, CmdH264Block, TurzxPacketTransport.PutU32Le((uint)block.Length), block);
                _blocksSent++;

                if ((_blocksSent & 1) == 0)
                {
                    byte[] qReply = TurzxPacketTransport.SendCommand(_usb, CmdQueueDepth);
                    int depth = (qReply != null && qReply.Length > 8) ? qReply[8] : 0;
                    if (depth > 2)
                    {
                        _consecutiveQueueStalls++;
                        if (_consecutiveQueueStalls >= 15)
                        {
                            // Decoder appears hung: reboot device and reinitialize on next frame.
                            try { TurzxPacketTransport.SendCommand(_usb, CmdReboot); } catch { }
                            throw new InvalidOperationException("TURZX H.264 decoder stalled; rebooted panel.");
                        }
                        System.Threading.Thread.Sleep(15);
                    }
                    else
                    {
                        _consecutiveQueueStalls = 0;
                    }
                }
            }
        }

        private void SendJpegFrameLocked(byte[] bgra, int width, int height)
        {
            byte[] jpeg = ImageEncoders.EncodeJpeg(bgra, width, height, MaxJpegBytes, 90);
            TurzxPacketTransport.SendCommand(_usb, CmdJpeg, TurzxPacketTransport.PutU32Le((uint)jpeg.Length), jpeg);
        }

        private void SendBrightnessLocked(int percent)
        {
            uint hw = (uint)Math.Round(Math.Max(0, Math.Min(100, percent)) * 1.02); // 0..102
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
            _videoModeActive = false;
            if (_h264 != null) { try { _h264.Dispose(); } catch { } _h264 = null; }
            if (_usb != null) { try { _usb.Dispose(); } catch { } _usb = null; }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    internal sealed class UsbTurzxFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-turing"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbTurzxDriver.VendorId) continue;
                LcdProduct prod = ProductCatalog.Find(c.Vid, c.Pid);
                if (prod == null || !string.Equals(prod.Protocol, ProtocolId, StringComparison.OrdinalIgnoreCase))
                    continue;

                string key = "usb-turing:" + c.Pid.ToString("X4") + ":" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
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
                    CreateDriver = () => new UsbTurzxDriver(key, prod, sn)
                };
            }
        }
    }
}
