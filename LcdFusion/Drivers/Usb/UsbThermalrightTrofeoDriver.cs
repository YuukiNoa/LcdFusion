using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using LibUsbDotNet;
using LibUsbDotNet.Main;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Instance-scoped unified LibUsb driver for Thermalright Trofeo USB bulk LCDs (VID 0x0416 : PID 0x5408).
    /// Supports 9.16" (1920x462 default), 6.86" (variant 4 -> 480x1280), and 11.3" (variant 5 -> 440x1920)
    /// detected from the 512B handshake ACK, with 512B/4-packet-aligned JPEG framing over EP09 / EP01.
    /// </summary>
    internal sealed class UsbThermalrightTrofeoDriver : ILcdDriver, IRefreshableDriver, IDynamicPanelDriver
    {
        public const ushort VendorId = 0x0416;
        public const ushort ProductId = 0x5408;
        public const string ProtocolName = "thermalright-trofeo-jpeg";
        public const int DefaultWidth = 1920;
        public const int DefaultHeight = 462;

        private const int WriteChunkSize = 4096;
        private const int TrofeoRefreshIntervalMs = 150;
        private const int JpegQuality = 90;

        private readonly object _stateLock = new object();
        private readonly object _ioLock = new object();
        private readonly string _usbSerial;
        private readonly int _deviceIndex;
        private readonly byte[] _ackScratch = new byte[512];
        private readonly DriverCapabilities _caps = new DriverCapabilities
        {
            SupportsHardwareBrightness = false,
            SupportsSoftwareBrightness = false,
            SupportsHardwareRotation = false,
            SupportsPartialUpdates = false,
            SupportsPanelSelection = false,
            SupportsScreenOff = false,
            SupportsInAppWinUsbBind = false,
            IsExperimental = false,
            DefaultFps = 20,
            StreamIntervalMs = 50,
            PreferredInput = FrameInputFormat.Bgra32
        };

        // Instance state (guarded by _stateLock)
        private int _width = DefaultWidth;
        private int _height = DefaultHeight;
        private bool _sessionOpen;
        private volatile bool _disposed;

        // Active LibUsb session & cached wire frame (guarded by _ioLock)
        private UsbDevice _usbDevice;
        private UsbEndpointWriter _writer;
        private UsbEndpointReader _reader;
        private byte[] _cachedPackets;
        private int _cachedPacketLen;

        public event Action PanelChanged;

        public UsbThermalrightTrofeoDriver(string screenKey = ScreenKeys.Thermalright, string serialNumber = "", int deviceIndex = 0)
        {
            ScreenKey = string.IsNullOrEmpty(screenKey) ? ScreenKeys.Thermalright : screenKey;
            _usbSerial = serialNumber ?? "";
            _deviceIndex = Math.Max(0, deviceIndex);
            DisplayName = _deviceIndex == 0 ? "Thermalright" : ("Thermalright #" + (_deviceIndex + 1));
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return ProtocolName; } }
        public string DisplayName { get; }
        public string SerialNumber { get { return _usbSerial; } }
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

        public int Brightness { get { return 100; } }
        public int RefreshIntervalMs { get { return TrofeoRefreshIntervalMs; } }

        public void SetBrightness(int percent) { }

        public DirectSendResult PushBitmap(Bitmap bmp)
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (bmp == null)
                return Fail("Invalid Thermalright frame.");
            if (VendorService.IsTrccRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCache: false); }
                return Fail(Loc.T("sum.busy", "TRCC"));
            }

            try
            {
                byte[] jpeg = ImageEncoders.EncodeJpeg(bmp, maxBytes: 0, startQuality: JpegQuality);
                return SendJpeg(jpeg, bmp.Width, bmp.Height);
            }
            catch (Exception ex)
            {
                return Fail("Thermalright send failed: " + ex.Message);
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                return Fail("Invalid Thermalright BGRA frame.");
            if (VendorService.IsTrccRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCache: false); }
                return Fail(Loc.T("sum.busy", "TRCC"));
            }

            try
            {
                byte[] jpeg = ImageEncoders.EncodeJpeg(bgra, width, height, maxBytes: 0, startQuality: JpegQuality);
                return SendJpeg(jpeg, width, height);
            }
            catch (Exception ex)
            {
                return Fail("Thermalright send failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Re-transmits the already-packetized JPEG wire buffer every 150 ms (~6.6 fps) matching TRCC cadence
        /// without re-encoding the bitmap or JPEG payload.
        /// </summary>
        public DirectSendResult RefreshCurrentFrame()
        {
            if (_disposed)
                return Fail("Driver disposed.");
            if (VendorService.IsTrccRunning())
            {
                lock (_ioLock) { CloseSessionLocked(clearCache: false); }
                return Fail(Loc.T("sum.busy", "TRCC"));
            }

            bool panelChanged = false;
            DirectSendResult result;
            lock (_ioLock)
            {
                if (_disposed)
                    return Fail("Driver disposed.");
                if (_cachedPackets == null || _cachedPacketLen <= 0)
                    return new DirectSendResult(true, Loc.T("st.active"));

                try
                {
                    EnsureSessionLocked(out panelChanged);
                    if (panelChanged)
                    {
                        _cachedPacketLen = 0;
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                    else
                    {
                        WritePacketsAndReadAckLocked(_cachedPackets, _cachedPacketLen);
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Thermalright", "RefreshCurrentFrame error", ex);
                    CloseSessionLocked(clearCache: false);
                    result = Fail("Thermalright refresh failed: " + ex.Message);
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
        }

        internal static byte[] Packetize(byte[] jpeg)
        {
            if (jpeg == null)
                throw new ArgumentNullException(nameof(jpeg));

            byte[] buf = null;
            int totalBytes = PacketizeInto(jpeg, ref buf);
            if (buf.Length == totalBytes) return buf;
            byte[] exact = new byte[totalBytes];
            Buffer.BlockCopy(buf, 0, exact, 0, totalBytes);
            return exact;
        }

        private static int PacketizeInto(byte[] jpeg, ref byte[] buffer)
        {
            const int payloadSize = 496;
            const int packetSize = 512;
            int packetCount = jpeg.Length / payloadSize + 1;
            int paddedCount = (packetCount + 3) / 4 * 4;
            int totalBytes = paddedCount * packetSize;
            int remainder = jpeg.Length % payloadSize;
            if (buffer == null || buffer.Length < totalBytes)
                buffer = new byte[totalBytes];

            for (int packet = 0; packet < packetCount; packet++)
            {
                int destination = packet * packetSize;
                int length = packet == packetCount - 1 ? remainder : payloadSize;
                Array.Clear(buffer, destination, 16);
                buffer[destination] = 0x01;
                buffer[destination + 1] = 0xFF;
                Put32(buffer, destination + 2, jpeg.Length);
                Put16(buffer, destination + 6, length);
                buffer[destination + 8] = 0x01;
                Put16(buffer, destination + 9, packetCount);
                Put16(buffer, destination + 11, packet);
                if (length > 0)
                    Buffer.BlockCopy(jpeg, packet * payloadSize, buffer, destination + 16, length);
                if (length < payloadSize)
                    Array.Clear(buffer, destination + 16 + length, payloadSize - length);
            }
            int trailingOffset = packetCount * packetSize;
            if (trailingOffset < totalBytes)
                Array.Clear(buffer, trailingOffset, totalBytes - trailingOffset);
            return totalBytes;
        }

        internal static bool TryGetTrofeoVariantDimensions(byte variantCode, out int width, out int height)
        {
            switch (variantCode)
            {
                case 4:
                    width = 480;
                    height = 1280;
                    return true;
                case 5:
                    width = 440;
                    height = 1920;
                    return true;
                default:
                    width = DefaultWidth;
                    height = DefaultHeight;
                    return false;
            }
        }

        internal bool ApplyHandshakeReplyForTest(byte[] reply)
        {
            if (reply == null)
                return false;
            bool changed = DetectTrofeoVariantState(reply, reply.Length);
            if (changed)
                NotifyPanelChanged();
            return changed;
        }

        private DirectSendResult SendJpeg(byte[] jpeg, int frameWidth, int frameHeight)
        {
            bool panelChanged = false;
            DirectSendResult result;
            lock (_ioLock)
            {
                if (_disposed)
                    return Fail("Driver disposed.");

                try
                {
                    EnsureSessionLocked(out panelChanged);

                    if (frameWidth != NativeWidth || frameHeight != NativeHeight)
                    {
                        _cachedPacketLen = 0;
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                    else
                    {
                        int packetLen = PacketizeInto(jpeg, ref _cachedPackets);
                        WritePacketsAndReadAckLocked(_cachedPackets, packetLen);
                        _cachedPacketLen = packetLen;
                        result = new DirectSendResult(true, Loc.T("st.active"));
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Thermalright", "SendPackets error", ex);
                    CloseSessionLocked(clearCache: false);
                    result = Fail("Thermalright send failed: " + ex.Message);
                }
            }

            if (panelChanged)
                NotifyPanelChanged();
            return result;
        }

        private void EnsureSessionLocked(out bool panelChanged)
        {
            panelChanged = false;
            if (_usbDevice != null && _usbDevice.IsOpen && _writer != null && _reader != null)
                return;

            CloseSessionLocked(clearCache: false);

            UsbDevice device = null;
            UsbEndpointWriter writer = null;
            UsbEndpointReader reader = null;
            try
            {
                device = OpenThermalrightUsbDevice(_usbSerial, _deviceIndex);
                if (device == null)
                    throw new InvalidOperationException("Thermalright USB device unavailable: " + UsbDevice.LastErrorString);

                writer = device.OpenEndpointWriter(WriteEndpointID.Ep09);
                reader = device.OpenEndpointReader(ReadEndpointID.Ep01, 512);

                byte[] init = new byte[2048];
                init[0] = 0x02;
                init[1] = 0xFF;
                init[8] = 0x01;

                int initTransferred;
                ErrorCode initCode = writer.Write(init, 1000, out initTransferred);
                if (initCode != ErrorCode.None || initTransferred != init.Length)
                    throw new IOException("Thermalright handshake failed: " + initCode + " (" + initTransferred + ").");

                int ackTransferred = ReadAckLocked(reader, "handshake");
                panelChanged = DetectTrofeoVariantState(_ackScratch, ackTransferred);

                _usbDevice = device;
                _writer = writer;
                _reader = reader;

                lock (_stateLock)
                {
                    _sessionOpen = true;
                }
            }
            catch
            {
                if (reader != null) { try { reader.Dispose(); } catch { } }
                if (writer != null) { try { writer.Dispose(); } catch { } }
                if (device != null) { try { device.Close(); } catch { } }
                throw;
            }
        }

        private void WritePacketsAndReadAckLocked(byte[] packets, int totalLength)
        {
            for (int offset = 0; offset < totalLength; offset += WriteChunkSize)
            {
                int length = Math.Min(WriteChunkSize, totalLength - offset);
                int transferred;
                ErrorCode code = _writer.Write(packets, offset, length, 1000, out transferred);
                if (code != ErrorCode.None || transferred != length)
                    throw new IOException("Thermalright USB write error " + code + " (" + transferred + "/" + length + ").");
            }
            ReadAckLocked(_reader, "frame");
        }

        private int ReadAckLocked(UsbEndpointReader reader, string phase)
        {
            int transferred;
            ErrorCode code = reader.Read(_ackScratch, 500, out transferred);
            if (code != ErrorCode.None || transferred < 2 || _ackScratch[0] != 0x03 || _ackScratch[1] != 0xFF)
                throw new IOException("Invalid Thermalright ACK during " + phase + ": " + code + ".");
            return transferred;
        }

        private bool DetectTrofeoVariantState(byte[] reply, int length)
        {
            if (reply == null || length < 10)
                return false;

            int newWidth, newHeight;
            TryGetTrofeoVariantDimensions(reply[8], out newWidth, out newHeight);

            lock (_stateLock)
            {
                if (_width == newWidth && _height == newHeight)
                    return false;
                _width = newWidth;
                _height = newHeight;
                return true;
            }
        }

        private void CloseSessionLocked(bool clearCache)
        {
            if (_reader != null)
            {
                try { _reader.Dispose(); } catch { }
                _reader = null;
            }
            if (_writer != null)
            {
                try { _writer.Dispose(); } catch { }
                _writer = null;
            }
            if (_usbDevice != null)
            {
                try { _usbDevice.Close(); } catch { }
                _usbDevice = null;
            }
            if (clearCache)
            {
                _cachedPackets = null;
                _cachedPacketLen = 0;
            }

            lock (_stateLock)
            {
                _sessionOpen = false;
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

        private static UsbDevice OpenThermalrightUsbDevice(string serialNumber, int deviceIndex)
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

        private static void Put16(byte[] target, int offset, int value)
        {
            target[offset] = (byte)value;
            target[offset + 1] = (byte)(value >> 8);
        }

        private static void Put32(byte[] target, int offset, int value)
        {
            target[offset] = (byte)value;
            target[offset + 1] = (byte)(value >> 8);
            target[offset + 2] = (byte)(value >> 16);
            target[offset + 3] = (byte)(value >> 24);
        }

        private static DirectSendResult Fail(string message)
        {
            return new DirectSendResult(false, message);
        }
    }

    internal sealed class UsbThermalrightTrofeoFactory : ILcdDriverFactory
    {
        public string ProtocolId { get { return UsbThermalrightTrofeoDriver.ProtocolName; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            if (candidates == null) yield break;

            var matched = new List<DetectedHardwareCandidate>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c == null || c.Vid != UsbThermalrightTrofeoDriver.VendorId || c.Pid != UsbThermalrightTrofeoDriver.ProductId)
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
                    ? ScreenKeys.Thermalright
                    : (ScreenKeys.Thermalright + ":" + (string.IsNullOrEmpty(sn) ? idx.ToString(CultureInfo.InvariantCulture) : sn));

                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = idx == 0 ? "Thermalright" : ("Thermalright #" + (idx + 1)),
                    HardwareId = "0416:5408",
                    InstanceId = c.PnpDeviceId ?? "",
                    WindowsName = c.WindowsName ?? "",
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    NeedsWinUsbBind = false,
                    IsExperimental = false,
                    Product = ProductCatalog.Thermalright,
                    CreateDriver = () => new UsbThermalrightTrofeoDriver(key, sn, index)
                };
            }
        }
    }
}
