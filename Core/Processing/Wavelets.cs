using System;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Ondelettes « à trous » (B3-spline, comme RegiStax et AstroSurface) : six couches de détails de 1, 2, 4, 8, 16 et 32 px,
    /// plus le fond. Chaque couche est renforcée par son gain après un seuillage doux qui retire le bruit.
    /// </summary>
    internal static class Wavelets {

        public const int Layers = 6;

        /// <summary>Écart-type de chaque couche pour un bruit blanc d'écart-type 1 (noyau B3).</summary>
        private static readonly double[] NoiseB3 = { 0.889, 0.200, 0.086, 0.041, 0.020, 0.010 };

        /// <summary>Lissage B3 [1 4 6 4 1] / 16 avec des trous de <paramref name="step"/> pixels (bords prolongés).</summary>
        private static void B3(float[] src, float[] dst, float[] tmp, int w, int h, int step) {
            const float k0 = 6f / 16f, k1 = 4f / 16f, k2 = 1f / 16f;
            for (int y = 0; y < h; y++) {
                int row = y * w;
                for (int x = 0; x < w; x++) {
                    int xm1 = Math.Max(0, x - step), xp1 = Math.Min(w - 1, x + step);
                    int xm2 = Math.Max(0, x - 2 * step), xp2 = Math.Min(w - 1, x + 2 * step);
                    tmp[row + x] = k0 * src[row + x] + k1 * (src[row + xm1] + src[row + xp1]) + k2 * (src[row + xm2] + src[row + xp2]);
                }
            }
            for (int y = 0; y < h; y++) {
                int ym1 = Math.Max(0, y - step) * w, yp1 = Math.Min(h - 1, y + step) * w;
                int ym2 = Math.Max(0, y - 2 * step) * w, yp2 = Math.Min(h - 1, y + 2 * step) * w;
                int row = y * w;
                for (int x = 0; x < w; x++)
                    dst[row + x] = k0 * tmp[row + x] + k1 * (tmp[ym1 + x] + tmp[yp1 + x]) + k2 * (tmp[ym2 + x] + tmp[yp2 + x]);
            }
        }

        /// <summary>
        /// Plan traité : fond + somme des couches seuillées et renforcées. <paramref name="gains"/> : renforcement ajouté
        /// (0 = couche inchangée, 1,5 = +150 %) ; <paramref name="denoise"/> : seuil en écarts-types du bruit de la couche.
        /// 1.2.1 : le bruit est mesuré couche par couche, sur l'objet seulement (le fond noir écrêté n'en a pas). Le bruit d'un
        /// empilement n'est pas « blanc » : l'interpolation et les points d'alignement le regroupent en petites plaques, 2,4 à
        /// 2,6 fois plus fortes en couche 2 que ne le prévoit la couche 1 (empilements d'AutoStakkert et de Pianeta, 25/11/2026).
        /// La mesure d'une couche est bornée entre le bruit blanc et 4 fois celui-ci : au-delà, ce sont les détails qui comptent.
        /// </summary>
        public static float[] Process(float[] plane, int w, int h, double[] gains, double[] denoise, out double noise) {
            int n = w * h;
            var current = (float[])plane.Clone();
            var next = new float[n];
            var tmp = new float[n];
            var detail = new float[n];
            var output = new float[n];
            var sample = ObjectSample(plane, n);
            var buffer = new float[sample.Length];
            noise = 0;
            for (int j = 0; j < Layers; j++) {
                B3(current, next, tmp, w, h, 1 << j);
                for (int i = 0; i < n; i++) detail[i] = current[i] - next[i];
                double layerNoise = 0;
                if (j == 0 || denoise[j] > 0) {
                    double mad = MedianAbs(detail, sample, buffer) / 0.6745;
                    if (j == 0) noise = mad / NoiseB3[0];
                    double white = noise * NoiseB3[j];
                    layerNoise = j == 0 ? mad : Math.Max(white, Math.Min(mad, 4 * white));
                }
                float t = (float)(Math.Max(0, denoise[j]) * layerNoise);
                float g = (float)(1 + gains[j]);
                for (int i = 0; i < n; i++) {
                    float d = detail[i];
                    float a = Math.Abs(d) - t;
                    if (a > 0) output[i] += g * (d > 0 ? a : -a);
                }
                var swap = current; current = next; next = swap;
            }
            for (int i = 0; i < n; i++) output[i] += current[i];
            return output;
        }

        /// <summary>Pixels de l'objet (au-dessus de 15 % du maximum), au plus 200 000, pour mesurer le bruit.</summary>
        private static int[] ObjectSample(float[] image, int n) {
            float top = Stacking.ImageMath.Percentile(image, n, 99.9);
            float thr = 0.15f * top;
            int step = Math.Max(1, n / 200000);
            var list = new System.Collections.Generic.List<int>();
            for (int i = 0; i < n; i += step) if (image[i] > thr) list.Add(i);
            if (list.Count < 100) {
                list.Clear();
                for (int i = 0; i < n; i += step) list.Add(i);
            }
            return list.ToArray();
        }

        private static double MedianAbs(float[] values, int[] sample, float[] buffer) {
            if (sample.Length == 0) return 0;
            for (int k = 0; k < sample.Length; k++) buffer[k] = Math.Abs(values[sample[k]]);
            Array.Sort(buffer, 0, sample.Length);
            return buffer[sample.Length / 2];
        }
    }
}
