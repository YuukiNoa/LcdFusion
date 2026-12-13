using System;
using System.IO;
using System.IO.Ports;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// USB Serial (CDC/VCP) transport using .NET Framework 4.8 in-box System.IO.Ports.SerialPort (usbser.sys).
    /// </summary>
    internal sealed class SerialPortTransport : ISerialTransport
    {
        private readonly object _ioLock = new object();
        private readonly string _portName;
        private SerialPort _port;
        private bool _disposed;

        public SerialPortTransport(string portName)
        {
            _portName = portName ?? "";
        }

        public string PortName { get { return _portName; } }

        public bool IsOpen
        {
            get
            {
                SerialPort p = _port;
                return !_disposed && p != null && p.IsOpen;
            }
        }

        public void Open(int baudRate, bool rtsCts, int readTimeoutMs = 2000, int writeTimeoutMs = 5000)
        {
            lock (_ioLock)
            {
                CloseInternal();
                if (string.IsNullOrEmpty(_portName))
                    throw new IOException("Serial port name is empty.");

                var sp = new SerialPort(_portName, baudRate, Parity.None, 8, StopBits.One)
                {
                    Handshake = rtsCts ? Handshake.RequestToSend : Handshake.None,
                    DtrEnable = true,
                    RtsEnable = true,
                    ReadTimeout = readTimeoutMs,
                    WriteTimeout = writeTimeoutMs,
                    WriteBufferSize = 131072,
                    ReadBufferSize = 65536
                };
                try
                {
                    sp.Open();
                }
                catch
                {
                    try { sp.Dispose(); } catch { }
                    throw;
                }
                _port = sp;
            }
        }

        public void Write(byte[] buffer, int offset, int length)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (length <= 0) return;

            lock (_ioLock)
            {
                EnsureOpen();
                _port.Write(buffer, offset, length);
            }
        }

        public int Read(byte[] buffer, int offset, int length, int timeoutMs = 2000)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (length <= 0) return 0;

            lock (_ioLock)
            {
                EnsureOpen();
                _port.ReadTimeout = timeoutMs;
                try
                {
                    return _port.Read(buffer, offset, length);
                }
                catch (TimeoutException)
                {
                    return 0;
                }
            }
        }

        public void DiscardInBuffer()
        {
            lock (_ioLock)
            {
                if (_port != null && _port.IsOpen)
                {
                    try { _port.DiscardInBuffer(); } catch { }
                }
            }
        }

        public void Close()
        {
            lock (_ioLock)
            {
                CloseInternal();
            }
        }

        private void CloseInternal()
        {
            if (_port != null)
            {
                try { if (_port.IsOpen) _port.Close(); } catch { }
                try { _port.Dispose(); } catch { }
                _port = null;
            }
        }

        private void EnsureOpen()
        {
            if (_disposed || _port == null || !_port.IsOpen)
                throw new IOException("Serial port " + _portName + " is closed.");
        }

        public void Dispose()
        {
            lock (_ioLock)
            {
                if (_disposed) return;
                _disposed = true;
                CloseInternal();
            }
        }
    }
}
