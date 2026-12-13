using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using Color = System.Drawing.Color;
using FontStyle = System.Drawing.FontStyle;
using LinearGradientBrush = System.Drawing.Drawing2D.LinearGradientBrush;
using Pen = System.Drawing.Pen;

namespace LcdFusion
{
    internal static partial class DashboardRenderer
    {
        // Precomputed unit-circle trig tables for 60 watch ticks and 13 tachometer ticks.
        private static readonly float[] WatchTickCos = BuildTrigTable(60, -90.0, 6.0, true);
        private static readonly float[] WatchTickSin = BuildTrigTable(60, -90.0, 6.0, false);
        private static readonly float[] TachoTickCos = BuildTrigTable(13, 150.0, 20.0, true);
        private static readonly float[] TachoTickSin = BuildTrigTable(13, 150.0, 20.0, false);

        private static float[] BuildTrigTable(int count, double startDeg, double stepDeg, bool isCos)
        {
            var arr = new float[count];
            for (int i = 0; i < count; i++)
            {
                double rad = (startDeg + i * stepDeg) * Math.PI / 180.0;
                arr[i] = (float)(isCos ? Math.Cos(rad) : Math.Sin(rad));
            }
            return arr;
        }

        // ---- 5. Analog Chrono Dial --------------------------------------------------

        private static void DrawAnalogChrono(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float aspect = r.Width / Math.Max(1f, r.Height);
            string cpuText = s != null && s.HasCpuTemp ? RoundInt(s.CpuTempC) + "°" : "--";
            string gpuText = s != null && s.HasGpuTemp ? RoundInt(s.GpuTempC) + "°" : "--";
            string ramText = s != null && s.HasRamLoad ? RoundInt(s.RamLoad) + "%" : "--";

            if (aspect >= 1.85f)
            {
                // Ultra-wide strip: precision watch dial on left, telemetry cards on right
                float dialD = Math.Min(r.Height * 0.94f, r.Width * 0.34f);
                float dialCx = r.Left + dialD * 0.56f;
                float dialCy = r.Top + r.Height * 0.5f;
                DrawWatchFace(g, dialCx, dialCy, dialD, now, accent, false, null, null);

                float rightLeft = dialCx + dialD * 0.58f + Math.Max(10f, r.Width * 0.03f);
                float rightW = Math.Max(40f, r.Right - rightLeft);
                float cardGap = Math.Max(6f, rightW * 0.035f);
                float cardW = (rightW - cardGap * 2f) / 3f;
                float cardH = r.Height * 0.72f;
                float cardY = r.Top + (r.Height - cardH) * 0.5f;

                DrawChronoCard(g, new RectangleF(rightLeft, cardY, cardW, cardH), "CPU", cpuText,
                    s != null && s.HasCpuLoad ? RoundInt(s.CpuLoad) + "%" : now.ToString("ddd").ToUpperInvariant(), accent);
                DrawChronoCard(g, new RectangleF(rightLeft + cardW + cardGap, cardY, cardW, cardH), "GPU", gpuText,
                    s != null && s.HasGpuLoad ? RoundInt(s.GpuLoad) + "%" : "TEMP", BlendColor(accent, Color.FromArgb(56, 189, 248), 0.45f));
                DrawChronoCard(g, new RectangleF(rightLeft + (cardW + cardGap) * 2f, cardY, cardW, cardH), "RAM", ramText,
                    now.ToString("MM/dd"), TextPrimary);
            }
            else if (aspect <= 0.65f)
            {
                // Tall portrait: watch dial on top, telemetry tiles below
                float dialD = Math.Min(r.Width * 0.92f, r.Height * 0.48f);
                float cx = r.Left + r.Width * 0.5f;
                float dialCy = r.Top + dialD * 0.52f;
                DrawWatchFace(g, cx, dialCy, dialD, now, accent, false, null, null);

                float areaTop = dialCy + dialD * 0.56f + Math.Max(8f, r.Height * 0.03f);
                float areaH = Math.Max(30f, r.Bottom - areaTop);
                float rowGap = Math.Max(6f, areaH * 0.08f);
                float cardH = (areaH - rowGap) * 0.5f;

                DrawChronoCard(g, new RectangleF(r.Left + r.Width * 0.06f, areaTop, r.Width * 0.88f, cardH),
                    "CPU TEMP", cpuText, s != null && s.HasCpuLoad ? "LOAD " + RoundInt(s.CpuLoad) + "%" : "", accent);
                DrawChronoCard(g, new RectangleF(r.Left + r.Width * 0.06f, areaTop + cardH + rowGap, r.Width * 0.88f, cardH),
                    "GPU TEMP", gpuText, s != null && s.HasGpuLoad ? "LOAD " + RoundInt(s.GpuLoad) + "%" : "", BlendColor(accent, TextPrimary, 0.35f));
            }
            else
            {
                // Square / Circular / Standard landscape: full dial with embedded CPU/GPU badges.
                // When roundMask is active, r is the 0.68x inscribed square, so expand the circular dial to ~90% of the bezel.
                float dialD = Math.Min(r.Width, r.Height) * (roundMask ? 1.32f : 0.94f);
                float cx = r.Left + r.Width * 0.5f;
                float cy = r.Top + r.Height * 0.5f;
                DrawWatchFace(g, cx, cy, dialD, now, accent, true, "CPU " + cpuText, "GPU " + gpuText);
            }
        }

