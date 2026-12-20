using System;
using System.Windows;
using System.Windows.Media;
using DjGopStudio.Audio;

namespace DjGopStudio.Controls
{
    public static class OrganBrushes
    {
        public static readonly string[] ModeNames =
        {
            "01. Segmente Neon Multi-Color (50% / 15% Galben / Roșu)",
            "02. Segmente Clasic LED (Albastru → Galben → Roșu)",
            "03. Segmente Verde → Portocaliu + Vârf Roșu",
            "04. Neon Continuu Multi-Color + Vârf Roșu",
            "05. Orizontal Segmente Neon Multi-Color",
            "06. VU-Metre Studio Stereo L/R — Multi-Color",
            "07. VU-Metre Studio Stereo L/R — Albastru 60% / Galben 20% / Roșu 20%",
            "08. VU-Metre Studio Stereo L/R — Verde 60% / Galben 20% / Roșu 20%",
            "09. VU-Metre Studio Stereo L/R — Bleo 60% / Galben 20% / Roșu 20%",
            "10. VU-Metre Studio Stereo L/R — 20% Albastru/Verde/Bleo/Galben/Roșu",
            "11. VU-Metre Studio Stereo L/R — Mov 60% / Galben 20% / Roșu 20%",
            "12. Neon Continuu — Albastru 60% / Galben 20% / Roșu 20%",
            "13. Neon Continuu — Verde 60% / Galben 20% / Roșu 20%",
            "14. Neon Continuu — Bleo 60% / Galben 20% / Roșu 20%",
            "15. Neon Continuu — 20% Albastru/Verde/Bleo/Galben/Roșu"
        };

        private static Brush Freeze(byte r, byte g, byte b, byte a = 255)
        {
            var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        public static readonly Brush BgDark = Freeze(2, 6, 23);
        public static readonly Brush TrackDim = Freeze(15, 23, 42, 175);

        public static readonly Brush NeonBlue = Freeze(0, 120, 255);
        public static readonly Brush NeonBleo = Freeze(56, 220, 255);
        public static readonly Brush NeonCyan = Freeze(0, 245, 255);
        public static readonly Brush NeonGreen = Freeze(16, 255, 110);
        public static readonly Brush NeonPurple = Freeze(192, 60, 255);
        public static readonly Brush NeonYellow = Freeze(255, 230, 0);
        public static readonly Brush NeonOrange = Freeze(255, 130, 0);
        public static readonly Brush SoftRed = Freeze(185, 45, 55);
        public static readonly Brush BrightRed = Freeze(255, 25, 35);
        public static readonly Brush ClassicBlue = Freeze(59, 130, 246);

        public static Brush GetUserMultiColor(double ratio, bool isTopSegment)
        {
            if (isTopSegment) return BrightRed;
            if (ratio >= 0.65) return SoftRed;
            if (ratio >= 0.50) return NeonYellow;
            if (ratio < 0.125) return NeonBlue;
            if (ratio < 0.25) return NeonCyan;
            if (ratio < 0.375) return NeonGreen;
            return NeonPurple;
        }

        public static Brush Get60_20_20(double ratio, Brush baseBrush, bool isTopSegment)
        {
            if (isTopSegment) return BrightRed;
            if (ratio >= 0.80) return BrightRed;
            if (ratio >= 0.60) return NeonYellow;
            return baseBrush;
        }

        public static Brush Get5x20(double ratio, bool isTopSegment)
        {
            if (isTopSegment) return BrightRed;
            if (ratio >= 0.80) return BrightRed;
            if (ratio >= 0.60) return NeonYellow;
            if (ratio >= 0.40) return NeonBleo;
            if (ratio >= 0.20) return NeonGreen;
            return NeonBlue;
        }

        public static Brush GetColorForMode(int mode, double ratio, bool isTopSegment)
        {
            switch (mode)
            {
                case 0:
                case 3:
                case 4:
                case 5:
                    return GetUserMultiColor(ratio, isTopSegment);
                case 1:
                    if (isTopSegment) return BrightRed;
                    if (ratio > 0.85) return SoftRed;
                    if (ratio > 0.65) return NeonOrange;
                    if (ratio > 0.45) return NeonYellow;
                    return ClassicBlue;
                case 2:
                    if (isTopSegment) return BrightRed;
                    if (ratio > 0.80) return SoftRed;
                    if (ratio > 0.50) return NeonOrange;
                    return NeonGreen;
                case 6:
                case 11:
                    return Get60_20_20(ratio, NeonBlue, isTopSegment);
                case 7:
                case 12:
                    return Get60_20_20(ratio, NeonGreen, isTopSegment);
                case 8:
                case 13:
                    return Get60_20_20(ratio, NeonBleo, isTopSegment);
                case 9:
                case 14:
                    return Get5x20(ratio, isTopSegment);
                case 10:
                    return Get60_20_20(ratio, NeonPurple, isTopSegment);
                default:
                    return GetUserMultiColor(ratio, isTopSegment);
            }
        }

        public static bool IsContinuousMode(int mode) => mode == 3 || mode >= 11;
        public static bool IsStereoVuMode(int mode) => mode >= 5 && mode <= 10;
    }

