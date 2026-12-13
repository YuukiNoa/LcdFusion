using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// JPEG (with byte-cap quality step-down & cached EncoderParameters) and RGBA PNG encoders built on in-box GDI+.
    /// Uses zero-copy pinned Bitmap wrapping for BGRA buffers and caches transparent PNG clear layers.
    /// </summary>
    internal static class ImageEncoders
    {
        private static readonly ImageCodecInfo JpegCodec = FindCodec(ImageFormat.Jpeg);
        private static readonly int[] DefaultQualityLadder = { 90, 80, 65, 50, 35, 25 };
        private static readonly EncoderParameters[] QualityParams = BuildQualityParams();
        private static readonly ConcurrentDictionary<long, byte[]> TransparentPngCache = new ConcurrentDictionary<long, byte[]>();

        [ThreadStatic]
        private static MemoryStream _scratchStream;

        private static EncoderParameters[] BuildQualityParams()
        {
            var arr = new EncoderParameters[101];
            for (int q = 0; q <= 100; q++)
            {
                var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)q);
                arr[q] = ep;
            }
            return arr;
        }

        private static ImageCodecInfo FindCodec(ImageFormat format)
        {
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == format.Guid) return c;
            return null;
        }

        private static MemoryStream GetScratchStream()
        {
            MemoryStream ms = _scratchStream;
            if (ms == null)
            {
                ms = new MemoryStream(65536);
                _scratchStream = ms;
            }
            ms.SetLength(0);
            ms.Position = 0;
            return ms;
        }

        public static Bitmap BitmapFromBgra(byte[] bgra, int width, int height)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = width * 4;
                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(bgra, 0, data.Scan0, rowBytes * height);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(bgra, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        public static byte[] EncodeJpeg(byte[] bgra, int width, int height, int maxBytes = 0, int startQuality = 90)
        {
            int usedQ;
            return EncodeJpegAdaptive(bgra, width, height, maxBytes, startQuality, out usedQ);
        }

        public static byte[] EncodeJpegAdaptive(byte[] bgra, int width, int height, int maxBytes, int startQuality, out int usedQuality)
        {
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
                throw new ArgumentException("Invalid BGRA buffer for JPEG encoding.");

            // Zero-copy pin: avoids allocating a brand-new multi-MB GDI+ Bitmap + LockBits + Marshal.Copy per frame.
            GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                using (var bmp = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject()))
                {
                    return EncodeJpegAdaptive(bmp, maxBytes, startQuality, out usedQuality);
                }
            }
            finally
            {
                pin.Free();
            }
        }

        public static byte[] EncodeJpeg(Bitmap bmp, int maxBytes = 0, int startQuality = 90)
        {
            int usedQ;
            return EncodeJpegAdaptive(bmp, maxBytes, startQuality, out usedQ);
        }

        public static byte[] EncodeJpegAdaptive(Bitmap bmp, int maxBytes, int startQuality, out int usedQuality)
        {
            if (JpegCodec == null)
                throw new InvalidOperationException("GDI+ JPEG encoder not available.");

            int clampedStart = Math.Max(10, Math.Min(100, startQuality));
            usedQuality = clampedStart;
            int[] ladder = maxBytes > 0 ? BuildLadder(clampedStart) : null;
            MemoryStream ms = GetScratchStream();

            if (ladder == null)
            {
                bmp.Save(ms, JpegCodec, QualityParams[clampedStart]);
                return CopyStreamToNewArray(ms);
            }

            byte[] last = null;
            for (int i = 0; i < ladder.Length; i++)
            {
                int q = ladder[i];
                ms.SetLength(0);
                ms.Position = 0;
                bmp.Save(ms, JpegCodec, QualityParams[q]);
                usedQuality = q;
                if (ms.Length <= maxBytes || i == ladder.Length - 1)
                    return CopyStreamToNewArray(ms);
                last = null;
            }
            return last ?? CopyStreamToNewArray(ms);
        }

        private static byte[] CopyStreamToNewArray(MemoryStream ms)
        {
            int len = (int)ms.Length;
            byte[] result = new byte[len];
            Buffer.BlockCopy(ms.GetBuffer(), 0, result, 0, len);
            return result;
        }

        public static byte[] EncodeRgbaPng(byte[] bgra, int width, int height)
        {
            GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                using (var bmp = new Bitmap(width, height, width * 4, PixelFormat.Format32bppArgb, pin.AddrOfPinnedObject()))
                {
                    MemoryStream ms = GetScratchStream();
                    bmp.Save(ms, ImageFormat.Png);
                    return CopyStreamToNewArray(ms);
                }
            }
            finally
            {
                pin.Free();
            }
        }

        /// <summary>
        /// Creates (and caches) a fully transparent RGBA (Color Type 6) PNG to clear overlays on TURZX/Lian Li panels.
        /// </summary>
        public static byte[] CreateTransparentRgbaPng(int width, int height)
        {
            int w = Math.Max(1, width);
            int h = Math.Max(1, height);
            long key = ((long)w << 32) | (uint)h;
            return TransparentPngCache.GetOrAdd(key, delegate
            {
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            });
        }

        internal static int[] BuildLadder(int startQuality)
        {
            int q = Math.Max(20, Math.Min(95, startQuality));
            if (q == 90) return DefaultQualityLadder;

            // Strictly monotonically decreasing ladder down to 20.
            var steps = new System.Collections.Generic.List<int>(6) { q };
            int[] offsets = { 12, 25, 40, 55 };
            for (int i = 0; i < offsets.Length; i++)
            {
                int next = q - offsets[i];
                if (next < 20) break;
                if (next < steps[steps.Count - 1]) steps.Add(next);
            }
            if (steps[steps.Count - 1] > 20) steps.Add(20);
            return steps.ToArray();
        }
    }
}
