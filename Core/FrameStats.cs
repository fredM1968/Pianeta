using System;

namespace Pianeta.Core {

    /// <summary>
    /// Mesures d'une image brute pour l'histogramme et le réglage automatique (jalon 4) :
    /// niveau du « pic » (centile 99,97 %, insensible à quelques pixels chauds), maximum, part de pixels saturés.
    /// Calculées sur tous les pixels bruts (les quatre couleurs de la matrice de Bayer comprises) : c'est la couleur
    /// la plus forte qui sature la première.
    /// </summary>
    internal sealed class FrameStats {

        public const int FineBins = 4096;
        public const int DisplayBins = 128;
        /// <summary>Part des pixels les plus brillants ignorée pour le pic : 0,03 % (une centaine de pixels en 640 × 480).</summary>
        public const double PeakTopFraction = 0.0003;

        public long Index;
        public int Width, Height;
        public int FullScale;
        public int Max;
        public double Peak;               // ADU
        public long Saturated;            // pixels à 99 % de la pleine échelle ou plus
        public long Pixels;
        public int[] Bins;                // DisplayBins classes, de 0 à la pleine échelle
        public double ExposureMs;
        public int Gain;
        public int SettledFrames;

        public double PeakFraction => FullScale > 0 ? Peak / FullScale : 0;
        public double MaxFraction => FullScale > 0 ? (double)Max / FullScale : 0;
        public double SaturatedFraction => Pixels > 0 ? (double)Saturated / Pixels : 0;

        /// <summary>Pleine échelle d'une image : 2^bits − 1, ou 65 535 si le pilote a déjà mis les données sur 16 bits.</summary>
        public static int FullScaleOf(int bitDepth, int max) {
            int fs = bitDepth >= 1 && bitDepth < 16 ? (1 << bitDepth) - 1 : 65535;
            return max > fs ? 65535 : fs;
        }

        /// <summary>Zone centrale d'une image : côté égal à « fraction » du côté de l'image, coins sur des pixels pairs
        /// (la matrice de Bayer reste en phase). Renvoie [x0 ; x1[ × [y0 ; y1[.</summary>
        public static (int X0, int Y0, int X1, int Y1) CentralWindow(int w, int h, double fraction) {
            if (fraction >= 0.999 || fraction <= 0) return (0, 0, w, h);
            int cw = Math.Max(16, (int)(w * fraction)) & ~1, ch = Math.Max(16, (int)(h * fraction)) & ~1;
            cw = Math.Min(cw, w & ~1);
            ch = Math.Min(ch, h & ~1);
            int x0 = ((w - cw) / 2) & ~1, y0 = ((h - ch) / 2) & ~1;
            return (x0, y0, x0 + cw, y0 + ch);
        }

        /// <param name="fraction">Zone de mesure : côté de la zone centrale rapporté à celui de l'image (1 : image entière).</param>
        public static FrameStats Compute(Frame f, double fraction = 1) {
            int w = f.Width, h = f.Height;
            var px = f.Pixels;
            if (px == null || w <= 0 || h <= 0 || px.Length < w * h) return null;
            var (x0, y0, x1, y1) = CentralWindow(w, h, fraction);
            int n = (x1 - x0) * (y1 - y0);
            if (n <= 0) return null;

            int max = 0;
            for (int y = y0; y < y1; y++) {
                int row = y * w;
                for (int x = x0; x < x1; x++) if (px[row + x] > max) max = px[row + x];
            }
            int fs = FullScaleOf(f.BitDepth, max);

            // Histogramme fin : 4 096 classes de la pleine échelle
            var fine = new int[FineBins];
            long div = (long)fs + 1;
            int satLevel = (int)Math.Ceiling(fs * 0.99);
            long sat = 0;
            for (int y = y0; y < y1; y++) {
                int row = y * w;
                for (int x = x0; x < x1; x++) {
                    int v = px[row + x];
                    fine[(int)(v * (long)FineBins / div)]++;
                    if (v >= satLevel) sat++;
                }
            }

            // Pic : centile haut, interpolé dans sa classe
            long top = Math.Max(1, (long)Math.Round(n * PeakTopFraction));
            long acc = 0;
            double peak = 0;
            for (int b = FineBins - 1; b >= 0; b--) {
                acc += fine[b];
                if (acc >= top) {
                    peak = (b + 0.5) * div / FineBins;
                    break;
                }
            }
            peak = Math.Min(peak, max);

            var bins = new int[DisplayBins];
            int group = FineBins / DisplayBins;
            for (int b = 0; b < FineBins; b++) bins[b / group] += fine[b];

            return new FrameStats {
                Index = f.Index, Width = f.Width, Height = f.Height, FullScale = fs, Max = max, Peak = peak,
                Saturated = sat, Pixels = n, Bins = bins, ExposureMs = f.ExposureMs, Gain = f.Gain,
                SettledFrames = f.SettledFrames
            };
        }
    }
}
