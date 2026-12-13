using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Clean-room driver for JONSBO ZC-360 / TF3-360 3.38" fan screens (43A8:0E61, 640x180).
    /// 32-byte DES-ECB encrypted commands (AA 55 ... 01 ... BB), raw BGR888 rotated 270° (180x640)
    /// sent as 720 records (32B header + 480B pixels), batched 8 records per 4096-byte bulk write.
    /// Global bus mutex serializes multi-fan transfers.
    /// </summary>
    internal sealed class UsbJonsboZc360Driver : ILcdDriver
    {
        public const ushort VendorId = 0x43A8;
        public const ushort ProductId = 0x0E61;
        public const byte EpOut = 0x02;
        public const byte EpIn = 0x82;

        private static readonly byte[] DesKey = { 65, 95, 217, 250, 19, 66, 88, 183 };
        private static readonly object BusMutex = new object();

        private const int RecordHeaderSize = 32;
        private const int RecordPayloadSize = 480;
        private const int RecordSize = RecordHeaderSize + RecordPayloadSize; // 512 bytes
        private const int RecordsPerFrame = 720; // 180 * 640 * 3 / 480 = 720
        private const int RecordsPerWrite = 8;   // 4096 bytes per bulk write

        private readonly object _sync = new object();
        private readonly int _deviceIndex;
        private readonly Func<IUsbBulkTransport> _transportFactory;
        private IUsbBulkTransport _usb;
        private bool _initialized;
        private bool _committed;
        private int _brightness = 100;
        private bool _hasLastFrameSig;
        private ulong _lastFrameSig;
        private byte[] _rotatedBuf;
        private byte[] _bgrBuf;

        public UsbJonsboZc360Driver(string screenKey, string serialNumber = "", int deviceIndex = 0, Func<IUsbBulkTransport> transportFactory = null)
        {
            ScreenKey = screenKey;
            SerialNumber = serialNumber ?? "";
            _deviceIndex = deviceIndex;
            DisplayName = "JONSBO ZC-360 #" + (deviceIndex + 1);
            _transportFactory = transportFactory ?? (() => UsbBulkTransport.Open(VendorId, ProductId, 0, SerialNumber, _deviceIndex));

            Capabilities = new DriverCapabilities
            {
                SupportsHardwareBrightness = true,
                SupportsSoftwareBrightness = false,
                SupportsHardwareRotation = true,
                SupportsPartialUpdates = false,
                SupportsScreenOff = true,
                DefaultFps = 22,
                StreamIntervalMs = 45
            };
        }

        public string ScreenKey { get; }
        public string ProtocolId { get { return "usb-jonsbo"; } }
        public string DisplayName { get; }
        public string SerialNumber { get; }
        public int NativeWidth { get { return 640; } }
        public int NativeHeight { get { return 180; } }
        public DriverCapabilities Capabilities { get; }
        public bool IsConnected { get { return _usb != null && _usb.IsOpen; } }
        public int Brightness { get { return _brightness; } }

        internal static byte[] BuildCommand(byte cmd, byte arg1 = 0, byte arg2 = 0)
        {
            byte[] block = new byte[8];
            block[0] = cmd;
            block[1] = arg1;
            block[2] = arg2;
            byte[] enc = DesCrypto.EncryptEcbNoPadding(block, DesKey);

            byte[] pkt = new byte[32];
            pkt[0] = 0xAA;
            pkt[1] = 0x55;
            Buffer.BlockCopy(enc, 0, pkt, 2, 8);
            pkt[10] = 0x01;
            pkt[31] = 0xBB;
            return pkt;
        }

        internal static byte[] BuildRecordHeader(ushort seq)
        {
            byte[] hdr = new byte[RecordHeaderSize];
            hdr[0] = 0xAA;
            hdr[1] = 0x55;
            hdr[10] = 0x02;
            hdr[11] = (byte)(seq >> 8);
            hdr[12] = (byte)(seq & 0xFF);
            hdr[31] = 0xBB;
            return hdr;
        }

        public void SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (_sync)
            {
                _brightness = clamped;
                if (_usb != null && _usb.IsOpen && _initialized)
                {
                    lock (BusMutex)
                    {
                        try { SendCmdLocked(84, (byte)clamped); } catch { }
                    }
                }
            }
        }

        public DirectSendResult PushBgra(byte[] bgra, int width, int height, Rectangle? dirtyRect = null)
        {
            if (bgra == null || width <= 0 || height <= 0)
                return new DirectSendResult(false, "Invalid BGRA frame.");

            int bgraLen = width * height * 4;
            if (bgra.Length < bgraLen)
                return new DirectSendResult(false, "BGRA buffer too small.");

            lock (_sync)
            {
                try
                {
                    // Check frame signature on input BGRA BEFORE rotating/converting to skip static frames at near-zero cost.
                    ulong quickSig = ComputeQuickSignature(bgra, bgraLen);
                    if (_committed && _hasLastFrameSig && quickSig == _lastFrameSig)
                        return new DirectSendResult(true, DisplayName + " unchanged.");

                    int rotW = height;
                    int rotH = width;
                    if (_rotatedBuf == null || _rotatedBuf.Length < bgraLen)
                        _rotatedBuf = new byte[bgraLen];
                    PixelEncoders.RotateBgraInto(bgra, width, height, 270, _rotatedBuf);

                    int bgrLen = rotW * rotH * 3;
                    if (_bgrBuf == null || _bgrBuf.Length < bgrLen)
                        _bgrBuf = new byte[bgrLen];
                    PixelEncoders.ToBgr888Into(_rotatedBuf, rotW, rotH, clamp0xFF: false, _bgrBuf, 0);

                    lock (BusMutex)
                    {
                        EnsureInitializedLocked();
                        SendFrameLocked(_bgrBuf, bgrLen);
                        _lastFrameSig = quickSig;
                        _hasLastFrameSig = true;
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
            return new DirectSendResult(false, "Use PushBgra for JONSBO ZC-360.");
        }

        private void EnsureInitializedLocked()
        {
            if (_usb != null && _usb.IsOpen && _initialized) return;
            ResetLocked();
            _usb = _transportFactory();
            SendCmdLocked(56); // Init
            SendCmdLocked(86, 0); // Orientation
            SendCmdLocked(84, (byte)_brightness); // Brightness
            _initialized = true;
            _committed = false;
        }

        private byte[] SendCmdLocked(byte cmd, byte arg1 = 0, byte arg2 = 0)
        {
            byte[] pkt = BuildCommand(cmd, arg1, arg2);
            _usb.WriteBulk(EpOut, pkt, 0, pkt.Length, 2000);
            byte[] reply = new byte[64];
            int n = _usb.ReadBulk(EpIn, reply, 0, reply.Length, 2000);
            if (n <= 0) return new byte[0];
            byte[] trimmed = new byte[n];
            Buffer.BlockCopy(reply, 0, trimmed, 0, n);
            return trimmed;
        }

        private readonly byte[] _batchBuf = new byte[RecordSize * RecordsPerWrite]; // 4096 bytes reused per frame
        private readonly byte[] _ackBuf = new byte[64];

        private static void WriteRecordHeaderInto(byte[] dst, int offset, ushort seq)
        {
            Array.Clear(dst, offset, RecordHeaderSize);
            dst[offset] = 0xAA;
            dst[offset + 1] = 0x55;
            dst[offset + 10] = 0x02;
            dst[offset + 11] = (byte)((seq >> 8) & 0xFF);
            dst[offset + 12] = (byte)(seq & 0xFF);
            dst[offset + 31] = 0xBB;
        }

        private void SendFrameLocked(byte[] bgr, int bgrLen)
        {
            byte[] batch = _batchBuf;
            int rec = 0;
            while (rec < RecordsPerFrame)
            {
                int count = Math.Min(RecordsPerWrite, RecordsPerFrame - rec);
                int batchLen = count * RecordSize;
                for (int i = 0; i < count; i++)
                {
                    int seq = rec + i;
                    int dstOff = i * RecordSize;
                    WriteRecordHeaderInto(batch, dstOff, (ushort)seq);

                    int srcOff = seq * RecordPayloadSize;
                    int copy = Math.Max(0, Math.Min(RecordPayloadSize, bgrLen - srcOff));
                    if (copy > 0)
                        Buffer.BlockCopy(bgr, srcOff, batch, dstOff + RecordHeaderSize, copy);
                    if (copy < RecordPayloadSize)
                        Array.Clear(batch, dstOff + RecordHeaderSize + copy, RecordPayloadSize - copy);
                }
                _usb.WriteBulk(EpOut, batch, 0, batchLen, 3000);
                rec += count;
            }

            int n = _usb.ReadBulk(EpIn, _ackBuf, 0, _ackBuf.Length, 2000);
            if (!_committed && n > 0 && _ackBuf[0] == 0x60)
            {
                SendCmdLocked(88); // Commit first frame after device ACK
                Thread.Sleep(300);
                _committed = true;
            }
        }

        private static ulong ComputeQuickSignature(byte[] data, int length)
        {
            // Dense sampled FNV-1a digest (~4096 sample pairs) to catch small telemetry text edits reliably.
            uint h1 = 2166136261u, h2 = 2166136261u;
            int step = Math.Max(1, length / 4096);
            for (int i = 0; i < length; i += step)
            {
                h1 = (h1 ^ data[i]) * 16777619u;
                h2 = (h2 ^ data[length - 1 - i]) * 16777619u;
            }
            return ((ulong)h2 << 32) | h1;
        }

        public void ScreenOff()
        {
            SetBrightness(0);
        }

        public void Stop()
        {
            lock (_sync) { ResetLocked(); }
        }

        private void ResetLocked()
        {
            _initialized = false;
            _committed = false;
            _hasLastFrameSig = false;
            _lastFrameSig = 0;
            if (_usb != null) { try { _usb.Dispose(); } catch { } _usb = null; }
        }

        public void Dispose() { Stop(); }
    }

    internal sealed class UsbJonsboZc360Factory : ILcdDriverFactory
    {
        public string ProtocolId { get { return "usb-jonsbo"; } }

        public IEnumerable<DriverRegistration> Match(IReadOnlyList<DetectedHardwareCandidate> candidates)
        {
            var matched = new List<DetectedHardwareCandidate>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < candidates.Count; i++)
            {
                DetectedHardwareCandidate c = candidates[i];
                if (c.Vid != UsbJonsboZc360Driver.VendorId || c.Pid != UsbJonsboZc360Driver.ProductId) continue;
                string uniq = string.IsNullOrEmpty(c.UsbSerial) ? c.PnpDeviceId : c.UsbSerial;
                if (seenIds.Add(uniq)) matched.Add(c);
            }

            // Deterministic ordering by serial / PnP path so 3-fan chains stay in consistent order
            matched.Sort((a, b) => string.Compare(a.UsbSerial + a.PnpDeviceId, b.UsbSerial + b.PnpDeviceId, StringComparison.OrdinalIgnoreCase));

            for (int idx = 0; idx < matched.Count; idx++)
            {
                DetectedHardwareCandidate c = matched[idx];
                int index = idx;
                string sn = c.UsbSerial;
                string key = "usb-jonsbo:" + (string.IsNullOrEmpty(sn) ? idx.ToString() : sn);
                yield return new DriverRegistration
                {
                    ScreenKey = key,
                    ProtocolId = ProtocolId,
                    Label = "JONSBO ZC-360 #" + (idx + 1),
                    HardwareId = "43A8:0E61",
                    InstanceId = c.PnpDeviceId,
                    WindowsName = c.WindowsName,
                    UsbSerial = sn,
                    ErrorCode = c.ConfigManagerErrorCode,
                    Product = ProductCatalog.FindByModelId("jonsbo-zc360-screen"),
                    CreateDriver = () => new UsbJonsboZc360Driver(key, sn, index)
                };
            }
        }
    }
}
