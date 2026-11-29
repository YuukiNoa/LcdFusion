using System;
using System.Text;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Shared 512-byte DES-CBC command packet transport for TURZX V1.x (1CBE:00xx) and Lian Li (1CBE:A0xx) displays.
    /// Plaintext: [0]=cmd, [2..4]=1A 6D, [4..8]=ms_since_midnight_le, [8..500]=args, zero-padded to 504B,
    /// encrypted with DES-CBC (key = IV = "slv3tuzx"), followed by 6 zero bytes + trailer A1 1A at bytes 510..511.
    /// </summary>
    internal sealed class TurzxPacketTransport
    {
        public const byte EpOut = 0x01;
        public const byte EpIn = 0x81;
        public const int CommandPacketSize = 512;
        public const int ReplyReadSize = 1024; // Must read 1024B to consume 512B reply + trailing ZLP

        private static readonly byte[] DesKeyIv = Encoding.ASCII.GetBytes("slv3tuzx");

        public static byte[] BuildCommandPacket(byte cmd, byte[] args = null, uint? msOverride = null)
        {
            byte[] plain = new byte[504];
            plain[0] = cmd;
            plain[2] = 0x1A;
            plain[3] = 0x6D;

            uint ms = msOverride ?? (uint)(DateTime.Now.TimeOfDay.TotalMilliseconds);
            plain[4] = (byte)(ms & 0xFF);
            plain[5] = (byte)((ms >> 8) & 0xFF);
            plain[6] = (byte)((ms >> 16) & 0xFF);
            plain[7] = (byte)((ms >> 24) & 0xFF);

            if (args != null && args.Length > 0)
            {
                int copy = Math.Min(args.Length, 492);
                Buffer.BlockCopy(args, 0, plain, 8, copy);
            }

            byte[] encrypted = DesCrypto.EncryptCbcNoPadding(plain, DesKeyIv, DesKeyIv);
            byte[] packet = new byte[CommandPacketSize];
            Buffer.BlockCopy(encrypted, 0, packet, 0, encrypted.Length);
            packet[510] = 0xA1;
            packet[511] = 0x1A;
            return packet;
        }

        public static byte[] BuildCommandWithPayload(byte cmd, byte[] args, byte[] payload)
        {
            byte[] header = BuildCommandPacket(cmd, args);
            if (payload == null || payload.Length == 0) return header;
            byte[] combined = new byte[header.Length + payload.Length];
            Buffer.BlockCopy(header, 0, combined, 0, header.Length);
            Buffer.BlockCopy(payload, 0, combined, header.Length, payload.Length);
            return combined;
        }

        public static byte[] SendCommand(IUsbBulkTransport usb, byte cmd, byte[] args = null, byte[] payload = null, int timeoutMs = 3000)
        {
            byte[] transfer = BuildCommandWithPayload(cmd, args, payload);
            usb.WriteBulk(EpOut, transfer, 0, transfer.Length, timeoutMs);
            byte[] reply = new byte[ReplyReadSize];
            int read = usb.ReadBulk(EpIn, reply, 0, reply.Length, timeoutMs);
            if (read <= 0) return new byte[0];
            byte[] trimmed = new byte[read];
            Buffer.BlockCopy(reply, 0, trimmed, 0, read);
            return trimmed;
        }

        public static byte[] PutU32Le(uint value)
        {
            return new byte[]
            {
                (byte)(value & 0xFF),
                (byte)((value >> 8) & 0xFF),
                (byte)((value >> 16) & 0xFF),
                (byte)((value >> 24) & 0xFF)
            };
        }
    }
}
