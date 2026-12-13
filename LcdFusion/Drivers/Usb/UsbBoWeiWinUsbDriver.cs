using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Instance-scoped unified WinUSB driver for BoWei V2 waterblock LCDs (e.g. Vk-Copl-08, VID 0x374A : PID 0xA005).
    /// Uses system in-box WinUSB (SetupAPI GUID D6A0CF3F-3825-4BD5-BB19-AAE43828058C), PipeOut 0x02 / PipeIn 0x81,
    /// 4x4 Bayer ordered dithering + gamma-2.2 5-bit LUT BGR565 LE frames, 4096B-aligned ZLP, and 0x000F idle heartbeat.
    /// </summary>
    internal sealed class UsbBoWeiWinUsbDriver : ILcdDriver, IRefreshableDriver, IDynamicPanelDriver
    {
        public const ushort VendorId = 0x374A;
        public const ushort ProductId = 0xA005;
        public const string ProtocolName = "bowei-winusb-rgb565";
        public const int DefaultWidth = 480;
        public const int DefaultHeight = 480;
        public const int DefaultBrightness = 100;

        private const byte HardwareBacklightLevel = 100;
        private static readonly Guid InterfaceGuid = new Guid("D6A0CF3F-3825-4BD5-BB19-AAE43828058C");

        private const byte PipeOut = 0x02;
        private const byte PipeIn = 0x81;
        private const uint PipeTransferTimeoutPolicy = 0x03;
        private const uint TimeoutMs = 2000;
        private const int BulkChunkSize = 0x20000; // 131072 bytes
        private const int ZlpAlignment = 4096;
        private const int TargetRefreshMs = 33;    // ~30 fps
        private const int IdleHeartbeatIntervalMs = 1000;

        private const ushort CmdGetInfo = 0x0001;
        private const ushort CmdSetBrightness = 0x0002;
        private const ushort CmdGetAttr = 0x0004;
        private const ushort CmdHeartbeat = 0x000F;
        private const ushort CmdStartFrame = 0x1001;
        private const ushort CmdHandshake = 0x1003;

        private const uint DigcfPresent = 0x02;
        private const uint DigcfDeviceInterface = 0x10;
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint FileShareRead = 0x01;
        private const uint FileShareWrite = 0x02;
        private const uint OpenExisting = 3;
        private const uint FileFlagOverlapped = 0x40000000;

        // 4x4 Bayer ordered dithering matrix (0..15) for smooth, color-balanced BGRA -> BGR565 quantization.
        private static readonly int[] Bayer4x4 =
        {
             0,  8,  2, 10,
            12,  4, 14,  6,
             3, 11,  1,  9,
            15,  7, 13,  5
        };

        // Immutable precomputed 4-bit fixed-point (16x) 5-bit target levels (0..31*16) per brightness 0..100.
        // Shared across R, G, and B so G expands via bit-replication (g6 = (g5<<1)|(g5>>4)), preventing odd G6=1
        // green-tinted dark grays at low brightness.
        private static readonly int[][] GammaLut5Table = BuildGammaLut5Table();

        private readonly object _stateLock = new object();
        private readonly object _ioLock = new object();
        private readonly string _usbSerial;
        private readonly int _deviceIndex;
        private readonly Stopwatch _ioClock = Stopwatch.StartNew();
        private readonly byte[] _readBuf = new byte[512];
        private readonly byte[] _startFrameCmd;
        private readonly byte[] _heartbeatCmd;
        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = true,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = false,
            SupportsScreenOff = false,
            SupportsInAppWinUsbBind = false,
            IsExperimental = false,
            DefaultFps = 30,
            StreamIntervalMs = TargetRefreshMs,
            PreferredInput = FrameInputFormat.Bgra32
        };

        // Instance state (guarded by _stateLock)
        private int _width = DefaultWidth;
        private int _height = DefaultHeight;
        private int _brightness = DefaultBrightness;
        private bool _brightnessDirty;
        private string _detectedSerial = "";
        private bool _sessionOpen;
        private volatile bool _disposed;

        // WinUSB session and frame cache (guarded by _ioLock)
        private IntPtr _hFile = new IntPtr(-1);
        private IntPtr _hWinUsb = IntPtr.Zero;
        private int _smemLen;
        private long _lastIoMs;

        private byte[] _cachedBgra;
        private int _cachedBgraWidth;
        private int _cachedBgraHeight;
        private byte[] _encodedFrame;
        private int _encodedBrightness = -1;

        public event Action PanelChanged;

        public UsbBoWeiWinUsbDriver(string screenKey = ScreenKeys.BoWei, string serialNumber = "", int deviceIndex = 0)
        {
            ScreenKey = string.IsNullOrEmpty(screenKey) ? ScreenKeys.BoWei : screenKey;
            _usbSerial = serialNumber ?? "";
            _deviceIndex = Math.Max(0, deviceIndex);
            DisplayName = _deviceIndex == 0 ? "BoWei" : ("BoWei #" + (_deviceIndex + 1));

            _startFrameCmd = new byte[10];
            _startFrameCmd[0] = (byte)(CmdStartFrame & 0xFF);
            _startFrameCmd[1] = (byte)(CmdStartFrame >> 8);
            _startFrameCmd[2] = 4; // payload_len = 4 (u32 frame byte count)

            _heartbeatCmd = new byte[10];
            _heartbeatCmd[0] = (byte)(CmdHeartbeat & 0xFF);
            _heartbeatCmd[1] = (byte)(CmdHeartbeat >> 8);
            _heartbeatCmd[2] = 4;
            PutU32(_heartbeatCmd, 6, 0x12345678u);
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return ProtocolName; } }
        public string DisplayName { get; }

        public string SerialNumber
        {
            get
            {
                lock (_stateLock)
                {
                    return !string.IsNullOrEmpty(_detectedSerial) ? _detectedSerial : _usbSerial;
                }
            }
        }

        public int NativeWidth { get { lock (_stateLock) { return _width; } } }
        public int NativeHeight { get { lock (_stateLock) { return _height; } } }
        public DriverCapabilities Capabilities { get { return _caps; } }

        public bool IsConnected
        {
            get
            {
                if (_disposed) return false;
                lock (_stateLock) { return _sessionOpen; }
            }
        }

        public int Brightness { get { lock (_stateLock) { return _brightness; } } }
        public int RefreshIntervalMs { get { return TargetRefreshMs; } }

        public void SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (_stateLock)
            {
                if (_brightness != clamped)
                {
                    _brightness = clamped;
                    _brightnessDirty = true;
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                return Fail("Invalid BoWei frame.");
            if (VendorService.IsMythCoolRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCache: false); }
                return Fail(Loc.T("err.closeMythCool"));
            }

            bool panelChanged = false;
            DirectSendResult result;
            lock (_ioLock)
            {
                if (_disposed)
                    return Fail("Driver disposed.");

                try
                {
                    EnsureSessionLocked(out panelChanged);

                    int bgraBytes = width * height * 4;
                    int frameBytes = width * height * 2;

                    if (frameBytes != _smemLen)
                    {
                        // Negotiated panel geometry differs from caller frame; skip mismatched frame and let PanelChanged re-render.
                        ClearCacheLocked();
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                    else
                    {
                        if (_cachedBgra == null || _cachedBgra.Length != bgraBytes)
                            _cachedBgra = new byte[bgraBytes];
                        Buffer.BlockCopy(bgra, 0, _cachedBgra, 0, bgraBytes);
                        _cachedBgraWidth = width;
                        _cachedBgraHeight = height;

                        int targetBrightness;
                        lock (_stateLock)
                        {
                            targetBrightness = _brightness;
                            _brightnessDirty = false;
                        }

                        if (_encodedFrame == null || _encodedFrame.Length != frameBytes)
                            _encodedFrame = new byte[frameBytes];
                        WriteBgr565FrameInto(_cachedBgra, width, height, targetBrightness, _encodedFrame);
                        _encodedBrightness = targetBrightness;

                        WriteFrameLocked(_encodedFrame);
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("BoWei", "PushBgra error", ex);
                    CloseSessionLocked(clearCache: false);
                    result = Fail("BoWei send failed: " + ex.Message);
                }
            }

            if (panelChanged)
                NotifyPanelChanged();
            return result;
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return Fail("Use PushBgra for BoWei.");
        }

        /// <summary>
        /// When software brightness changed since the last transmission, re-encodes the cached raw BGRA frame
        /// with the new gamma-2.2 LUT and pushes immediately. Otherwise re-transmits the cached BGR565 wire frame
        /// without re-encoding pixels (or sends the 0x000F idle heartbeat when waiting for a matching frame).
        /// </summary>
        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (VendorService.IsMythCoolRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCache: false); }
                return Fail(Loc.T("err.closeMythCool"));
            }

            bool panelChanged = false;
            DirectSendResult result;
            lock (_ioLock)
            {
                if (_disposed)
                    return Fail("Driver disposed.");
                if (_cachedBgra == null && _encodedFrame == null && _hWinUsb == IntPtr.Zero)
                    return new DirectSendResult(true, Loc.T("st.active"));

                try
                {
                    EnsureSessionLocked(out panelChanged);

                    int targetBrightness;
                    bool brightnessChanged;
                    lock (_stateLock)
                    {
                        targetBrightness = _brightness;
                        brightnessChanged = _brightnessDirty || _encodedBrightness != targetBrightness;
                        _brightnessDirty = false;
                    }

                    if (brightnessChanged && _cachedBgra != null && _cachedBgraWidth * _cachedBgraHeight * 2 == _smemLen)
                    {
                        if (_encodedFrame == null || _encodedFrame.Length != _smemLen)
                            _encodedFrame = new byte[_smemLen];
                        WriteBgr565FrameInto(_cachedBgra, _cachedBgraWidth, _cachedBgraHeight, targetBrightness, _encodedFrame);
                        _encodedBrightness = targetBrightness;
                    }

                    if (_encodedFrame != null && _encodedFrame.Length == _smemLen)
                    {
                        WriteFrameLocked(_encodedFrame);
                    }
                    else if (_ioClock.ElapsedMilliseconds - _lastIoMs >= IdleHeartbeatIntervalMs)
                    {
                        try
                        {
                            WritePipeWithZlp(_hWinUsb, _heartbeatCmd, 0, _heartbeatCmd.Length);
                            ReadCommandReply(_hWinUsb, CmdHeartbeat, _readBuf);
                        }
                        catch { }
                        _lastIoMs = _ioClock.ElapsedMilliseconds;
                    }

                    result = new DirectSendResult(true, Loc.T("st.active"));
                }
                catch (Exception ex)
                {
                    AppLogger.Error("BoWei", "RefreshCurrentFrame error", ex);
                    CloseSessionLocked(clearCache: false);
                    result = Fail("BoWei refresh failed: " + ex.Message);
                }
            }

            if (panelChanged)
                NotifyPanelChanged();
            return result;
        }

        public void ScreenOff() { }

        public void Stop()
        {
            lock (_ioLock)
            {
                CloseSessionLocked(clearCache: true);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
            GC.SuppressFinalize(this);
        }

        ~UsbBoWeiWinUsbDriver()
        {
            IntPtr winUsb = _hWinUsb;
            _hWinUsb = IntPtr.Zero;
            if (winUsb != IntPtr.Zero)
            {
                try { WinUsb_Free(winUsb); } catch { }
            }
            IntPtr file = _hFile;
            _hFile = new IntPtr(-1);
            if (file != IntPtr.Zero && file != new IntPtr(-1))
            {
                try { CloseHandle(file); } catch { }
            }
        }

        private void EnsureSessionLocked(out bool panelChanged)
        {
            panelChanged = false;
            if (_hWinUsb != IntPtr.Zero && _hFile != IntPtr.Zero && _hFile != new IntPtr(-1) && _smemLen > 0)
                return;

            CloseSessionLocked(clearCache: false);

            string path = FindDevicePath(_usbSerial, _deviceIndex);
            if (string.IsNullOrEmpty(path))
                throw new InvalidOperationException("BoWei device not found (374A:A005).");

            IntPtr hFile = new IntPtr(-1);
            IntPtr hWinUsb = IntPtr.Zero;
            try
            {
                AppLogger.Info("BoWei", "Opening WinUSB device (" + ScreenKey + ")");
                hFile = CreateFileW(path, GenericRead | GenericWrite, FileShareRead | FileShareWrite,
                                    IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
                if (hFile == IntPtr.Zero || hFile == new IntPtr(-1))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateFileW failed for BoWei device");

                if (!WinUsb_Initialize(hFile, out hWinUsb))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_Initialize failed for BoWei device");

                uint timeout = TimeoutMs;
                WinUsb_SetPipePolicy(hWinUsb, PipeOut, PipeTransferTimeoutPolicy, 4, ref timeout);
                WinUsb_SetPipePolicy(hWinUsb, PipeIn, PipeTransferTimeoutPolicy, 4, ref timeout);

                ResetAndDrainPipes(hWinUsb, _readBuf);
                int smemLen = NegotiateLocked(hWinUsb, out panelChanged);

                _hFile = hFile;
                _hWinUsb = hWinUsb;
                _smemLen = smemLen;
                _lastIoMs = _ioClock.ElapsedMilliseconds;

                int w, h;
                string sn;
                lock (_stateLock)
                {
                    _sessionOpen = true;
                    w = _width;
                    h = _height;
                    sn = _detectedSerial;
                }
                AppLogger.Info("BoWei", string.Format("WinUSB negotiate OK ({0}x{1} smem={2} sn='{3}')", w, h, smemLen, sn ?? ""));
            }
            catch
            {
                if (hWinUsb != IntPtr.Zero) { try { WinUsb_Free(hWinUsb); } catch { } }
                if (hFile != IntPtr.Zero && hFile != new IntPtr(-1)) { try { CloseHandle(hFile); } catch { } }
                throw;
            }
        }

        private int NegotiateLocked(IntPtr hWinUsb, out bool dimsChanged)
        {
            // 1) Handshake: 0x1003, payload = u32 LE 0x00012345
            SendCommand(hWinUsb, CmdHandshake, BitConverter.GetBytes((uint)0x00012345), _readBuf);

            // 2) Read screen parameters: 0x0001 -> 28 bytes (+0x0C width, +0x10 height, +0x18 smem_len)
            byte[] info = SendCommand(hWinUsb, CmdGetInfo, null, _readBuf);
            if (info.Length < 28)
                throw new IOException("BoWei 0x0001 response too short (" + info.Length + " bytes).");

            int width = (int)BitConverter.ToUInt32(info, 0x0C);
            int height = (int)BitConverter.ToUInt32(info, 0x10);
            int smemLen = (int)BitConverter.ToUInt32(info, 0x18);
            if (width <= 0 || height <= 0 || smemLen <= 0)
                throw new IOException("Invalid BoWei panel geometry: " + width + "x" + height + " smem=" + smemLen);

            // 3) Read optional device attributes (SN at +0x06..+0x20)
            string serial = "";
            try
            {
                byte[] attr = SendCommand(hWinUsb, CmdGetAttr, null, _readBuf);
                if (attr.Length > 6)
                {
                    int end = 6;
                    while (end < attr.Length && attr[end] != 0) end++;
                    serial = Encoding.ASCII.GetString(attr, 6, end - 6).Trim();
                }
            }
            catch { }

            lock (_stateLock)
            {
                if (!string.IsNullOrEmpty(serial))
                    _detectedSerial = serial;
                dimsChanged = _width != width || _height != height;
                _width = width;
                _height = height;
            }

            // 4) Keep hardware backlight at 100 (0x0002, u8 = 100); user brightness dims pixels in software
            // because 0x0002 does not visibly adjust physical backlight on Vk-Copl-08.
            SendCommand(hWinUsb, CmdSetBrightness, new[] { HardwareBacklightLevel }, _readBuf);

            return smemLen;
        }

        private void WriteFrameLocked(byte[] frame)
        {
            // 1) Frame start command (0x1001, u32 LE byte length) + read reply
            PutU32(_startFrameCmd, 6, (uint)frame.Length);
            WritePipeWithZlp(_hWinUsb, _startFrameCmd, 0, _startFrameCmd.Length);
            ReadCommandReply(_hWinUsb, CmdStartFrame, _readBuf);

            // 2) Raw BGR565 LE pixels in 131072-byte chunks (ZLP automatically appended on 4K-aligned chunks)
            for (int offset = 0; offset < frame.Length; offset += BulkChunkSize)
            {
                int len = Math.Min(BulkChunkSize, frame.Length - offset);
                WritePipeWithZlp(_hWinUsb, frame, offset, len);
            }

            _lastIoMs = _ioClock.ElapsedMilliseconds;
        }

        private void CloseSessionLocked(bool clearCache)
        {
            if (_hWinUsb != IntPtr.Zero)
            {
                try { WinUsb_Free(_hWinUsb); } catch { }
                _hWinUsb = IntPtr.Zero;
            }
            if (_hFile != IntPtr.Zero && _hFile != new IntPtr(-1))
            {
                try { CloseHandle(_hFile); } catch { }
                _hFile = new IntPtr(-1);
            }
            _smemLen = 0;

            if (clearCache)
                ClearCacheLocked();

            lock (_stateLock)
            {
                _sessionOpen = false;
            }
        }

        private void ClearCacheLocked()
        {
            _cachedBgra = null;
            _cachedBgraWidth = 0;
            _cachedBgraHeight = 0;
            _encodedFrame = null;
            _encodedBrightness = -1;
        }

        private void NotifyPanelChanged()
        {
            Action handler = PanelChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        private static byte[] SendCommand(IntPtr hWinUsb, ushort cmdId, byte[] payload, byte[] readBuf)
        {
            int payloadLen = payload != null ? payload.Length : 0;
            byte[] packet = new byte[6 + payloadLen];
            packet[0] = (byte)(cmdId & 0xFF);
            packet[1] = (byte)(cmdId >> 8);
            PutU32(packet, 2, (uint)payloadLen);
            if (payloadLen > 0)
                Buffer.BlockCopy(payload, 0, packet, 6, payloadLen);

            WritePipeWithZlp(hWinUsb, packet, 0, packet.Length);
            return ReadCommandReply(hWinUsb, cmdId, readBuf);
        }

        private static void ResetAndDrainPipes(IntPtr hWinUsb, byte[] readBuf)
        {
            try { WinUsb_ResetPipe(hWinUsb, PipeOut); } catch { }
            try { WinUsb_ResetPipe(hWinUsb, PipeIn); } catch { }
            try { WinUsb_FlushPipe(hWinUsb, PipeIn); } catch { }

            // Drain any stale replies left in the device's IN FIFO from an interrupted previous session.
            uint drainTimeout = 60;
            WinUsb_SetPipePolicy(hWinUsb, PipeIn, PipeTransferTimeoutPolicy, 4, ref drainTimeout);
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    uint got;
                    if (!WinUsb_ReadPipe(hWinUsb, PipeIn, readBuf, (uint)readBuf.Length, out got, IntPtr.Zero) || got == 0)
                        break;
                }
            }
            finally
            {
                uint normalTimeout = TimeoutMs;
                WinUsb_SetPipePolicy(hWinUsb, PipeIn, PipeTransferTimeoutPolicy, 4, ref normalTimeout);
            }
        }

        private static byte[] ReadCommandReply(IntPtr hWinUsb, ushort cmdId, byte[] readBuf)
        {
            ushort expectedCmd = (ushort)(cmdId | 0x8000);
            ushort lastMismatchCmd = 0;
            uint lastMismatchGot = 0;
            uint lastMismatchLen = 0;
            bool shortenedTimeout = false;

            try
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    uint got;
                    if (!WinUsb_ReadPipe(hWinUsb, PipeIn, readBuf, (uint)readBuf.Length, out got, IntPtr.Zero))
                    {
                        if (attempt > 0 && lastMismatchCmd != 0)
                            throw new IOException(string.Format("BoWei reply mismatch: 0x{0:X4} != 0x{1:X4} (got={2}, len={3})", lastMismatchCmd, expectedCmd, lastMismatchGot, lastMismatchLen));
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_ReadPipe failed for cmd 0x" + cmdId.ToString("X4"));
                    }

                    if (got < 6)
                        throw new IOException("BoWei reply too short for cmd 0x" + cmdId.ToString("X4") + " (" + got + " bytes).");

                    ushort respCmd = BitConverter.ToUInt16(readBuf, 0);
                    uint respLen = BitConverter.ToUInt32(readBuf, 2);
                    if (respCmd != expectedCmd)
                    {
                        lastMismatchCmd = respCmd;
                        lastMismatchGot = got;
                        lastMismatchLen = respLen;
                        if (!shortenedTimeout)
                        {
                            uint shortTimeout = 300;
                            WinUsb_SetPipePolicy(hWinUsb, PipeIn, PipeTransferTimeoutPolicy, 4, ref shortTimeout);
                            shortenedTimeout = true;
                        }
                        continue;
                    }

                    int available = (int)Math.Min(respLen, got - 6);
                    byte[] result = available > 0 ? new byte[available] : Array.Empty<byte>();
                    if (available > 0)
                        Buffer.BlockCopy(readBuf, 6, result, 0, available);
                    return result;
                }

                throw new IOException(string.Format("BoWei reply mismatch: 0x{0:X4} != 0x{1:X4} (got={2}, len={3})", lastMismatchCmd, expectedCmd, lastMismatchGot, lastMismatchLen));
            }
            finally
            {
                if (shortenedTimeout)
                {
                    uint normalTimeout = TimeoutMs;
                    WinUsb_SetPipePolicy(hWinUsb, PipeIn, PipeTransferTimeoutPolicy, 4, ref normalTimeout);
                }
            }
        }

        private static unsafe void WritePipeWithZlp(IntPtr hWinUsb, byte[] data, int offset, int length)
        {
            if (length <= 0)
                return;

            fixed (byte* pBase = data)
            {
                IntPtr ptr = (IntPtr)(pBase + offset);
                uint sent;
                if (!WinUsb_WritePipe(hWinUsb, PipeOut, ptr, (uint)length, out sent, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_WritePipe failed (" + length + " bytes)");
                if (sent != (uint)length)
                    throw new IOException("WinUsb_WritePipe short write: " + sent + "/" + length);
            }

            // BoWei V2 protocol requires a ZLP after every 4096-byte aligned transfer (test edi, 0xfff).
            if ((length % ZlpAlignment) == 0)
            {
                uint zlpSent;
                if (!WinUsb_WritePipe(hWinUsb, PipeOut, IntPtr.Zero, 0, out zlpSent, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "WinUsb_WritePipe ZLP failed");
            }
        }

        private static int[][] BuildGammaLut5Table()
        {
            var table = new int[101][];
            for (int br = 0; br <= 100; br++)
            {
                // Convert slider percentage (linear physical brightness) to sRGB scale (gamma ~2.2) so low
                // settings (e.g. 5%) represent ~5% actual light instead of ~0.14%.
                double scale = br >= 100 ? 1.0 : (br <= 0 ? 0.0 : Math.Pow(br / 100.0, 1.0 / 2.2));
                int[] lut5 = new int[256];
                for (int i = 0; i < 256; i++)
                {
                    int v16 = (int)Math.Round(i * scale * (31.0 * 16.0 / 255.0));
                    if (v16 < 0) v16 = 0;
                    else if (v16 > 31 * 16) v16 = 31 * 16;
                    lut5[i] = v16;
                }
                table[br] = lut5;
            }
            return table;
        }

        internal static byte[] EncodeBgr565Frame(byte[] bgra, int width, int height, int brightnessPercent)
        {
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                throw new ArgumentException("Invalid BGRA frame for BoWei BGR565 encoding.");

            byte[] dst = new byte[width * height * 2];
            WriteBgr565FrameInto(bgra, width, height, brightnessPercent, dst);
            return dst;
        }

        private static unsafe void WriteBgr565FrameInto(byte[] bgra, int width, int height, int brightnessPercent, byte[] dst)
        {
            int br = brightnessPercent < 0 ? 0 : (brightnessPercent > 100 ? 100 : brightnessPercent);
            int[] lut5 = GammaLut5Table[br];

            fixed (byte* pSrcBase = bgra)
            fixed (byte* pDstBase = dst)
            fixed (int* pLut = lut5)
            fixed (int* pBayer = Bayer4x4)
            {
                byte* s = pSrcBase;
                byte* d = pDstBase;
                for (int y = 0; y < height; y++)
                {
                    int* bayerRow = pBayer + ((y & 3) << 2);
                    for (int x = 0; x < width; x++)
                    {
                        int m = bayerRow[x & 3];
                        int b5 = (pLut[s[0]] + m) >> 4;
                        int g5 = (pLut[s[1]] + m) >> 4;
                        int r5 = (pLut[s[2]] + m) >> 4;
                        s += 4;

                        // Bit-replicate 5-bit G to 6-bit so R, G, and B share the exact same 5-bit grid at low brightness.
                        int g6 = (g5 << 1) | (g5 >> 4);

                        // BoWei V2 panel expects BGR565 LE (bits 15..11 = B, 10..5 = G, 4..0 = R).
                        int v = (b5 << 11) | (g6 << 5) | r5;
                        d[0] = (byte)v;
                        d[1] = (byte)(v >> 8);
                        d += 2;
                    }
                }
            }
        }

        private static string FindDevicePath(string serialNumber, int deviceIndex)
        {
            List<string> paths = EnumerateInterfacePaths(InterfaceGuid);
            if (paths.Count == 0)
                return null;

            var matched = new List<string>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                if (paths[i].IndexOf("vid_374a&pid_a005", StringComparison.OrdinalIgnoreCase) >= 0)
                    matched.Add(paths[i]);
            }
            if (matched.Count == 0)
                matched = paths;

            matched.Sort(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(serialNumber))
            {
                for (int i = 0; i < matched.Count; i++)
                {
                    if (matched[i].IndexOf(serialNumber, StringComparison.OrdinalIgnoreCase) >= 0)
                        return matched[i];
                }
                if (deviceIndex > 0)
                    return null;
            }

            if (deviceIndex >= 0 && deviceIndex < matched.Count)
                return matched[deviceIndex];
            return deviceIndex == 0 ? matched[0] : null;
        }

        private static List<string> EnumerateInterfacePaths(Guid guid)
        {
            var result = new List<string>();
            IntPtr set = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
            if (set == IntPtr.Zero || set == new IntPtr(-1))
                return result;

            try
            {
                int interfaceDataSize = Marshal.SizeOf<SpDeviceInterfaceData>();
                for (uint index = 0; ; index++)
                {
                    var data = new SpDeviceInterfaceData { cbSize = interfaceDataSize };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index, ref data))
                        break;

                    uint required;
                    SetupDiGetDeviceInterfaceDetailW(set, ref data, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required <= 4)
                        continue;

                    IntPtr detail = Marshal.AllocHGlobal((int)required);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, required, out required, IntPtr.Zero))
                            continue;
                        string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                        if (!string.IsNullOrEmpty(path))
                            result.Add(path);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(detail);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return result;
        }

        private static void PutU32(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static DirectSendResult Fail(string message)
        {
            return new DirectSendResult(false, message);
        }

        // ---- Win32 / SetupAPI / WinUSB P/Invoke -------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDeviceInterfaceData
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(
            ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr infoSet, IntPtr deviceInfo, ref Guid classGuid, uint index, ref SpDeviceInterfaceData data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(
            IntPtr infoSet, ref SpDeviceInterfaceData data, IntPtr detail, uint detailSize,
            out uint requiredSize, IntPtr deviceInfo);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr infoSet);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string name, uint access, uint share, IntPtr security,
            uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_Initialize(IntPtr deviceHandle, out IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_Free(IntPtr interfaceHandle);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_SetPipePolicy(
            IntPtr interfaceHandle, byte pipeId, uint policyType, uint valueLength, ref uint value);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_WritePipe(
            IntPtr interfaceHandle, byte pipeId, IntPtr buffer, uint bufferLength,
            out uint lengthTransferred, IntPtr overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_ReadPipe(
            IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint bufferLength,
            out uint lengthTransferred, IntPtr overlapped);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_ResetPipe(IntPtr interfaceHandle, byte pipeId);

        [DllImport("winusb.dll", SetLastError = true)]
        private static extern bool WinUsb_FlushPipe(IntPtr interfaceHandle, byte pipeId);
    }

    internal sealed class UsbBoWeiWinUsbFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return UsbBoWeiWinUsbDriver.ProtocolName; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            if (candidates == null) yield break;

            var matched = new List<DetectedHardwareCandidate>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c == null || c.Vid != UsbBoWeiWinUsbDriver.VendorId || c.Pid != UsbBoWeiWinUsbDriver.ProductId)
                    continue;

                string uniq = !string.IsNullOrEmpty(c.UsbSerial)
                    ? ("sn:" + c.UsbSerial)
                    : (!string.IsNullOrEmpty(c.PnpDeviceId) ? ("pnp:" + c.PnpDeviceId) : "default");
                if (seenIds.Add(uniq))
                    matched.Add(c);
            }

            matched.Sort((a, b) => string.Compare(
                (a.UsbSerial ?? "") + "|" + (a.PnpDeviceId ?? ""),
                (b.UsbSerial ?? "") + "|" + (b.PnpDeviceId ?? ""),
                StringComparison.OrdinalIgnoreCase));

            for (int idx = 0; idx < matched.Count; idx++)
            {
                DetectedHardwareCandidate c = matched[idx];
                int index = idx;
                string sn = c.UsbSerial ?? "";
                string key = idx == 0
                    ? ScreenKeys.BoWei
                    : (ScreenKeys.BoWei + ":" + (string.IsNullOrEmpty(sn) ? idx.ToString(CultureInfo.InvariantCulture) : sn));

                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = idx == 0 ? "BoWei" : ("BoWei #" + (idx + 1)),
                    HardwareId = "374A:A005",
                    InstanceId = c.PnpDeviceId ?? "",
                    WindowsName = c.WindowsName ?? "",
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    NeedsWinUsbBind = false,
                    IsExperimental = false,
                    Product = ProductCatalog.BoWei,
                    CreateDriver = () => new UsbBoWeiWinUsbDriver(key, sn, index)
                };
            }
        }
    }
}
