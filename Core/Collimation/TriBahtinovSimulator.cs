using System;
using System.Threading.Tasks;

namespace Pianeta.Core.Collimation {

    /// <summary>
    /// Étoile vue à travers le masque tri-Bahtinov (jalon 9b), en optique ondulatoire : transformée de Fourier de la pupille
    /// masquée (fentes comprises) en 7 longueurs d'onde de 0,82 à 1,18 λ, avec la défocalisation et la coma du simulateur.
    /// Turbulence : à chaque image, les modes de Zernike 2 à 11 (variances de Noll, comme WaveSimulator) donnent à chacune des
    /// 9 zones du masque sa propre inclinaison ; l'image de chaque zone (calculée une fois, sans aberration, puis gardée en
    /// cache) se déplace d'autant, celle du cœur suit l'inclinaison moyenne. C'est ce qui agite les aigrettes les unes par
    /// rapport aux autres, et oblige à empiler plusieurs secondes d'images.
    /// Luminosité : une étoile brillante (1000 fois l'étoile des autres scènes) : le cœur sature, les aigrettes se voient.
    /// </summary>
    internal sealed class TriBahtinovSimulator {
        private static readonly double[] LambdaRel = { 0.82, 0.88, 0.94, 1.0, 1.06, 1.12, 1.18 };
        private static readonly double[] Noll = { 1.0299, 0.582, 0.134, 0.111, 0.0880, 0.0648, 0.0587, 0.0525, 0.0463, 0.0401, 0.0377 };
        public const double Brightness = 1000;

        private sealed class SubCache {
            public string Key;
            public float[][] Sub;           // image de chaque zone sans aberration (polychromatique, somme = part du flux)
            public double Tau;              // transmission du masque (surface ouverte / anneau)
        }
        private static SubCache cache;
        private static readonly object cacheLock = new object();

        private readonly SimulatorSettings s;
        private readonly Random rng;
        private readonly int n;
        private readonly double[] template;
        private readonly float[][] sub;
        private readonly double tau, refPeak, kappa, turbK;
        private readonly double[] gX = new double[9], gY = new double[9], area = new double[9];
        private readonly double[,] tX = new double[9, 10], tY = new double[9, 10];

        public SimulatorSettings Settings => s;
        public TriBahtinovMask Mask { get; }
        public int Size => n;
        /// <summary>Vrai si les images des zones viennent d'être calculées (première fois ou optique changée).</summary>
        public bool CacheBuilt { get; }

        public TriBahtinovSimulator(SimulatorSettings settings, int seed) {
            s = settings.Clone();
            rng = new Random(seed);
            double lam0 = s.LambdaUm, fn = s.N, pix = s.PixelUm;
            double lamN = lam0 * fn / pix;
            n = lamN <= 1.6 ? 512 : 1024;
            Mask = new TriBahtinovMask(s.MaskRotDeg, s.Obstruction);
            kappa = 2 * lamN;

            // images des zones (cache) : ne changent qu'avec l'optique ou l'orientation du masque
            string key = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}|{1:0.####}|{2:0.####}|{3:0.####}|{4:0.###}|{5:0.###}",
                n, fn, lam0, pix, s.Obstruction, s.MaskRotDeg);
            SubCache c;
            lock (cacheLock) {
                c = cache;
                if (c == null || c.Key != key) {
                    c = BuildSubCache(key);
                    cache = c;
                    CacheBuilt = true;
                }
            }
            sub = c.Sub;
            tau = c.Tau;

            // figure complète (cohérente) avec la défocalisation et la coma vues par l'étoile, en λ à lam0
            var coma = s.TotalComaUm();
            double cx = coma.X / lam0, cy = coma.Y / lam0, w020 = s.W020;
            template = Coherent(w020, cx, cy);

            // déplacement géométrique de l'image de chaque zone : κ × gradient moyen de W ; inclinaisons de la turbulence
            var m = Mask.Moments(240);
            for (int j = 0; j < 9; j++) {
                area[j] = m.Area[j];
                gX[j] = kappa * (2 * w020 * m.X[j] + cx * m.Cxx[j] + cy * m.Cxy[j]);
                gY[j] = kappa * (2 * w020 * m.Y[j] + cx * m.Cxy[j] + cy * m.Cyy[j]);
                for (int q = 0; q < 10; q++) {
                    tX[j, q] = kappa / (2 * Math.PI) * m.Gx[j, q];
                    tY[j, q] = kappa / (2 * Math.PI) * m.Gy[j, q];
                }
            }
            turbK = s.R0Mm > 0 ? Math.Pow(s.ApertureMm / s.R0AtLambdaMm, 5.0 / 3.0) : 0;
            // pic d'une étoile sans masque (tache d'Airy d'une pupille annulaire, flux 1) : référence de luminosité
            double q0 = pix / (lam0 * fn);
            refPeak = Math.PI / 4 * (1 - s.Obstruction * s.Obstruction) * q0 * q0;
        }

