using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Drawing.Color;
using FontStyle = System.Drawing.FontStyle;
using LinearGradientBrush = System.Drawing.Drawing2D.LinearGradientBrush;
using Pen = System.Drawing.Pen;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace LcdFusion
{
    internal sealed class DashboardPresetInfo
    {
        public string Id;
        public string NameKey;
        public string DefaultAccentHex;

        public string DisplayName
        {
            get { return Loc.T(NameKey); }
        }
    }

    // Renders 12 built-in adaptive hardware telemetry dashboards (pure GDI+, zero external deps).
    // Automatically adapts layout to square, circular-masked, tall portrait, and ultra-wide strip panels.
    internal static partial class DashboardRenderer
    {
        public const string DefaultId = "glacier-ring";
        public const string MinimalTypoId = "minimal-typo";
        public const string CyberHudId = "cyber-hud";
        public const string ZenClockId = "zen-clock";
        public const string AnalogChronoId = "analog-chrono";
        public const string RetroTerminalId = "retro-terminal";
        public const string AuroraWaveId = "aurora-wave";
        public const string VaporGridId = "vapor-grid";
        public const string TachometerId = "tachometer";
        public const string MatrixGridId = "matrix-grid";
        public const string ThermalBarsId = "thermal-bars";
        public const string PixelArcadeId = "pixel-arcade";

        public static bool IsAnimated(string dashboardId)
        {
            return false;
        }

        public static bool NeedsSecondTick(string dashboardId)
        {
            string id = NormalizeId(dashboardId);
            return id == AnalogChronoId || id == RetroTerminalId || id == AuroraWaveId;
        }

        public static readonly DashboardPresetInfo[] Presets =
        {
            new DashboardPresetInfo { Id = DefaultId,       NameKey = "dash.glacierRing",   DefaultAccentHex = "#5E8BFF" },
            new DashboardPresetInfo { Id = MinimalTypoId,   NameKey = "dash.minimalTypo",   DefaultAccentHex = "#34D399" },
            new DashboardPresetInfo { Id = CyberHudId,      NameKey = "dash.cyberHud",      DefaultAccentHex = "#38BDF8" },
            new DashboardPresetInfo { Id = ZenClockId,      NameKey = "dash.zenClock",      DefaultAccentHex = "#E2E8F0" },
            new DashboardPresetInfo { Id = AnalogChronoId,  NameKey = "dash.analogChrono",  DefaultAccentHex = "#F59E0B" },
            new DashboardPresetInfo { Id = RetroTerminalId, NameKey = "dash.retroTerminal", DefaultAccentHex = "#22C55E" },
            new DashboardPresetInfo { Id = AuroraWaveId,    NameKey = "dash.auroraWave",    DefaultAccentHex = "#A855F7" },
            new DashboardPresetInfo { Id = VaporGridId,     NameKey = "dash.vaporGrid",     DefaultAccentHex = "#EC4899" },
            new DashboardPresetInfo { Id = TachometerId,    NameKey = "dash.tachometer",    DefaultAccentHex = "#EF4444" },
            new DashboardPresetInfo { Id = MatrixGridId,    NameKey = "dash.matrixGrid",    DefaultAccentHex = "#06B6D4" },
            new DashboardPresetInfo { Id = ThermalBarsId,   NameKey = "dash.thermalBars",   DefaultAccentHex = "#F97316" },
            new DashboardPresetInfo { Id = PixelArcadeId,   NameKey = "dash.pixelArcade",   DefaultAccentHex = "#FACC15" }
        };

        private static readonly Color CanvasBgTop = Color.FromArgb(9, 12, 20);
        private static readonly Color CanvasBgBot = Color.FromArgb(15, 20, 34);
        private static readonly Color TextPrimary = Color.FromArgb(242, 246, 252);
        private static readonly Color TextMuted = Color.FromArgb(136, 150, 174);
        private static readonly Color TrackDark = Color.FromArgb(46, 255, 255, 255);
        private static readonly double[] FallbackCoreLoads = { 18, 32, 26, 44, 30, 22, 38, 25 };

        private static readonly SensorReading MockThumbnailSensors = new SensorReading
        {
            Available = true,
            HasCpuTemp = true, CpuTempC = 42,
            HasCpuLoad = true, CpuLoad = 28,
            HasCpuClock = true, CpuClockMhz = 4850,
            HasCpuPower = true, CpuPowerW = 54,
            HasGpuTemp = true, GpuTempC = 51,
            HasGpuLoad = true, GpuLoad = 44,
            HasGpuClock = true, GpuClockMhz = 2420,
            HasGpuPower = true, GpuPowerW = 148,
            HasGpuVram = true, GpuVramUsedMb = 5400, GpuVramTotalMb = 12288,
            HasRamLoad = true, RamLoad = 46, RamUsedGb = 14.7, RamTotalGb = 32.0,
            CpuCoreLoads = new double[] { 22, 48, 35, 68, 41, 29, 55, 33 }
        };

        // Thread-local GDI+ resource cache (GDI+ Font/StringFormat/Brush/Pen are not thread-safe).
        private sealed class GdiCache
        {
            public readonly Dictionary<long, Font> Fonts = new Dictionary<long, Font>(64);
            public readonly Dictionary<int, SolidBrush> Brushes = new Dictionary<int, SolidBrush>(64);
            public readonly Dictionary<int, TextureBrush> ScanlineBrushes = new Dictionary<int, TextureBrush>(8);
            public readonly Dictionary<int, TextureBrush> DotGridBrushes = new Dictionary<int, TextureBrush>(8);
            public readonly StringFormat FmtCenter = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            public readonly StringFormat FmtNear = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
            public readonly StringFormat FmtFar = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            public readonly Pen DividerPen = new Pen(Color.FromArgb(32, 255, 255, 255), 1f);
            public readonly Pen BaseLinePen = new Pen(Color.FromArgb(45, 255, 255, 255), 1f);

            public Font GetFont(bool mono, float px, FontStyle style)
            {
                int qPx = (int)Math.Round(Math.Max(7f, px) * 2f); // 0.5px quantization
                long key = ((long)(mono ? 1 : 0) << 40) | ((long)((int)style & 0xF) << 32) | (uint)qPx;
                Font f;
                if (!Fonts.TryGetValue(key, out f))
                {
                    if (Fonts.Count >= 128)
                    {
                        foreach (Font old in Fonts.Values) old.Dispose();
                        Fonts.Clear();
                    }
                    f = new Font(mono ? "Consolas" : "Segoe UI", qPx * 0.5f, style, GraphicsUnit.Pixel);
                    Fonts[key] = f;
                }
                return f;
            }

            public SolidBrush GetBrush(Color color)
            {
                int argb = color.ToArgb();
                SolidBrush br;
                if (!Brushes.TryGetValue(argb, out br))
                {
                    if (Brushes.Count >= 128)
                    {
                        foreach (SolidBrush old in Brushes.Values) old.Dispose();
                        Brushes.Clear();
                    }
                    br = new SolidBrush(color);
                    Brushes[argb] = br;
                }
                return br;
            }

            public TextureBrush GetScanlineBrush(int step)
            {
                TextureBrush tb;
                if (!ScanlineBrushes.TryGetValue(step, out tb))
                {
                    using (var tile = new Bitmap(1, step, PixelFormat.Format32bppPArgb))
                    {
                        tile.SetPixel(0, 0, Color.FromArgb(26, 0, 0, 0));
                        tb = new TextureBrush(tile, WrapMode.Tile);
                    }
                    ScanlineBrushes[step] = tb;
                }
                return tb;
            }

            public TextureBrush GetDotGridBrush(int step)
            {
                TextureBrush tb;
                if (!DotGridBrushes.TryGetValue(step, out tb))
                {
                    using (var tile = new Bitmap(step, step, PixelFormat.Format32bppPArgb))
                    using (var tg = Graphics.FromImage(tile))
                    using (var br = new SolidBrush(Color.FromArgb(20, 255, 255, 255)))
                    {
                        int off = step / 2;
                        tg.FillRectangle(br, off, off, 2, 2);
                        tb = new TextureBrush(tile, WrapMode.Tile);
                    }
                    DotGridBrushes[step] = tb;
                }
                return tb;
            }
        }

        [ThreadStatic]
        private static GdiCache _gdiCache;

        private static GdiCache Cache
        {
            get { return _gdiCache ?? (_gdiCache = new GdiCache()); }
        }

        public static string NormalizeId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return DefaultId;
            string trimmed = id.Trim();
            for (int i = 0; i < Presets.Length; i++)
                if (string.Equals(Presets[i].Id, trimmed, StringComparison.OrdinalIgnoreCase))
                    return Presets[i].Id;
            return DefaultId;
        }

        public static List<DashboardPresetInfo> GetAllPresets()
        {
            return new List<DashboardPresetInfo>(Presets);
        }

        private static bool HasOpaqueFullBackdrop(string id)
        {
            return id == RetroTerminalId || id == AuroraWaveId || id == VaporGridId || id == PixelArcadeId;
        }

        public static void Render(Graphics g, string dashboardId, SensorReading sensors, Color accent, int w, int h, bool roundMask)
        {
            if (g == null || w <= 0 || h <= 0) return;
            if (accent.A == 0) accent = Color.FromArgb(94, 139, 255);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            string id = NormalizeId(dashboardId);
            if (!HasOpaqueFullBackdrop(id))
            {
                // Deep dark radial-accented backdrop (skipped for presets that paint 100% opaque backdrops)
                using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), CanvasBgTop, CanvasBgBot, 135f))
                    g.FillRectangle(bg, 0, 0, w, h);

                DrawSubtleGlow(g, accent, w, h);
            }

            RectangleF safe = ComputeSafeRect(w, h, roundMask);
            DateTime now = DateTime.Now;

            switch (id)
            {
                case MinimalTypoId:
                    DrawMinimalTypo(g, sensors, accent, safe, roundMask, now);
                    break;
                case CyberHudId:
                    DrawCyberHud(g, sensors, accent, safe, roundMask);
                    break;
                case ZenClockId:
                    DrawZenClock(g, sensors, accent, safe, roundMask, now);
                    break;
                case AnalogChronoId:
                    DrawAnalogChrono(g, sensors, accent, safe, roundMask, now);
                    break;
                case RetroTerminalId:
                    DrawRetroTerminal(g, sensors, accent, safe, w, h, roundMask, now);
                    break;
                case AuroraWaveId:
                    DrawAuroraWave(g, sensors, accent, safe, w, h, roundMask, now);
                    break;
                case VaporGridId:
                    DrawVaporGrid(g, sensors, accent, safe, w, h, roundMask, now);
                    break;
                case TachometerId:
                    DrawTachometer(g, sensors, accent, safe, roundMask, now);
                    break;
                case MatrixGridId:
                    DrawMatrixGrid(g, sensors, accent, safe, roundMask, now);
                    break;
                case ThermalBarsId:
                    DrawThermalBars(g, sensors, accent, safe, roundMask, now);
                    break;
                case PixelArcadeId:
                    DrawPixelArcade(g, sensors, accent, safe, w, h, roundMask, now);
                    break;
                default:
                    DrawGlacierRing(g, sensors, accent, safe, roundMask, now);
                    break;
            }
        }

        public static BitmapSource RenderThumbnail(string dashboardId, Color accent, int w = 160, int h = 96)
        {
            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    Render(g, dashboardId, MockThumbnailSensors, accent, w, h, false);
                }

                var rect = new Rectangle(0, 0, w, h);
                BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int byteCount = Math.Abs(data.Stride) * h;
                    byte[] pixels = new byte[byteCount];
                    Marshal.Copy(data.Scan0, pixels, 0, byteCount);
                    BitmapSource src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, Math.Abs(data.Stride));
                    src.Freeze();
                    return src;
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
        }

        private static void DrawSubtleGlow(Graphics g, Color accent, int w, int h)
        {
            int diam = (int)(Math.Max(w, h) * 1.15f);
            float cx = w * 0.5f;
            float cy = h * 0.25f;
            var rect = new RectangleF(cx - diam * 0.5f, cy - diam * 0.5f, diam, diam);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(rect);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterColor = Color.FromArgb(42, accent.R, accent.G, accent.B);
                    pgb.SurroundColors = new[] { Color.FromArgb(0, accent.R, accent.G, accent.B) };
                    g.FillEllipse(pgb, rect);
                }
            }
        }

        private static RectangleF ComputeSafeRect(int w, int h, bool roundMask)
        {
            if (roundMask)
            {
                float d = Math.Min(w, h);
                // Inscribed safe square strictly inside circle (0.68 < 1/sqrt(2) ~= 0.7071)
                float side = d * 0.68f;
                return new RectangleF((w - side) * 0.5f, (h - side) * 0.5f, side, side);
            }
            float padX = Math.Max(8f, w * 0.07f);
            float padY = Math.Max(8f, h * 0.08f);
            return new RectangleF(padX, padY, Math.Max(16f, w - padX * 2f), Math.Max(16f, h - padY * 2f));
        }

        // ---- 1. Glacier Dual Ring ---------------------------------------------------

        private static void DrawGlacierRing(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float aspect = r.Width / Math.Max(1f, r.Height);
            double cpuTemp = s != null && s.HasCpuTemp ? s.CpuTempC : 0;
            double gpuTemp = s != null && s.HasGpuTemp ? s.GpuTempC : 0;
            string cpuText = s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "°" : "--";
            string gpuText = s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "°" : "--";
            string cpuSub = s != null && s.HasCpuLoad ? "CPU " + RoundInt(s.CpuLoad) + "%" : "CPU";
            string gpuSub = s != null && s.HasGpuLoad ? "GPU " + RoundInt(s.GpuLoad) + "%" : "GPU";
            Color gpuAccent = BlendColor(accent, Color.FromArgb(52, 211, 153), 0.35f);

            if (aspect >= 1.85f)
            {
                float ringD = Math.Min(r.Height * 0.88f, r.Width * 0.28f);
                float cy = r.Top + r.Height * 0.5f;
                DrawRingGauge(g, r.Left + r.Width * 0.20f, cy, ringD, cpuTemp / 100.0, cpuText, "CPU", accent);
                DrawRingGauge(g, r.Left + r.Width * 0.52f, cy, ringD, gpuTemp / 100.0, gpuText, "GPU", gpuAccent);

                float timeX = r.Left + r.Width * 0.82f;
                float timePx = Math.Max(10f, Math.Min(r.Height * 0.36f, r.Width * 0.085f));
                DrawTextCentered(g, now.ToString("HH:mm"), timeX, cy - timePx * 0.14f, timePx, FontStyle.Bold, TextPrimary);
                DrawTextCentered(g, now.ToString("MM/dd"), timeX, cy + timePx * 0.62f, Math.Max(8f, timePx * 0.42f), FontStyle.Regular, TextMuted);
            }
            else if (aspect <= 0.62f)
            {
                float ringD = Math.Min(r.Width * 0.84f, r.Height * 0.34f);
                float cx = r.Left + r.Width * 0.5f;
                DrawRingGauge(g, cx, r.Top + r.Height * 0.24f, ringD, cpuTemp / 100.0, cpuText, cpuSub, accent);
                DrawRingGauge(g, cx, r.Top + r.Height * 0.60f, ringD, gpuTemp / 100.0, gpuText, gpuSub, gpuAccent);
                float clkPx = Math.Max(10f, r.Width * 0.16f);
                DrawTextCentered(g, now.ToString("HH:mm"), cx, r.Top + r.Height * 0.89f, clkPx, FontStyle.Bold, TextMuted);
            }
            else
            {
                float ringD = Math.Min(r.Width * 0.44f, r.Height * (roundMask ? 0.64f : 0.62f));
                float cy = r.Top + r.Height * (roundMask ? 0.46f : 0.45f);
                float gap = ringD * 0.12f;
                float leftX = r.Left + r.Width * 0.5f - (ringD * 0.5f + gap * 0.5f);
                float rightX = r.Left + r.Width * 0.5f + (ringD * 0.5f + gap * 0.5f);

                DrawRingGauge(g, leftX, cy, ringD, cpuTemp / 100.0, cpuText, "CPU", accent);
                DrawRingGauge(g, rightX, cy, ringD, gpuTemp / 100.0, gpuText, "GPU", gpuAccent);

                float subPx = Math.Max(8.5f, r.Height * 0.095f);
                string footer = now.ToString("HH:mm");
                if (s != null && s.HasRamLoad)
                    footer += "  ·  RAM " + RoundInt(s.RamLoad) + "%";
                DrawTextCentered(g, footer, r.Left + r.Width * 0.5f, r.Top + r.Height * 0.87f, subPx, FontStyle.Regular, TextMuted);
            }
        }

        private static void DrawRingGauge(Graphics g, float cx, float cy, float diameter, double fraction, string value, string label, Color color)
        {
            if (diameter < 16f) return;
            double safeFrac = (double.IsNaN(fraction) || double.IsInfinity(fraction)) ? 0.05 : fraction;
            float clamped = (float)Math.Max(0.05, Math.Min(1.0, safeFrac));
            float stroke = Math.Max(2.5f, diameter * 0.085f);
            float rad = diameter * 0.5f - stroke * 0.5f;
            var arcRect = new RectangleF(cx - rad, cy - rad, rad * 2f, rad * 2f);

            using (var trackPen = new Pen(TrackDark, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(trackPen, arcRect, 135f, 270f);

            using (var glowPen = new Pen(Color.FromArgb(65, color.R, color.G, color.B), stroke * 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(glowPen, arcRect, 135f, 270f * clamped);

            using (var valPen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(valPen, arcRect, 135f, 270f * clamped);

            float valPx = Math.Max(9f, diameter * 0.27f);
            float lblPx = Math.Max(7f, diameter * 0.135f);
            DrawTextCentered(g, value, cx, cy - diameter * 0.04f, valPx, FontStyle.Bold, TextPrimary);
            DrawTextCentered(g, label, cx, cy + diameter * 0.26f, lblPx, FontStyle.Regular, TextMuted);
        }

        // ---- 2. Minimal Swiss Typography --------------------------------------------

        private static void DrawMinimalTypo(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float aspect = r.Width / Math.Max(1f, r.Height);
            string cpuStr = s != null && s.HasCpuTemp ? RoundInt(s.CpuTempC) + "°" : "--";
            string gpuStr = s != null && s.HasGpuTemp ? RoundInt(s.GpuTempC) + "°" : "--";
            string timeStr = now.ToString("HH:mm");

            if (aspect >= 1.6f)
            {
                float cy = r.Top + r.Height * 0.5f;
                float valPx = Math.Max(12f, Math.Min(r.Height * 0.42f, r.Width * 0.13f));
                float lblPx = Math.Max(7.5f, valPx * 0.34f);

                float x1 = r.Left + r.Width * 0.17f;
                float x2 = r.Left + r.Width * 0.50f;
                float x3 = r.Left + r.Width * 0.83f;

                DrawMetricColumn(g, "CPU", cpuStr, x1, cy, lblPx, valPx, accent);
                DrawDividerVertical(g, r.Left + r.Width * 0.335f, r.Top + r.Height * 0.22f, r.Bottom - r.Height * 0.22f);
                DrawMetricColumn(g, "GPU", gpuStr, x2, cy, lblPx, valPx, TextPrimary);
                DrawDividerVertical(g, r.Left + r.Width * 0.665f, r.Top + r.Height * 0.22f, r.Bottom - r.Height * 0.22f);
                DrawMetricColumn(g, now.ToString("ddd").ToUpperInvariant(), timeStr, x3, cy, lblPx, valPx * 0.82f, TextPrimary);
            }
            else if (aspect <= 0.68f)
            {
                float cx = r.Left + r.Width * 0.5f;
                float valPx = Math.Max(14f, Math.Min(r.Width * 0.34f, r.Height * 0.16f));
                float lblPx = Math.Max(8f, valPx * 0.32f);

                DrawMetricColumn(g, "CPU", cpuStr, cx, r.Top + r.Height * 0.21f, lblPx, valPx, accent);
                DrawDividerHorizontal(g, r.Left + r.Width * 0.20f, r.Right - r.Width * 0.20f, r.Top + r.Height * 0.38f);
                DrawMetricColumn(g, "GPU", gpuStr, cx, r.Top + r.Height * 0.55f, lblPx, valPx, TextPrimary);
                DrawDividerHorizontal(g, r.Left + r.Width * 0.20f, r.Right - r.Width * 0.20f, r.Top + r.Height * 0.72f);
                DrawMetricColumn(g, now.ToString("MM/dd"), timeStr, cx, r.Top + r.Height * 0.86f, lblPx, valPx * 0.78f, TextMuted);
            }
            else
            {
                float cx = r.Left + r.Width * 0.5f;
                float topY = r.Top + r.Height * 0.32f;
                float botY = r.Top + r.Height * 0.73f;
                float bigPx = Math.Max(14f, Math.Min(r.Width, r.Height) * 0.24f);
                float lblPx = Math.Max(8f, bigPx * 0.30f);

                DrawMetricColumn(g, "CPU", cpuStr, r.Left + r.Width * 0.27f, topY, lblPx, bigPx, accent);
                DrawDividerVertical(g, cx, r.Top + r.Height * 0.16f, r.Top + r.Height * 0.48f);
                DrawMetricColumn(g, "GPU", gpuStr, r.Left + r.Width * 0.73f, topY, lblPx, bigPx, TextPrimary);

                DrawDividerHorizontal(g, r.Left + r.Width * 0.14f, r.Right - r.Width * 0.14f, r.Top + r.Height * 0.55f);
                DrawTextCentered(g, timeStr, cx, botY, bigPx * 0.85f, FontStyle.Bold, TextPrimary);
            }
        }

        private static void DrawMetricColumn(Graphics g, string label, string value, float cx, float cy, float lblPx, float valPx, Color valueColor)
        {
            DrawTextCentered(g, label, cx, cy - valPx * 0.56f, lblPx, FontStyle.Regular, TextMuted);
            DrawTextCentered(g, value, cx, cy + lblPx * 0.45f, valPx, FontStyle.Bold, valueColor);
        }

        // ---- 3. Cyber HUD / Multi-Core Spectrum -------------------------------------

        private static void DrawCyberHud(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask)
        {
            float railX = r.Left;
            float railW = Math.Max(2f, Math.Min(4f, r.Width * 0.015f));
            if (!roundMask)
            {
                g.FillRectangle(Cache.GetBrush(accent), railX, r.Top + r.Height * 0.08f, railW, r.Height * 0.84f);
            }

            RectangleF inner = roundMask
                ? r
                : new RectangleF(r.Left + railW + Math.Max(6f, r.Width * 0.04f), r.Top, Math.Max(16f, r.Width - railW - Math.Max(6f, r.Width * 0.04f)), r.Height);

            string cpuVal = s != null && s.HasCpuTemp ? RoundInt(s.CpuTempC) + "°C" : "--°C";
            string gpuVal = s != null && s.HasGpuTemp ? RoundInt(s.GpuTempC) + "°C" : "--°C";
            string cpuSub = s != null && s.HasCpuPower ? RoundInt(s.CpuPowerW) + "W" : (s != null && s.HasCpuLoad ? RoundInt(s.CpuLoad) + "%" : "");
            string gpuSub = s != null && s.HasGpuPower ? RoundInt(s.GpuPowerW) + "W" : (s != null && s.HasGpuLoad ? RoundInt(s.GpuLoad) + "%" : "");

            float aspect = inner.Width / Math.Max(1f, inner.Height);
            if (aspect >= 1.9f)
            {
                float leftW = inner.Width * 0.46f;
                float valPx = Math.Max(10f, Math.Min(inner.Height * 0.34f, leftW * 0.22f));
                DrawTextLeft(g, "CPU  " + cpuVal + (cpuSub.Length > 0 ? "  " + cpuSub : ""), inner.Left, inner.Top + inner.Height * 0.28f, valPx, FontStyle.Bold, accent);
                DrawTextLeft(g, "GPU  " + gpuVal + (gpuSub.Length > 0 ? "  " + gpuSub : ""), inner.Left, inner.Top + inner.Height * 0.72f, valPx, FontStyle.Bold, TextPrimary);

                var barsRect = new RectangleF(inner.Left + leftW + 8f, inner.Top + inner.Height * 0.16f, Math.Max(20f, inner.Width - leftW - 8f), inner.Height * 0.68f);
                DrawCoreSpectrum(g, s, accent, barsRect);
            }
            else
            {
                float valPx = Math.Max(11f, Math.Min(inner.Width * 0.14f, inner.Height * 0.16f));
                float lblPx = Math.Max(7.5f, valPx * 0.46f);
                float topY = inner.Top + inner.Height * 0.22f;

                DrawMetricColumn(g, "CPU " + cpuSub, cpuVal, inner.Left + inner.Width * 0.26f, topY, lblPx, valPx, accent);
                DrawMetricColumn(g, "GPU " + gpuSub, gpuVal, inner.Left + inner.Width * 0.74f, topY, lblPx, valPx, TextPrimary);

                var barsRect = new RectangleF(
                    inner.Left + inner.Width * 0.04f,
                    inner.Top + inner.Height * 0.50f,
                    inner.Width * 0.92f,
                    inner.Height * 0.40f);
                DrawCoreSpectrum(g, s, accent, barsRect);
            }
        }

        private static void DrawCoreSpectrum(Graphics g, SensorReading s, Color accent, RectangleF rect)
        {
            double[] loads = (s != null && s.CpuCoreLoads != null && s.CpuCoreLoads.Length > 0)
                ? s.CpuCoreLoads
                : FallbackCoreLoads;

            int count = Math.Min(loads.Length, 16);
            float gap = Math.Max(2f, rect.Width * 0.025f);
            float barW = Math.Max(3f, (rect.Width - gap * (count - 1)) / count);

            g.DrawLine(Cache.BaseLinePen, rect.Left, rect.Bottom, rect.Right, rect.Bottom);

            Color hotCol = Color.FromArgb(248, 113, 113);
            Color warmCol = BlendColor(accent, Color.FromArgb(251, 191, 36), 0.45f);
            float radius = Math.Min(3f, barW * 0.4f);

            for (int i = 0; i < count; i++)
            {
                double v = Math.Max(6.0, Math.Min(100.0, double.IsNaN(loads[i]) ? 6.0 : loads[i]));
                float bh = (float)(rect.Height * (v / 100.0));
                float bx = rect.Left + i * (barW + gap);
                float by = rect.Bottom - bh;

                Color barCol = v > 80.0 ? hotCol : (v > 55.0 ? warmCol : accent);
                using (var br = new LinearGradientBrush(
                    new RectangleF(bx, by, barW, Math.Max(2f, bh)),
                    barCol,
                    Color.FromArgb(80, barCol.R, barCol.G, barCol.B),
                    90f))
                {
                    FillRoundedRect(g, br, bx, by, barW, bh, radius);
                }
            }
        }

        // ---- 4. Zen Clock -----------------------------------------------------------

        private static void DrawZenClock(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float cx = r.Left + r.Width * 0.5f;
            float aspect = r.Width / Math.Max(1f, r.Height);

            string timeStr = now.ToString("HH:mm");
            string dateStr = now.ToString("MMM dd · ddd").ToUpperInvariant();
            string cpu = s != null && s.HasCpuTemp ? "CPU " + RoundInt(s.CpuTempC) + "°" : "CPU --";
            string gpu = s != null && s.HasGpuTemp ? "GPU " + RoundInt(s.GpuTempC) + "°" : "GPU --";
            string badge = cpu + "   ·   " + gpu;

            if (aspect >= 2.1f)
            {
                float timePx = Math.Max(14f, Math.Min(r.Height * 0.56f, r.Width * 0.16f));
                float subPx = Math.Max(8f, timePx * 0.28f);
                DrawTextCentered(g, timeStr, cx, r.Top + r.Height * 0.42f, timePx, FontStyle.Bold, TextPrimary);
                DrawTextCentered(g, badge, cx, r.Top + r.Height * 0.82f, subPx, FontStyle.Regular, accent);
            }
            else
            {
                float timePx = Math.Max(16f, Math.Min(r.Width * 0.28f, r.Height * 0.30f));
                float datePx = Math.Max(8f, timePx * 0.25f);
                float badgePx = Math.Max(8f, timePx * 0.24f);

                DrawTextCentered(g, timeStr, cx, r.Top + r.Height * 0.38f, timePx, FontStyle.Bold, TextPrimary);
                DrawTextCentered(g, dateStr, cx, r.Top + r.Height * 0.62f, datePx, FontStyle.Regular, TextMuted);

                float pillY = r.Top + r.Height * 0.81f;
                DrawTextCentered(g, badge, cx, pillY, badgePx, FontStyle.Regular, BlendColor(accent, TextPrimary, 0.35f));
            }
        }

        // ---- Drawing Helpers --------------------------------------------------------

        private static void DrawDividerVertical(Graphics g, float x, float y1, float y2)
        {
            g.DrawLine(Cache.DividerPen, x, y1, x, y2);
        }

        private static void DrawDividerHorizontal(Graphics g, float x1, float x2, float y)
        {
            g.DrawLine(Cache.DividerPen, x1, y, x2, y);
        }

        private static void DrawTextCentered(Graphics g, string text, float cx, float cy, float px, FontStyle style, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            GdiCache c = Cache;
            g.DrawString(text, c.GetFont(false, px, style), c.GetBrush(color), new PointF(cx, cy), c.FmtCenter);
        }

        private static void DrawTextLeft(Graphics g, string text, float x, float cy, float px, FontStyle style, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            GdiCache c = Cache;
            g.DrawString(text, c.GetFont(false, px, style), c.GetBrush(color), new PointF(x, cy), c.FmtNear);
        }

        private static void FillRoundedRect(Graphics g, System.Drawing.Brush brush, float x, float y, float w, float h, float r)
        {
            if (w <= 0 || h <= 0) return;
            float d = Math.Min(r * 2f, Math.Min(w, h));
            if (d < 1f)
            {
                g.FillRectangle(brush, x, y, w, h);
                return;
            }
            using (var path = CreateRoundedRectPath(x, y, w, h, d))
                g.FillPath(brush, path);
        }

        private static GraphicsPath CreateRoundedRectPath(float x, float y, float w, float h, float d)
        {
            var path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static int RoundInt(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return 0;
            return (int)Math.Round(v, MidpointRounding.AwayFromZero);
        }

        private static Color BlendColor(Color a, Color b, float t)
        {
            int r = (int)Math.Round(a.R + (b.R - a.R) * t);
            int g = (int)Math.Round(a.G + (b.G - a.G) * t);
            int bl = (int)Math.Round(a.B + (b.B - a.B) * t);
            return Color.FromArgb(255, Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, bl)));
        }
    }
}
