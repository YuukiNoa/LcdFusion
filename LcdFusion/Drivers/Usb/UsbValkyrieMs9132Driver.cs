using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using LibUsbDotNet;
using LibUsbDotNet.Main;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Instance-scoped unified driver for Valkyrie / MacroSilicon MS9132 hybrid HID+Bulk displays (345F:9132),
    /// including 360x960 / 320x240 UYVY panels as well as JONSBO DS339 (376x960 BGR888 with 0xFF clamp)
    /// and VMAX 4.6" (320x960 BGR888).
    /// </summary>
    internal sealed class UsbValkyrieMs9132Driver : ILcdDriver, IRefreshableDriver, IDynamicPanelDriver, IPanelConfigurableDriver
    {
        public const ushort VendorId = 0x345F;
        public const ushort ProductId = 0x9132;
        public const string ProtocolName = "valkyrie-hid-uyvy";

        // Myth.Cool sends the B5 00 32 heartbeat roughly every 250 ms (~4 Hz) during streaming.
        private const int KeepaliveIntervalMs = 250;
        private const int BulkChunkSize = 65536;
        private const int ClaimedInterface = 3;

        private readonly object _stateLock = new object();
        private readonly object _ioLock = new object();
        private readonly string _usbSerial;
        private readonly int _deviceIndex;
        private readonly byte[] _zlpBuffer = new byte[1];
        private readonly Stopwatch _keepaliveClock = new Stopwatch();
        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = false,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = true,
            SupportsScreenOff = false,
            SupportsInAppWinUsbBind = false,
            IsExperimental = false,
            DefaultFps = 25,
            StreamIntervalMs = 40,
            PreferredInput = FrameInputFormat.Bgra32
        };

        // Panel configuration state (guarded by _stateLock)
        private string _panelMode = "auto";
        private int _width = ProductCatalog.DefaultValkyriePanel.Width;
        private int _height = ProductCatalog.DefaultValkyriePanel.Height;
        private byte _vic = ProductCatalog.DefaultValkyriePanel.Vic;
        private bool _isBgr888 = ProductCatalog.DefaultValkyriePanel.IsBgr888;
        private bool _clamp0xFF = ProductCatalog.DefaultValkyriePanel.Clamp0xFF;
        private string _detectedSerial = "";
        private bool _sessionOpen;
        private bool _reinitRequested;
        private volatile bool _disposed;

        // Active USB/HID session and cached wire frame (guarded by _ioLock)
        private IntPtr _hid = IntPtr.Zero;
        private UsbDevice _usbDevice;
        private IUsbDevice _wholeDevice;
        private UsbEndpointWriter _writer;
        private int _sessionWidth;
        private int _sessionHeight;
        private bool _sessionIsBgr888;
        private bool _sessionClamp0xFF;
        private bool _firstFrameDone;
        private long _lastCommitMs;

        private byte[] _encodedFrame;
        private int _encodedFrameWidth;
        private int _encodedFrameHeight;
        private bool _encodedFrameIsBgr888;
        private bool _encodedFrameClamp0xFF;

        public event Action PanelChanged;

        public UsbValkyrieMs9132Driver(string screenKey = ScreenKeys.Valkyrie, string serialNumber = "", int deviceIndex = 0)
        {
            ScreenKey = string.IsNullOrEmpty(screenKey) ? ScreenKeys.Valkyrie : screenKey;
            _usbSerial = serialNumber ?? "";
            _deviceIndex = Math.Max(0, deviceIndex);
            DisplayName = _deviceIndex == 0 ? "Valkyrie" : ("Valkyrie #" + (_deviceIndex + 1));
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
        public byte Vic { get { lock (_stateLock) { return _vic; } } }
        public string PanelMode { get { lock (_stateLock) { return _panelMode; } } }
        public string DetectedSerial { get { lock (_stateLock) { return _detectedSerial; } } }

        public bool IsAutoMode
        {
            get
            {
                lock (_stateLock)
                {
                    return string.Equals(_panelMode, "auto", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        public string CurrentPanelKey
        {
            get
            {
                lock (_stateLock)
                {
                    return _isBgr888 ? (_width + "x" + _height + "-bgr") : (_width + "x" + _height);
                }
            }
        }

        public DriverCapabilities Capabilities { get { return _caps; } }

        public bool IsConnected
        {
            get
            {
                if (_disposed) return false;
                lock (_stateLock) { return _sessionOpen; }
            }
        }

        public int Brightness { get { return 100; } }

        public int RefreshIntervalMs
        {
            get
            {
                lock (_stateLock)
                {
                    // ~25 fps for 360x960 / DS339 / VMAX, ~30 fps for 320x240
                    return (_width * _height > 100000) ? 40 : 33;
                }
            }
        }

        public void SetBrightness(int percent) { }

        /// <summary>
        /// Configures either "auto" (probe Flash SN) or an explicit panel key like "360x960" or "376x960-bgr".
        /// Closes the active USB/HID session if resolution/VIC/pixel format changed so the next frame re-initializes
        /// the MS9132 timing registers (A6 01 / A6 02) and notifies listeners via <see cref="PanelChanged"/>.
        /// </summary>
        public void ConfigurePanel(string mode, string fallbackKey = null)
        {
            string normalized = string.IsNullOrWhiteSpace(mode) ? "auto" : mode.Trim();
            bool isAuto = string.Equals(normalized, "auto", StringComparison.OrdinalIgnoreCase);
            ValkyriePanelSpec spec = isAuto
                ? (ProductCatalog.FindValkyriePanel(fallbackKey) ?? ProductCatalog.DefaultValkyriePanel)
                : (ProductCatalog.FindValkyriePanel(normalized) ?? ProductCatalog.DefaultValkyriePanel);

            bool changed;
            lock (_stateLock)
            {
                _panelMode = isAuto ? "auto" : spec.Key;
                changed = _width != spec.Width ||
                          _height != spec.Height ||
                          _vic != spec.Vic ||
                          _isBgr888 != spec.IsBgr888 ||
                          _clamp0xFF != spec.Clamp0xFF;
                if (changed)
                {
                    _width = spec.Width;
                    _height = spec.Height;
                    _vic = spec.Vic;
                    _isBgr888 = spec.IsBgr888;
                    _clamp0xFF = spec.Clamp0xFF;
                    _reinitRequested = true;
                }
            }

            if (changed)
            {
                lock (_ioLock)
                {
                    bool stillNeedsClose;
                    lock (_stateLock)
                    {
                        stillNeedsClose = _reinitRequested;
                        _reinitRequested = false;
                    }
                    if (stillNeedsClose)
                        CloseSessionLocked(clearCachedFrame: true);
                }
                NotifyPanelChanged();
            }
        }

        /// <summary>
        /// Probes the connected 345F:9132 HID interface for its Flash SN and updates resolution/VIC when in Auto mode.
        /// </summary>
        public bool TryProbePanel()
        {
            if (_disposed || !IsAutoMode || VendorService.IsMythCoolRunning())
                return false;

            if (!Monitor.TryEnter(_ioLock))
                return false;

            bool changed = false;
            try
            {
                bool alreadyOpen;
                lock (_stateLock) { alreadyOpen = _sessionOpen; }
                if (_disposed || alreadyOpen || !IsAutoMode)
                    return false;

                int w, h;
                byte vic;
                string serial;
                if (!global::ValkyrieHidInitializer.TryProbePanel(_usbSerial, _deviceIndex, out w, out h, out vic, out serial))
                    return false;

                changed = ApplyDetectedPanelState(w, h, vic, serial);
                if (changed)
                    ClearCachedFrameLocked();
            }
            finally
            {
                Monitor.Exit(_ioLock);
            }

            if (changed)
                NotifyPanelChanged();
            return changed;
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                return Fail("Invalid Valkyrie/MSDisplay frame.");
            if (VendorService.IsMythCoolRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCachedFrame: false); }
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

                    // If auto-detection or ConfigurePanel just switched resolution, do not push a mismatched frame;
                    // let PanelChanged prompt ContentEngine to re-render at NativeWidth x NativeHeight.
                    if (width != _sessionWidth || height != _sessionHeight)
                    {
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                    else
                    {
                        if (_sessionIsBgr888)
                            _encodedFrame = WriteBgr888FrameInto(bgra, width, height, _sessionClamp0xFF, _encodedFrame);
                        else
                            _encodedFrame = WriteUyvyFrameInto(bgra, width, height, _encodedFrame);

                        _encodedFrameWidth = width;
                        _encodedFrameHeight = height;
                        _encodedFrameIsBgr888 = _sessionIsBgr888;
                        _encodedFrameClamp0xFF = _sessionClamp0xFF;

                        WriteEncodedFrameAndKeepaliveLocked(_encodedFrame);
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                }
                catch (Exception ex)
                {
                    string message = FormatStreamException(ex);
                    AppLogger.Error("Valkyrie", "PushBgra error: " + message, ex);
                    CloseSessionLocked(clearCachedFrame: false);
                    result = Fail(message);
                }
            }

            if (panelChanged)
                NotifyPanelChanged();
            return result;
        }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            return Fail("Use PushBgra for Valkyrie.");
        }

        /// <summary>
        /// Re-transmits the already encoded wire frame without re-encoding pixels, interleaving the
        /// MS9132 B5 00 32 HID commit heartbeat every >= 250 ms.
        /// </summary>
        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (VendorService.IsMythCoolRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCachedFrame: false); }
                return Fail(Loc.T("err.closeMythCool"));
            }

            bool panelChanged = false;
            DirectSendResult result;
            lock (_ioLock)
            {
                if (_disposed)
                    return Fail("Driver disposed.");
                if (_encodedFrame == null)
                    return new DirectSendResult(true, Loc.T("st.active"));

                try
                {
                    EnsureSessionLocked(out panelChanged);

                    if (_encodedFrameWidth != _sessionWidth ||
                        _encodedFrameHeight != _sessionHeight ||
                        _encodedFrameIsBgr888 != _sessionIsBgr888 ||
                        _encodedFrameClamp0xFF != _sessionClamp0xFF)
                    {
                        ClearCachedFrameLocked();
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                    else
                    {
                        WriteEncodedFrameAndKeepaliveLocked(_encodedFrame);
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                }
                catch (Exception ex)
                {
                    string message = FormatStreamException(ex);
                    AppLogger.Error("Valkyrie", "RefreshCurrentFrame error: " + message, ex);
                    CloseSessionLocked(clearCachedFrame: false);
                    result = Fail(message);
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
                CloseSessionLocked(clearCachedFrame: true);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
            GC.SuppressFinalize(this);
        }

        ~UsbValkyrieMs9132Driver()
        {
            IntPtr hid = _hid;
            _hid = IntPtr.Zero;
            if (hid != IntPtr.Zero && hid != new IntPtr(-1))
            {
                try { global::ValkyrieHidInitializer.Close(hid); } catch { }
            }
        }

        private void EnsureSessionLocked(out bool panelChanged)
        {
            panelChanged = false;
            bool needOpen;
            lock (_stateLock)
            {
                needOpen = !_sessionOpen || _reinitRequested || _usbDevice == null || !_usbDevice.IsOpen || _writer == null || _hid == IntPtr.Zero;
            }
            if (!needOpen)
                return;

            CloseSessionLocked(clearCachedFrame: false);

            int activeW, activeH;
            byte activeVic;
            string activePanelMode;
            bool autoDetect;
            lock (_stateLock)
            {
                activeW = _width;
                activeH = _height;
                activeVic = _vic;
                activePanelMode = _panelMode;
                autoDetect = string.Equals(_panelMode, "auto", StringComparison.OrdinalIgnoreCase);
                _reinitRequested = false;
            }

            ValkyriePanelSpec initialSpec = ProductCatalog.FindValkyriePanel(activePanelMode) ?? ProductCatalog.FindValkyriePanel(activeW, activeH);
            bool initialBgr888 = initialSpec != null && initialSpec.IsBgr888;
            byte pixelFmt = initialBgr888 ? (byte)0x24 : (byte)0x22; // 0x24 = BGR888, 0x22 = UYVY

            IntPtr hid = IntPtr.Zero;
            UsbDevice device = null;
            IUsbDevice wholeDevice = null;
            UsbEndpointWriter writer = null;

            try
            {
                AppLogger.Info("Valkyrie", string.Format("Opening MS9132 session (panelMode={0}, initial={1}x{2}, fmt=0x{3:X2})", activePanelMode, activeW, activeH, pixelFmt));
                hid = global::ValkyrieHidInitializer.Open(_usbSerial, _deviceIndex);

                string serial;
                global::ValkyrieHidInitializer.RunInit(hid, autoDetect, ref activeW, ref activeH, ref activeVic, out serial, pixelFmt);
                AppLogger.Info("Valkyrie", string.Format("HID init OK ({0}x{1} vic=0x{2:X2} sn='{3}')", activeW, activeH, activeVic, serial ?? ""));

                panelChanged = ApplyDetectedPanelState(activeW, activeH, activeVic, serial);

                ValkyriePanelSpec resolvedSpec = ProductCatalog.FindValkyriePanel(activePanelMode) ?? ProductCatalog.FindValkyriePanel(activeW, activeH);
                bool resolvedBgr888 = resolvedSpec != null && resolvedSpec.IsBgr888;
                bool resolvedClamp0xFF = resolvedSpec != null && resolvedSpec.Clamp0xFF;

                device = OpenValkyrieUsbDevice(_usbSerial, _deviceIndex);
                if (device == null)
                    throw new InvalidOperationException("Valkyrie/MSDisplay USB device unavailable: " + UsbDevice.LastErrorString);

                wholeDevice = device as IUsbDevice;
                if (wholeDevice != null && !wholeDevice.ClaimInterface(ClaimedInterface))
                    throw new InvalidOperationException("Valkyrie/MSDisplay interface 3 busy: " + UsbDevice.LastErrorString);

                writer = device.OpenEndpointWriter(WriteEndpointID.Ep04);
                writer.Reset();
                writer.Flush();

                _hid = hid;
                _usbDevice = device;
                _wholeDevice = wholeDevice;
                _writer = writer;
                _sessionWidth = activeW;
                _sessionHeight = activeH;
                _sessionIsBgr888 = resolvedBgr888;
                _sessionClamp0xFF = resolvedClamp0xFF;
                _firstFrameDone = false;
                _lastCommitMs = 0;
                _keepaliveClock.Restart();

                lock (_stateLock)
                {
                    _sessionOpen = true;
                }
            }
            catch
            {
                if (writer != null) { try { writer.Dispose(); } catch { } }
                if (wholeDevice != null) { try { wholeDevice.ReleaseInterface(ClaimedInterface); } catch { } }
                if (device != null) { try { device.Close(); } catch { } }
                if (hid != IntPtr.Zero) { try { global::ValkyrieHidInitializer.Close(hid); } catch { } }
                throw;
            }
        }

        private void WriteEncodedFrameAndKeepaliveLocked(byte[] frame)
        {
            WriteFrameChunked(_writer, frame, _zlpBuffer);

            // Mirror Myth.Cool: start scan-out right after the first frame is buffered,
            // then issue periodic B5 00 32 keepalive every >= 250 ms between frames.
            if (!_firstFrameDone)
            {
                global::ValkyrieHidInitializer.RunPostFrame(_hid);
                _firstFrameDone = true;
                _lastCommitMs = _keepaliveClock.ElapsedMilliseconds;
            }
            else if (_keepaliveClock.ElapsedMilliseconds - _lastCommitMs >= KeepaliveIntervalMs)
            {
                global::ValkyrieHidInitializer.Commit(_hid);
                _lastCommitMs = _keepaliveClock.ElapsedMilliseconds;
            }
        }

        private void CloseSessionLocked(bool clearCachedFrame)
        {
            if (_writer != null)
            {
                try { _writer.Dispose(); } catch { }
                _writer = null;
            }
            if (_wholeDevice != null)
            {
                try { _wholeDevice.ReleaseInterface(ClaimedInterface); } catch { }
                _wholeDevice = null;
            }
            if (_usbDevice != null)
            {
                try { _usbDevice.Close(); } catch { }
                _usbDevice = null;
            }
            if (_hid != IntPtr.Zero)
            {
                try { global::ValkyrieHidInitializer.Close(_hid); } catch { }
                _hid = IntPtr.Zero;
            }

            _firstFrameDone = false;
            _lastCommitMs = 0;
            _sessionWidth = 0;
            _sessionHeight = 0;
            _sessionIsBgr888 = false;
            _sessionClamp0xFF = false;

            if (clearCachedFrame)
                ClearCachedFrameLocked();

            lock (_stateLock)
            {
                _sessionOpen = false;
            }
        }

        private void ClearCachedFrameLocked()
        {
            _encodedFrame = null;
            _encodedFrameWidth = 0;
            _encodedFrameHeight = 0;
            _encodedFrameIsBgr888 = false;
            _encodedFrameClamp0xFF = false;
        }

        private bool ApplyDetectedPanelState(int width, int height, byte vic, string serial)
        {
            ValkyriePanelSpec detectedSpec = ProductCatalog.FindValkyriePanel(width, height);
            bool isBgr888 = detectedSpec != null && detectedSpec.IsBgr888;
            bool clamp0xFF = detectedSpec != null && detectedSpec.Clamp0xFF;

            lock (_stateLock)
            {
                if (!string.IsNullOrEmpty(serial))
                    _detectedSerial = serial;
                if (!string.Equals(_panelMode, "auto", StringComparison.OrdinalIgnoreCase))
                    return false;

                bool changed = _width != width ||
                               _height != height ||
                               _vic != vic ||
                               _isBgr888 != isBgr888 ||
                               _clamp0xFF != clamp0xFF;
                if (changed)
                {
                    _width = width;
                    _height = height;
                    _vic = vic;
                    _isBgr888 = isBgr888;
                    _clamp0xFF = clamp0xFF;
                }
                return changed;
            }
        }

        private void NotifyPanelChanged()
        {
            Action handler = PanelChanged;
            if (handler != null)
            {
                try { handler(); } catch { }
            }
        }

        private static UsbDevice OpenValkyrieUsbDevice(string serialNumber, int deviceIndex)
        {
            bool hasSerial = !string.IsNullOrEmpty(serialNumber);
            if (hasSerial || deviceIndex > 0)
            {
                UsbRegistry matchedBySerial = null;
                UsbRegistry matchedByIndex = null;
                bool sawDifferentSerial = false;
                int seenIndex = 0;

                foreach (UsbRegistry reg in UsbDevice.AllDevices)
                {
                    if (reg.Vid != VendorId || reg.Pid != ProductId) continue;

                    if (hasSerial)
                    {
                        string sn = "";
                        try
                        {
                            object snObj;
                            if (reg.DeviceProperties != null && reg.DeviceProperties.TryGetValue("SerialNumber", out snObj) && snObj != null)
                                sn = snObj.ToString();
                        }
                        catch { }

                        if (!string.IsNullOrEmpty(sn))
                        {
                            if (string.Equals(sn, serialNumber, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedBySerial = reg;
                                break;
                            }
                            sawDifferentSerial = true;
                            seenIndex++;
                            continue;
                        }
                    }

                    if (seenIndex == deviceIndex)
                        matchedByIndex = reg;
                    seenIndex++;
                }

                UsbRegistry target = matchedBySerial ?? matchedByIndex;
                if (target != null)
                {
                    UsbDevice specific;
                    if (target.Open(out specific) && specific != null)
                        return specific;
                }

                if (deviceIndex > 0 || sawDifferentSerial)
                    return null;
            }

            return UsbDevice.OpenUsbDevice(new UsbDeviceFinder(VendorId, ProductId));
        }

        private static void WriteFrameChunked(UsbEndpointWriter writer, byte[] frame, byte[] zlpBuffer)
        {
            for (int offset = 0; offset < frame.Length; offset += BulkChunkSize)
            {
                int remaining = Math.Min(BulkChunkSize, frame.Length - offset);
                int chunkOffset = offset;
                int attempts = 0;
                while (remaining > 0)
                {
                    int transferred;
                    ErrorCode code = writer.Write(frame, chunkOffset, remaining, 3000, out transferred);
                    if (transferred > 0)
                    {
                        chunkOffset += transferred;
                        remaining -= transferred;
                    }
                    if (remaining > 0)
                    {
                        attempts++;
                        if (attempts >= 2)
                            throw new IOException("USB Valkyrie/MSDisplay error " + code + " (" + transferred + "/" + remaining + " bytes).");
                    }
                }
            }

            // End-of-frame ZLP (matches Myth.Cool ETW capture: e.g. 10*65536 + 35856 + ZLP).
            int zlpTransferred;
            ErrorCode zlpCode = writer.Write(zlpBuffer, 0, 0, 3000, out zlpTransferred);
            if (zlpCode != ErrorCode.None)
                throw new IOException("USB Valkyrie/MSDisplay ZLP error " + zlpCode + ".");
        }

        internal static byte[] BuildUyvyFrame(byte[] bgra, int width, int height)
        {
            return WriteUyvyFrameInto(bgra, width, height, null);
        }

        internal static byte[] BuildUyvyFrame(byte[] bgra, int width, int height, byte[] frame)
        {
            return WriteUyvyFrameInto(bgra, width, height, frame);
        }

        internal static byte[] BuildBgr888Frame(byte[] bgra, int width, int height)
        {
            return WriteBgr888FrameInto(bgra, width, height, clamp0xFF: true, frame: null);
        }

        internal static byte[] BuildBgr888Frame(byte[] bgra, int width, int height, bool clamp0xFF, byte[] frame = null)
        {
            return WriteBgr888FrameInto(bgra, width, height, clamp0xFF, frame);
        }

        private static unsafe byte[] WriteUyvyFrameInto(byte[] bgra, int width, int height, byte[] frame)
        {
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                throw new ArgumentException("Invalid BGRA frame for MS9132 UYVY encoding.");

            int pixelCount = width * height;
            int expected = 8 + pixelCount * 2 + 8;
            if (frame == null || frame.Length != expected)
                frame = new byte[expected];

            // 8-byte header: FF 00 00 00 00 (W>>4) (((W&0xF)<<4)|((H>>8)&0xF)) (H&0xFF)
            //   320x240 -> FF 00 00 00 00 14 00 F0
            //   360x960 -> FF 00 00 00 00 16 83 C0
            frame[0] = 0xFF;
            frame[1] = 0;
            frame[2] = 0;
            frame[3] = 0;
            frame[4] = 0;
            frame[5] = (byte)((width >> 4) & 0xFF);
            frame[6] = (byte)(((width & 0x0F) << 4) | ((height >> 8) & 0x0F));
            frame[7] = (byte)(height & 0xFF);

            int pairCount = pixelCount >> 1;
            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = frame)
            {
                byte* s = pSrc;
                byte* d = pDst + 8;
                for (int i = 0; i < pairCount; i++)
                {
                    int b0 = s[0];
                    int g0 = s[1];
                    int r0 = s[2];
                    int b1 = s[4];
                    int g1 = s[5];
                    int r1 = s[6];
                    s += 8;

                    int y0 = ((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16;
                    int y1 = ((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16;
                    int rs = r0 + r1;
                    int gs = g0 + g1;
                    int bs = b0 + b1;
                    int u = ((-38 * rs - 74 * gs + 112 * bs + 256) >> 9) + 128;
                    int v = ((112 * rs - 94 * gs - 18 * bs + 256) >> 9) + 128;

                    d[0] = (byte)(u < 0 ? 0 : (u > 255 ? 255 : u));
                    d[1] = (byte)(y0 < 0 ? 0 : (y0 > 255 ? 255 : y0));
                    d[2] = (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
                    d[3] = (byte)(y1 < 0 ? 0 : (y1 > 255 ? 255 : y1));
                    d += 4;
                }

                if ((pixelCount & 1) != 0)
                {
                    d[0] = 0;
                    d[1] = 0;
                }
            }

            // 8-byte footer: FF C0 00 00 00 00 00 00
            int footerOffset = expected - 8;
            frame[footerOffset] = 0xFF;
            frame[footerOffset + 1] = 0xC0;
            frame[footerOffset + 2] = 0;
            frame[footerOffset + 3] = 0;
            frame[footerOffset + 4] = 0;
            frame[footerOffset + 5] = 0;
            frame[footerOffset + 6] = 0;
            frame[footerOffset + 7] = 0;
            return frame;
        }

        private static unsafe byte[] WriteBgr888FrameInto(byte[] bgra, int width, int height, bool clamp0xFF, byte[] frame)
        {
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                throw new ArgumentException("Invalid BGRA frame for MS9132 BGR888 encoding.");

            int pixelCount = width * height;
            int expected = 8 + pixelCount * 3 + 8;
            if (frame == null || frame.Length != expected)
                frame = new byte[expected];

            // MS9132 BGR888 header: FF 00 00 00 00 (W>>4) (0x80 | ((W&0xF)<<4) | ((H>>8)&0xF)) (H&0xFF)
            frame[0] = 0xFF;
            frame[1] = 0;
            frame[2] = 0;
            frame[3] = 0;
            frame[4] = 0;
            frame[5] = (byte)((width >> 4) & 0xFF);
            frame[6] = (byte)(0x80 | ((width & 0x0F) << 4) | ((height >> 8) & 0x0F));
            frame[7] = (byte)(height & 0xFF);

            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = frame)
            {
                byte* s = pSrc;
                byte* d = pDst + 8;
                if (clamp0xFF)
                {
                    for (int i = 0; i < pixelCount; i++)
                    {
                        byte b = s[0]; if (b == 0xFF) b = 0xFE;
                        byte g = s[1]; if (g == 0xFF) g = 0xFE;
                        byte r = s[2]; if (r == 0xFF) r = 0xFE;
                        d[0] = b;
                        d[1] = g;
                        d[2] = r;
                        s += 4;
                        d += 3;
                    }
                }
                else
                {
                    for (int i = 0; i < pixelCount; i++)
                    {
                        d[0] = s[0];
                        d[1] = s[1];
                        d[2] = s[2];
                        s += 4;
                        d += 3;
                    }
                }
            }

            // 8-byte footer: FF C0 00 00 00 00 00 00
            int footerOffset = expected - 8;
            frame[footerOffset] = 0xFF;
            frame[footerOffset + 1] = 0xC0;
            frame[footerOffset + 2] = 0;
            frame[footerOffset + 3] = 0;
            frame[footerOffset + 4] = 0;
            frame[footerOffset + 5] = 0;
            frame[footerOffset + 6] = 0;
            frame[footerOffset + 7] = 0;
            return frame;
        }

        private static string FormatStreamException(Exception ex)
        {
            var win32 = ex as Win32Exception;
            if (win32 != null && (win32.NativeErrorCode == 31 || win32.NativeErrorCode == 1167 || win32.NativeErrorCode == 121))
            {
                return ex.Message + " — USB device is unresponsive; reconnect or power-cycle the cooler USB connection if this persists.";
            }
            return ex.Message;
        }

        private static DirectSendResult Fail(string message)
        {
            return new DirectSendResult(false, message);
        }
    }

    internal sealed class UsbValkyrieMs9132Factory : ILcdDriverFactory
    {
        public string ProtocolId { get { return UsbValkyrieMs9132Driver.ProtocolName; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            if (candidates == null) yield break;

            var matched = new List<DetectedHardwareCandidate>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c == null || c.Vid != UsbValkyrieMs9132Driver.VendorId || c.Pid != UsbValkyrieMs9132Driver.ProductId)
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
                    ? ScreenKeys.Valkyrie
                    : (ScreenKeys.Valkyrie + ":" + (string.IsNullOrEmpty(sn) ? idx.ToString(CultureInfo.InvariantCulture) : sn));

                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = idx == 0 ? "Valkyrie" : ("Valkyrie #" + (idx + 1)),
                    HardwareId = "345F:9132",
                    InstanceId = c.PnpDeviceId ?? "",
                    WindowsName = c.WindowsName ?? "",
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    NeedsWinUsbBind = false,
                    IsExperimental = false,
                    Product = ProductCatalog.Valkyrie,
                    CreateDriver = () => new UsbValkyrieMs9132Driver(key, sn, index)
                };
            }
        }
    }
}