    public class LightOrganControl : FrameworkElement
    {
        public SpectrumAnalyzer Analyzer { get; set; }
        public int Mode { get; set; } = 0;

        public LightOrganControl()
        {
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;
            ClipToBounds = true;
        }

        public void RenderFrame() => InvalidateVisual();

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 4 || h <= 4) return;

            dc.DrawRectangle(OrganBrushes.BgDark, null, new Rect(0, 0, w, h));
            if (Analyzer == null) return;

            if (OrganBrushes.IsStereoVuMode(Mode))
            {
                RenderStereoVu(dc, w, h);
                return;
            }
            if (Mode == 4)
            {
                RenderHorizontalSegmented(dc, w, h);
                return;
            }

            int n = SpectrumAnalyzer.NumBars;
            double gap = 2.0;
            double pad = 2.0;
            double barW = Math.Max(2.0, (w - pad * 2 - gap * (n - 1)) / n);
            double uh = Math.Max(8.0, h - pad * 2);

            for (int i = 0; i < n; i++)
            {
                double x = pad + i * (barW + gap);
                double v = Analyzer.Bars[i];
                double pk = Analyzer.Peaks[i];

                if (OrganBrushes.IsContinuousMode(Mode))
                {
                    if (v > 0.01)
                    {
                        double bh = v * uh;
                        int slices = Math.Max(6, (int)(bh / 3.0));
                        double sh = bh / slices;
                        for (int s = 0; s < slices; s++)
                        {
                            double ratio = ((s + 0.5) * sh) / uh;
                            bool isTop = (s == slices - 1 && v > 0.12);
                            dc.DrawRectangle(OrganBrushes.GetColorForMode(Mode, ratio, isTop), null,
                                new Rect(x, h - pad - (s + 1) * sh, barW, sh + 0.6));
                        }
                    }
                }
                else
                {
                    // Doubled segment height & thicker peak line
                    double segH = 6.0;
                    double segGap = 2.2;
                    double step = segH + segGap;
                    int maxS = Math.Max(1, (int)(uh / step));
                    int actS = (int)Math.Round(v * maxS);
                    for (int s = 0; s < actS; s++)
                    {
                        double ratio = (s + 0.5) / maxS;
                        bool isTop = (s == maxS - 1) || (s == actS - 1 && ratio >= 0.90);
                        dc.DrawRectangle(OrganBrushes.GetColorForMode(Mode, ratio, isTop), null,
                            new Rect(x, h - pad - (s + 1) * step + segGap, barW, segH));
                    }
                }

                if (pk > 0.015)
                {
                    double pkY = Math.Max(pad, h - pad - pk * uh);
                    dc.DrawRectangle(OrganBrushes.BrightRed, null, new Rect(x, pkY, barW, 5.0));
                }
            }
        }

