using System;
using System.Collections.Generic;
using System.IO;
using LibUsbDotNet;
using LibUsbDotNet.Main;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// LibUsbDotNet-backed USB bulk/control transport with cached endpoints to eliminate per-transfer
    /// endpoint open/dispose overhead (up to 12,000x/sec on Kraken Z / Jonsbo ZC-360).
    /// </summary>
    internal sealed class UsbBulkTransport : IUsbBulkTransport
    {
        private static readonly byte[] ZeroByte = new byte[1];
        private static readonly byte[] EmptyBytes = new byte[0];

        private readonly object _ioLock = new object();
        private readonly Dictionary<byte, UsbEndpointWriter> _writers = new Dictionary<byte, UsbEndpointWriter>();
        private readonly Dictionary<byte, UsbEndpointReader> _readers = new Dictionary<byte, UsbEndpointReader>();
        private UsbDevice _device;
        private IUsbDevice _wholeDevice;
        private int _claimedInterface = -1;
        private volatile bool _disposed;

        public bool IsOpen
        {
            get
            {
                UsbDevice d = _device;
                return !_disposed && d != null && d.IsOpen;
            }
        }

        public static UsbBulkTransport Open(ushort vid, ushort pid, int interfaceNumber = 0, string serialNumber = null, int deviceIndex = 0)
        {
            UsbRegistry matched = null;
            bool requireSerial = !string.IsNullOrEmpty(serialNumber);
            int seenIndex = 0;

            foreach (UsbRegistry reg in UsbDevice.AllDevices)
            {
                if (reg.Vid != vid || reg.Pid != pid) continue;

                if (requireSerial)
                {
                    string sn = "";
                    try
                    {
                        object snObj;
                        if (reg.DeviceProperties != null && reg.DeviceProperties.TryGetValue("SerialNumber", out snObj) && snObj != null)
                            sn = snObj.ToString();
                    }
                    catch { }

                    if (string.IsNullOrEmpty(sn) || !string.Equals(sn, serialNumber, StringComparison.OrdinalIgnoreCase))
                        continue;

                    matched = reg;
                    break;
                }

                if (seenIndex == deviceIndex)
                {
                    matched = reg;
                    break;
                }
                seenIndex++;
            }

            UsbDevice dev = null;
            if (matched != null)
            {
                if (!matched.Open(out dev) || dev == null)
                    throw new IOException(string.Format("Failed to open USB device {0:X4}:{1:X4}: {2}", vid, pid, UsbDevice.LastErrorString));
            }
            else if (requireSerial || deviceIndex > 0)
            {
                string detail = requireSerial
                    ? string.Format(" (serial '{0}')", serialNumber)
                    : string.Format(" (index {0})", deviceIndex);
                throw new IOException(string.Format("USB device {0:X4}:{1:X4}{2} not found.", vid, pid, detail));
            }
            else
            {
                dev = UsbDevice.OpenUsbDevice(new UsbDeviceFinder(vid, pid));
                if (dev == null)
                    throw new IOException(string.Format("USB device {0:X4}:{1:X4} not found: {2}", vid, pid, UsbDevice.LastErrorString));
            }

            var transport = new UsbBulkTransport { _device = dev };
            try
            {
                IUsbDevice whole = dev as IUsbDevice;
                if (whole != null)
                {
                    transport._wholeDevice = whole;
                    if (!whole.SetConfiguration(1))
                        throw new IOException(string.Format("USB SetConfiguration(1) failed for {0:X4}:{1:X4}: {2}", vid, pid, UsbDevice.LastErrorString));
                    if (interfaceNumber >= 0)
                    {
                        if (!whole.ClaimInterface(interfaceNumber))
                            throw new IOException(string.Format("USB ClaimInterface({0}) failed for {1:X4}:{2:X4}: {3}", interfaceNumber, vid, pid, UsbDevice.LastErrorString));
                        transport._claimedInterface = interfaceNumber;
                    }
                }
            }
            catch
            {
                transport.Dispose();
                throw;
            }
            return transport;
        }

        private UsbEndpointWriter GetWriterLocked(byte endpointOut)
        {
            byte key = (byte)(endpointOut & 0x0F);
            UsbEndpointWriter writer;
            if (!_writers.TryGetValue(key, out writer) || writer == null || writer.IsDisposed)
            {
                writer = _device.OpenEndpointWriter((WriteEndpointID)key, EndpointType.Bulk);
                _writers[key] = writer;
            }
            return writer;
        }

        private UsbEndpointReader GetReaderLocked(byte endpointIn, int minBufferSize)
        {
            byte key = (byte)(endpointIn | 0x80);
            UsbEndpointReader reader;
            if (!_readers.TryGetValue(key, out reader) || reader == null || reader.IsDisposed)
            {
                reader = _device.OpenEndpointReader((ReadEndpointID)key, Math.Max(minBufferSize, 4096), EndpointType.Bulk);
                _readers[key] = reader;
            }
            return reader;
        }

        public void WriteBulk(byte endpointOut, byte[] buffer, int offset, int length, int timeoutMs = 5000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (length <= 0) return;

            lock (_ioLock)
            {
                EnsureOpen();
                UsbEndpointWriter writer = GetWriterLocked(endpointOut);
                int written;
                ErrorCode ec = writer.Write(buffer, offset, length, timeoutMs, out written);
                if (ec != ErrorCode.None)
                    throw new IOException("USB bulk write failed on EP 0x" + endpointOut.ToString("X2") + ": " + ec);
                if (written != length)
                    throw new IOException("USB bulk short write: " + written + " / " + length);
            }
        }

        public int ReadBulk(byte endpointIn, byte[] buffer, int offset, int length, int timeoutMs = 5000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (length <= 0) return 0;

            lock (_ioLock)
            {
                EnsureOpen();
                UsbEndpointReader reader = GetReaderLocked(endpointIn, length);
                int read;
                ErrorCode ec = reader.Read(buffer, offset, length, timeoutMs, out read);
                if (ec != ErrorCode.None && ec != ErrorCode.IoTimedOut)
                    throw new IOException("USB bulk read failed on EP 0x" + endpointIn.ToString("X2") + ": " + ec);
                return read;
            }
        }

        public void WriteZeroLengthPacket(byte endpointOut, int timeoutMs = 2000)
        {
            lock (_ioLock)
            {
                EnsureOpen();
                UsbEndpointWriter writer = GetWriterLocked(endpointOut);
                int written;
                ErrorCode ec = writer.Write(ZeroByte, 0, 0, timeoutMs, out written);
                if (ec != ErrorCode.None)
                    throw new IOException("USB ZLP write failed on EP 0x" + endpointOut.ToString("X2") + ": " + ec);
            }
        }

        public int ControlTransfer(byte requestType, byte request, ushort value, ushort index, byte[] buffer, int length, int timeoutMs = 2000)
        {
            // Note: LibUsbDotNet 2.x UsbDevice.ControlTransfer does not expose a per-call timeout overload
            // (it uses the library default control timeout); timeoutMs is retained on IUsbBulkTransport for mock/future transports.
            _ = timeoutMs;
            lock (_ioLock)
            {
                EnsureOpen();
                var packet = new UsbSetupPacket(requestType, request, (short)value, (short)index, (short)length);
                int transferred;
                bool ok = _device.ControlTransfer(ref packet, buffer ?? EmptyBytes, length, out transferred);
                if (!ok)
                    throw new IOException("USB control transfer failed: req=0x" + request.ToString("X2"));
                return transferred;
            }
        }

        private void EnsureOpen()
        {
            if (_disposed || _device == null || !_device.IsOpen)
                throw new IOException("USB transport is closed.");
        }

        public void Dispose()
        {
            lock (_ioLock)
            {
                if (_disposed) return;
                _disposed = true;

                foreach (UsbEndpointWriter w in _writers.Values)
                {
                    try { if (w != null) w.Dispose(); } catch { }
                }
                _writers.Clear();

                foreach (UsbEndpointReader r in _readers.Values)
                {
                    try { if (r != null) r.Dispose(); } catch { }
                }
                _readers.Clear();

                try
                {
                    if (_wholeDevice != null && _claimedInterface >= 0)
                        _wholeDevice.ReleaseInterface(_claimedInterface);
                }
                catch { }

                try
                {
                    if (_device != null) _device.Close();
                }
                catch { }

                _wholeDevice = null;
                _device = null;
            }
        }
    }
}
