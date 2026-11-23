using System;
using System.Collections.Generic;
using System.Linq;

namespace Pianeta.Core.Collimation {

    /// <summary>Résultat d'une mesure de collimation sur une étoile défocalisée.</summary>
    internal sealed class DonutMeasure {
        public bool Valid;
        public string Error = "";
        public double Decenter;          // distance des centres (ombre − bord) / rayon extérieur
        public double Sigma;             // incertitude (1 σ) sur le décentrement
        public double Vx, Vy;            // centre de l'ombre − centre du bord (pixels ; y vers le bas)
        public double OuterX, OuterY, OuterR, InnerX, InnerY, InnerR;   // cercles ajustés, dans l'image empilée
        public int FramesUsed, FramesTotal;
        public int StackSize;
        public float[] Stack;            // image empilée (fond soustrait), StackSize × StackSize

        public double Obstruction => OuterR > 0 ? InnerR / OuterR : 0;

        /// <summary>Direction du décalage de l'ombre, en heures (12 h en haut de l'image, 3 h à droite).</summary>
        public double ShadowClock {
            get {
                double a = Math.Atan2(Vx, -Vy) * 180 / Math.PI;
                if (a < 0) a += 360;
                double h = a / 30;
                return h < 0.5 ? h + 12 : h;
            }
        }
    }

    /// <summary>
    /// Mesure du décentrement de l'ombre du secondaire dans le donut d'une étoile défocalisée (jalon 5), sur 3 à 5 s de vidéo :
    /// 1. chaque image : fond, centroïde, netteté, vignette recentrée (couleurs de la matrice égalisées) ;
    /// 2. tri : on garde les 70 % les plus nettes (comparé sur le simulateur à « toutes les images sauf les floues » : le tri
    ///    réduit le biais dû au flou sur les petits donuts, sans perte de précision ailleurs) ;
    /// 3. recalage sous-pixel sur le centroïde et empilement ;
    /// 4. bord extérieur et bord de l'ombre repérés à mi-hauteur le long de 180 rayons, deux cercles ajustés en écartant les points
    ///    aberrants ; décentrement = distance des centres / rayon extérieur ;
    /// 5. incertitude : la mesure est refaite sur 5 sous-paquets d'images (erreur type × SigmaFactor, calé sur le simulateur).
    /// Vérifié en Python sur images simulées avec turbulence réaliste (voir NOTES_DEVELOPPEMENT, jalon 5).
    /// </summary>
    internal sealed class DonutCollector {

        private sealed class Item {
            public float[] Crop;
            public double Fx, Fy;        // part fractionnaire du centroïde
            public double Sharpness;
        }

        private readonly List<Item> items = new List<Item>();
        private readonly BayerPattern bayer;
        private int size;                // côté des vignettes (impair)
        private int total;

        private readonly int rx, ry, bx, by;    // position du rouge et du bleu dans un bloc 2 × 2

        public DonutCollector(BayerPattern bayer) {
            this.bayer = bayer;
            if (bayer != BayerPattern.None) FrameRenderer.Positions(bayer, out rx, out ry, out bx, out by);
        }

        public int Count => items.Count;
        public int Total => total;
        public double EstimatedDiameter { get; private set; }

        /// <summary>Ajoute une image ; renvoie faux si aucune étoile n'y est trouvée.</summary>
        public bool Add(Frame f) {
            total++;
            var px = f.Pixels;
            int w = f.Width, h = f.Height;
            if (!StarLocator.Find(px, w, h, out _, out double thr, out double cx, out double cy, out int lit)) return false;

            // Taille des vignettes : fixée à la première image (diamètre estimé d'après la surface éclairée, obstruction ≈ 0,37)
            if (size == 0) {
                double r = Math.Sqrt(lit / (Math.PI * (1 - 0.37 * 0.37)));
                EstimatedDiameter = 2 * r;
                size = 2 * (int)Math.Ceiling(1.3 * r + 10) + 1;
            }

            // Vignette centrée sur le centroïde, fond soustrait, couleurs égalisées
            int icx = (int)Math.Round(cx), icy = (int)Math.Round(cy), half = size / 2;
            var crop = new float[size * size];
            double[] gains = ChannelGains(px, w, h, icx, icy, half, thr, out double[] bgs);
            for (int y = 0; y < size; y++) {
                int sy0 = icy - half + y;
                if (sy0 < 0 || sy0 >= h) continue;
                for (int x = 0; x < size; x++) {
                    int sx0 = icx - half + x;
                    if (sx0 < 0 || sx0 >= w) continue;
                    int c = Channel(sx0, sy0);
                    crop[y * size + x] = (float)((px[sy0 * w + sx0] - bgs[c]) * gains[c]);
                }
            }
            items.Add(new Item { Crop = crop, Fx = cx - icx, Fy = cy - icy, Sharpness = Sharpness(crop, size) });
            return true;
        }

