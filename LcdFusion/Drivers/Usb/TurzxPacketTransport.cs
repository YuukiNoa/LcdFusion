using System;
using System.Text;
using LcdFusion.Drivers.Common;

namespace LcdFusion.Drivers.Usb
{
    /// <summary>
    /// Shared 512-byte DES-CBC command packet transport for TURZX V1.x (1CBE:00xx) and Lian Li (1CBE:A0xx) displays.
    /// Uses thread-local reusable plaintext/TX/RX buffers and cached DES transforms to eliminate per-packet heap churn.
    /// </summary>
    internal sealed class TurzxPacketTransport
    {
        public const byte EpOut = 0x01;
        public const byte EpIn = 0x81;
        public const int CommandPacketSize = 512;
        public const int ReplyReadSize = 1024; // Must read 1024B to consume 512B reply + trailing ZLP

        private static readonly byte[] DesKeyIv = Encoding.ASCII.GetBytes("slv3tuzx");
        private static readonly byte[] EmptyReply = new byte[0];

        [ThreadStatic] private static byte[] _tlsPlain;
        [ThreadStatic] private static byte[] _tlsTx;
        [ThreadStatic] private static byte[] _tlsReply;

        private static void WriteCommandHeaderInto(byte[] dst, int dstOffset, byte cmd, byte[] args, uint? msOverride)
        {
            byte[] plain = _tlsPlain ?? (_tlsPlain = new byte[504]);
            Array.Clear(plain, 0, 504);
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

            DesCrypto.EncryptCbcNoPaddingInto(plain, 0, 504, DesKeyIv, DesKeyIv, dst, dstOffset);
            dst[dstOffset + 504] = 0;
            dst[dstOffset + 505] = 0;
            dst[dstOffset + 506] = 0;
            dst[dstOffset + 507] = 0;
            dst[dstOffset + 508] = 0;
            dst[dstOffset + 509] = 0;
            dst[dstOffset + 510] = 0xA1;
            dst[dstOffset + 511] = 0x1A;
        }

        public static byte[] BuildCommandPacket(byte cmd, byte[] args = null, uint? msOverride = null)
        {
            byte[] packet = new byte[CommandPacketSize];
            WriteCommandHeaderInto(packet, 0, cmd, args, msOverride);
            return packet;
        }

        public static byte[] BuildCommandWithPayload(byte cmd, byte[] args, byte[] payload)
        {
            int payloadLen = payload != null ? payload.Length : 0;
            byte[] combined = new byte[CommandPacketSize + payloadLen];
            WriteCommandHeaderInto(combined, 0, cmd, args, null);
            if (payloadLen > 0)
                Buffer.BlockCopy(payload, 0, combined, CommandPacketSize, payloadLen);
            return combined;
        }

        public static byte[] SendCommand(IUsbBulkTransport usb, byte cmd, byte[] args = null, byte[] payload = null, int timeoutMs = 3000)
        {
            int payloadLen = payload != null ? payload.Length : 0;
            int totalLen = CommandPacketSize + payloadLen;
            byte[] tx = _tlsTx;
            if (tx == null || tx.Length < totalLen)
            {
                tx = new byte[Math.Max(totalLen, 65536)];
                _tlsTx = tx;
            }
            WriteCommandHeaderInto(tx, 0, cmd, args, null);
            if (payloadLen > 0)
                Buffer.BlockCopy(payload, 0, tx, CommandPacketSize, payloadLen);

            usb.WriteBulk(EpOut, tx, 0, totalLen, timeoutMs);

            byte[] reply = _tlsReply ?? (_tlsReply = new byte[ReplyReadSize]);
            int read = usb.ReadBulk(EpIn, reply, 0, ReplyReadSize, timeoutMs);
            if (read <= 0) return EmptyReply;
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
