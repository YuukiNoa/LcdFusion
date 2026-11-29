using System;
using System.Drawing;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// Fast, allocation-friendly pixel format encoders and software brightness LUTs from BGRA32.
    /// </summary>
    internal static class PixelEncoders
    {
        public static byte[] BuildBrightnessLut(int percent)
        {
            int p = Math.Max(0, Math.Min(100, percent));
            byte[] lut = new byte[256];
            if (p >= 100)
            {
                for (int i = 0; i < 256; i++) lut[i] = (byte)i;
                return lut;
            }
            if (p <= 0) return lut;

            double scale = Math.Pow(p / 100.0, 1.0 / 2.2);
            for (int i = 0; i < 256; i++)
            {
                int v = (int)Math.Round(i * scale);
                lut[i] = (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
            }
            return lut;
        }

        public static byte[] ApplyBrightness(byte[] bgra, int percent)
        {
            if (percent >= 100 || bgra == null) return bgra;
            byte[] lut = BuildBrightnessLut(percent);
            byte[] dst = new byte[bgra.Length];
            for (int i = 0; i + 3 < bgra.Length; i += 4)
            {
                dst[i] = lut[bgra[i]];
                dst[i + 1] = lut[bgra[i + 1]];
                dst[i + 2] = lut[bgra[i + 2]];
                dst[i + 3] = bgra[i + 3];
            }
            return dst;
        }

        public static byte[] ToRgb565(byte[] bgra, int width, int height, bool bigEndian, Rectangle? region = null)
        {
            Rectangle r = region ?? new Rectangle(0, 0, width, height);
            int rw = Math.Max(0, Math.Min(r.Width, width - r.X));
            int rh = Math.Max(0, Math.Min(r.Height, height - r.Y));
            byte[] dst = new byte[rw * rh * 2];
            int di = 0;

            for (int y = r.Y; y < r.Y + rh; y++)
            {
                int rowOff = y * width * 4;
                for (int x = r.X; x < r.X + rw; x++)
                {
                    int si = rowOff + x * 4;
                    int b = bgra[si];
                    int g = bgra[si + 1];
                    int red = bgra[si + 2];
                    ushort px = (ushort)(((red & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3));
                    if (bigEndian)
                    {
                        dst[di++] = (byte)(px >> 8);
                        dst[di++] = (byte)(px & 0xFF);
                    }
                    else
                    {
                        dst[di++] = (byte)(px & 0xFF);
                        dst[di++] = (byte)(px >> 8);
                    }
                }
            }
            return dst;
        }

        public static byte[] ToBgr565Le(byte[] bgra, int width, int height)
        {
            byte[] dst = new byte[width * height * 2];
            int di = 0;
            int total = width * height * 4;
            for (int si = 0; si + 3 < total; si += 4)
            {
                int b = bgra[si];
                int g = bgra[si + 1];
                int r = bgra[si + 2];
                ushort px = (ushort)(((b & 0xF8) << 8) | ((g & 0xFC) << 3) | (r >> 3));
                dst[di++] = (byte)(px & 0xFF);
                dst[di++] = (byte)(px >> 8);
            }
            return dst;
        }

        public static byte[] ToBgr888(byte[] bgra, int width, int height, bool clamp0xFF = false, Rectangle? region = null)
        {
            Rectangle r = region ?? new Rectangle(0, 0, width, height);
            int rw = Math.Max(0, Math.Min(r.Width, width - r.X));
            int rh = Math.Max(0, Math.Min(r.Height, height - r.Y));
            byte[] dst = new byte[rw * rh * 3];
            int di = 0;

            for (int y = r.Y; y < r.Y + rh; y++)
            {
                int rowOff = y * width * 4;
                for (int x = r.X; x < r.X + rw; x++)
                {
                    int si = rowOff + x * 4;
                    byte b = bgra[si];
                    byte g = bgra[si + 1];
                    byte red = bgra[si + 2];
                    if (clamp0xFF)
                    {
                        if (b == 0xFF) b = 0xFE;
                        if (g == 0xFF) g = 0xFE;
                        if (red == 0xFF) red = 0xFE;
                    }
                    dst[di++] = b;
                    dst[di++] = g;
                    dst[di++] = red;
                }
            }
            return dst;
        }

        public static byte[] ToRgb888(byte[] bgra, int width, int height)
        {
            byte[] dst = new byte[width * height * 3];
            int di = 0;
            int total = width * height * 4;
            for (int si = 0; si + 3 < total; si += 4)
            {
                dst[di++] = bgra[si + 2];
                dst[di++] = bgra[si + 1];
                dst[di++] = bgra[si];
            }
            return dst;
        }

        /// <summary>
        /// Converts BGRA32 to R,G,B,0 layout used by NZXT Kraken standard firmware.
        /// </summary>
        public static byte[] ToRgbaZeroAlpha(byte[] bgra, int width, int height)
        {
            byte[] dst = new byte[width * height * 4];
            int total = width * height * 4;
            for (int i = 0; i + 3 < total; i += 4)
            {
                dst[i] = bgra[i + 2];
                dst[i + 1] = bgra[i + 1];
                dst[i + 2] = bgra[i];
                dst[i + 3] = 0;
            }
            return dst;
        }

        public static byte[] ExtractBgraRegion(byte[] bgra, int width, int height, Rectangle region)
        {
            int rw = Math.Max(0, Math.Min(region.Width, width - region.X));
            int rh = Math.Max(0, Math.Min(region.Height, height - region.Y));
            byte[] dst = new byte[rw * rh * 4];
            int rowBytes = rw * 4;
            for (int row = 0; row < rh; row++)
            {
                int srcOff = ((region.Y + row) * width + region.X) * 4;
                Buffer.BlockCopy(bgra, srcOff, dst, row * rowBytes, rowBytes);
            }
            return dst;
        }

        public static byte[] RotateBgra(byte[] src, int width, int height, int degrees, out int outW, out int outH)
        {
            int d = ((degrees % 360) + 360) % 360;
            if (d == 0)
            {
                outW = width;
                outH = height;
                return src;
            }

            if (d == 180)
            {
                outW = width;
                outH = height;
                byte[] dst = new byte[width * height * 4];
                for (int y = 0; y < height; y++)
                {
                    int dy = height - 1 - y;
                    for (int x = 0; x < width; x++)
                    {
                        int dx = width - 1 - x;
                        int si = (y * width + x) * 4;
                        int di = (dy * outW + dx) * 4;
                        dst[di] = src[si];
                        dst[di + 1] = src[si + 1];
                        dst[di + 2] = src[si + 2];
                        dst[di + 3] = src[si + 3];
                    }
                }
                return dst;
            }

            outW = height;
            outH = width;
            byte[] rot = new byte[outW * outH * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int dx, dy;
                    if (d == 90)
                    {
                        dx = height - 1 - y;
                        dy = x;
                    }
                    else // 270
                    {
                        dx = y;
                        dy = width - 1 - x;
                    }
                    int si = (y * width + x) * 4;
                    int di = (dy * outW + dx) * 4;
                    rot[di] = src[si];
                    rot[di + 1] = src[si + 1];
                    rot[di + 2] = src[si + 2];
                    rot[di + 3] = src[si + 3];
                }
            }
            return rot;
        }
    }
}
