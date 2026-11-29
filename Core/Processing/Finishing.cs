using Pianeta.Core.Stacking;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Finitions (jalon T5), après le traitement et avant les niveaux : bord du disque (assombrissement compensé), compression
    /// des grandes échelles (comme HDRMultiscaleTransform de PixInsight), contraste local (comme LocalHistogramEqualization).
    /// Essais sur la dérotation de six images du 06/02/2026 traitée par Fred : mesuré sur le disque, le contraste des détails
    /// de 1 à 6 px passe de 0,023 à 0,035 avec les trois (version Photoshop de Fred : 0,029), et le bord devient franc.
    /// Le bord, l'image traitée le tient déjà (flou de 1,7 px) : c'est l'assombrissement vers le bord qui le fondait dans le noir.
    /// </summary>
    internal static class Finishing {

        public static bool Active(ProcessSettings s) => DiskActive(s) || s.FinishMoons > 0.001;

        private static bool DiskActive(ProcessSettings s) => s.FinishLimb > 0.001 || s.FinishLocal > 0.001 || s.FinishHdr > 0.001;

        /// <summary>
        /// Finitions de l'image <paramref name="core"/> (plans entrelacés, valeurs non bornées). <paramref name="o"/> : contour
        /// (T3), ou null ; <paramref name="edgeSigma"/> et <paramref name="edgeK"/> : flou et assombrissement du bord mesurés sur
        /// l'image traitée (<see cref="LimbFit.EdgeShape"/>). 1.7.1 : <paramref name="soft"/>, la même image sans déconvolution ni
        /// renforcement (<see cref="ProcessEngine.ApplySoft"/>), et <paramref name="outside"/>, le poids « hors de la planète »
        /// (<see cref="OutsideWeight"/>) : satellites et fond reprennent leur aspect naturel. Rend <paramref name="core"/>
        /// lui-même s'il n'y a rien à faire.
        /// </summary>
        public static float[] Apply(float[] core, int w, int h, int planes, ProcessSettings s, DiskOutline o, bool edgeOk, double edgeSigma, double edgeK,
                                    float[] soft = null, float[] outside = null) {
            if (!Active(s)) return core;
            var outp = DiskActive(s) ? Disk(core, w, h, planes, s, o, edgeOk, edgeSigma, edgeK) : core;
            if (s.FinishMoons > 0.001 && soft != null && outside != null && soft.Length == core.Length && outside.Length == w * h) {
                if (ReferenceEquals(outp, core)) outp = (float[])core.Clone();
                float k = (float)Math.Min(1, s.FinishMoons);
                for (int i = 0; i < outside.Length; i++) {
                    float t = outside[i] * k;
                    if (t <= 0) continue;
                    for (int c = 0; c < planes; c++) {
                        int j = i * planes + c;
                        outp[j] += t * (soft[j] - outp[j]);
                    }
                }
            }
            return outp;
        }

        /// <summary>Bord, grandes échelles et contraste local (jalon T5).</summary>
        private static float[] Disk(float[] core, int w, int h, int planes, ProcessSettings s, DiskOutline o, bool edgeOk, double edgeSigma, double edgeK) {
            int n = w * h;
            float[] rho = o != null ? Rho(o, w, h) : null;
            // tout se fait sur la luminance ; l'écart est ajouté aux trois couleurs (un facteur par couleur amplifiait les
            // franges colorées du bord, dues au reste de dispersion atmosphérique)
            var lum = new float[n];
            for (int i = 0; i < n; i++) {
                float sum = 0;
                for (int c = 0; c < planes; c++) sum += core[i * planes + c];
                lum[i] = sum / planes;
            }
            Bounds(lum, n, rho, out double lo, out double hi);
            if (hi - lo < 1e-6) return core;
            var l2 = (float[])lum.Clone();
            // 1. bord du disque : le disque prend un assombrissement moindre, μ^(k(1−s)), avec le même flou
            if (s.FinishLimb > 0.001 && rho != null && edgeOk) Limb(l2, n, rho, o.A, lo, edgeSigma, edgeK, Math.Min(1, s.FinishLimb));
            // 2. grandes échelles ; 3. contraste local
            if (s.FinishHdr > 0.001) Hdr(l2, w, h, lo, hi, rho, Math.Min(1, s.FinishHdr), Math.Max(3, Math.Min(7, s.FinishHdrLayers)));
            if (s.FinishLocal > 0.001) Clahe(l2, w, h, lo, hi, rho, s.FinishLocalRadius, s.FinishLocalLimit, Math.Min(1, s.FinishLocal));
            var outp = (float[])core.Clone();
            for (int i = 0; i < n; i++) {
                float dl = l2[i] - lum[i];
                if (dl == 0) continue;
                for (int c = 0; c < planes; c++) outp[i * planes + c] += dl;
            }
            return outp;
        }

        /// <summary>
        /// 1.7.1 : poids « hors de la planète » (0 sur la planète, 1 au-delà), pris sur l'image d'origine : la planète est la
        /// plus grande tache claire (au-dessus de 15 % entre le fond et le haut, après un flou de 2 px), anneaux de Saturne
        /// compris, sans contour ni éphémérides. Fondu entre 3 % et 12 % du rayon équivalent au-delà de son bord (5 à 22 px
        /// pour Jupiter à F/30), comme les satellites nets de la dérotation. Null si rien ne ressemble à une planète entière
        /// (Lune, paysage : la tache touche le bord de l'image).
        /// </summary>
        public static float[] OutsideWeight(float[] lum, int w, int h) {
            int n = w * h;
            if (n < 64) return null;
            var blur = new float[n];
            var tmp = new float[n];
            ImageMath.Gaussian(lum, blur, tmp, w, h, 2.0);
            double sky = ImageMath.Percentile(blur, n, 10), top = ImageMath.Percentile(blur, n, 99.9);
            if (top - sky <= 1e-9) return null;
            float thr = (float)(sky + 0.15 * (top - sky));
            // plus grande tache claire (4-connexité)
            var label = new int[n];
            var queue = new int[n];
            int best = 0, bestArea = 0, next = 0;
            bool bestTouches = false;
            for (int start = 0; start < n; start++) {
                if (label[start] != 0 || blur[start] <= thr) continue;
                next++;
                int head = 0, tail = 0, area = 0;
                bool touches = false;
                queue[tail++] = start;
                label[start] = next;
                while (head < tail) {
                    int p = queue[head++];
                    area++;
                    int x = p % w, y = p / w;
                    if (x == 0 || y == 0 || x == w - 1 || y == h - 1) touches = true;
                    if (x > 0 && label[p - 1] == 0 && blur[p - 1] > thr) { label[p - 1] = next; queue[tail++] = p - 1; }
                    if (x < w - 1 && label[p + 1] == 0 && blur[p + 1] > thr) { label[p + 1] = next; queue[tail++] = p + 1; }
                    if (y > 0 && label[p - w] == 0 && blur[p - w] > thr) { label[p - w] = next; queue[tail++] = p - w; }
                    if (y < h - 1 && label[p + w] == 0 && blur[p + w] > thr) { label[p + w] = next; queue[tail++] = p + w; }
                }
                if (area > bestArea) { bestArea = area; best = next; bestTouches = touches; }
            }
            if (bestArea < 50 || bestTouches || bestArea > n / 2) return null;
            double radius = Math.Sqrt(bestArea / Math.PI);
            // distance au bord de la planète (chanfrein 1 – √2, deux passes)
            const float Far = 1e9f, Diag = 1.41421356f;
            var d = new float[n];
            for (int p = 0; p < n; p++) d[p] = label[p] == best ? 0 : Far;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) {
                    int p = y * w + x;
                    float v = d[p];
                    if (v == 0) continue;
                    if (x > 0) v = Math.Min(v, d[p - 1] + 1);
                    if (y > 0) {
                        v = Math.Min(v, d[p - w] + 1);
                        if (x > 0) v = Math.Min(v, d[p - w - 1] + Diag);
                        if (x < w - 1) v = Math.Min(v, d[p - w + 1] + Diag);
                    }
                    d[p] = v;
                }
            for (int y = h - 1; y >= 0; y--)
                for (int x = w - 1; x >= 0; x--) {
                    int p = y * w + x;
                    float v = d[p];
                    if (v == 0) continue;
                    if (x < w - 1) v = Math.Min(v, d[p + 1] + 1);
                    if (y < h - 1) {
                        v = Math.Min(v, d[p + w] + 1);
                        if (x < w - 1) v = Math.Min(v, d[p + w + 1] + Diag);
                        if (x > 0) v = Math.Min(v, d[p + w - 1] + Diag);
                    }
                    d[p] = v;
                }
            var weight = new float[n];
            double d0 = 0.03 * radius, span = Math.Max(1, 0.09 * radius);
            for (int p = 0; p < n; p++) weight[p] = d[p] <= d0 ? 0f : (float)Smooth((d[p] - d0) / span);
            return weight;
        }

        /// <summary>Rayon elliptique de chaque pixel, en rayons équatoriaux du contour.</summary>
        private static float[] Rho(DiskOutline o, int w, int h) {
            double t = o.Theta * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t), q = o.Q > 0 ? o.Q : 1, a = o.A;
            var rho = new float[w * h];
            Parallel.For(0, h, y => {
                for (int x = 0; x < w; x++) {
                    double dx = x - o.Cx, dy = y - o.Cy;
                    double u = -dx * c - dy * s, v = dx * s - dy * c;
                    rho[y * w + x] = (float)(Math.Sqrt(u * u + v * v / (q * q)) / a);
                }
            });
            return rho;
        }

        private static double Smooth(double t) {
            t = t < 0 ? 0 : (t > 1 ? 1 : t);
            return t * t * (3 - 2 * t);
        }

        /// <summary>Fond du ciel (médiane loin du disque) et haut du disque (99,9 %).</summary>
        private static void Bounds(float[] lum, int n, float[] rho, out double lo, out double hi) {
            if (rho != null) {
                var sky = new List<float>();
                var disk = new List<float>();
                for (int i = 0; i < n; i += 3) {
                    if (rho[i] > 1.35f) sky.Add(lum[i]);
                    else if (rho[i] < 0.9f) disk.Add(lum[i]);
                }
                if (sky.Count > 100 && disk.Count > 100) {
                    sky.Sort();
                    disk.Sort();
                    lo = sky[sky.Count / 2];
                    hi = disk[(int)(0.999 * (disk.Count - 1))];
                    return;
                }
            }
            lo = ImageMath.Percentile(lum, n, 1.0);
            hi = ImageMath.Percentile(lum, n, 99.95);
        }

        /// <summary>
        /// Bord du disque : facteur D′(ρ)/D(ρ) appliqué à la luminance au-dessus du fond <paramref name="sky"/> (le creux sombre
        /// laissé par les ondelettes autour du disque n'est pas amplifié).
        /// </summary>
        private static void Limb(float[] lum, int n, float[] rho, double a, double sky, double sigma, double k, double strength) {
            var db = LimbFit.ProfileTable(sigma / a, k);
            var dp = LimbFit.ProfileTable(sigma / a, k * (1 - strength));
            Parallel.For(0, n, i => {
                double r = rho[i];
                if (r > 1.45) return;
                double f = LimbFit.Lookup(dp, r) / Math.Max(LimbFit.Lookup(db, r), 1e-6);
                f = f < 1 ? 1 : (f > 4 ? 4 : f);
                double d = lum[i] - sky;
                if (f > 1 && d > 0) lum[i] = (float)(sky + d * f);
            });
        }

        /// <summary>
        /// Grandes échelles (comme HDRMultiscaleTransform) : la luminance est divisée par sa composante lisse (résidu des
        /// ondelettes au-delà de 2^n px), à la puissance <paramref name="strength"/>. Rien près du bord : le fond noir y entre
        /// dans les grandes échelles et y ferait un anneau clair.
        /// </summary>
        private static void Hdr(float[] lum, int w, int h, double lo, double hi, float[] rho, double strength, int layers) {
            int n = w * h;
            var res = AtrousResidual(lum, w, h, layers);
            double sum = 0;
            long cnt = 0;
            for (int i = 0; i < n; i++) {
                double t = (lum[i] - lo) / (hi - lo);
                if (t > 0.3) { sum += res[i]; cnt++; }
            }
            if (cnt == 0) return;
            double rd = sum / cnt;
            Parallel.For(0, n, i => {
                double t = (lum[i] - lo) / (hi - lo);
                double m = Smooth((t - 0.05) / 0.15) * (rho != null ? Smooth((0.97 - rho[i]) / 0.12) : Smooth((t - 0.3) / 0.3));
                if (m <= 0) return;
                double ratio = Math.Pow(rd / Math.Max(res[i], 0.05 * rd), strength);
                ratio = ratio < 0.5 ? 0.5 : (ratio > 3 ? 3 : ratio);
                lum[i] = (float)(lum[i] * (1 + m * (ratio - 1)));
            });
        }

        /// <summary>Lissage en ondelettes à trous (B3) sur <paramref name="layers"/> couches, bords en miroir.</summary>
        private static float[] AtrousResidual(float[] src, int w, int h, int layers) {
            var a = (float[])src.Clone();
            var tmp = new float[a.Length];
            float[] k = { 1 / 16f, 4 / 16f, 6 / 16f, 4 / 16f, 1 / 16f };
            for (int j = 0; j < layers; j++) {
                int step = 1 << j;
                var cur = a;
                Parallel.For(0, h, y => {
                    for (int x = 0; x < w; x++) {
                        float s = 0;
                        for (int t = -2; t <= 2; t++) s += k[t + 2] * cur[y * w + Mirror(x + t * step, w)];
                        tmp[y * w + x] = s;
                    }
                });
                var o = new float[a.Length];
                Parallel.For(0, h, y => {
                    for (int x = 0; x < w; x++) {
                        float s = 0;
                        for (int t = -2; t <= 2; t++) s += k[t + 2] * tmp[Mirror(y + t * step, h) * w + x];
                        o[y * w + x] = s;
                    }
                });
                a = o;
            }
            return a;
        }

        private static int Mirror(int i, int n) {
            if (n == 1) return 0;
            while (i < 0 || i >= n) i = i < 0 ? -i : 2 * (n - 1) - i;
            return i;
        }

        /// <summary>
        /// Contraste local (comme LocalHistogramEqualization) : égalisation d'histogramme limitée (CLAHE) par tuiles de
        /// 2 × <paramref name="radius"/> px, 256 classes, correspondances interpolées entre les centres des tuiles ; fond et
        /// bord du disque protégés ; mélange à <paramref name="amount"/>.
        /// </summary>
        private static void Clahe(float[] lum, int w, int h, double lo, double hi, float[] rho, double radius, double limit, double amount) {
            int n = w * h;
            int T = Math.Max(16, (int)Math.Round(2 * radius));
            int nx = Math.Max(1, (w + T - 1) / T), ny = Math.Max(1, (h + T - 1) / T);
            var t = new float[n];
            var bin = new byte[n];
            for (int i = 0; i < n; i++) {
                double v = (lum[i] - lo) / (hi - lo);
                v = v < 0 ? 0 : (v > 1 ? 1 : v);
                t[i] = (float)v;
                bin[i] = (byte)Math.Min(255, (int)(v * 255));
            }
            var maps = new float[ny, nx, 256];
            Parallel.For(0, ny * nx, ti => {
                int ty = ti / nx, tx = ti % nx;
                var hist = new double[256];
                int count = 0;
                for (int y = ty * T; y < Math.Min(h, (ty + 1) * T); y++)
                    for (int x = tx * T; x < Math.Min(w, (tx + 1) * T); x++) { hist[bin[y * w + x]]++; count++; }
                double clip = Math.Max(1.0, Math.Max(1.0, limit) * count / 256.0), excess = 0;
                for (int b = 0; b < 256; b++) if (hist[b] > clip) { excess += hist[b] - clip; hist[b] = clip; }
                double add = excess / 256.0, cum = 0, first = 0, total = 0;
                for (int b = 0; b < 256; b++) total += hist[b] + add;
                for (int b = 0; b < 256; b++) {
                    cum += hist[b] + add;
                    if (b == 0) first = cum;
                    maps[ty, tx, b] = (float)((cum - first) / Math.Max(total - first, 1e-9));
                }
            });
            Parallel.For(0, h, y => {
                double fy = Math.Max(0, Math.Min(ny - 1, (y + 0.5) / T - 0.5));
                int y0 = (int)fy, y1 = Math.Min(y0 + 1, ny - 1);
                double ay = fy - y0;
                for (int x = 0; x < w; x++) {
                    int i = y * w + x;
                    double m = Smooth((t[i] - 0.05) / 0.15) * (rho != null ? Smooth((1.0 - rho[i]) / 0.06) : 1);
                    if (m <= 0) continue;
                    double fx = Math.Max(0, Math.Min(nx - 1, (x + 0.5) / T - 0.5));
                    int x0 = (int)fx, x1 = Math.Min(x0 + 1, nx - 1);
                    double ax = fx - x0;
                    int b = bin[i];
                    double v = maps[y0, x0, b] * (1 - ax) * (1 - ay) + maps[y0, x1, b] * ax * (1 - ay)
                             + maps[y1, x0, b] * (1 - ax) * ay + maps[y1, x1, b] * ax * ay;
                    double t2 = t[i] + amount * m * (v - t[i]);
                    lum[i] = (float)(lo + t2 * (hi - lo));
                }
            });
        }
    }
}