        private double Dp(double lam) => n * s.PixelUm / (lam * s.N);   // diamètre de la pupille (points) : pixel de la figure = pixel de la caméra

        /// <summary>Images des 9 zones sans aberration, 7 longueurs d'onde (63 transformées, en parallèle).</summary>
        private SubCache BuildSubCache(string key) {
            int nn = n * n;
            var acc = new double[9][];
            for (int j = 0; j < 9; j++) acc[j] = new double[nn];
            var locks = new object[9];
            for (int j = 0; j < 9; j++) locks[j] = new object();
            var open = new double[LambdaRel.Length];
            double openRef = 0, annRef = 0;
            // nombre de points ouverts par longueur d'onde (normalisation : chaque longueur d'onde pèse autant)
            for (int li = 0; li < LambdaRel.Length; li++) {
                double dp = Dp(s.LambdaUm * LambdaRel[li]);
                double cnt = 0;
                for (int y = 0; y < n; y++) {
                    double uy = (y - n / 2.0 + 0.5) / (dp / 2);
                    for (int x = 0; x < n; x++) {
                        double ux = (x - n / 2.0 + 0.5) / (dp / 2);
                        bool o = Mask.Open(ux, uy, out _);
                        if (o) cnt++;
                        if (li == 3) {
                            double r2 = ux * ux + uy * uy;
                            if (r2 <= 1 && r2 >= s.Obstruction * s.Obstruction) annRef++;
                            if (o) openRef++;
                        }
                    }
                }
                open[li] = Math.Max(1, cnt);
            }
            Parallel.For(0, LambdaRel.Length * 9, task => {
                int li = task / 9, j = task % 9;
                double dp = Dp(s.LambdaUm * LambdaRel[li]);
                var re = new double[nn];
                var im = new double[nn];
                for (int y = 0; y < n; y++) {
                    double uy = (y - n / 2.0 + 0.5) / (dp / 2);
                    for (int x = 0; x < n; x++) {
                        double ux = (x - n / 2.0 + 0.5) / (dp / 2);
                        if (Mask.Open(ux, uy, out int reg) && reg == j) re[y * n + x] = 1;
                    }
                }
                Fft.Transform2D(re, im, n);
                double norm = 1.0 / ((double)nn * open[li] * LambdaRel.Length);
                var a = acc[j];
                int h = n / 2;
                lock (locks[j]) {
                    for (int y = 0; y < n; y++) {
                        int sy = (y + h) % n;
                        for (int x = 0; x < n; x++) {
                            int i = sy * n + (x + h) % n;
                            a[y * n + x] += (re[i] * re[i] + im[i] * im[i]) * norm;
                        }
                    }
                }
            });
            var subs = new float[9][];
            for (int j = 0; j < 9; j++) {
                subs[j] = new float[nn];
                for (int i = 0; i < nn; i++) subs[j][i] = (float)acc[j][i];
            }
            return new SubCache { Key = key, Sub = subs, Tau = annRef > 0 ? openRef / annRef : 0.45 };
        }

        /// <summary>Figure complète, cohérente, polychromatique (somme 1) ; W en λ à la longueur d'onde du simulateur.</summary>
        private double[] Coherent(double w020, double cx, double cy) {
            int nn = n * n;
            var img = new double[nn];
            var lk = new object();
            Parallel.For(0, LambdaRel.Length, li => {
                double lam = s.LambdaUm * LambdaRel[li], dp = Dp(lam), k = 2 * Math.PI / LambdaRel[li];
                var re = new double[nn];
                var im = new double[nn];
                double cnt = 0;
                for (int y = 0; y < n; y++) {
                    double uy = (y - n / 2.0 + 0.5) / (dp / 2);
                    for (int x = 0; x < n; x++) {
                        double ux = (x - n / 2.0 + 0.5) / (dp / 2);
                        if (!Mask.Open(ux, uy, out _)) continue;
                        double r2 = ux * ux + uy * uy;
                        double ph = k * (w020 * r2 + r2 * (cx * ux + cy * uy));
                        re[y * n + x] = Math.Cos(ph);
                        im[y * n + x] = Math.Sin(ph);
                        cnt++;
                    }
                }
                Fft.Transform2D(re, im, n);
                double norm = 1.0 / ((double)nn * Math.Max(1, cnt) * LambdaRel.Length);
                int h = n / 2;
                var part = new double[nn];
                for (int y = 0; y < n; y++) {
                    int sy = (y + h) % n;
                    for (int x = 0; x < n; x++) {
                        int i = sy * n + (x + h) % n;
                        part[y * n + x] = (re[i] * re[i] + im[i] * im[i]) * norm;
                    }
                }
                lock (lk) { for (int i = 0; i < nn; i++) img[i] += part[i]; }
            });
            return img;
        }