        /// <summary>Couleur d'un pixel : 0 rouge, 1 vert, 2 bleu ; 1 pour une caméra monochrome.</summary>
        private int Channel(int x, int y) {
            if (bayer == BayerPattern.None) return 1;
            int cx = x & 1, cy = y & 1;
            return cx == rx && cy == ry ? 0 : (cx == bx && cy == by ? 2 : 1);
        }

        /// <summary>Fond et gain de chaque couleur dans la vignette : les trois couleurs de l'étoile sont ramenées au même niveau.</summary>
        private double[] ChannelGains(ushort[] px, int w, int h, int icx, int icy, int half, double thr, out double[] bgs) {
            var lows = new List<int>[3] { new List<int>(), new List<int>(), new List<int>() };
            var highs = new double[3];
            var counts = new int[3];
            for (int y = icy - half; y <= icy + half; y++) {
                if (y < 0 || y >= h) continue;
                for (int x = icx - half; x <= icx + half; x++) {
                    if (x < 0 || x >= w) continue;
                    int c = Channel(x, y);
                    int v = px[y * w + x];
                    if (v > thr) { highs[c] += v; counts[c]++; }
                    else if (((x + y) & 3) == 0) lows[c].Add(v);
                }
            }
            bgs = new double[3];
            var levels = new double[3];
            for (int c = 0; c < 3; c++) {
                if (lows[c].Count > 0) { lows[c].Sort(); bgs[c] = lows[c][lows[c].Count / 2]; }
                levels[c] = counts[c] > 0 ? highs[c] / counts[c] - bgs[c] : 0;
            }
            if (bayer == BayerPattern.None) return new[] { 1.0, 1.0, 1.0 };
            double top = levels.Max();
            var g = new double[3];
            for (int c = 0; c < 3; c++) g[c] = levels[c] > 0 ? Math.Min(8, top / levels[c]) : 1;
            return g;
        }

        private static double Sharpness(float[] img, int size) {
            float max = 0;
            for (int i = 0; i < img.Length; i++) if (img[i] > max) max = img[i];
            double thr = 0.2 * max, g2 = 0, s2 = 0;
            for (int y = 0; y < size - 1; y++) {
                for (int x = 0; x < size - 1; x++) {
                    int i = y * size + x;
                    double v = img[i];
                    if (v <= thr) continue;
                    double gx = img[i + 1] - v, gy = img[i + size] - v;
                    g2 += gx * gx + gy * gy;
                    s2 += v * v;
                }
            }
            return s2 > 0 ? g2 / s2 : 0;
        }

        /// <summary>Facteur appliqué à l'erreur type des sous-paquets, calé sur le simulateur (erreur réelle / erreur type).</summary>
        internal const double SigmaFactor = 1.15;

        /// <summary>Mesure sur les images reçues : tri, empilement, cercles, incertitude.</summary>
        public DonutMeasure Measure(double keep = 0.7, int groups = 5) {
            var result = new DonutMeasure { FramesTotal = total };
            if (items.Count < 2 * groups) { result.Error = "trop peu d'images avec une étoile"; return result; }
            var sel = items.OrderByDescending(i => i.Sharpness).Take(Math.Max(2 * groups, (int)(items.Count * keep))).ToList();

            var all = Stack(sel);
            var m = MeasureStack(all, size);
            if (!m.Valid) return m;
            m.FramesTotal = total;
            m.FramesUsed = sel.Count;
            m.Stack = all;
            m.StackSize = size;

            var vx = new List<double>();
            var vy = new List<double>();
            for (int g = 0; g < groups; g++) {
                var part = sel.Where((it, idx) => idx % groups == g).ToList();
                var mg = MeasureStack(Stack(part), size);
                if (mg.Valid) { vx.Add(mg.Vx); vy.Add(mg.Vy); }
            }
            if (vx.Count >= 3) {
                double se = Math.Sqrt((Variance(vx) + Variance(vy)) / 2 / vx.Count);
                m.Sigma = SigmaFactor * se / m.OuterR;
            } else {
                m.Sigma = double.NaN;
            }
            return m;
        }

