using System;

namespace Pianeta.Core {

    /// <summary>
    /// Centre d'une planète dans une image (jalon 9, suivi) : barycentre des pixels plus clairs que le fond + 30 % de l'écart
    /// fond-sommet, sur une grille d'environ 80 000 points. Le seuil coupe le bord assombri tout autour de la même façon : le
    /// centre ne dépend ni des bandes ni de l'assombrissement du bord. Coordonnées du capteur (zone et binning pris en compte).
    /// </summary>
    internal static class PlanetLocator {

        public readonly struct Result {
            public readonly bool Ok;
            public readonly double X, Y, Diameter, Coverage;   // centre (capteur), diamètre équivalent (px du capteur), part de l'image couverte
            public readonly bool TouchesEdge;
            public Result(double x, double y, double d, double cov, bool edge) { Ok = true; X = x; Y = y; Diameter = d; Coverage = cov; TouchesEdge = edge; }
        }

        public static Result Find(Frame f) {
            var px = f?.Pixels;
            if (px == null || f.Width < 16 || f.Height < 16) return default;
            int w = f.Width, h = f.Height;
            int step = Math.Max(1, (int)Math.Sqrt(w * (double)h / 80000.0));
            int nx = (w + step - 1) / step, ny = (h + step - 1) / step;
            var sample = new int[nx * ny];
            int n = 0;
            for (int y = 0; y < h; y += step)
                for (int x = 0; x < w; x += step) sample[n++] = px[y * w + x];
            Array.Sort(sample, 0, n);
            double bg = sample[(int)(0.10 * (n - 1))], top = sample[(int)(0.998 * (n - 1))];
            if (top - bg < 30) return default;
            double thr = bg + 0.3 * (top - bg);
            double sx = 0, sy = 0;
            long count = 0;
            bool edge = false;
            for (int y = 0; y < h; y += step) {
                int row = y * w;
                for (int x = 0; x < w; x += step) {
                    if (px[row + x] <= thr) continue;
                    sx += x;
                    sy += y;
                    count++;
                    if (x < step || y < step || x >= w - step || y >= h - step) edge = true;
                }
            }
            if (count < 6) return default;
            int bin = Math.Max(1, f.Binning);
            double cx = sx / count, cy = sy / count;
            double area = count * (double)step * step;
            return new Result(f.SensorX + cx * bin, f.SensorY + cy * bin, 2 * Math.Sqrt(area / Math.PI) * bin, area / (w * (double)h), edge);
        }
    }
}
