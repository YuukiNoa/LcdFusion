using System;
using System.IO;
using LibUsbDotNet;
using LibUsbDotNet.Main;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Unified USB Bulk transport backed by LibUsbDotNet (supports both Windows in-box WinUSB.sys and libusb0.sys).
    /// </summary>
    internal sealed class UsbBulkTransport : IUsbBulkTransport
    {
        private readonly object _ioLock = new object();
        private UsbDevice _device;
        private IUsbDevice _wholeDevice;
        private int _claimedInterface = -1;
        private bool _disposed;

        public bool IsOpen
        {
            get { return !_disposed && _device != null && _device.IsOpen; }
        }

        public static UsbBulkTransport Open(ushort vid, ushort pid, int interfaceNumber = 0, string serialMatch = null, int deviceIndex = 0)
        {
            UsbRegDeviceList all = UsbDevice.AllDevices;
            UsbRegistry selected = null;
            int matchCount = 0;

            foreach (UsbRegistry reg in all)
            {
                if (reg.Vid != vid || reg.Pid != pid) continue;
                if (!string.IsNullOrEmpty(serialMatch))
                {
                    object snObj;
                    string sn = reg.DeviceProperties != null && reg.DeviceProperties.TryGetValue("SerialNumber", out snObj)
                        ? Convert.ToString(snObj) : "";
                    if (string.IsNullOrEmpty(sn) && !string.IsNullOrEmpty(reg.SymbolicName))
                        sn = reg.SymbolicName;
                    if (sn.IndexOf(serialMatch, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }
                if (matchCount == deviceIndex)
                {
                    selected = reg;
                    break;
                }
                matchCount++;
            }

            if (selected == null)
                throw new IOException(string.Format("USB device {0:X4}:{1:X4} not found or driver not bound.", vid, pid));

            UsbDevice dev;
            if (!selected.Open(out dev) || dev == null)
                throw new IOException(string.Format("Failed to open USB device {0:X4}:{1:X4}.", vid, pid));

            var transport = new UsbBulkTransport { _device = dev };
            try
            {
                IUsbDevice whole = dev as IUsbDevice;
                if (whole != null)
                {
                    transport._wholeDevice = whole;
                    whole.SetConfiguration(1);
                    if (interfaceNumber >= 0)
                    {
                        whole.ClaimInterface(interfaceNumber);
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

        public void WriteBulk(byte endpointOut, byte[] buffer, int offset, int length, int timeoutMs = 5000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (length <= 0) return;

            lock (_ioLock)
            {
                EnsureOpen();
                WriteEndpointID epId = (WriteEndpointID)(endpointOut & 0x0F);
                using (UsbEndpointWriter writer = _device.OpenEndpointWriter(epId, EndpointType.Bulk))
                {
                    int written;
                    ErrorCode ec = writer.Write(buffer, offset, length, timeoutMs, out written);
                    if (ec != ErrorCode.None)
                        throw new IOException("USB bulk write failed on EP 0x" + endpointOut.ToString("X2") + ": " + ec);
                    if (written != length)
                        throw new IOException("USB bulk short write: " + written + " / " + length);
                }
            }
        }

        public int ReadBulk(byte endpointIn, byte[] buffer, int offset, int length, int timeoutMs = 5000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (length <= 0) return 0;

            lock (_ioLock)
            {
                EnsureOpen();
                ReadEndpointID epId = (ReadEndpointID)(endpointIn | 0x80);
                using (UsbEndpointReader reader = _device.OpenEndpointReader(epId, Math.Max(length, 512), EndpointType.Bulk))
                {
                    int read;
                    ErrorCode ec = reader.Read(buffer, offset, length, timeoutMs, out read);
                    if (ec != ErrorCode.None && ec != ErrorCode.IoTimedOut)
                        throw new IOException("USB bulk read failed on EP 0x" + endpointIn.ToString("X2") + ": " + ec);
                    return read;
                }
            }
        }

        public void WriteZeroLengthPacket(byte endpointOut, int timeoutMs = 2000)
        {
            lock (_ioLock)
            {
                EnsureOpen();
                WriteEndpointID epId = (WriteEndpointID)(endpointOut & 0x0F);
                using (UsbEndpointWriter writer = _device.OpenEndpointWriter(epId, EndpointType.Bulk))
                {
                    int written;
                    writer.Write(new byte[1], 0, 0, timeoutMs, out written);
                }
            }
        }

        public int ControlTransfer(byte requestType, byte request, ushort value, ushort index, byte[] buffer, int length, int timeoutMs = 2000)
        {
            lock (_ioLock)
            {
                EnsureOpen();
                var packet = new UsbSetupPacket(requestType, request, (short)value, (short)index, (short)length);
                int transferred;
                bool ok = _device.ControlTransfer(ref packet, buffer ?? new byte[0], length, out transferred);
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
                try
                {
                    if (_wholeDevice != null && _claimedInterface >= 0)
                        _wholeDevice.ReleaseInterface(_claimedInterface);
                }
                catch { }
                try
                {
                    if (_device != null && _device.IsOpen)
                        _device.Close();
                }
                catch { }
                _wholeDevice = null;
                _device = null;
            }
        }
    }
}
