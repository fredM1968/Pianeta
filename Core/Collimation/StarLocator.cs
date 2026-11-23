using System;
using System.Collections.Generic;

namespace Pianeta.Core.Collimation {

    /// <summary>Position d'une étoile (donut ou point) dans le repère du capteur, en pixels non binnés.</summary>
    internal readonly struct StarSpot {
        public readonly bool Ok;
        public readonly double X, Y;          // centroïde, repère du capteur
        public readonly double Diameter;      // diamètre estimé d'après la surface éclairée (obstruction ≈ 0,37)
        public readonly long Ticks;           // horodatage (Stopwatch)

        public StarSpot(double x, double y, double diameter, long ticks) {
            Ok = true; X = x; Y = y; Diameter = diameter; Ticks = ticks;
        }
    }

    /// <summary>Repérage rapide de l'étoile sur toute l'image : fond, seuil, centroïde (jalon 6, suivi en direct).</summary>
    internal static class StarLocator {

        /// <summary>
        /// Fond (médiane d'un échantillon), seuil à 25 % entre fond et niveau haut, centroïde pondéré des pixels au-dessus du seuil.
        /// Renvoie faux si rien ne se détache du fond (écart inférieur à 50 ADU) ou si moins de 20 pixels sont éclairés.
        /// </summary>
        public static bool Find(ushort[] px, int w, int h, out double bg, out double thr, out double cx, out double cy, out int lit, int minLit = 20) {
            bg = thr = cx = cy = 0;
            lit = 0;
            if (px == null || w < 16 || h < 16 || px.Length < w * h) return false;
            int step = Math.Max(1, w * h / 20000);
            var sample = new List<int>(w * h / step + 1);
            for (int i = 0; i < w * h; i += step) sample.Add(px[i]);
            sample.Sort();
            bg = sample[sample.Count / 2];
            double hi = sample[Math.Min(sample.Count - 1, (int)(sample.Count * 0.995))];
            int imax = 0;
            for (int i = 0; i < w * h; i++) if (px[i] > imax) imax = px[i];
            hi = Math.Max(hi, bg + 0.5 * (imax - bg));
            if (hi - bg < 50) return false;
            thr = bg + 0.25 * (hi - bg);

            double sw = 0, sx = 0, sy = 0;
            for (int y = 0; y < h; y++) {
                int row = y * w;
                for (int x = 0; x < w; x++) {
                    int v = px[row + x];
                    if (v <= thr) continue;
                    double wt = v - bg;
                    sw += wt; sx += wt * x; sy += wt * y;
                    lit++;
                }
            }
            if (sw <= 0 || lit < minLit) return false;
            cx = sx / sw;
            cy = sy / sw;
            return true;
        }

        /// <summary>Étoile d'une image, dans le repère du capteur (6 pixels éclairés suffisent : étoile au point comprise).</summary>
        public static StarSpot Locate(Frame f, long ticks) {
            if (f == null || !Find(f.Pixels, f.Width, f.Height, out _, out _, out double cx, out double cy, out int lit, 6)) return default;
            int bin = Math.Max(1, f.Binning);
            double d = 2 * Math.Sqrt(lit / (Math.PI * (1 - 0.37 * 0.37)));
            return new StarSpot(f.SensorX + cx * bin, f.SensorY + cy * bin, d * bin, ticks);
        }
    }
}