        private static void DrawWatchFace(Graphics g, float cx, float cy, float diam, DateTime now, Color accent, bool showEmbeddedStats, string leftStat, string rightStat)
        {
            if (diam < 24f) return;
            float rad = diam * 0.5f;

            // Dark brushed dial face
            var faceRect = new RectangleF(cx - rad, cy - rad, diam, diam);
            using (var faceBg = new LinearGradientBrush(faceRect, Color.FromArgb(24, 30, 46), Color.FromArgb(10, 14, 24), 135f))
                g.FillEllipse(faceBg, faceRect);

            // Outer metallic bezel ring
            using (var bezelPen = new Pen(Color.FromArgb(90, 255, 255, 255), Math.Max(1.5f, diam * 0.018f)))
                g.DrawEllipse(bezelPen, faceRect);

            using (var innerRim = new Pen(ColorAlpha(accent, 70), Math.Max(1f, diam * 0.008f)))
            {
                float rIn = rad * 0.92f;
                g.DrawEllipse(innerRim, cx - rIn, cy - rIn, rIn * 2f, rIn * 2f);
            }

            // 60 ticks (3 hoisted pens + precomputed trig)
            using (var cardPen = new Pen(accent, Math.Max(2f, diam * 0.022f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var majorPen = new Pen(Color.FromArgb(200, 226, 232, 240), Math.Max(1.3f, diam * 0.012f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var minorPen = new Pen(Color.FromArgb(65, 226, 232, 240), Math.Max(0.8f, diam * 0.006f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float outer = rad * 0.89f;
                float inCard = rad * 0.72f;
                float inMajor = rad * 0.77f;
                float inMinor = rad * 0.84f;
                for (int i = 0; i < 60; i++)
                {
                    bool isMajor = (i % 5) == 0;
                    bool isCardinal = (i % 15) == 0;
                    float cos = WatchTickCos[i];
                    float sin = WatchTickSin[i];
                    float inner = isCardinal ? inCard : (isMajor ? inMajor : inMinor);
                    Pen pen = isCardinal ? cardPen : (isMajor ? majorPen : minorPen);
                    g.DrawLine(pen, cx + cos * inner, cy + sin * inner, cx + cos * outer, cy + sin * outer);
                }
            }

            // Date window at 12-6 axis
            float datePx = Math.Max(7f, diam * 0.075f);
            DrawTextCentered(g, now.ToString("ddd dd").ToUpperInvariant(), cx, cy - rad * 0.36f, datePx, FontStyle.Bold, TextMuted);

            if (showEmbeddedStats && diam >= 68f)
            {
                float statPx = Math.Max(7f, diam * 0.082f);
                DrawTextCentered(g, leftStat, cx, cy + rad * 0.34f, statPx, FontStyle.Bold, accent);
                DrawTextCentered(g, rightStat, cx, cy + rad * 0.52f, statPx * 0.92f, FontStyle.Regular, TextPrimary);
            }

            // Clock hands
            double sec = now.Second + now.Millisecond / 1000.0;
            double min = now.Minute + sec / 60.0;
            double hr = (now.Hour % 12) + min / 60.0;

            DrawClockHand(g, cx, cy, (hr * 30.0 - 90.0) * Math.PI / 180.0, rad * 0.50f, rad * 0.12f, Math.Max(2.5f, diam * 0.032f), TextPrimary);
            DrawClockHand(g, cx, cy, (min * 6.0 - 90.0) * Math.PI / 180.0, rad * 0.72f, rad * 0.14f, Math.Max(1.8f, diam * 0.022f), Color.FromArgb(230, 240, 250));
            DrawClockHand(g, cx, cy, (sec * 6.0 - 90.0) * Math.PI / 180.0, rad * 0.80f, rad * 0.18f, Math.Max(1.0f, diam * 0.010f), accent);

            // Center cap
            float capR = Math.Max(3f, diam * 0.042f);
            using (var capBr = new SolidBrush(accent))
                g.FillEllipse(capBr, cx - capR, cy - capR, capR * 2f, capR * 2f);
            float dotR = capR * 0.45f;
            using (var dotBr = new SolidBrush(CanvasBgTop))
                g.FillEllipse(dotBr, cx - dotR, cy - dotR, dotR * 2f, dotR * 2f);
        }

        private static void DrawClockHand(Graphics g, float cx, float cy, double angleRad, float length, float tail, float width, Color color)
        {
            float cos = (float)Math.Cos(angleRad);
            float sin = (float)Math.Sin(angleRad);
            using (var shadowPen = new Pen(Color.FromArgb(90, 0, 0, 0), width + 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(shadowPen, cx - cos * tail + 1f, cy - sin * tail + 1.5f, cx + cos * length + 1f, cy + sin * length + 1.5f);
            using (var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, cx - cos * tail, cy - sin * tail, cx + cos * length, cy + sin * length);
        }

        private static void DrawChronoCard(Graphics g, RectangleF rect, string title, string value, string sub, Color valueColor)
        {
            using (var bg = new SolidBrush(Color.FromArgb(30, 255, 255, 255)))
                FillRoundedRect(g, bg, rect.X, rect.Y, rect.Width, rect.Height, Math.Min(10f, rect.Height * 0.16f));
            using (var pen = new Pen(Color.FromArgb(45, 255, 255, 255), 1f))
                DrawRoundedRect(g, pen, rect.X, rect.Y, rect.Width, rect.Height, Math.Min(10f, rect.Height * 0.16f));

            float cx = rect.X + rect.Width * 0.5f;
            float valPx = Math.Max(10f, Math.Min(rect.Height * 0.38f, rect.Width * 0.32f));
            float lblPx = Math.Max(7f, valPx * 0.36f);
            DrawTextCentered(g, title, cx, rect.Y + rect.Height * 0.22f, lblPx, FontStyle.Regular, TextMuted);
            DrawTextCentered(g, value, cx, rect.Y + rect.Height * 0.54f, valPx, FontStyle.Bold, valueColor);
            if (!string.IsNullOrEmpty(sub))
                DrawTextCentered(g, sub, cx, rect.Y + rect.Height * 0.82f, Math.Max(6.5f, lblPx * 0.9f), FontStyle.Regular, TextMuted);
        }

        // ---- 6. Retro CRT Terminal --------------------------------------------------

        private static void DrawRetroTerminal(Graphics g, SensorReading s, Color accent, RectangleF r, int w, int h, bool roundMask, DateTime now)
        {
            // Deep CRT dark backdrop tinted slightly toward accent
            Color crtBg = BlendColor(Color.FromArgb(4, 8, 6), accent, 0.07f);
            g.FillRectangle(Cache.GetBrush(crtBg), 0, 0, w, h);

            // Subtle CRT scanlines via cached TextureBrush (1 fill instead of ~160 DrawLine calls)
            int step = Math.Max(3, Math.Min(5, h / 60));
            g.FillRectangle(Cache.GetScanlineBrush(step), 0, 0, w, h);

            // Corner bracket frame
            if (!roundMask)
            {
                float bLen = Math.Max(8f, Math.Min(r.Width, r.Height) * 0.10f);
                using (var framePen = new Pen(ColorAlpha(accent, 150), Math.Max(1.2f, Math.Min(w, h) * 0.006f)))
                {
                    g.DrawLine(framePen, r.Left, r.Top + bLen, r.Left, r.Top);
                    g.DrawLine(framePen, r.Left, r.Top, r.Left + bLen, r.Top);
                    g.DrawLine(framePen, r.Right - bLen, r.Top, r.Right, r.Top);
                    g.DrawLine(framePen, r.Right, r.Top, r.Right, r.Top + bLen);
                    g.DrawLine(framePen, r.Left, r.Bottom - bLen, r.Left, r.Bottom);
                    g.DrawLine(framePen, r.Left, r.Bottom, r.Left + bLen, r.Bottom);
                    g.DrawLine(framePen, r.Right - bLen, r.Bottom, r.Right, r.Bottom);
                    g.DrawLine(framePen, r.Right, r.Bottom, r.Right, r.Bottom - bLen);
                }
            }

            float pad = Math.Max(6f, Math.Min(r.Width, r.Height) * 0.06f);
            var inner = new RectangleF(r.Left + pad, r.Top + pad, Math.Max(16f, r.Width - pad * 2f), Math.Max(16f, r.Height - pad * 2f));
            float aspect = inner.Width / Math.Max(1f, inner.Height);

            double cpuTemp = s != null && s.HasCpuTemp ? s.CpuTempC : 0;
            double gpuTemp = s != null && s.HasGpuTemp ? s.GpuTempC : 0;
            double cpuLoad = s != null && s.HasCpuLoad ? s.CpuLoad : 0;
            double gpuLoad = s != null && s.HasGpuLoad ? s.GpuLoad : 0;
            double ramLoad = s != null && s.HasRamLoad ? s.RamLoad : 0;
            string timeStr = now.ToString("HH:mm:ss");
            Color dimAccent = ColorAlpha(accent, 160);

            if (aspect >= 1.85f)
            {
                // Wide terminal: 2-column split
                float leftW = inner.Width * 0.56f;
                float fontPx = Math.Max(8.5f, Math.Min(inner.Height * 0.21f, leftW * 0.085f));
                DrawMonoTextLeft(g, "> SYS.MON // ONLINE", inner.Left, inner.Top + inner.Height * 0.14f, fontPx * 0.85f, FontStyle.Bold, dimAccent);

                DrawTerminalBarRow(g, "CPU", s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "C" : "--", cpuLoad / 100.0,
                    inner.Left, inner.Top + inner.Height * 0.42f, leftW, fontPx, accent);
                DrawTerminalBarRow(g, "GPU", s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "C" : "--", gpuLoad / 100.0,
                    inner.Left, inner.Top + inner.Height * 0.68f, leftW, fontPx, accent);
                DrawTerminalBarRow(g, "RAM", s != null && s.HasRamLoad ? RoundInt(ramLoad) + "%" : "--", ramLoad / 100.0,
                    inner.Left, inner.Top + inner.Height * 0.90f, leftW, fontPx, dimAccent);

                float rightX = inner.Left + leftW + Math.Max(10f, inner.Width * 0.05f);
                DrawDividerVertical(g, rightX - Math.Max(5f, inner.Width * 0.025f), inner.Top + inner.Height * 0.1f, inner.Bottom - inner.Height * 0.1f);
                DrawMonoTextLeft(g, "CLK " + timeStr, rightX, inner.Top + inner.Height * 0.26f, fontPx * 1.1f, FontStyle.Bold, accent);
                string pwr = (s != null && (s.HasCpuPower || s.HasGpuPower))
                    ? "PWR " + RoundInt((s.HasCpuPower ? s.CpuPowerW : 0) + (s.HasGpuPower ? s.GpuPowerW : 0)) + "W"
                    : "PWR --W";
                DrawMonoTextLeft(g, pwr, rightX, inner.Top + inner.Height * 0.56f, fontPx, FontStyle.Regular, dimAccent);
                DrawMonoTextLeft(g, "OK_ [READY]", rightX, inner.Top + inner.Height * 0.82f, fontPx * 0.85f, FontStyle.Regular, ColorAlpha(accent, 115));
            }
            else
            {
                // Square / Circular / Tall portrait
                float fontPx = Math.Max(8f, Math.Min(inner.Width * 0.095f, inner.Height * 0.115f));
                DrawMonoTextLeft(g, "> SYS.MON", inner.Left, inner.Top + inner.Height * 0.10f, fontPx * 0.95f, FontStyle.Bold, accent);
                DrawMonoTextRight(g, now.ToString("HH:mm"), inner.Right, inner.Top + inner.Height * 0.10f, fontPx * 0.95f, FontStyle.Bold, dimAccent);

                using (var sep = new Pen(ColorAlpha(accent, 90), 1f))
                    g.DrawLine(sep, inner.Left, inner.Top + inner.Height * 0.19f, inner.Right, inner.Top + inner.Height * 0.19f);

                DrawTerminalBarRow(g, "CPU", s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "C" : "--",
                    s != null && s.HasCpuLoad ? cpuLoad / 100.0 : cpuTemp / 100.0,
                    inner.Left, inner.Top + inner.Height * 0.36f, inner.Width, fontPx, accent);
                DrawTerminalBarRow(g, "GPU", s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "C" : "--",
                    s != null && s.HasGpuLoad ? gpuLoad / 100.0 : gpuTemp / 100.0,
                    inner.Left, inner.Top + inner.Height * 0.56f, inner.Width, fontPx, accent);
                DrawTerminalBarRow(g, "RAM", s != null && s.HasRamLoad ? RoundInt(ramLoad) + "%" : "--",
                    ramLoad / 100.0,
                    inner.Left, inner.Top + inner.Height * 0.76f, inner.Width, fontPx, dimAccent);

                string footer = (s != null && (s.HasCpuPower || s.HasGpuPower))
                    ? "PWR:" + RoundInt((s.HasCpuPower ? s.CpuPowerW : 0) + (s.HasGpuPower ? s.GpuPowerW : 0)) + "W  " + now.ToString("MM-dd")
                    : "STATUS: NOMINAL _";
                DrawMonoTextLeft(g, footer, inner.Left, inner.Top + inner.Height * 0.92f, fontPx * 0.78f, FontStyle.Regular, ColorAlpha(accent, 130));
            }
        }

        private static void DrawTerminalBarRow(Graphics g, string label, string valStr, double frac, float x, float cy, float width, float fontPx, Color accent)
        {
            double clamped = Clamp01(frac);
            float lblW = Math.Max(26f, fontPx * 2.7f);
            float valW = Math.Max(28f, fontPx * 3.0f);
            DrawMonoTextLeft(g, label, x, cy, fontPx, FontStyle.Bold, accent);
            DrawMonoTextRight(g, valStr, x + width, cy, fontPx, FontStyle.Bold, TextPrimary);

            float barX = x + lblW;
            float barW = Math.Max(14f, width - lblW - valW - 4f);
            float barH = Math.Max(4f, fontPx * 0.62f);
            float barY = cy - barH * 0.5f;

            int segs = Math.Max(6, Math.Min(14, (int)(barW / Math.Max(5f, fontPx * 0.55f))));
            float segGap = Math.Max(1.5f, barW * 0.025f);
            float segW = Math.Max(2f, (barW - segGap * (segs - 1)) / segs);
            int lit = (int)Math.Round(clamped * segs);

            SolidBrush litBr = Cache.GetBrush(accent);
            SolidBrush dimBr = Cache.GetBrush(ColorAlpha(accent, 38));
            for (int i = 0; i < segs; i++)
            {
                float sx = barX + i * (segW + segGap);
                g.FillRectangle(i < lit ? litBr : dimBr, sx, barY, segW, barH);
            }
        }

        // ---- 7. Aurora Wave (Artistic Polar Glow + Glass Telemetry) -----------------

        private static void DrawAuroraWave(Graphics g, SensorReading s, Color accent, RectangleF r, int w, int h, bool roundMask, DateTime now)
        {
            // Deep polar night gradient
            using (var sky = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(6, 10, 24), Color.FromArgb(14, 18, 38), 90f))
                g.FillRectangle(sky, 0, 0, w, h);

            // Soft deterministic starfield (quantized into 4 cached alpha brushes)
            GdiCache cache = Cache;
            for (int i = 0; i < 24; i++)
            {
                float sx = ((i * 73 + 19) % 97) / 97f * w;
                float sy = ((i * 41 + 11) % 61) / 100f * h;
                float sr = (i % 3 == 0) ? 1.6f : 1.0f;
                int alpha = 80 + (((i * 29) % 110) / 30) * 30;
                g.FillEllipse(cache.GetBrush(Color.FromArgb(alpha, 235, 244, 255)), sx, sy, sr, sr);
            }

            // Layered aurora ribbons
            float phase = (now.Second % 60) / 60f * (float)(Math.PI * 2.0);
            Color c1 = accent;
            Color c2 = BlendColor(accent, Color.FromArgb(45, 212, 191), 0.65f);
            Color c3 = BlendColor(accent, Color.FromArgb(244, 114, 182), 0.55f);

            DrawAuroraRibbon(g, w, h, h * 0.36f, h * 0.16f, h * 0.30f, phase, c2, 95);
            DrawAuroraRibbon(g, w, h, h * 0.48f, h * 0.14f, h * 0.28f, phase + 1.4f, c1, 125);
            DrawAuroraRibbon(g, w, h, h * 0.58f, h * 0.11f, h * 0.24f, phase + 2.7f, c3, 80);

            // Floating translucent glass telemetry
            float aspect = r.Width / Math.Max(1f, r.Height);
            string timeStr = now.ToString("HH:mm");
            string cpuStr = s != null && s.HasCpuTemp ? "CPU " + RoundInt(s.CpuTempC) + "°" : "CPU --";
            string gpuStr = s != null && s.HasGpuTemp ? "GPU " + RoundInt(s.GpuTempC) + "°" : "GPU --";
            float cx = r.Left + r.Width * 0.5f;

            if (aspect >= 1.85f)
            {
                float timePx = Math.Max(14f, Math.Min(r.Height * 0.54f, r.Width * 0.14f));
                DrawTextCentered(g, timeStr, r.Left + r.Width * 0.26f, r.Top + r.Height * 0.50f, timePx, FontStyle.Bold, TextPrimary);

                float pillW = r.Width * 0.24f;
                float pillH = Math.Min(r.Height * 0.52f, 44f);
                float py = r.Top + (r.Height - pillH) * 0.5f;
                DrawGlassPill(g, r.Left + r.Width * 0.48f, py, pillW, pillH, cpuStr, accent);
                DrawGlassPill(g, r.Left + r.Width * 0.75f, py, pillW, pillH, gpuStr, c2);
            }
            else
            {
                float timePx = Math.Max(16f, Math.Min(r.Width * 0.29f, r.Height * 0.28f));
                DrawTextCentered(g, timeStr, cx, r.Top + r.Height * 0.34f, timePx, FontStyle.Bold, TextPrimary);
                DrawTextCentered(g, now.ToString("MMM dd · ddd").ToUpperInvariant(), cx, r.Top + r.Height * 0.56f, Math.Max(7.5f, timePx * 0.24f), FontStyle.Regular, Color.FromArgb(210, 232, 240, 255));

                float pillW = Math.Min(r.Width * 0.45f, 150f);
                float pillH = Math.Max(18f, Math.Min(r.Height * 0.16f, 34f));
                float gap = Math.Max(6f, r.Width * 0.04f);
                float py = r.Top + r.Height * 0.78f - pillH * 0.5f;
                DrawGlassPill(g, cx - pillW - gap * 0.5f, py, pillW, pillH, cpuStr, accent);
                DrawGlassPill(g, cx + gap * 0.5f, py, pillW, pillH, gpuStr, c2);
            }
        }

        private static void DrawAuroraRibbon(Graphics g, int w, int h, float baseY, float amp, float thickness, float phase, Color color, int alpha)
        {
            const int steps = 18;
            var pts = new PointF[steps * 2];
            for (int i = 0; i < steps; i++)
            {
                float t = i / (float)(steps - 1);
                float x = t * w;
                float wave = (float)(Math.Sin(t * Math.PI * 2.2 + phase) * amp + Math.Cos(t * Math.PI * 1.3 - phase * 0.5) * amp * 0.45);
                pts[i] = new PointF(x, baseY + wave - thickness * 0.5f);
                pts[steps * 2 - 1 - i] = new PointF(x, baseY + wave + thickness * 0.5f);
            }

            using (var path = new GraphicsPath())
            {
                path.AddPolygon(pts);
                RectangleF bounds = path.GetBounds();
                if (bounds.Width < 1f || bounds.Height < 1f) return;
                using (var br = new LinearGradientBrush(bounds, ColorAlpha(color, alpha), Color.FromArgb(0, color.R, color.G, color.B), 90f))
                {
                    var cb = new ColorBlend(3)
                    {
                        Colors = new[] { Color.FromArgb(0, color.R, color.G, color.B), ColorAlpha(color, alpha), Color.FromArgb(0, color.R, color.G, color.B) },
                        Positions = new[] { 0f, 0.45f, 1f }
                    };
                    br.InterpolationColors = cb;
                    g.FillPath(br, path);
                }
            }
        }

        private static void DrawGlassPill(Graphics g, float x, float y, float w, float h, string text, Color rimColor)
        {
            if (w < 12f || h < 10f) return;
            float rad = h * 0.5f;
            using (var fill = new SolidBrush(Color.FromArgb(125, 10, 14, 26)))
                FillRoundedRect(g, fill, x, y, w, h, rad);
            using (var pen = new Pen(ColorAlpha(rimColor, 130), 1f))
                DrawRoundedRect(g, pen, x, y, w, h, rad);
            float px = Math.Max(7.5f, Math.Min(h * 0.46f, w * 0.19f));
            DrawTextCentered(g, text, x + w * 0.5f, y + h * 0.5f, px, FontStyle.Bold, TextPrimary);
        }

        // ---- 8. Synthwave Sun / Vapor Grid ------------------------------------------

        private static void DrawVaporGrid(Graphics g, SensorReading s, Color accent, RectangleF r, int w, int h, bool roundMask, DateTime now)
        {
            float horizonY = h * (w > h * 1.8f ? 0.64f : 0.62f);
            Color skyTop = Color.FromArgb(14, 8, 34);
            Color skyBot = BlendColor(Color.FromArgb(46, 16, 72), accent, 0.28f);
            Color floorBot = Color.FromArgb(8, 5, 22);

            using (var sky = new LinearGradientBrush(new RectangleF(0, 0, w, Math.Max(2f, horizonY + 1f)), skyTop, skyBot, 90f))
                g.FillRectangle(sky, 0, 0, w, horizonY + 1f);
            using (var floor = new LinearGradientBrush(new RectangleF(0, horizonY, w, Math.Max(2f, h - horizonY)), Color.FromArgb(28, 10, 48), floorBot, 90f))
                g.FillRectangle(floor, 0, horizonY, w, h - horizonY);

            // Retro striped sun clipped above horizon
            float sunD = Math.Min(w, h) * (w > h * 1.8f ? 0.56f : 0.42f);
            float sunCx = w * 0.5f;
            float sunCy = horizonY - sunD * 0.08f;
            var sunRect = new RectangleF(sunCx - sunD * 0.5f, sunCy - sunD * 0.5f, sunD, sunD);

            GraphicsState saved = g.Save();
            try
            {
                g.SetClip(new RectangleF(0, 0, w, horizonY));
                using (var sunBr = new LinearGradientBrush(sunRect, Color.FromArgb(254, 215, 102), accent, 90f))
                    g.FillEllipse(sunBr, sunRect);

                // Horizontal retro scan slices across lower half of sun
                SolidBrush sliceBr = Cache.GetBrush(skyBot);
                for (int i = 0; i < 5; i++)
                {
                    float sy = sunCy + sunD * (0.04f + i * 0.085f);
                    float sh = Math.Max(1.5f, sunD * (0.014f + i * 0.008f));
                    g.FillRectangle(sliceBr, sunRect.Left - 2f, sy, sunRect.Width + 4f, sh);
                }
            }
            finally
            {
                g.Restore(saved);
            }

            // Perspective neon laser grid below horizon
            Color gridCol = BlendColor(accent, Color.FromArgb(56, 189, 248), 0.35f);
            using (var horGlow = new Pen(ColorAlpha(accent, 190), Math.Max(1.5f, h * 0.008f)))
                g.DrawLine(horGlow, 0, horizonY, w, horizonY);

            using (var gridPen = new Pen(ColorAlpha(gridCol, 105), 1f))
            {
                // Horizontal perspective lines
                for (int i = 1; i <= 7; i++)
                {
                    float t = i / 7f;
                    float y = horizonY + (h - horizonY) * (t * t);
                    g.DrawLine(gridPen, 0, y, w, y);
                }
                // Vanishing perspective rays
                for (int i = -6; i <= 6; i++)
                {
                    float topX = w * 0.5f + i * (w * 0.06f);
                    float botX = w * 0.5f + i * (w * 0.24f);
                    g.DrawLine(gridPen, topX, horizonY, botX, h);
                }
            }

            // Crisp floating telemetry
            string timeStr = now.ToString("HH:mm");
            string cpuStr = s != null && s.HasCpuTemp ? "CPU " + RoundInt(s.CpuTempC) + "°" : "CPU --";
            string gpuStr = s != null && s.HasGpuTemp ? "GPU " + RoundInt(s.GpuTempC) + "°" : "GPU --";
            float cx = r.Left + r.Width * 0.5f;
            float aspect = r.Width / Math.Max(1f, r.Height);

            if (aspect >= 1.85f)
            {
                float px = Math.Max(11f, Math.Min(r.Height * 0.30f, r.Width * 0.08f));
                DrawShadowTextCentered(g, cpuStr, r.Left + r.Width * 0.16f, r.Top + r.Height * 0.48f, px, FontStyle.Bold, Color.FromArgb(56, 189, 248));
                DrawShadowTextCentered(g, timeStr, cx, r.Top + r.Height * 0.26f, px * 1.25f, FontStyle.Bold, TextPrimary);
                DrawShadowTextCentered(g, gpuStr, r.Left + r.Width * 0.84f, r.Top + r.Height * 0.48f, px, FontStyle.Bold, accent);
            }
            else
            {
                float timePx = Math.Max(14f, Math.Min(r.Width * 0.24f, r.Height * 0.21f));
                float subPx = Math.Max(8.5f, timePx * 0.40f);
                DrawShadowTextCentered(g, timeStr, cx, r.Top + r.Height * 0.17f, timePx, FontStyle.Bold, TextPrimary);
                DrawShadowTextCentered(g, cpuStr + "   ·   " + gpuStr, cx, r.Top + r.Height * 0.85f, subPx, FontStyle.Bold, Color.FromArgb(245, 248, 255));
            }
        }

        // ---- 9. Apex Tachometer (Motorsport Cockpit Gauge) --------------------------

        private static void DrawTachometer(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float aspect = r.Width / Math.Max(1f, r.Height);
            double cpuLoad = s != null && s.HasCpuLoad ? s.CpuLoad : (s != null && s.HasCpuTemp ? s.CpuTempC : 30);
            double gpuLoad = s != null && s.HasGpuLoad ? s.GpuLoad : (s != null && s.HasGpuTemp ? s.GpuTempC : 40);
            string cpuTempStr = s != null && s.HasCpuTemp ? RoundInt(s.CpuTempC) + "°" : "--";
            string gpuTempStr = s != null && s.HasGpuTemp ? RoundInt(s.GpuTempC) + "°" : "--";
            string pwrStr = s != null && (s.HasCpuPower || s.HasGpuPower)
                ? RoundInt((s.HasCpuPower ? s.CpuPowerW : 0) + (s.HasGpuPower ? s.GpuPowerW : 0)) + "W"
                : now.ToString("HH:mm");

            if (aspect >= 1.85f)
            {
                // Twin cockpit gauges + center telemetry
                float d = Math.Min(r.Height * 0.94f, r.Width * 0.34f);
                float cy = r.Top + r.Height * 0.54f;
                DrawTachoDial(g, r.Left + r.Width * 0.21f, cy, d, cpuLoad / 100.0, cpuTempStr, "CPU", accent);
                DrawTachoDial(g, r.Left + r.Width * 0.79f, cy, d, gpuLoad / 100.0, gpuTempStr, "GPU", BlendColor(accent, Color.FromArgb(251, 146, 60), 0.4f));

                float cx = r.Left + r.Width * 0.5f;
                float midPx = Math.Max(10f, Math.Min(r.Height * 0.26f, r.Width * 0.065f));
                DrawTextCentered(g, now.ToString("HH:mm"), cx, r.Top + r.Height * 0.34f, midPx, FontStyle.Bold, TextPrimary);
                DrawTextCentered(g, pwrStr, cx, r.Top + r.Height * 0.66f, midPx * 0.78f, FontStyle.Bold, accent);
            }
            else if (aspect <= 0.65f)
            {
                // Stacked twin tachometers
                float d = Math.Min(r.Width * 0.92f, r.Height * 0.42f);
                float cx = r.Left + r.Width * 0.5f;
                DrawTachoDial(g, cx, r.Top + r.Height * 0.26f, d, cpuLoad / 100.0, cpuTempStr, "CPU", accent);
                DrawTachoDial(g, cx, r.Top + r.Height * 0.70f, d, gpuLoad / 100.0, gpuTempStr, "GPU", BlendColor(accent, Color.FromArgb(251, 146, 60), 0.4f));
                DrawTextCentered(g, pwrStr, cx, r.Top + r.Height * 0.94f, Math.Max(8f, r.Width * 0.11f), FontStyle.Bold, TextMuted);
            }
            else
            {
                // Single hero tachometer driven by peak load + CPU/GPU flanking badges.
                // Expand circular arc to fill ~88% of round AIO bezels when roundMask is active.
                float d = Math.Min(r.Width, r.Height) * (roundMask ? 1.28f : 0.92f);
                float cx = r.Left + r.Width * 0.5f;
                float cy = r.Top + r.Height * 0.52f;
                double peak = Math.Max(cpuLoad, gpuLoad);
                DrawTachoDial(g, cx, cy, d, peak / 100.0, cpuTempStr, "CPU  ·  GPU " + gpuTempStr, accent);
                DrawTextCentered(g, pwrStr, cx, cy + d * 0.34f, Math.Max(7.5f, d * 0.085f), FontStyle.Bold, TextMuted);
            }
        }

        private static void DrawTachoDial(Graphics g, float cx, float cy, float diam, double frac, string centerVal, string subLabel, Color accent)
        {
            if (diam < 24f) return;
            double clamped = Clamp01(frac);
            float rad = diam * 0.46f;
            float stroke = Math.Max(2.5f, diam * 0.065f);
            var arcRect = new RectangleF(cx - rad, cy - rad, rad * 2f, rad * 2f);

            // Base arc (240 deg sweep from 150 deg)
            using (var trackPen = new Pen(Color.FromArgb(40, 255, 255, 255), stroke))
                g.DrawArc(trackPen, arcRect, 150f, 240f);

            // Redline zone (last 25% = 60 deg)
            using (var redPen = new Pen(Color.FromArgb(145, 239, 68, 68), stroke * 0.55f))
                g.DrawArc(redPen, arcRect, 330f, 60f);

            // Active sweep
            Color activeCol = clamped >= 0.78 ? Color.FromArgb(239, 68, 68) : accent;
            float sweep = Math.Max(6f, (float)(240.0 * clamped));
            using (var glowPen = new Pen(ColorAlpha(activeCol, 65), stroke * 1.8f))
                g.DrawArc(glowPen, arcRect, 150f, sweep);
            using (var valPen = new Pen(activeCol, stroke))
                g.DrawArc(valPen, arcRect, 150f, sweep);

            // 13 precision radial ticks (hoisted pens + precomputed trig)
            float majorW = Math.Max(1.4f, diam * 0.012f);
            float rOuter = rad - stroke * 0.7f;
            float rInnerMajor = rOuter - Math.Max(3f, diam * 0.065f);
            float rInnerMinor = rOuter - Math.Max(3f, diam * 0.038f);
            using (var normMajor = new Pen(Color.FromArgb(145, 226, 232, 240), majorW))
            using (var normMinor = new Pen(Color.FromArgb(145, 226, 232, 240), 1f))
            using (var redMajor = new Pen(Color.FromArgb(220, 239, 68, 68), majorW))
            using (var redMinor = new Pen(Color.FromArgb(220, 239, 68, 68), 1f))
            {
                for (int i = 0; i <= 12; i++)
                {
                    float cos = TachoTickCos[i];
                    float sin = TachoTickSin[i];
                    bool isMajor = (i % 3) == 0;
                    float rInner = isMajor ? rInnerMajor : rInnerMinor;
                    Pen tp = i >= 9 ? (isMajor ? redMajor : redMinor) : (isMajor ? normMajor : normMinor);
                    g.DrawLine(tp, cx + cos * rInner, cy + sin * rInner, cx + cos * rOuter, cy + sin * rOuter);
                }
            }

            float valPx = Math.Max(10f, diam * 0.24f);
            float lblPx = Math.Max(7f, diam * 0.075f);
            DrawTextCentered(g, centerVal, cx, cy - diam * 0.05f, valPx, FontStyle.Bold, TextPrimary);
            DrawTextCentered(g, subLabel, cx, cy + diam * 0.145f, lblPx, FontStyle.Bold, activeCol);
        }

        // ---- 10. Telemetry Matrix (Bento Glass Tiles) -------------------------------

        private static void DrawMatrixGrid(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float aspect = r.Width / Math.Max(1f, r.Height);
            int cols, rows;
            if (aspect >= 2.0f) { cols = 4; rows = 1; }
            else if (aspect <= 0.62f) { cols = 1; rows = 4; }
            else { cols = 2; rows = 2; }

            float gap = Math.Max(4f, Math.Min(r.Width, r.Height) * 0.045f);
            float cellW = (r.Width - gap * (cols - 1)) / cols;
            float cellH = (r.Height - gap * (rows - 1)) / rows;

            double cpuTemp = s != null && s.HasCpuTemp ? s.CpuTempC : 0;
            double gpuTemp = s != null && s.HasGpuTemp ? s.GpuTempC : 0;
            double ramLoad = s != null && s.HasRamLoad ? s.RamLoad : 0;
            double totalW = (s != null && s.HasCpuPower ? s.CpuPowerW : 0) + (s != null && s.HasGpuPower ? s.GpuPowerW : 0);
            bool hasPwr = s != null && (s.HasCpuPower || s.HasGpuPower);

            string[] titles = { "CPU", "GPU", "RAM", hasPwr ? "PWR" : "CLK" };
            string[] values =
            {
                s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "°" : "--",
                s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "°" : "--",
                s != null && s.HasRamLoad ? RoundInt(ramLoad) + "%" : "--",
                hasPwr ? RoundInt(totalW) + "W" : now.ToString("HH:mm")
            };
            string[] subs =
            {
                s != null && s.HasCpuLoad ? RoundInt(s.CpuLoad) + "%" : "",
                s != null && s.HasGpuLoad ? RoundInt(s.GpuLoad) + "%" : "",
                s != null && s.RamTotalGb > 0.1 ? string.Format("{0:0}G", s.RamUsedGb) : "",
                hasPwr ? now.ToString("HH:mm") : now.ToString("MM/dd")
            };
            double[] fracs =
            {
                Clamp01(cpuTemp / 100.0),
                Clamp01(gpuTemp / 100.0),
                Clamp01(ramLoad / 100.0),
                hasPwr ? Clamp01(totalW / 400.0) : (now.Minute / 60.0)
            };
            Color[] colors =
            {
                accent,
                BlendColor(accent, Color.FromArgb(52, 211, 153), 0.55f),
                BlendColor(accent, Color.FromArgb(168, 85, 247), 0.55f),
                BlendColor(accent, Color.FromArgb(251, 191, 36), 0.55f)
            };

            for (int i = 0; i < 4; i++)
            {
                int col = i % cols;
                int row = i / cols;
                var tile = new RectangleF(r.Left + col * (cellW + gap), r.Top + row * (cellH + gap), cellW, cellH);
                DrawBentoTile(g, tile, titles[i], values[i], subs[i], fracs[i], colors[i]);
            }
        }

        private static void DrawBentoTile(Graphics g, RectangleF rect, string title, string value, string sub, double frac, Color color)
        {
            if (rect.Width < 16f || rect.Height < 16f) return;
            float rad = Math.Min(12f, Math.Min(rect.Width, rect.Height) * 0.18f);

            using (var bg = new LinearGradientBrush(rect, Color.FromArgb(32, 255, 255, 255), Color.FromArgb(14, 255, 255, 255), 135f))
                FillRoundedRect(g, bg, rect.X, rect.Y, rect.Width, rect.Height, rad);
            using (var border = new Pen(Color.FromArgb(46, 255, 255, 255), 1f))
                DrawRoundedRect(g, border, rect.X, rect.Y, rect.Width, rect.Height, rad);

            float padX = Math.Max(6f, rect.Width * 0.10f);
            float padY = Math.Max(5f, rect.Height * 0.10f);
            float titlePx = Math.Max(7f, Math.Min(rect.Height * 0.14f, rect.Width * 0.11f));
            float valPx = Math.Max(10f, Math.Min(rect.Height * 0.34f, rect.Width * 0.27f));

            // Status dot + title
            float dotD = Math.Max(4f, titlePx * 0.52f);
            using (var dotBr = new SolidBrush(color))
                g.FillEllipse(dotBr, rect.X + padX, rect.Y + padY + titlePx * 0.24f, dotD, dotD);
            DrawTextLeft(g, title, rect.X + padX + dotD + 4f, rect.Y + padY + titlePx * 0.5f, titlePx, FontStyle.Bold, TextMuted);

            // Big value
            DrawTextLeft(g, value, rect.X + padX, rect.Y + rect.Height * 0.52f, valPx, FontStyle.Bold, TextPrimary);

            // Mini progress bar + sub
            float barH = Math.Max(3f, rect.Height * 0.075f);
            float barY = rect.Bottom - padY - barH;
            float barW = Math.Max(10f, rect.Width - padX * 2f);
            using (var trk = new SolidBrush(Color.FromArgb(36, 255, 255, 255)))
                FillRoundedRect(g, trk, rect.X + padX, barY, barW, barH, barH * 0.5f);
            float fillW = Math.Max(barH, (float)(barW * Clamp01(frac)));
            using (var fill = new SolidBrush(color))
                FillRoundedRect(g, fill, rect.X + padX, barY, fillW, barH, barH * 0.5f);

            if (rect.Height >= 48f && rect.Width >= 72f && !string.IsNullOrEmpty(sub))
                DrawTextRight(g, sub, rect.Right - padX, rect.Y + padY + titlePx * 0.5f, Math.Max(6.5f, titlePx * 0.90f), FontStyle.Bold, ColorAlpha(color, 215));
        }

        // ---- 11. Thermal Bars (Molten Vertical / Horizontal Meters) -----------------

        private static void DrawThermalBars(Graphics g, SensorReading s, Color accent, RectangleF r, bool roundMask, DateTime now)
        {
            float aspect = r.Width / Math.Max(1f, r.Height);

            double cpuTemp = s != null && s.HasCpuTemp ? s.CpuTempC : 0;
            double gpuTemp = s != null && s.HasGpuTemp ? s.GpuTempC : 0;
            double cpuLoad = s != null && s.HasCpuLoad ? s.CpuLoad : 0;
            double gpuLoad = s != null && s.HasGpuLoad ? s.GpuLoad : 0;
            double ramLoad = s != null && s.HasRamLoad ? s.RamLoad : 0;

            string[] labels = { "CPU°", "GPU°", "CPU%", "GPU%", "RAM%" };
            string[] valTexts =
            {
                s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "°" : "--",
                s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "°" : "--",
                s != null && s.HasCpuLoad ? RoundInt(cpuLoad) + "%" : "--",
                s != null && s.HasGpuLoad ? RoundInt(gpuLoad) + "%" : "--",
                s != null && s.HasRamLoad ? RoundInt(ramLoad) + "%" : "--"
            };
            double[] fracs =
            {
                Clamp01(cpuTemp / 100.0),
                Clamp01(gpuTemp / 100.0),
                Clamp01(cpuLoad / 100.0),
                Clamp01(gpuLoad / 100.0),
                Clamp01(ramLoad / 100.0)
            };

            int count = (aspect >= 1.5f || r.Width >= 220f) ? 5 : 4;

            if (aspect <= 0.65f)
            {
                // Tall portrait: sleek horizontal thermal bars
                float headerH = r.Height * 0.14f;
                DrawTextLeft(g, "THERMAL", r.Left, r.Top + headerH * 0.5f, Math.Max(9f, r.Width * 0.10f), FontStyle.Bold, accent);
                DrawTextRight(g, now.ToString("HH:mm"), r.Right, r.Top + headerH * 0.5f, Math.Max(9f, r.Width * 0.10f), FontStyle.Bold, TextMuted);

                float areaTop = r.Top + headerH;
                float rowH = (r.Height - headerH) / count;
                for (int i = 0; i < count; i++)
                {
                    float ry = areaTop + i * rowH;
                    float lblPx = Math.Max(8f, Math.Min(rowH * 0.28f, r.Width * 0.11f));
                    DrawTextLeft(g, labels[i], r.Left, ry + rowH * 0.28f, lblPx, FontStyle.Bold, TextMuted);
                    DrawTextRight(g, valTexts[i], r.Right, ry + rowH * 0.28f, lblPx * 1.1f, FontStyle.Bold, TextPrimary);

                    float bh = Math.Max(6f, rowH * 0.28f);
                    float by = ry + rowH * 0.56f;
                    using (var trk = new SolidBrush(Color.FromArgb(34, 255, 255, 255)))
                        FillRoundedRect(g, trk, r.Left, by, r.Width, bh, bh * 0.5f);

                    float fw = Math.Max(bh, (float)(r.Width * Math.Max(0.06, fracs[i])));
                    Color cHot = ThermalColor(fracs[i], accent);
                    using (var fill = new LinearGradientBrush(new RectangleF(r.Left, by, Math.Max(2f, fw), bh), BlendColor(accent, Color.FromArgb(56, 189, 248), 0.35f), cHot, 0f))
                        FillRoundedRect(g, fill, r.Left, by, fw, bh, bh * 0.5f);
                }
            }
            else
            {
                // Square / Circular / Wide: bold vertical thermal columns
                float headerH = r.Height * 0.18f;
                float hdrPx = Math.Max(8f, Math.Min(headerH * 0.65f, r.Width * 0.08f));
                DrawTextLeft(g, "THERMAL", r.Left, r.Top + headerH * 0.45f, hdrPx, FontStyle.Bold, accent);
                DrawTextRight(g, now.ToString("HH:mm"), r.Right, r.Top + headerH * 0.45f, hdrPx, FontStyle.Bold, TextMuted);

                float barAreaTop = r.Top + headerH + Math.Max(4f, r.Height * 0.06f);
                float lblBandH = Math.Max(12f, r.Height * 0.14f);
                float valBandH = Math.Max(12f, r.Height * 0.14f);
                float trackTop = barAreaTop + valBandH;
                float trackH = Math.Max(18f, r.Bottom - lblBandH - trackTop);

                float gap = Math.Min(Math.Max(2f, r.Width * 0.045f), Math.Max(1f, r.Width / (count * 3f)));
                float colW = (r.Width - gap * (count - 1)) / count;
                if (colW < 2f) return;
                float barW = Math.Max(2f, Math.Min(colW * 0.72f, 44f));

                SolidBrush trkBr = Cache.GetBrush(Color.FromArgb(32, 255, 255, 255));
                for (int i = 0; i < count; i++)
                {
                    float cx = r.Left + i * (colW + gap) + colW * 0.5f;
                    float bx = cx - barW * 0.5f;
                    float rad = Math.Min(8f, barW * 0.35f);

                    FillRoundedRect(g, trkBr, bx, trackTop, barW, trackH, rad);

                    float fh = Math.Max(Math.Min(trackH, barW * 0.5f), (float)(trackH * Math.Max(0.08, fracs[i])));
                    float fy = trackTop + trackH - fh;
                    Color topCol = ThermalColor(fracs[i], accent);
                    using (var fill = new LinearGradientBrush(new RectangleF(bx, fy, Math.Max(2f, barW), Math.Max(2f, fh)), topCol, ColorAlpha(accent, 110), 90f))
                        FillRoundedRect(g, fill, bx, fy, barW, fh, rad);

                    float valPx = Math.Max(8f, Math.Min(valBandH * 0.78f, colW * 0.36f));
                    float lblPx = Math.Max(7f, Math.Min(lblBandH * 0.72f, colW * 0.30f));
                    DrawTextCentered(g, valTexts[i], cx, barAreaTop + valBandH * 0.45f, valPx, FontStyle.Bold, TextPrimary);
                    DrawTextCentered(g, labels[i], cx, r.Bottom - lblBandH * 0.45f, lblPx, FontStyle.Regular, TextMuted);
                }
            }
        }

        // ---- 12. Pixel Arcade HUD ---------------------------------------------------

        private static void DrawPixelArcade(Graphics g, SensorReading s, Color accent, RectangleF r, int w, int h, bool roundMask, DateTime now)
        {
            // Deep arcade cabinet navy backdrop
            g.FillRectangle(Cache.GetBrush(Color.FromArgb(11, 12, 30)), 0, 0, w, h);

            // Subtle pixel dot pattern via cached TextureBrush (1 fill instead of up to 2400 FillRectangle calls)
            int gridStep = Math.Max(8, Math.Min(16, Math.Min(w, h) / 18));
            g.FillRectangle(Cache.GetDotGridBrush(gridStep), 0, 0, w, h);

            // Stepped pixel border (skip when roundMask is active)
            if (!roundMask)
            {
                float u = Math.Max(2f, Math.Min(5f, Math.Min(r.Width, r.Height) * 0.022f));
                using (var br = new SolidBrush(accent))
                {
                    g.FillRectangle(br, r.Left + u, r.Top, r.Width - u * 2f, u);
                    g.FillRectangle(br, r.Left + u, r.Bottom - u, r.Width - u * 2f, u);
                    g.FillRectangle(br, r.Left, r.Top + u, u, r.Height - u * 2f);
                    g.FillRectangle(br, r.Right - u, r.Top + u, u, r.Height - u * 2f);
                }
            }

            float pad = Math.Max(7f, Math.Min(r.Width, r.Height) * 0.08f);
            var inner = new RectangleF(r.Left + pad, r.Top + pad, Math.Max(16f, r.Width - pad * 2f), Math.Max(16f, r.Height - pad * 2f));
            float aspect = inner.Width / Math.Max(1f, inner.Height);

            double cpuTemp = s != null && s.HasCpuTemp ? s.CpuTempC : 0;
            double gpuTemp = s != null && s.HasGpuTemp ? s.GpuTempC : 0;
            double ramLoad = s != null && s.HasRamLoad ? s.RamLoad : 0;

            Color cyan = Color.FromArgb(56, 189, 248);
            Color pink = Color.FromArgb(244, 114, 182);
            Color green = Color.FromArgb(74, 222, 128);

            if (aspect >= 1.85f)
            {
                // Wide arcade marquee: Score/Clock left, HP/MP/XP pixel bars right
                float leftW = inner.Width * 0.34f;
                float clkPx = Math.Max(12f, Math.Min(inner.Height * 0.44f, leftW * 0.30f));
                DrawMonoTextCentered(g, "1UP " + now.ToString("MM/dd"), inner.Left + leftW * 0.5f, inner.Top + inner.Height * 0.24f, Math.Max(7.5f, clkPx * 0.38f), FontStyle.Bold, accent);
                DrawMonoTextCentered(g, now.ToString("HH:mm"), inner.Left + leftW * 0.5f, inner.Top + inner.Height * 0.66f, clkPx, FontStyle.Bold, TextPrimary);

                float rightX = inner.Left + leftW + Math.Max(10f, inner.Width * 0.04f);
                float rightW = Math.Max(40f, inner.Right - rightX);
                float rowPx = Math.Max(8f, Math.Min(inner.Height * 0.22f, rightW * 0.07f));
                DrawArcadeBar(g, "CPU", s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "°" : "--", cpuTemp / 100.0, rightX, inner.Top + inner.Height * 0.22f, rightW, rowPx, pink);
                DrawArcadeBar(g, "GPU", s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "°" : "--", gpuTemp / 100.0, rightX, inner.Top + inner.Height * 0.52f, rightW, rowPx, cyan);
                DrawArcadeBar(g, "RAM", s != null && s.HasRamLoad ? RoundInt(ramLoad) + "%" : "--", ramLoad / 100.0, rightX, inner.Top + inner.Height * 0.82f, rightW, rowPx, green);
            }
            else
            {
                float hdrPx = Math.Max(8f, Math.Min(inner.Width * 0.11f, inner.Height * 0.11f));
                DrawMonoTextLeft(g, "1UP", inner.Left, inner.Top + inner.Height * 0.11f, hdrPx, FontStyle.Bold, accent);
                DrawMonoTextRight(g, now.ToString("HH:mm"), inner.Right, inner.Top + inner.Height * 0.11f, hdrPx * 1.15f, FontStyle.Bold, TextPrimary);

                // 3 pixel hearts below header
                float heartSize = Math.Max(4f, Math.Min(inner.Width * 0.055f, inner.Height * 0.06f));
                for (int i = 0; i < 3; i++)
                    DrawPixelHeart(g, inner.Left + i * (heartSize * 1.9f), inner.Top + inner.Height * 0.23f, heartSize, i < 2 ? pink : ColorAlpha(pink, 90));

                float rowPx = Math.Max(8f, Math.Min(inner.Width * 0.095f, inner.Height * 0.11f));
                DrawArcadeBar(g, "CPU", s != null && s.HasCpuTemp ? RoundInt(cpuTemp) + "°" : "--", cpuTemp / 100.0, inner.Left, inner.Top + inner.Height * 0.45f, inner.Width, rowPx, pink);
                DrawArcadeBar(g, "GPU", s != null && s.HasGpuTemp ? RoundInt(gpuTemp) + "°" : "--", gpuTemp / 100.0, inner.Left, inner.Top + inner.Height * 0.66f, inner.Width, rowPx, cyan);
                DrawArcadeBar(g, "RAM", s != null && s.HasRamLoad ? RoundInt(ramLoad) + "%" : "--", ramLoad / 100.0, inner.Left, inner.Top + inner.Height * 0.87f, inner.Width, rowPx, green);
            }
        }

        private static void DrawArcadeBar(Graphics g, string tag, string val, double frac, float x, float cy, float width, float fontPx, Color barColor)
        {
            float tagW = Math.Max(24f, fontPx * 2.5f);
            float valW = Math.Max(24f, fontPx * 2.7f);
            DrawMonoTextLeft(g, tag, x, cy, fontPx, FontStyle.Bold, barColor);
            DrawMonoTextRight(g, val, x + width, cy, fontPx, FontStyle.Bold, TextPrimary);

            float bx = x + tagW;
            float bw = Math.Max(14f, width - tagW - valW - 4f);
            float bh = Math.Max(5f, fontPx * 0.75f);
            float by = cy - bh * 0.5f;

            int blocks = Math.Max(5, Math.Min(10, (int)(bw / Math.Max(5f, bh * 0.9f))));
            float gap = Math.Max(2f, bw * 0.03f);
            float segW = Math.Max(2f, (bw - gap * (blocks - 1)) / blocks);
            int lit = Math.Max(1, (int)Math.Round(Clamp01(frac) * blocks));

            SolidBrush litBr = Cache.GetBrush(barColor);
            SolidBrush dimBr = Cache.GetBrush(Color.FromArgb(34, 255, 255, 255));
            SolidBrush hiBr = Cache.GetBrush(Color.FromArgb(95, 255, 255, 255));
            float hiH = Math.Max(1f, bh * 0.25f);
            for (int i = 0; i < blocks; i++)
            {
                float sx = bx + i * (segW + gap);
                g.FillRectangle(i < lit ? litBr : dimBr, sx, by, segW, bh);
                if (i < lit && bh >= 5f)
                    g.FillRectangle(hiBr, sx, by, segW, hiH);
            }
        }

        private static void DrawPixelHeart(Graphics g, float x, float y, float size, Color color)
        {
            float p = Math.Max(1f, size / 5f);
            using (var br = new SolidBrush(color))
            {
                g.FillRectangle(br, x + p, y, p, p);
                g.FillRectangle(br, x + p * 3f, y, p, p);
                g.FillRectangle(br, x, y + p, p * 5f, p);
                g.FillRectangle(br, x + p * 0.5f, y + p * 2f, p * 4f, p);
                g.FillRectangle(br, x + p * 1.5f, y + p * 3f, p * 2f, p);
                g.FillRectangle(br, x + p * 2f, y + p * 4f, p, p);
            }
        }

        // ---- Additional Shared Helpers ----------------------------------------------

        private static void DrawRoundedRect(Graphics g, Pen pen, float x, float y, float w, float h, float r)
        {
            if (w <= 0 || h <= 0) return;
            float d = Math.Min(r * 2f, Math.Min(w, h));
            if (d < 1f)
            {
                g.DrawRectangle(pen, x, y, w, h);
                return;
            }
            using (var path = new GraphicsPath())
            {
                path.AddArc(x, y, d, d, 180, 90);
                path.AddArc(x + w - d, y, d, d, 270, 90);
                path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                path.AddArc(x, y + h - d, d, d, 90, 90);
                path.CloseFigure();
                g.DrawPath(pen, path);
            }
        }

        private static void DrawTextRight(Graphics g, string text, float rightX, float cy, float px, FontStyle style, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            GdiCache c = Cache;
            g.DrawString(text, c.GetFont(false, px, style), c.GetBrush(color), new PointF(rightX, cy), c.FmtFar);
        }

        private static void DrawShadowTextCentered(Graphics g, string text, float cx, float cy, float px, FontStyle style, Color color)
        {
            DrawTextCentered(g, text, cx + 1.5f, cy + 1.5f, px, style, Color.FromArgb(145, 0, 0, 0));
            DrawTextCentered(g, text, cx, cy, px, style, color);
        }

        private static void DrawMonoTextCentered(Graphics g, string text, float cx, float cy, float px, FontStyle style, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            GdiCache c = Cache;
            g.DrawString(text, c.GetFont(true, px, style), c.GetBrush(color), new PointF(cx, cy), c.FmtCenter);
        }

        private static void DrawMonoTextLeft(Graphics g, string text, float x, float cy, float px, FontStyle style, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            GdiCache c = Cache;
            g.DrawString(text, c.GetFont(true, px, style), c.GetBrush(color), new PointF(x, cy), c.FmtNear);
        }

        private static void DrawMonoTextRight(Graphics g, string text, float rightX, float cy, float px, FontStyle style, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            GdiCache c = Cache;
            g.DrawString(text, c.GetFont(true, px, style), c.GetBrush(color), new PointF(rightX, cy), c.FmtFar);
        }

        private static Color ColorAlpha(Color c, int alpha)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c.R, c.G, c.B);
        }

        private static double Clamp01(double v)
        {
            if (double.IsNaN(v) || v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        private static Color ThermalColor(double frac, Color accent)
        {
            if (frac >= 0.78) return Color.FromArgb(248, 113, 113);
            if (frac >= 0.55) return BlendColor(accent, Color.FromArgb(251, 191, 36), 0.55f);
            return accent;
        }
    }
}
