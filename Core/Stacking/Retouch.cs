using System;
using System.Threading.Tasks;

namespace Pianeta.Core.Stacking {

    /// <summary>Retouche rapide de l'empilement, pour juger le résultat (le vrai traitement viendra avec le module Traitement).</summary>
    internal sealed class RetouchSettings {
        /// <summary>Équilibre des couleurs : moyenne du rouge et du bleu ramenée à celle du vert, sur l'objet.</summary>
        public bool Balance = true;
        /// <summary>Force du renforcement (1 = réglage de départ ; 0 = aucun).</summary>
        public double Strength = 1;
        /// <summary>Échelle de base du renforcement (px) : environ 1,5 à F/30, moins quand l'image est moins échantillonnée.</summary>
        public double Scale = 1.5;

        public RetouchSettings Clone() => (RetouchSettings)MemberwiseClone();
    }

    internal static class Retouch {

        /// <summary>Gains des quatre échelles du renforcement (σ, 2σ, 4σ, 8σ), réglés sur les vidéos de Jupiter de Fred.</summary>
        private static readonly double[] ScaleGains = { 1.0, 4.0, 2.5, 0.6 };

        /// <summary>Copie retouchée de l'empilement (mêmes unités).</summary>
        public static float[] Apply(StackResult s, RetouchSettings r) {
            int w = s.Width, h = s.Height, planes = s.Planes, n = w * h;
            var data = s.Data;
            var o = new float[data.Length];
            var gains = r.Balance && planes == 3 ? ColorGains(s) : new float[] { 1, 1, 1 };
            Parallel.For(0, planes, c => {
                var plane = new float[n];
                for (int i = 0; i < n; i++) plane[i] = data[i * planes + c] * gains[c];
                if (r.Strength > 0.001) Sharpen(plane, w, h, r.Strength, r.Scale);
                for (int i = 0; i < n; i++) o[i * planes + c] = plane[i];
            });
            return o;
        }

        /// <summary>Renforcement multi-échelle (masque flou à quatre échelles, proche des ondelettes de RegiStax).</summary>
        private static void Sharpen(float[] p, int w, int h, double strength, double sigma) {
            int n = w * h;
            var current = (float[])p.Clone();
            var blur = new float[n];
            var tmp = new float[n];
            var detail = new float[n];
            for (int k = 0; k < ScaleGains.Length; k++) {
                ImageMath.Gaussian(current, blur, tmp, w, h, Math.Max(0.3, sigma) * (1 << k));
                float g = (float)ScaleGains[k];
                for (int i = 0; i < n; i++) detail[i] += g * (current[i] - blur[i]);
                var swap = current; current = blur; blur = swap;
            }
            float s = (float)strength;
            for (int i = 0; i < n; i++) p[i] += s * detail[i];
        }

        /// <summary>Gains rouge, vert, bleu qui donnent au disque une moyenne neutre (« monde gris »).</summary>
        public static float[] ColorGains(StackResult s) {
            int n = s.Width * s.Height;
            var d = s.Data;
            float thr = s.Black + 0.3f * (s.White - s.Black);
            double r = 0, g = 0, b = 0;
            for (int i = 0; i < n; i++) {
                int o = i * 3;
                float l = (d[o] + d[o + 1] + d[o + 2]) * (1f / 3f);
                if (l <= thr) continue;
                r += d[o] - s.Black; g += d[o + 1] - s.Black; b += d[o + 2] - s.Black;
            }
            if (r <= 0 || g <= 0 || b <= 0) return new float[] { 1, 1, 1 };
            return new float[] { (float)Math.Min(4, g / r), 1, (float)Math.Min(4, g / b) };
        }

        /// <summary>Image 8 bits BGR pour l'écran : noir et blanc donnés, échelle linéaire.</summary>
        public static byte[] ToBgr24(float[] data, int w, int h, int planes, float black, float white) {
            int n = w * h;
            var o = new byte[n * 3];
            float k = 255f / Math.Max(1e-6f, white - black);
            for (int i = 0; i < n; i++) {
                if (planes == 3) {
                    int s = i * 3;
                    o[s] = Byte(data[s + 2], black, k);
                    o[s + 1] = Byte(data[s + 1], black, k);
                    o[s + 2] = Byte(data[s], black, k);
                } else {
                    byte v = Byte(data[i], black, k);
                    o[i * 3] = v; o[i * 3 + 1] = v; o[i * 3 + 2] = v;
                }
            }
            return o;
        }

        private static byte Byte(float v, float black, float k) {
            float t = (v - black) * k;
            return t <= 0 ? (byte)0 : (t >= 255 ? (byte)255 : (byte)(t + 0.5f));
        }
    }
}