        private static double Variance(List<double> v) {
            double mean = v.Average();
            return v.Sum(x => (x - mean) * (x - mean)) / (v.Count - 1);
        }

        /// <summary>Recalage sous-pixel (interpolation bilinéaire) et moyenne des vignettes.</summary>
        private float[] Stack(List<Item> sel) {
            var acc = new double[size * size];
            foreach (var it in sel) {
                for (int y = 0; y < size; y++) {
                    for (int x = 0; x < size; x++) {
                        acc[y * size + x] += Bilinear(it.Crop, size, x + it.Fx, y + it.Fy);
                    }
                }
            }
            var st = new float[size * size];
            for (int i = 0; i < st.Length; i++) st[i] = (float)(acc[i] / sel.Count);
            return st;
        }

        private static double Bilinear(float[] img, int size, double x, double y) {
            if (x < 0) x = 0; else if (x > size - 1.001) x = size - 1.001;
            if (y < 0) y = 0; else if (y > size - 1.001) y = size - 1.001;
            int x0 = (int)x, y0 = (int)y;
            double fx = x - x0, fy = y - y0;
            int i = y0 * size + x0;
            return img[i] * (1 - fx) * (1 - fy) + img[i + 1] * fx * (1 - fy) + img[i + size] * (1 - fx) * fy + img[i + size + 1] * fx * fy;
        }

        /// <summary>Bords du donut sur 180 rayons et cercles ajustés.</summary>
        internal static DonutMeasure MeasureStack(float[] st, int size) {
            var m = new DonutMeasure();
            // fond : médiane du pourtour
            var border = new List<float>();
            for (int i = 0; i < size; i++) {
                for (int b = 0; b < 4; b++) {
                    border.Add(st[b * size + i]); border.Add(st[(size - 1 - b) * size + i]);
                    border.Add(st[i * size + b]); border.Add(st[i * size + size - 1 - b]);
                }
            }
            border.Sort();
            double bg = border[border.Count / 2];
            var sorted = (float[])st.Clone();
            Array.Sort(sorted);
            double hi = sorted[(int)(sorted.Length * 0.99)];
            if (hi - bg <= 0) { m.Error = "image empilée sans signal"; return m; }
            double thr = bg + 0.25 * (hi - bg);

            double sw = 0, sx = 0, sy = 0;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    double v = st[y * size + x];
                    if (v <= thr) continue;
                    sw += v - bg; sx += (v - bg) * x; sy += (v - bg) * y;
                }
            }
            if (sw <= 0) { m.Error = "étoile introuvable dans l'image empilée"; return m; }
            double c0x = sx / sw, c0y = sy / sw;

