using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace LcdFusion.Drivers.Common
{
    /// <summary>
    /// JPEG (with byte-cap quality step-down) and RGBA PNG encoders built on in-box GDI+.
    /// </summary>
    internal static class ImageEncoders
    {
        private static readonly ImageCodecInfo JpegCodec = FindCodec(ImageFormat.Jpeg);
        private static readonly int[] DefaultQualityLadder = { 90, 80, 65, 50, 35, 25 };

        private static ImageCodecInfo FindCodec(ImageFormat format)
        {
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == format.Guid) return c;
            return null;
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
            using (Bitmap bmp = BitmapFromBgra(bgra, width, height))
            {
                return EncodeJpeg(bmp, maxBytes, startQuality);
            }
        }

        public static byte[] EncodeJpeg(Bitmap bmp, int maxBytes = 0, int startQuality = 90)
        {
            if (JpegCodec == null)
                throw new InvalidOperationException("GDI+ JPEG encoder not available.");

            int[] ladder = maxBytes > 0 ? BuildLadder(startQuality) : new[] { Math.Max(10, Math.Min(100, startQuality)) };
            byte[] last = null;

            for (int i = 0; i < ladder.Length; i++)
            {
                using (var ep = new EncoderParameters(1))
                using (var ms = new MemoryStream())
                {
                    ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)ladder[i]);
                    bmp.Save(ms, JpegCodec, ep);
                    last = ms.ToArray();
                    if (maxBytes <= 0 || last.Length <= maxBytes)
                        return last;
                }
            }
            return last;
        }

        public static byte[] EncodeRgbaPng(byte[] bgra, int width, int height)
        {
            using (Bitmap bmp = BitmapFromBgra(bgra, width, height))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Creates a fully transparent RGBA (Color Type 6) PNG of the requested dimensions to clear overlays on TURZX/Lian Li panels.
        /// </summary>
        public static byte[] CreateTransparentRgbaPng(int width, int height)
        {
            using (var bmp = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static int[] BuildLadder(int startQuality)
        {
            int q = Math.Max(25, Math.Min(95, startQuality));
            if (q == 90) return DefaultQualityLadder;
            return new[] { q, Math.Max(25, q - 12), Math.Max(25, q - 25), Math.Max(25, q - 40), 30, 20 };
        }
    }
}
