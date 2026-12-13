using System;
using System.Drawing;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// High-throughput, low-allocation pixel format encoders and cached software brightness LUTs from BGRA32.
    /// Uses unsafe pointer loops and precomputed gamma tables to avoid per-frame LOH allocations and bounds checks.
    /// </summary>
    internal static class PixelEncoders
    {
        private static readonly byte[][] BrightnessLuts = BuildAllBrightnessLuts();

        private static byte[][] BuildAllBrightnessLuts()
        {
            var table = new byte[101][];
            for (int p = 0; p <= 100; p++)
            {
                byte[] lut = new byte[256];
                if (p >= 100)
                {
                    for (int i = 0; i < 256; i++) lut[i] = (byte)i;
                }
                else if (p > 0)
                {
                    double scale = Math.Pow(p / 100.0, 1.0 / 2.2);
                    for (int i = 0; i < 256; i++)
                    {
                        int v = (int)Math.Round(i * scale);
                        lut[i] = (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
                    }
                }
                table[p] = lut;
            }
            return table;
        }

        public static byte[] BuildBrightnessLut(int percent)
        {
            int p = Math.Max(0, Math.Min(100, percent));
            return BrightnessLuts[p];
        }

        public static byte[] ApplyBrightness(byte[] bgra, int percent)
        {
            if (percent >= 100 || bgra == null) return bgra;
            byte[] dst = new byte[bgra.Length];
            ApplyBrightnessInto(bgra, dst, bgra.Length, percent);
            return dst;
        }

        public static unsafe void ApplyBrightnessInto(byte[] bgra, byte[] dst, int byteCount, int percent)
        {
            if (bgra == null || dst == null || byteCount <= 0) return;
            if (percent >= 100)
            {
                if (!ReferenceEquals(bgra, dst))
                    Buffer.BlockCopy(bgra, 0, dst, 0, byteCount);
                return;
            }
            byte[] lut = BuildBrightnessLut(percent);
            int pixels = Math.Min(byteCount, Math.Min(bgra.Length, dst.Length)) >> 2;
            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = dst)
            fixed (byte* pLut = lut)
            {
                byte* s = pSrc;
                byte* d = pDst;
                for (int i = 0; i < pixels; i++)
                {
                    d[0] = pLut[s[0]];
                    d[1] = pLut[s[1]];
                    d[2] = pLut[s[2]];
                    d[3] = s[3];
                    s += 4;
                    d += 4;
                }
            }
        }

        private static void ClampRegion(int width, int height, Rectangle? region, out int rx, out int ry, out int rw, out int rh)
        {
            if (!region.HasValue)
            {
                rx = 0; ry = 0; rw = Math.Max(0, width); rh = Math.Max(0, height);
                return;
            }
            Rectangle r = region.Value;
            rx = Math.Max(0, Math.Min(width, r.X));
            ry = Math.Max(0, Math.Min(height, r.Y));
            int x2 = Math.Max(rx, Math.Min(width, r.X + r.Width));
            int y2 = Math.Max(ry, Math.Min(height, r.Y + r.Height));
            rw = x2 - rx;
            rh = y2 - ry;
        }

        public static byte[] ToRgb565(byte[] bgra, int width, int height, bool bigEndian, Rectangle? region = null)
        {
            int rx, ry, rw, rh;
            ClampRegion(width, height, region, out rx, out ry, out rw, out rh);
            byte[] dst = new byte[rw * rh * 2];
            ToRgb565Into(bgra, width, height, bigEndian, dst, 0, region);
            return dst;
        }

        public static unsafe int ToRgb565Into(byte[] bgra, int width, int height, bool bigEndian, byte[] dst, int dstOffset, Rectangle? region = null, int brightnessPercent = 100)
        {
            if (bgra == null || dst == null || width <= 0 || height <= 0) return 0;
            int rx, ry, rw, rh;
            ClampRegion(width, height, region, out rx, out ry, out rw, out rh);
            if (rw <= 0 || rh <= 0) return 0;
            int neededBytes = rw * rh * 2;
            if (bgra.Length < width * height * 4 || dstOffset < 0 || dst.Length - dstOffset < neededBytes)
                throw new ArgumentException("Buffer too small for RGB565 conversion.");

            byte[] lut = brightnessPercent < 100 ? BuildBrightnessLut(brightnessPercent) : null;
            int srcRowStride = width * 4;

            fixed (byte* pSrcBase = bgra)
            fixed (byte* pDstBase = dst)
            fixed (byte* pLut = lut)
            {
                byte* d = pDstBase + dstOffset;
                if (lut == null)
                {
                    if (bigEndian)
                    {
                        for (int y = ry; y < ry + rh; y++)
                        {
                            byte* s = pSrcBase + y * srcRowStride + rx * 4;
                            for (int x = 0; x < rw; x++)
                            {
                                uint px = (uint)(((s[2] & 0xF8) << 8) | ((s[1] & 0xFC) << 3) | (s[0] >> 3));
                                d[0] = (byte)(px >> 8);
                                d[1] = (byte)px;
                                s += 4;
                                d += 2;
                            }
                        }
                    }
                    else
                    {
                        for (int y = ry; y < ry + rh; y++)
                        {
                            byte* s = pSrcBase + y * srcRowStride + rx * 4;
                            for (int x = 0; x < rw; x++)
                            {
                                uint px = (uint)(((s[2] & 0xF8) << 8) | ((s[1] & 0xFC) << 3) | (s[0] >> 3));
                                d[0] = (byte)px;
                                d[1] = (byte)(px >> 8);
                                s += 4;
                                d += 2;
                            }
                        }
                    }
                }
                else
                {
                    if (bigEndian)
                    {
                        for (int y = ry; y < ry + rh; y++)
                        {
                            byte* s = pSrcBase + y * srcRowStride + rx * 4;
                            for (int x = 0; x < rw; x++)
                            {
                                uint px = (uint)(((pLut[s[2]] & 0xF8) << 8) | ((pLut[s[1]] & 0xFC) << 3) | (pLut[s[0]] >> 3));
                                d[0] = (byte)(px >> 8);
                                d[1] = (byte)px;
                                s += 4;
                                d += 2;
                            }
                        }
                    }
                    else
                    {
                        for (int y = ry; y < ry + rh; y++)
                        {
                            byte* s = pSrcBase + y * srcRowStride + rx * 4;
                            for (int x = 0; x < rw; x++)
                            {
                                uint px = (uint)(((pLut[s[2]] & 0xF8) << 8) | ((pLut[s[1]] & 0xFC) << 3) | (pLut[s[0]] >> 3));
                                d[0] = (byte)px;
                                d[1] = (byte)(px >> 8);
                                s += 4;
                                d += 2;
                            }
                        }
                    }
                }
            }
            return neededBytes;
        }

        public static unsafe byte[] ToBgr565Le(byte[] bgra, int width, int height)
        {
            int count = Math.Max(0, width * height);
            byte[] dst = new byte[count * 2];
            if (count == 0 || bgra == null || bgra.Length < count * 4) return dst;

            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = dst)
            {
                byte* s = pSrc;
                byte* d = pDst;
                for (int i = 0; i < count; i++)
                {
                    uint px = (uint)(((s[0] & 0xF8) << 8) | ((s[1] & 0xFC) << 3) | (s[2] >> 3));
                    d[0] = (byte)px;
                    d[1] = (byte)(px >> 8);
                    s += 4;
                    d += 2;
                }
            }
            return dst;
        }

        public static byte[] ToBgr888(byte[] bgra, int width, int height, bool clamp0xFF = false, Rectangle? region = null)
        {
            int rx, ry, rw, rh;
            ClampRegion(width, height, region, out rx, out ry, out rw, out rh);
            byte[] dst = new byte[rw * rh * 3];
            ToBgr888Into(bgra, width, height, clamp0xFF, dst, 0, region);
            return dst;
        }

        public static unsafe int ToBgr888Into(byte[] bgra, int width, int height, bool clamp0xFF, byte[] dst, int dstOffset, Rectangle? region = null)
        {
            if (bgra == null || dst == null || width <= 0 || height <= 0) return 0;
            int rx, ry, rw, rh;
            ClampRegion(width, height, region, out rx, out ry, out rw, out rh);
            if (rw <= 0 || rh <= 0) return 0;
            int needed = rw * rh * 3;
            if (bgra.Length < width * height * 4 || dstOffset < 0 || dst.Length - dstOffset < needed)
                throw new ArgumentException("Buffer too small for BGR888 conversion.");

            int srcRowStride = width * 4;
            fixed (byte* pSrcBase = bgra)
            fixed (byte* pDstBase = dst)
            {
                byte* d = pDstBase + dstOffset;
                if (clamp0xFF)
                {
                    for (int y = ry; y < ry + rh; y++)
                    {
                        byte* s = pSrcBase + y * srcRowStride + rx * 4;
                        for (int x = 0; x < rw; x++)
                        {
                            byte b = s[0]; if (b == 0xFF) b = 0xFE;
                            byte g = s[1]; if (g == 0xFF) g = 0xFE;
                            byte r = s[2]; if (r == 0xFF) r = 0xFE;
                            d[0] = b; d[1] = g; d[2] = r;
                            s += 4; d += 3;
                        }
                    }
                }
                else
                {
                    for (int y = ry; y < ry + rh; y++)
                    {
                        byte* s = pSrcBase + y * srcRowStride + rx * 4;
                        for (int x = 0; x < rw; x++)
                        {
                            d[0] = s[0]; d[1] = s[1]; d[2] = s[2];
                            s += 4; d += 3;
                        }
                    }
                }
            }
            return needed;
        }

        public static unsafe byte[] ToRgb888(byte[] bgra, int width, int height)
        {
            int count = Math.Max(0, width * height);
            byte[] dst = new byte[count * 3];
            if (count == 0 || bgra == null || bgra.Length < count * 4) return dst;

            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = dst)
            {
                byte* s = pSrc;
                byte* d = pDst;
                for (int i = 0; i < count; i++)
                {
                    d[0] = s[2];
                    d[1] = s[1];
                    d[2] = s[0];
                    s += 4;
                    d += 3;
                }
            }
            return dst;
        }

        /// <summary>
        /// Converts BGRA32 to R,G,B,0 layout used by NZXT Kraken standard firmware.
        /// </summary>
        public static unsafe byte[] ToRgbaZeroAlpha(byte[] bgra, int width, int height)
        {
            int count = Math.Max(0, width * height);
            byte[] dst = new byte[count * 4];
            if (count == 0 || bgra == null || bgra.Length < count * 4) return dst;

            fixed (byte* pSrc = bgra)
            fixed (byte* pDst = dst)
            {
                byte* s = pSrc;
                byte* d = pDst;
                for (int i = 0; i < count; i++)
                {
                    d[0] = s[2];
                    d[1] = s[1];
                    d[2] = s[0];
                    d[3] = 0;
                    s += 4;
                    d += 4;
                }
            }
            return dst;
        }

        public static byte[] ExtractBgraRegion(byte[] bgra, int width, int height, Rectangle region)
        {
            int rx, ry, rw, rh;
            ClampRegion(width, height, region, out rx, out ry, out rw, out rh);
            byte[] dst = new byte[rw * rh * 4];
            int rowBytes = rw * 4;
            for (int row = 0; row < rh; row++)
            {
                int srcOff = ((ry + row) * width + rx) * 4;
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
            outW = d == 180 ? width : height;
            outH = d == 180 ? height : width;
            byte[] dst = new byte[outW * outH * 4];
            RotateBgraInto(src, width, height, d, dst);
            return dst;
        }

        public static unsafe void RotateBgraInto(byte[] src, int width, int height, int degrees, byte[] dst)
        {
            int d = ((degrees % 360) + 360) % 360;
            if (src == null || dst == null || width <= 0 || height <= 0) return;
            int total = width * height;
            if (src.Length < total * 4 || dst.Length < total * 4) return;

            fixed (byte* pSrcB = src)
            fixed (byte* pDstB = dst)
            {
                uint* pSrc = (uint*)pSrcB;
                uint* pDst = (uint*)pDstB;

                if (d == 0)
                {
                    if (!ReferenceEquals(src, dst))
                        Buffer.BlockCopy(src, 0, dst, 0, total * 4);
                    return;
                }

                if (d == 180)
                {
                    for (int i = 0; i < total; i++)
                        pDst[total - 1 - i] = pSrc[i];
                    return;
                }

                // 16x16 cache-tiled 90° / 270° rotation eliminates L1/L2 column-stride thrashing.
                const int Tile = 16;
                int outW = height;
                if (d == 90)
                {
                    for (int by = 0; by < height; by += Tile)
                    {
                        int yEnd = Math.Min(by + Tile, height);
                        for (int bx = 0; bx < width; bx += Tile)
                        {
                            int xEnd = Math.Min(bx + Tile, width);
                            for (int y = by; y < yEnd; y++)
                            {
                                uint* sRow = pSrc + y * width;
                                int dx = height - 1 - y;
                                for (int x = bx; x < xEnd; x++)
                                    pDst[x * outW + dx] = sRow[x];
                            }
                        }
                    }
                }
                else // 270
                {
                    for (int by = 0; by < height; by += Tile)
                    {
                        int yEnd = Math.Min(by + Tile, height);
                        for (int bx = 0; bx < width; bx += Tile)
                        {
                            int xEnd = Math.Min(bx + Tile, width);
                            for (int y = by; y < yEnd; y++)
                            {
                                uint* sRow = pSrc + y * width;
                                for (int x = bx; x < xEnd; x++)
                                    pDst[(width - 1 - x) * outW + y] = sRow[x];
                            }
                        }
                    }
                }
            }
        }
    }
}
