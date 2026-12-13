using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.RegularExpressions;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    internal enum UdispPixelFormat : byte
    {
        Rgb565 = 0,
        Rgb888 = 1,
        Yuv420 = 2,
        Jpeg = 3
    }

    internal sealed class UdispDescriptor
    {
        public int Width = 480;
        public int Height = 480;
        public UdispPixelFormat Format = UdispPixelFormat.Jpeg;
        public int MaxFps = 30;
        public int MaxJpegKb = 0;
        public bool Rotate180;
    }

    /// <summary>
    /// Clean-room driver for Waveshare 2.8" udisp / ESP32 xfz1986 USB displays (303A:2986 / 303A:2987).
    /// 16-byte LE header + payload on Bulk OUT 0x01, appending a 16-byte type=0xFF terminator when total length is 512B-aligned.
    /// </summary>
    internal sealed class UsbUdispDriver : ILcdDriver, IRefreshableDriver
    {
        public const ushort VendorId = 0x303A;
        public const ushort PidWithAudio = 0x2986;
        public const ushort PidDisplayOnly = 0x2987;
        public const byte EpOut = 0x01;

        private static readonly Regex ResRegex = new Regex(@"_R(\d+)x(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex FpsRegex = new Regex(@"_Fps(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BlRegex = new Regex(@"_Bl(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EncRegex = new Regex(@"_E(jpg\d*|rgb16|rgb32)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly object _sync = new object();
        private readonly ushort _pid;
        private readonly UdispDescriptor _desc;
        private readonly Func<IUsbBulkTransport> _transportFactory;
        private IUsbBulkTransport _usb;
        private byte[] _brightnessBuf;
        private byte[] _rotateBuf;
        private byte[] _packetBuf;
        private int _lastPacketLen;
        private int _frameNo;
        private int _brightness = 100;
        private bool _disposed;

        public UsbUdispDriver(string screenKey, ushort pid, string productString, string serialNumber = "", Func<IUsbBulkTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            _pid = pid;
            SerialNumber = serialNumber ?? "";
            _desc = ParseProductString(productString);
            DisplayName = "Waveshare udisp (" + _desc.Width + "x" + _desc.Height + ")";
            _transportFactory = transportFactory ?? (() => UsbBulkTransport.Open(VendorId, _pid, 0, SerialNumber));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = false,
                SupportsSoftwareBrightness = true,
                SupportsPartialUpdates = false,
                SupportsScreenOff = false,
                SupportsInAppWinUsbBind = true,
                DefaultFps = _desc.MaxFps,
                StreamIntervalMs = Math.Max(16, 1000 / Math.Max(1, _desc.MaxFps))
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-udisp"; } }
        public string DisplayName { get; }
        public string SerialNumber { get; }
        public int NativeWidth { get { return _desc.Width; } }
        public int NativeHeight { get { return _desc.Height; } }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { IUsbBulkTransport u = _usb; return !_disposed && u != null && u.IsOpen; } }
        public int Brightness { get { return _brightness; } }
        public int RefreshIntervalMs { get { return 1000; } }

        internal static UdispDescriptor ParseProductString(string productString)
        {
            var d = new UdispDescriptor();
            if (string.IsNullOrEmpty(productString)) return d;

            if (productString.IndexOf("t113udisp", StringComparison.OrdinalIgnoreCase) >= 0)
                d.Rotate180 = true;

            Match rm = ResRegex.Match(productString);
            int w, h;
            if (rm.Success && int.TryParse(rm.Groups[1].Value, out w) && int.TryParse(rm.Groups[2].Value, out h) && w > 0 && h > 0)
            {
                d.Width = w;
                d.Height = h;
            }

            Match fm = FpsRegex.Match(productString);
            int fps;
            if (fm.Success && int.TryParse(fm.Groups[1].Value, out fps) && fps > 0)
                d.MaxFps = Math.Min(60, fps);

            Match bm = BlRegex.Match(productString);
            int bl;
            if (bm.Success && int.TryParse(bm.Groups[1].Value, out bl) && bl > 0)
                d.MaxJpegKb = bl;

            // First _E token sets priority format
            Match em = EncRegex.Match(productString);
            if (em.Success)
            {
                string tok = em.Groups[1].Value.ToLowerInvariant();
                if (tok.StartsWith("jpg")) d.Format = UdispPixelFormat.Jpeg;
                else if (tok == "rgb16") d.Format = UdispPixelFormat.Rgb565;
                else if (tok == "rgb32") d.Format = UdispPixelFormat.Rgb888;
            }

            return d;
        }

        internal static byte[] BuildFramePacket(UdispPixelFormat fmt, int width, int height, byte[] payload, int frameNo)
        {
            int total = 16 + payload.Length;
            bool needTerminator = (total % 512) == 0;
            byte[] packet = new byte[total + (needTerminator ? 16 : 0)];

            packet[0] = 0; // crc16 = 0
            packet[1] = 0;
            packet[2] = (byte)fmt;
            packet[3] = 0; // cmd = 0
            // x = 0, y = 0
            packet[8] = (byte)(width & 0xFF);
            packet[9] = (byte)((width >> 8) & 0xFF);
            packet[10] = (byte)(height & 0xFF);
            packet[11] = (byte)((height >> 8) & 0xFF);

            uint lenAndFrame = ((uint)payload.Length << 10) | ((uint)frameNo & 0x3FFu);
            packet[12] = (byte)(lenAndFrame & 0xFF);
            packet[13] = (byte)((lenAndFrame >> 8) & 0xFF);
            packet[14] = (byte)((lenAndFrame >> 16) & 0xFF);
            packet[15] = (byte)((lenAndFrame >> 24) & 0xFF);

            Buffer.BlockCopy(payload, 0, packet, 16, payload.Length);

            if (needTerminator)
            {
                packet[total + 2] = 0xFF; // dummy terminator packet
                packet[total + 8] = 1;
                packet[total + 10] = 1;
            }
            return packet;
        }

        public void SetBrightness(int percent)
        {
            _brightness = Math.Max(0, Math.Min(100, percent));
        }

        private int WriteFrameHeaderAndTerminator(UdispPixelFormat fmt, int width, int height, int payloadLen, int frameNo)
        {
            int total = 16 + payloadLen;
            bool needTerminator = (total % 512) == 0;
            int packetLen = total + (needTerminator ? 16 : 0);
            if (_packetBuf == null || _packetBuf.Length < packetLen)
                _packetBuf = new byte[packetLen];

            byte[] packet = _packetBuf;
            Array.Clear(packet, 0, 16);
            packet[2] = (byte)fmt;
            packet[8] = (byte)(width & 0xFF);
            packet[9] = (byte)((width >> 8) & 0xFF);
            packet[10] = (byte)(height & 0xFF);
            packet[11] = (byte)((height >> 8) & 0xFF);

            uint lenAndFrame = ((uint)payloadLen << 10) | ((uint)frameNo & 0x3FFu);
            packet[12] = (byte)(lenAndFrame & 0xFF);
            packet[13] = (byte)((lenAndFrame >> 8) & 0xFF);
            packet[14] = (byte)((lenAndFrame >> 16) & 0xFF);
            packet[15] = (byte)((lenAndFrame >> 24) & 0xFF);

            if (needTerminator)
            {
                Array.Clear(packet, total, 16);
                packet[total + 2] = 0xFF;
                packet[total + 8] = 1;
                packet[total + 10] = 1;
            }
            return packetLen;
        }

        private static unsafe void ConvertBgraToRgb888Into(byte[] bgra, int width, int height, byte[] dst, int dstOffset)
        {
            int count = width * height;
            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = dst)
            {
                byte* s = pSrc;
                byte* d = pDst + dstOffset;
                for (int i = 0; i < count; i++)
                {
                    d[0] = s[2];
                    d[1] = s[1];
                    d[2] = s[0];
                    s += 4;
                    d += 3;
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            int bgraBytes = width * height * 4;
            if (bgra.Length < bgraBytes)
                return new DirectSendResult(false, "BGRA buffer too small.");

            lock (_sync)
            {
                try
                {
                    if (_usb == null || !_usb.IsOpen)
                        _usb = _transportFactory();

                    byte[] src = bgra;
                    int br = _brightness;
                    if (br < 100 && _desc.Format != UdispPixelFormat.Rgb565)
                    {
                        if (_brightnessBuf == null || _brightnessBuf.Length < bgraBytes)
                            _brightnessBuf = new byte[bgraBytes];
                        PixelEncoders.ApplyBrightnessInto(bgra, _brightnessBuf, bgraBytes, br);
                        src = _brightnessBuf;
                    }

                    if (_desc.Rotate180)
                    {
                        if (_rotateBuf == null || _rotateBuf.Length < bgraBytes)
                            _rotateBuf = new byte[bgraBytes];
                        PixelEncoders.RotateBgraInto(src, width, height, 180, _rotateBuf);
                        src = _rotateBuf;
                    }

                    int packetLen;
                    if (_desc.Format == UdispPixelFormat.Rgb565)
                    {
                        int payloadLen = width * height * 2;
                        packetLen = WriteFrameHeaderAndTerminator(_desc.Format, width, height, payloadLen, _frameNo++);
                        PixelEncoders.ToRgb565Into(src, width, height, bigEndian: false, _packetBuf, 16, null, br);
                    }
                    else if (_desc.Format == UdispPixelFormat.Rgb888)
                    {
                        int payloadLen = width * height * 3;
                        packetLen = WriteFrameHeaderAndTerminator(_desc.Format, width, height, payloadLen, _frameNo++);
                        ConvertBgraToRgb888Into(src, width, height, _packetBuf, 16);
                    }
                    else
                    {
                        byte[] payload = ImageEncoders.EncodeJpeg(src, width, height, _desc.MaxJpegKb > 0 ? _desc.MaxJpegKb * 1024 : 0, 90);
                        packetLen = WriteFrameHeaderAndTerminator(_desc.Format, width, height, payload.Length, _frameNo++);
                        Buffer.BlockCopy(payload, 0, _packetBuf, 16, payload.Length);
                    }

                    _usb.WriteBulk(EpOut, _packetBuf, 0, packetLen, 3000);
                    _lastPacketLen = packetLen;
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
            return new DirectSendResult(false, "Use PushBgra for udisp.");
        }

        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed) return new DirectSendResult(false, "Driver disposed.");
            lock (_sync)
            {
                if (_disposed || _packetBuf == null || _lastPacketLen <= 0)
                    return new DirectSendResult(true, DisplayName + " idle.");
                try
                {
                    if (_usb == null || !_usb.IsOpen)
                        _usb = _transportFactory();
                    _usb.WriteBulk(EpOut, _packetBuf, 0, _lastPacketLen, 2000);
                    return new DirectSendResult(true, DisplayName + " active.");
                }
                catch (Exception ex)
                {
                    ResetLocked();
                    return new DirectSendResult(false, ex.Message);
                }
            }
        }

        public void ScreenOff() { }

        public void Stop()
        {
            lock (_sync)
            {
                _lastPacketLen = 0;
                ResetLocked();
            }
        }

        private void ResetLocked()
        {
            if (_usb != null) { try { _usb.Dispose(); } catch { } _usb = null; }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }

    internal sealed class UsbUdispFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-udisp"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbUdispDriver.VendorId) continue;
                if (c.Pid != UsbUdispDriver.PidWithAudio && c.Pid != UsbUdispDriver.PidDisplayOnly) continue;

                string key = "usb-udisp:" + c.Pid.ToString("X4") + ":" + (string.IsNullOrEmpty(c.UsbSerial) ? "0" : c.UsbSerial);
                if (!seen.Add(key)) continue;

                ushort pid = c.Pid;
                string prodStr = c.ProductString;
                string sn = c.UsbSerial;
                bool needsBind = c.ConfigManagerErrorCode == 28; // CM_PROB_FAILED_INSTALL (no driver bound)

                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "Waveshare udisp",
                    HardwareId = string.Format("303A:{0:X4}", pid),
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    NeedsWinUsbBind = needsBind,
                    Product = ProductCatalog.FindByModelId(pid == UsbUdispDriver.PidWithAudio ? "waveshare-2.8-udisp" : "waveshare-udisp-alt"),
                    CreateDriver = () => new UsbUdispDriver(key, pid, prodStr, sn)
                };
            }
        }
    }
}