        private double Normal() {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        /// <summary>Une image (zone [x0 ; x0 + w[ × [y0 ; y0 + h[ du capteur), comme DonutSimulator.Frame.</summary>
        public ushort[] Frame(int x0, int y0, int w, int h, double peak, double bias = 500, double readNoise = 8) {
            int nn = n * n;
            var canvas = new double[nn];
            double fx = s.StarX - Math.Round(s.StarX), fy = s.StarY - Math.Round(s.StarY);
            if (turbK > 0) {
                var c = new double[10];
                for (int q = 0; q < 10; q++) c[q] = Normal() * Math.Sqrt((Noll[q] - Noll[q + 1]) * turbK);
                var dx = new double[9];
                var dy = new double[9];
                double gx = 0, gy = 0, aw = 0;
                for (int j = 0; j < 9; j++) {
                    for (int q = 0; q < 10; q++) { dx[j] += c[q] * tX[j, q]; dy[j] += c[q] * tY[j, q]; }
                    gx += area[j] * dx[j]; gy += area[j] * dy[j]; aw += area[j];
                }
                if (aw > 0) { gx /= aw; gy /= aw; }
                AddShifted(template, null, fx + gx, fy + gy, 1, canvas);
                // chaque zone quitte la position du cœur pour la sienne
                for (int j = 0; j < 9; j++) {
                    AddShifted(null, sub[j], gX[j] + fx + dx[j], gY[j] + fy + dy[j], 1, canvas);
                    AddShifted(null, sub[j], gX[j] + fx + gx, gY[j] + fy + gy, -1, canvas);
                }
            } else {
                AddShifted(template, null, fx, fy, 1, canvas);
            }
            double scale = peak * Brightness * tau / Math.Max(1e-12, refPeak) * (0.85 + 0.15 * rng.NextDouble());   // scintillation
            return Render(canvas, scale, x0, y0, w, h, bias, readNoise);
        }

        /// <summary>dst(x, y) += poids × src(x − dx, y − dy), interpolation bilinéaire (hors de la grille : 0).</summary>
        private void AddShifted(double[] srcD, float[] srcF, double dx, double dy, double weight, double[] dst) {
            double sx = -dx, sy = -dy;
            int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
            double ffx = sx - ix, ffy = sy - iy;
            double w00 = weight * (1 - ffx) * (1 - ffy), w10 = weight * ffx * (1 - ffy), w01 = weight * (1 - ffx) * ffy, w11 = weight * ffx * ffy;
            int xs = Math.Max(0, -ix), xe = Math.Min(n, n - 1 - ix);      // x + ix et x + ix + 1 dans [0 ; n[
            int ys = Math.Max(0, -iy), ye = Math.Min(n, n - 1 - iy);
            for (int y = ys; y < ye; y++) {
                int r0 = (y + iy) * n + ix, r1 = r0 + n, o = y * n;
                if (srcD != null) {
                    for (int x = xs; x < xe; x++)
                        dst[o + x] += w00 * srcD[r0 + x] + w10 * srcD[r0 + x + 1] + w01 * srcD[r1 + x] + w11 * srcD[r1 + x + 1];
                } else {
                    for (int x = xs; x < xe; x++)
                        dst[o + x] += w00 * srcF[r0 + x] + w10 * srcF[r0 + x + 1] + w01 * srcF[r1 + x] + w11 * srcF[r1 + x + 1];
                }
            }
        }

        /// <summary>Image : fond, figure centrée sur la position de l'étoile, bruits de photons et de lecture, saturation.</summary>
        private ushort[] Render(double[] canvas, double scale, int x0, int y0, int w, int h, double bias, double readNoise) {
            var img = new ushort[w * h];
            int center = n / 2;
            int ox = s.SensorWidth / 2 + (int)Math.Round(s.StarX) - center - x0, oy = s.SensorHeight / 2 + (int)Math.Round(s.StarY) - center - y0;
            var table = DonutSimulator.NormalTable;
            int mask = table.Length - 1, ni = rng.Next(table.Length), stride = 2 * rng.Next(1, 16000) + 1;
            for (int y = 0; y < h; y++) {
                int cyy = y - oy;
                for (int x = 0; x < w; x++) {
                    int cxx = x - ox;
                    double v = 0;
                    if (cxx >= 0 && cxx < n && cyy >= 0 && cyy < n) v = Math.Max(0, canvas[cyy * n + cxx] * scale);
                    ni = (ni + stride) & mask;
                    double noise = Math.Sqrt(readNoise * readNoise + 4 * Math.Min(v, 1e6)) * table[ni];
                    double total = bias + v + noise;
                    img[y * w + x] = (ushort)Math.Max(0, Math.Min(65535, Math.Round(total)));
                }
            }
            return img;
        }
    }
}
