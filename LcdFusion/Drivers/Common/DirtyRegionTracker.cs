using System;
using System.Drawing;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Tracks previous BGRA32 frame and computes minimal dirty bounding box using 64-bit RGB-masked scanning.
    /// Copies only changed rows back into _previous to avoid full-frame copies on small updates.
    /// </summary>
    internal sealed class DirtyRegionTracker
    {
        private const ulong RgbMask64 = 0x00FFFFFF00FFFFFFUL;
        private const uint RgbMask32 = 0x00FFFFFFU;

        private byte[] _previous;
        private int _width;
        private int _height;

        public void Reset()
        {
            _previous = null;
            _width = 0;
            _height = 0;
        }

        /// <summary>
        /// Returns null if unchanged, or the minimal changed Rectangle (full screen on first frame or size change).
        /// </summary>
        public unsafe Rectangle? ComputeDirtyRect(byte[] currentBgra, int width, int height)
        {
            if (currentBgra == null || width <= 0 || height <= 0) return null;
            int expected = width * height * 4;
            if (currentBgra.Length < expected) return null;

            if (_previous == null || _width != width || _height != height || _previous.Length != expected)
            {
                _previous = new byte[expected];
                Buffer.BlockCopy(currentBgra, 0, _previous, 0, expected);
                _width = width;
                _height = height;
                return new Rectangle(0, 0, width, height);
            }

            int minX = width, minY = height, maxX = -1, maxY = -1;
            int rowBytes = width * 4;

            fixed (byte* pCurBase = currentBgra)
            fixed (byte* pPrevBase = _previous)
            {
                // 1) Scan top-down to find minY.
                for (int y = 0; y < height; y++)
                {
                    if (RowDiffers((uint*)(pCurBase + y * rowBytes), (uint*)(pPrevBase + y * rowBytes), width))
                    {
                        minY = y;
                        break;
                    }
                }
                if (minY == height) return null;

                // 2) Scan bottom-up to find maxY.
                for (int y = height - 1; y >= minY; y--)
                {
                    if (RowDiffers((uint*)(pCurBase + y * rowBytes), (uint*)(pPrevBase + y * rowBytes), width))
                    {
                        maxY = y;
                        break;
                    }
                }

                // 3) Within [minY..maxY], shrink minX and maxX inward.
                for (int y = minY; y <= maxY; y++)
                {
                    uint* cRow = (uint*)(pCurBase + y * rowBytes);
                    uint* pRow = (uint*)(pPrevBase + y * rowBytes);

                    for (int x = 0; x < minX; x++)
                    {
                        if (((cRow[x] ^ pRow[x]) & RgbMask32) != 0)
                        {
                            minX = x;
                            break;
                        }
                    }

                    for (int x = width - 1; x > maxX; x--)
                    {
                        if (((cRow[x] ^ pRow[x]) & RgbMask32) != 0)
                        {
                            maxX = x;
                            break;
                        }
                    }

                    if (minX == 0 && maxX == width - 1)
                        break;
                }
            }

            if (maxX < minX || maxY < minY)
                return null;

            // Only update changed rows in _previous.
            int copyStart = minY * rowBytes;
            int copyLen = (maxY - minY + 1) * rowBytes;
            Buffer.BlockCopy(currentBgra, copyStart, _previous, copyStart, copyLen);
            return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }

        private static unsafe bool RowDiffers(uint* a, uint* b, int width)
        {
            int pairs = width >> 1;
            ulong* a64 = (ulong*)a;
            ulong* b64 = (ulong*)b;
            for (int i = 0; i < pairs; i++)
            {
                if (((a64[i] ^ b64[i]) & RgbMask64) != 0)
                    return true;
            }
            if ((width & 1) != 0)
            {
                if (((a[width - 1] ^ b[width - 1]) & RgbMask32) != 0)
                    return true;
            }
            return false;
        }
    }
}