        private void RenderHorizontalSegmented(DrawingContext dc, double w, double h)
        {
            int rows = 12;
            double pad = 2.0;
            double rGap = 2.0;
            double rowH = Math.Max(3.0, (h - pad * 2 - rGap * (rows - 1)) / rows);
            double uw = Math.Max(10.0, w - pad * 2);

            for (int r = 0; r < rows; r++)
            {
                int src = Math.Min(SpectrumAnalyzer.NumBars - 1, (r * SpectrumAnalyzer.NumBars) / rows);
                double v = Analyzer.Bars[src];
                double pk = Analyzer.Peaks[src];
                double y = h - pad - (r + 1) * rowH - r * rGap;

                double sW = 6.5, sG = 2.2, step = sW + sG;
                int maxS = Math.Max(1, (int)(uw / step));
                int actS = (int)Math.Round(v * maxS);
                for (int s = 0; s < actS; s++)
                {
                    double ratio = (s + 0.5) / maxS;
                    dc.DrawRectangle(OrganBrushes.GetUserMultiColor(ratio, s == maxS - 1), null,
                        new Rect(pad + s * step, y, sW, rowH));
                }
                if (pk > 0.015)
                {
                    double pkX = Math.Min(w - pad - 5, pad + pk * uw);
                    dc.DrawRectangle(OrganBrushes.BrightRed, null, new Rect(pkX, y, 5.0, rowH));
                }
            }
        }

        private void RenderStereoVu(DrawingContext dc, double w, double h)
        {
            double pad = 6.0;
            double barH = Math.Max(14.0, (h - pad * 3) * 0.5);
            double uw = Math.Max(20.0, w - pad * 2);
            double[] lvls = { Analyzer.PeakL, Analyzer.PeakR };

            for (int c = 0; c < 2; c++)
            {
                double y = pad + c * (barH + pad);
                dc.DrawRectangle(OrganBrushes.TrackDim, null, new Rect(pad, y, uw, barH));
                int segs = 50;
                double sw = (uw - (segs - 1) * 2.0) / segs;
                int act = (int)Math.Round(Math.Clamp(lvls[c], 0, 1) * segs);
                for (int s = 0; s < act; s++)
                {
                    double ratio = (s + 0.5) / segs;
                    dc.DrawRectangle(OrganBrushes.GetColorForMode(Mode, ratio, s == segs - 1), null,
                        new Rect(pad + s * (sw + 2.0), y + 2, sw, barH - 4));
                }
            }
        }
    }

    public class EqBandMeter : FrameworkElement
    {
        public float Level { get; set; }
        public float Peak { get; set; }
        public int Mode { get; set; } = 0;

        public void SetValues(float level, float peak, int mode)
        {
            Level = level;
            Peak = peak;
            Mode = mode;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 2 || h <= 4) return;

            double pad = 2.0;
            double uh = Math.Max(4.0, h - pad * 2);

            if (OrganBrushes.IsContinuousMode(Mode))
            {
                double bh = Math.Clamp(Level, 0f, 1f) * uh;
                if (bh > 1.0)
                {
                    int slices = Math.Max(4, (int)(bh / 2.5));
                    double sh = bh / slices;
                    for (int s = 0; s < slices; s++)
                    {
                        double ratio = ((s + 0.5) * sh) / uh;
                        dc.DrawRectangle(OrganBrushes.GetColorForMode(Mode, ratio, s == slices - 1 && Level > 0.15f), null,
                            new Rect(pad, h - pad - (s + 1) * sh, w - pad * 2, sh + 0.5));
                    }
                }
            }
            else
            {
                double segH = 4.2, segGap = 1.8, step = segH + segGap;
                int maxS = Math.Max(1, (int)(uh / step));
                int actS = (int)Math.Round(Math.Clamp(Level, 0f, 1f) * maxS);

                for (int s = 0; s < actS; s++)
                {
                    double ratio = (s + 0.5) / maxS;
                    dc.DrawRectangle(OrganBrushes.GetColorForMode(Mode, ratio, s == maxS - 1), null,
                        new Rect(pad, h - pad - (s + 1) * step + segGap, w - pad * 2, segH));
                }
            }

            if (Peak > 0.02f)
            {
                double pkY = Math.Max(pad, h - pad - Peak * uh);
                dc.DrawRectangle(OrganBrushes.BrightRed, null, new Rect(pad, pkY, w - pad * 2, 3.0));
            }
        }
    }
}