            const int nrays = 180;
            const double dr = 0.25;
            double rmax = size / 2.0 - 2;
            int nr = (int)(rmax / dr);
            var prof = new double[nr];
            var sm = new double[nr];
            var ox = new List<double>(); var oy = new List<double>();
            var ix = new List<double>(); var iy = new List<double>();
            for (int kr = 0; kr < nrays; kr++) {
                double t = 2 * Math.PI * kr / nrays, ct = Math.Cos(t), stt = Math.Sin(t);
                for (int j = 0; j < nr; j++) prof[j] = Bilinear(st, size, c0x + j * dr * ct, c0y + j * dr * stt);
                double peak = double.MinValue;
                for (int j = 0; j < nr; j++) {
                    double a = 0; int n = 0;
                    for (int q = j - 2; q <= j + 2; q++) if (q >= 0 && q < nr) { a += prof[q]; n++; }
                    sm[j] = a / n;
                    if (sm[j] > peak) peak = sm[j];
                }
                double half = bg + 0.5 * (peak - bg);
                int first = -1, last = -1, above = 0;
                for (int j = 0; j < nr; j++) {
                    if (sm[j] > half) { if (first < 0) first = j; last = j; above++; }
                }
                if (above < 4) continue;
                if (last + 1 < nr) {
                    double rOut = last * dr + dr * (sm[last] - half) / (sm[last] - sm[last + 1] + 1e-9);
                    ox.Add(c0x + rOut * ct); oy.Add(c0y + rOut * stt);
                }
                if (first > 0 && sm[0] < half) {
                    double rIn = (first - 1) * dr + dr * (half - sm[first - 1]) / (sm[first] - sm[first - 1] + 1e-9);
                    ix.Add(c0x + rIn * ct); iy.Add(c0y + rIn * stt);
                }
            }
            if (ox.Count < 30) { m.Error = "bord du donut introuvable"; return m; }
            if (ix.Count < 30) { m.Error = "ombre du secondaire introuvable (défocaliser davantage ?)"; return m; }
            if (!FitCircle(ox, oy, out double ocx, out double ocy, out double orr) || !FitCircle(ix, iy, out double icx, out double icy, out double irr)) {
                m.Error = "ajustement des cercles impossible";
                return m;
            }
            m.Valid = true;
            m.OuterX = ocx; m.OuterY = ocy; m.OuterR = orr;
            m.InnerX = icx; m.InnerY = icy; m.InnerR = irr;
            m.Vx = icx - ocx; m.Vy = icy - ocy;
            m.Decenter = Math.Sqrt(m.Vx * m.Vx + m.Vy * m.Vy) / orr;
            return m;
        }

        /// <summary>Cercle des moindres carrés (méthode de Kåsa), trois passes en écartant les points à plus de 3 écarts absolus médians.</summary>
        internal static bool FitCircle(List<double> xs, List<double> ys, out double cx, out double cy, out double r) {
            cx = cy = r = 0;
            int n = xs.Count;
            var keep = Enumerable.Repeat(true, n).ToArray();
            for (int pass = 0; pass < 3; pass++) {
                // Normales de A p = b avec A = [2x, 2y, 1], b = x² + y²
                double s11 = 0, s12 = 0, s13 = 0, s22 = 0, s23 = 0, s33 = 0, b1 = 0, b2 = 0, b3 = 0;
                int used = 0;
                for (int i = 0; i < n; i++) {
                    if (!keep[i]) continue;
                    double a1 = 2 * xs[i], a2 = 2 * ys[i], bb = xs[i] * xs[i] + ys[i] * ys[i];
                    s11 += a1 * a1; s12 += a1 * a2; s13 += a1; s22 += a2 * a2; s23 += a2; s33 += 1;
                    b1 += a1 * bb; b2 += a2 * bb; b3 += bb;
                    used++;
                }
                if (used < 10) return false;
                double det = s11 * (s22 * s33 - s23 * s23) - s12 * (s12 * s33 - s23 * s13) + s13 * (s12 * s23 - s22 * s13);
                if (Math.Abs(det) < 1e-12) return false;
                double p1 = (b1 * (s22 * s33 - s23 * s23) - s12 * (b2 * s33 - s23 * b3) + s13 * (b2 * s23 - s22 * b3)) / det;
                double p2 = (s11 * (b2 * s33 - s23 * b3) - b1 * (s12 * s33 - s23 * s13) + s13 * (s12 * b3 - b2 * s13)) / det;
                double p3 = (s11 * (s22 * b3 - b2 * s23) - s12 * (s12 * b3 - b2 * s13) + b1 * (s12 * s23 - s22 * s13)) / det;
                cx = p1; cy = p2;
                double rr = p3 + cx * cx + cy * cy;
                if (rr <= 0) return false;
                r = Math.Sqrt(rr);
                // résidus et écart absolu médian
                var res = new double[n];
                var kept = new List<double>();
                for (int i = 0; i < n; i++) {
                    res[i] = Math.Sqrt((xs[i] - cx) * (xs[i] - cx) + (ys[i] - cy) * (ys[i] - cy)) - r;
                    if (keep[i]) kept.Add(res[i]);
                }
                kept.Sort();
                double med = kept[kept.Count / 2];
                var dev = kept.Select(v => Math.Abs(v - med)).OrderBy(v => v).ToList();
                double mad = 1.4826 * dev[dev.Count / 2] + 1e-6;
                for (int i = 0; i < n; i++) keep[i] = Math.Abs(res[i]) < 3 * mad + 0.05;
            }
            return true;
        }
    }
}
