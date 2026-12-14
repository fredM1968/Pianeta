using System;

namespace Pianeta.Core.Collimation {

    /// <summary>Transformée de Fourier rapide (radix 2, en place) sur des tableaux de réels et d'imaginaires.</summary>
    internal static class Fft {

        public static void Transform(double[] re, double[] im, int offset, int stride, int n) {
            // permutation par inversion des bits
            for (int i = 1, j = 0; i < n; i++) {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) {
                    int a = offset + i * stride, b = offset + j * stride;
                    double t = re[a]; re[a] = re[b]; re[b] = t;
                    t = im[a]; im[a] = im[b]; im[b] = t;
                }
            }
            for (int len = 2; len <= n; len <<= 1) {
                double ang = -2 * Math.PI / len;
                double wr = Math.Cos(ang), wi = Math.Sin(ang);
                for (int i = 0; i < n; i += len) {
                    double cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++) {
                        int a = offset + (i + k) * stride, b = offset + (i + k + len / 2) * stride;
                        double xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - xr; im[b] = im[a] - xi;
                        re[a] += xr; im[a] += xi;
                        double nr = cr * wr - ci * wi;
                        ci = cr * wi + ci * wr;
                        cr = nr;
                    }
                }
            }
        }

        /// <summary>Transformée 2D d'une grille n × n (n puissance de 2).</summary>
        public static void Transform2D(double[] re, double[] im, int n) {
            for (int y = 0; y < n; y++) Transform(re, im, y * n, 1, n);
            for (int x = 0; x < n; x++) Transform(re, im, x, n, n);
        }
    }

    /// <summary>
    /// Figure de diffraction d'un Schmidt-Cassegrain près du foyer (jalon 8) : transformée de Fourier de la pupille annulaire avec
    /// défocalisation, coma de collimation et turbulence (modes de Zernike 2 à 11 tirés à chaque image, variances de Noll).
    /// La grille est choisie pour que le pixel de la figure soit celui de la caméra : pupille de n · pix / (λ N) points.
    /// </summary>
    internal sealed class WaveSimulator {
        private readonly int n;
        private readonly double[] mask;
        private readonly double[][] modes;     // modes de Zernike 2 à 11 (normalisés, variance unité)
        private readonly double[] rho2, px, py;
        private readonly double turbK;           // (D / r0)^(5/3)
        private readonly double shiftK;          // phase (rad) par unité de coordonnée de pupille pour décaler l'image d'un pixel
        private readonly Random rng;
        public int Size => n;

        // variances résiduelles de Noll (rad² pour (D/r0)^(5/3) = 1) : Δ1 à Δ11
        private static readonly double[] Noll = { 1.0299, 0.582, 0.134, 0.111, 0.0880, 0.0648, 0.0587, 0.0525, 0.0463, 0.0401, 0.0377 };

        /// <param name="vanes">1.14.0 : branches de l'araignée d'un Newton (0 : aucune), demi-largeur en rayon de pupille, direction de la première (0 en haut, sens horaire)</param>
        public WaveSimulator(double focalRatio, double lambdaUm, double pixelUm, double obstruction, double apertureMm, double r0Mm, int seed,
                             int vanes = 0, double vaneHalfWidth = 0, double vaneAngleDeg = 0) {
            double q = pixelUm / (lambdaUm * focalRatio);       // pixel en λ/D
            n = q > 0.25 ? 128 : 256;
            double dp = n * q;                                   // diamètre de la pupille (points)
            mask = new double[n * n];
            rho2 = new double[n * n];
            px = new double[n * n];
            py = new double[n * n];
            modes = new double[10][];
            for (int j = 0; j < 10; j++) modes[j] = new double[n * n];
            for (int y = 0; y < n; y++) {
                for (int x = 0; x < n; x++) {
                    int i = y * n + x;
                    double ux = (x - n / 2.0 + 0.5) / (dp / 2), uy = (y - n / 2.0 + 0.5) / (dp / 2);
                    double r = Math.Sqrt(ux * ux + uy * uy);
                    if (r > 1 || r < obstruction) continue;
                    double t = VaneTransmission(ux, uy, vanes, vaneHalfWidth, vaneAngleDeg, 2 / dp);
                    if (t <= 0) continue;
                    double th = Math.Atan2(uy, ux), r2 = r * r;
                    mask[i] = t;
                    rho2[i] = r2;
                    px[i] = ux;
                    py[i] = uy;
                    modes[0][i] = 2 * r * Math.Cos(th);
                    modes[1][i] = 2 * r * Math.Sin(th);
                    modes[2][i] = Math.Sqrt(3) * (2 * r2 - 1);
                    modes[3][i] = Math.Sqrt(6) * r2 * Math.Sin(2 * th);
                    modes[4][i] = Math.Sqrt(6) * r2 * Math.Cos(2 * th);
                    modes[5][i] = Math.Sqrt(8) * (3 * r2 * r - 2 * r) * Math.Sin(th);
                    modes[6][i] = Math.Sqrt(8) * (3 * r2 * r - 2 * r) * Math.Cos(th);
                    modes[7][i] = Math.Sqrt(8) * r2 * r * Math.Sin(3 * th);
                    modes[8][i] = Math.Sqrt(8) * r2 * r * Math.Cos(3 * th);
                    modes[9][i] = Math.Sqrt(5) * (6 * r2 * r2 - 6 * r2 + 1);
                }
            }
            turbK = r0Mm > 0 ? Math.Pow(apertureMm / r0Mm, 5.0 / 3.0) : 0;
            shiftK = 2 * Math.PI * (dp / 2) / n;
            rng = new Random(seed);
        }

        /// <summary>
        /// Part de la surface d'un point de la pupille (côté « cell ») laissée libre par les branches de l'araignée : une branche
        /// plus fine qu'un point n'en cache qu'une partie (la figure de diffraction garde ainsi ses aigrettes, atténuées).
        /// </summary>
        private static double VaneTransmission(double x, double y, int vanes, double hw, double angleDeg, double cell) {
            if (vanes <= 0 || hw <= 0) return 1;
            double t = 1;
            for (int k = 0; k < vanes; k++) {
                double a = (angleDeg + 360.0 * k / vanes) * Math.PI / 180;
                double ux = Math.Sin(a), uy = -Math.Cos(a);
                if (x * ux + y * uy < -cell / 2) continue;           // de l'autre côté du centre
                double d = -x * uy + y * ux;                          // distance signée à l'axe de la branche
                double overlap = Math.Max(0, Math.Min(d + cell / 2, hw) - Math.Max(d - cell / 2, -hw));
                t *= Math.Max(0, 1 - overlap / cell);
            }
            return t;
        }

        private double Normal() {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        /// <summary>
        /// Figure de diffraction n × n normalisée (somme 1), centre en (n/2, n/2) sans turbulence ni décalage.
        /// w020 : défocalisation (λ) ; comaX, comaY : coma de Seidel (λ) en vecteur de l'image (y vers le bas) ;
        /// shiftX, shiftY : décalage de l'image (pixels, fraction de pixel de la position de l'étoile).
        /// </summary>
        public double[] Psf(double w020, double comaX, double comaY, bool turbulence, double shiftX = 0, double shiftY = 0) {
            var c = new double[10];
            if (turbulence && turbK > 0)
                for (int j = 0; j < 10; j++) c[j] = Normal() * Math.Sqrt((Noll[j] - Noll[j + 1]) * turbK);
            var re = new double[n * n];
            var im = new double[n * n];
            for (int i = 0; i < re.Length; i++) {
                if (mask[i] == 0) continue;
                double ph = 2 * Math.PI * (w020 * rho2[i] + rho2[i] * (comaX * px[i] + comaY * py[i])) + shiftK * (shiftX * px[i] + shiftY * py[i]);
                for (int j = 0; j < 10; j++) if (c[j] != 0) ph += c[j] * modes[j][i];
                re[i] = mask[i] * Math.Cos(ph);   // 1.14.0 : transmission (branches plus fines qu'un point de la pupille)
                im[i] = mask[i] * Math.Sin(ph);
            }
            Fft.Transform2D(re, im, n);
            // intensité, recentrée (équivalent de fftshift)
            var psf = new double[n * n];
            double sum = 0;
            int h = n / 2;
            for (int y = 0; y < n; y++) {
                int sy = (y + h) % n;
                for (int x = 0; x < n; x++) {
                    int sx = (x + h) % n;
                    double v = re[sy * n + sx] * re[sy * n + sx] + im[sy * n + sx] * im[sy * n + sx];
                    psf[y * n + x] = v;
                    sum += v;
                }
            }
            if (sum > 0) for (int i = 0; i < psf.Length; i++) psf[i] /= sum;
            return psf;
        }
    }
}
