using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Déconvolution de Richardson-Lucy (jalon T2). La tache de diffraction est celle d'un télescope à obstruction centrale
    /// (figure d'Airy, échantillonnée au F/D et à la taille des pixels) élargie par un flou gaussien qui représente la
    /// turbulence : c'est lui qui domine sur une vidéo planétaire. Calcul limité à la zone de l'objet, par FFT.
    /// </summary>
    internal static class Deconvolution {

        private const int Margin = 24;      // autour de l'objet
        private const int Pad = 48;         // prolongement par reflet (pas de bord franc pour la FFT)
        private const float Epsilon = 1e-4f;

        /// <summary>Tache de diffraction normalisée (somme 1), carrée, de côté impair <paramref name="size"/>.</summary>
        public static float[] Psf(double focalRatio, double pixelUm, double obstruction, double seeingFwhmPx, out int size,
                                  double lambdaUm = 0.55) {
            // Airy avec obstruction, suréchantillonnée 5 fois puis moyennée sur chaque pixel
            double scale = pixelUm / (lambdaUm * Math.Max(1, focalRatio));        // argument : x = π r scale (r en pixels)
            double firstRing = 1.22 / scale;
            int ra = Math.Max(1, (int)Math.Ceiling(3 * firstRing));               // trois anneaux
            double eps = Math.Max(0, Math.Min(0.8, obstruction));
            const int over = 5;
            int na = 2 * ra + 1;
            var airy = new double[na * na];
            for (int y = 0; y < na; y++)
                for (int x = 0; x < na; x++) {
                    double sum = 0;
                    for (int sy = 0; sy < over; sy++)
                        for (int sx = 0; sx < over; sx++) {
                            double dx = x - ra + (sx + 0.5) / over - 0.5, dy = y - ra + (sy + 0.5) / over - 0.5;
                            double r = Math.Sqrt(dx * dx + dy * dy);
                            double u = Math.PI * r * scale;
                            double a;
                            if (u < 1e-9) a = 1;
                            else {
                                double j = 2 * BesselJ1(u) / u;
                                double je = eps > 0 ? 2 * BesselJ1(eps * u) / (eps * u) : 0;
                                a = (j - eps * eps * je) / (1 - eps * eps);
                            }
                            sum += a * a;
                        }
                    airy[y * na + x] = sum;
                }

            // Flou gaussien de la turbulence
            double sigma = Math.Max(0, seeingFwhmPx) / 2.3548;
            int rg = sigma < 0.2 ? 0 : (int)Math.Ceiling(3 * sigma);
            int r0 = ra + rg;
            size = 2 * r0 + 1;
            var k = new double[size * size];
            if (rg == 0) {
                for (int y = 0; y < na; y++) for (int x = 0; x < na; x++) k[(y + rg) * size + x + rg] = airy[y * na + x];
            } else {
                var g = new double[2 * rg + 1];
                for (int i = -rg; i <= rg; i++) g[i + rg] = Math.Exp(-i * i / (2 * sigma * sigma));
                for (int y = 0; y < na; y++)
                    for (int x = 0; x < na; x++) {
                        double v = airy[y * na + x];
                        if (v == 0) continue;
                        for (int gy = 0; gy <= 2 * rg; gy++)
                            for (int gx = 0; gx <= 2 * rg; gx++)
                                k[(y + gy) * size + x + gx] += v * g[gy] * g[gx];
                    }
            }
            double total = 0;
            foreach (double v in k) total += v;
            var psf = new float[k.Length];
            for (int i = 0; i < k.Length; i++) psf[i] = (float)(k[i] / total);
            return psf;
        }

        /// <summary>Fonction de Bessel J1 (approximation de Numerical Recipes, erreur &lt; 1e-7).</summary>
        public static double BesselJ1(double x) {
            double ax = Math.Abs(x);
            if (ax < 8.0) {
                double y = x * x;
                double a1 = x * (72362614232.0 + y * (-7895059235.0 + y * (242396853.1 + y * (-2972611.439 + y * (15704.48260 + y * (-30.16036606))))));
                double a2 = 144725228442.0 + y * (2300535178.0 + y * (18583304.74 + y * (99447.43394 + y * (376.9991397 + y * 1.0))));
                return a1 / a2;
            } else {
                double z = 8.0 / ax, y = z * z, xx = ax - 2.356194491;
                double a1 = 1.0 + y * (0.183105e-2 + y * (-0.3516396496e-4 + y * (0.2457520174e-5 + y * (-0.240337019e-6))));
                double a2 = 0.04687499995 + y * (-0.2002690873e-3 + y * (0.8449199096e-5 + y * (-0.88228987e-6 + y * 0.105787412e-6)));
                double ans = Math.Sqrt(0.636619772 / ax) * (Math.Cos(xx) * a1 - z * Math.Sin(xx) * a2);
                return x < 0 ? -ans : ans;
            }
        }

        /// <summary>
        /// Richardson-Lucy : u ← u · K ⊗ (d / K ⊗ u), la tache K étant symétrique. Seule la zone de l'objet (plus une marge)
        /// est traitée ; le reste de l'image est rendu tel quel.
        /// </summary>
        public static float[] RichardsonLucy(float[] lum, int w, int h, float[] psf, int psfSize, int iterations, CancellationToken ct = default) {
            var output = (float[])lum.Clone();
            if (iterations <= 0) return output;
            int n = w * h;

            // zone de l'objet : au-dessus de 5 % du maximum, plus une marge
            float top = Stacking.ImageMath.Percentile(lum, n, 99.9);
            float thr = 0.05f * top;
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (lum[y * w + x] > thr) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            if (x1 < x0) return output;
            x0 = Math.Max(0, x0 - Margin); y0 = Math.Max(0, y0 - Margin);
            x1 = Math.Min(w - 1, x1 + Margin); y1 = Math.Min(h - 1, y1 + Margin);
            int rw = x1 - x0 + 1, rh = y1 - y0 + 1;
            int pad = Math.Max(Pad, psfSize);
            int fw = Fft2D.NextPow2(rw + 2 * pad), fh = Fft2D.NextPow2(rh + 2 * pad);
            int fn = fw * fh;
            var fft = new Fft2D(fw, fh);

            // données prolongées par reflet sur tout le tableau de la FFT
            var d = new float[fn];
            for (int y = 0; y < fh; y++) {
                int sy = y0 + Mirror(y - pad, rh);
                for (int x = 0; x < fw; x++) {
                    int sx = x0 + Mirror(x - pad, rw);
                    d[y * fw + x] = Math.Max(0, lum[sy * w + sx]) + Epsilon;
                }
            }

            // spectre de la tache, centrée sur (0, 0)
            var pr = new float[fn];
            var pi = new float[fn];
            int pc = psfSize / 2;
            for (int y = 0; y < psfSize; y++)
                for (int x = 0; x < psfSize; x++) {
                    int ty = (y - pc + fh) % fh, tx = (x - pc + fw) % fw;
                    pr[ty * fw + tx] += psf[y * psfSize + x];
                }
            fft.Transform(pr, pi, false);

            var u = (float[])d.Clone();
            var re = new float[fn];
            var im = new float[fn];
            void Convolve(float[] src) {
                Array.Copy(src, re, fn);
                Array.Clear(im, 0, fn);
                fft.Transform(re, im, false);
                for (int i = 0; i < fn; i++) {
                    float a = re[i], b = im[i];
                    re[i] = a * pr[i] - b * pi[i];
                    im[i] = a * pi[i] + b * pr[i];
                }
                fft.Transform(re, im, true);
            }
            var ratio = new float[fn];
            for (int it = 0; it < iterations; it++) {
                ct.ThrowIfCancellationRequested();
                Convolve(u);
                for (int i = 0; i < fn; i++) ratio[i] = d[i] / Math.Max(re[i], 1e-7f);
                Convolve(ratio);
                for (int i = 0; i < fn; i++) {
                    float v = u[i] * re[i];
                    u[i] = v > 0 ? v : 0;
                }
            }

            for (int y = 0; y < rh; y++)
                for (int x = 0; x < rw; x++)
                    output[(y0 + y) * w + x0 + x] = u[(y + pad) * fw + x + pad] - Epsilon;
            return output;
        }

        /// <summary>
        /// 1.9.0 : filtre de Wiener, G = H / (H² + K), H étant la fonction de transfert de la tache (réelle : tache symétrique).
        /// Une passe ; K règle le compromis entre netteté et bruit (K petit : plus de détails fins, puis une texture au voisinage
        /// de la coupure optique). Même zone et même prolongement par reflet que Richardson-Lucy. Essais sur l'empilement de
        /// Jupiter de Fred (06/02/2026, F/30) : tache optique et flou de 4 px, K = 1e-3 : détails de 1 à 3 px renforcés ×2 à ×4,
        /// sans texture ni anneau au bord ; K = 1e-4 : texture régulière visible.
        /// </summary>
        public static float[] Wiener(float[] lum, int w, int h, float[] psf, int psfSize, double k, CancellationToken ct = default) {
            var output = (float[])lum.Clone();
            if (!Zone(lum, w, h, psfSize, out int x0, out int y0, out int rw, out int rh, out int pad, out int fw, out int fh)) return output;
            int fn = fw * fh;
            var fft = new Fft2D(fw, fh);
            var re = new float[fn];
            var im = new float[fn];
            for (int y = 0; y < fh; y++) {
                int sy = y0 + Mirror(y - pad, rh);
                for (int x = 0; x < fw; x++) re[y * fw + x] = lum[sy * w + x0 + Mirror(x - pad, rw)];
            }
            ct.ThrowIfCancellationRequested();
            fft.Transform(re, im, false);

            // fonction de transfert de la tache, centrée sur (0, 0)
            var hr = new float[fn];
            var hi = new float[fn];
            int pc = psfSize / 2;
            for (int y = 0; y < psfSize; y++)
                for (int x = 0; x < psfSize; x++) {
                    int ty = (y - pc + fh) % fh, tx = (x - pc + fw) % fw;
                    hr[ty * fw + tx] += psf[y * psfSize + x];
                }
            fft.Transform(hr, hi, false);
            float kf = (float)Math.Max(1e-9, k);
            for (int i = 0; i < fn; i++) {
                float hv = hr[i];
                float g = hv / (hv * hv + kf);
                re[i] *= g;
                im[i] *= g;
            }
            ct.ThrowIfCancellationRequested();
            fft.Transform(re, im, true);
            for (int y = 0; y < rh; y++)
                for (int x = 0; x < rw; x++)
                    output[(y0 + y) * w + x0 + x] = re[(y + pad) * fw + x + pad];
            return output;
        }

        /// <summary>Zone de l'objet (au-dessus de 5 % du maximum, plus une marge) et taille de la FFT avec son prolongement.</summary>
        private static bool Zone(float[] lum, int w, int h, int psfSize, out int x0, out int y0, out int rw, out int rh, out int pad, out int fw, out int fh) {
            int n = w * h;
            float top = Stacking.ImageMath.Percentile(lum, n, 99.9);
            float thr = 0.05f * top;
            x0 = w; y0 = h;
            int x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (lum[y * w + x] > thr) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            rw = rh = pad = fw = fh = 0;
            if (x1 < x0) return false;
            x0 = Math.Max(0, x0 - Margin); y0 = Math.Max(0, y0 - Margin);
            x1 = Math.Min(w - 1, x1 + Margin); y1 = Math.Min(h - 1, y1 + Margin);
            rw = x1 - x0 + 1; rh = y1 - y0 + 1;
            pad = Math.Max(Pad, psfSize);
            fw = Fft2D.NextPow2(rw + 2 * pad); fh = Fft2D.NextPow2(rh + 2 * pad);
            return true;
        }

        /// <summary>Indice ramené dans [0, n[ par reflets successifs (… 2 1 0 | 0 1 2 … n−1 | n−1 n−2 …).</summary>
        private static int Mirror(int i, int n) {
            int period = 2 * n;
            int j = ((i % period) + period) % period;
            return j < n ? j : period - 1 - j;
        }
    }
}
