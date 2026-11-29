using System;
using System.Drawing;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Tracks previous BGRA32 frame and computes minimal dirty bounding box for partial-update serial panels.
    /// </summary>
    internal sealed class DirtyRegionTracker
    {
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
        public Rectangle? ComputeDirtyRect(byte[] currentBgra, int width, int height)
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
            for (int y = 0; y < height; y++)
            {
                int rowOff = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    int i = rowOff + x * 4;
                    if (currentBgra[i] != _previous[i] ||
                        currentBgra[i + 1] != _previous[i + 1] ||
                        currentBgra[i + 2] != _previous[i + 2])
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX < minX || maxY < minY)
                return null;

            Buffer.BlockCopy(currentBgra, 0, _previous, 0, expected);
            return new Rectangle(minX, minY, maxX - minX + 1, maxY - minY + 1);
        }
    }
}
