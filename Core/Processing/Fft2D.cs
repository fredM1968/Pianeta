using System;
using System.Threading.Tasks;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Transformée de Fourier 2D (jalon T2), radix 2, en flottants : lignes puis colonnes, en parallèle.
    /// Les dimensions sont des puissances de 2. Sert aux convolutions de la déconvolution.
    /// </summary>
    internal sealed class Fft2D {

        public readonly int Width, Height;
        private readonly int[] revW, revH;
        private readonly float[] cosW, sinW, cosH, sinH;

        public Fft2D(int width, int height) {
            if (!IsPow2(width) || !IsPow2(height)) throw new ArgumentException("Dimensions de la FFT : puissances de 2.");
            Width = width;
            Height = height;
            Tables(width, out revW, out cosW, out sinW);
            Tables(height, out revH, out cosH, out sinH);
        }

        public static bool IsPow2(int n) => n > 0 && (n & (n - 1)) == 0;

        public static int NextPow2(int n) {
            int p = 1;
            while (p < n) p <<= 1;
            return p;
        }

        private static void Tables(int n, out int[] rev, out float[] cos, out float[] sin) {
            rev = new int[n];
            int bits = 0;
            while ((1 << bits) < n) bits++;
            for (int i = 0; i < n; i++) {
                int r = 0;
                for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
                rev[i] = r;
            }
            cos = new float[Math.Max(1, n / 2)];
            sin = new float[Math.Max(1, n / 2)];
            for (int k = 0; k < n / 2; k++) {
                cos[k] = (float)Math.Cos(2 * Math.PI * k / n);
                sin[k] = (float)Math.Sin(2 * Math.PI * k / n);
            }
        }

        /// <summary>FFT 1D en place sur re[offset..offset+n[, im idem.</summary>
        private static void Fft1D(float[] re, float[] im, int offset, int n, int[] rev, float[] cos, float[] sin, bool inverse) {
            for (int i = 0; i < n; i++) {
                int j = rev[i];
                if (j > i) {
                    float t = re[offset + i]; re[offset + i] = re[offset + j]; re[offset + j] = t;
                    t = im[offset + i]; im[offset + i] = im[offset + j]; im[offset + j] = t;
                }
            }
            for (int len = 2; len <= n; len <<= 1) {
                int half = len >> 1, step = n / len;
                for (int i = 0; i < n; i += len) {
                    for (int k = 0; k < half; k++) {
                        float wr = cos[k * step], wi = inverse ? sin[k * step] : -sin[k * step];
                        int a = offset + i + k, b = a + half;
                        float xr = re[b] * wr - im[b] * wi, xi = re[b] * wi + im[b] * wr;
                        re[b] = re[a] - xr; im[b] = im[a] - xi;
                        re[a] += xr; im[a] += xi;
                    }
                }
            }
        }

        /// <summary>Transformée directe (inverse = false) ou inverse, normalisée par W × H pour l'inverse.</summary>
        public void Transform(float[] re, float[] im, bool inverse) {
            int w = Width, h = Height;
            Parallel.For(0, h, y => Fft1D(re, im, y * w, w, revW, cosW, sinW, inverse));
            Parallel.For(0, w, () => (new float[h], new float[h]), (x, state, buf) => {
                var (cr, ci) = buf;
                for (int y = 0; y < h; y++) { cr[y] = re[y * w + x]; ci[y] = im[y * w + x]; }
                Fft1D(cr, ci, 0, h, revH, cosH, sinH, inverse);
                for (int y = 0; y < h; y++) { re[y * w + x] = cr[y]; im[y * w + x] = ci[y]; }
                return buf;
            }, buf => { });
            if (inverse) {
                float k = 1f / (w * h);
                for (int i = 0; i < re.Length; i++) { re[i] *= k; im[i] *= k; }
            }
        }
    }
}
