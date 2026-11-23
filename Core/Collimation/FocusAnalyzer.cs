using System;
using System.Collections.Generic;
using System.Linq;

namespace Pianeta.Core.Collimation {

    /// <summary>Optique de la mesure au foyer : F/D effectif (Barlow comprise), longueur d'onde, pixel (binning compris), obstruction.</summary>
    internal readonly struct FocusOptics {
        public readonly double N, LambdaUm, PixelUm, Obstruction;

        public FocusOptics(double n, double lambdaUm, double pixelUm, double obstruction) {
            N = n;
            LambdaUm = lambdaUm;
            PixelUm = pixelUm;
            Obstruction = obstruction > 0.05 && obstruction < 0.6 ? obstruction : 0.37;
        }

        public bool Valid => N > 0 && LambdaUm > 0 && PixelUm > 0;

        /// <summary>λ N / pixel (px) : le rayon du premier anneau sombre vaut environ 1,22 fois cette valeur.</summary>
        public double LamN => Valid ? LambdaUm * N / PixelUm : 0;

        /// <summary>Pas du moteur par λ de défocalisation W020, d'après la pente de la courbe en V (px de diamètre par pas).</summary>
        public double StepsPerLambda(double slopePxPerStep) => slopePxPerStep > 0 ? 8 * N * LambdaUm / (slopePxPerStep * PixelUm) : double.NaN;
    }

    /// <summary>Résultat d'une mesure de coma au foyer (jalon 8).</summary>
    internal sealed class FocusMeasure {
        public bool Valid;
        public string Error = "";
        public double AsymX, AsymY;      // dissymétrie du premier anneau : premier harmonique de l'intensité, sans unité
        public double Strehl;            // pic / flux de l'empilement, rapporté à celui d'une figure parfaite passée par la même chaîne
        public double W131X, W131Y;      // coma (λ, coefficient de Seidel), vecteur de l'image (y vers le bas), vers l'aigrette
        public double Sigma;             // incertitude (1 σ) par axe (λ)
        public double LamN, R1, R2;      // λN/pixel ; rayons intérieur et extérieur de l'anneau analysé (px)
        public int FramesUsed, FramesTotal, Saturated;
        public int StackSize;
        public float[] Stack;            // image empilée, fond soustrait, StackSize × StackSize, pic au centre

        public double W131 => Math.Sqrt(W131X * W131X + W131Y * W131Y);

        /// <summary>Direction de la coma (heures, 12 h en haut) : côté de l'aigrette, le même que le côté épais du donut.</summary>
        public double Clock => SimulatorSettings.ClockOf(W131X, W131Y);
    }

    /// <summary>
    /// Mesure de la coma au foyer (jalon 8), d'après la dissymétrie du premier anneau de diffraction. Calée en Python sur des
    /// images simulées en optique ondulatoire (pupille annulaire ε = 0,37, turbulence de Kolmogorov, bruits), voir NOTES_DEVELOPPEMENT :
    /// 1. chaque image : pic (maximum des paires de pixels voisins, insensible à un pixel chaud), sommet parabolique, fond et
    ///    couleurs de la matrice égalisés, vignette de ± 5 λN recalée sur le pic par interpolation bilinéaire ;
    /// 2. TOUTES les images sont empilées (garder les plus piquées biaise fortement la mesure vers zéro) ;
    /// 3. dissymétrie : premier harmonique de l'intensité dans l'anneau de 1,02 à 2,39 λN ; Strehl S de l'empilement
    ///    (pic / flux dans 4 λN, rapporté à celui d'une figure parfaite) ;
    /// 4. W131 = dissymétrie / (1,24 S^1,32) : la turbulence étale l'anneau, S en corrige l'effet (sans biais de r0 = 60 à 200 mm) ;
    /// 5. incertitude : 5 sous-paquets d'images.
    /// Il faut λN/pixel ≥ 3 : une Barlow (×2,5 au moins à F/10 avec des pixels de 3,75 µm).
    /// Fenêtre glissante possible (« point de coma » en direct) : seules les dernières images comptent.
    /// </summary>
    internal sealed class FocusCollector {

        public const double MinLamN = 3.0;
        public const double MinStrehl = 0.3;
        public const int Groups = 5;
        private const int MaxSharpness = 20000;

        private readonly BayerPattern bayer;
        private readonly int rx, ry, bx, by;
        private readonly FocusOptics optics;
        private readonly double lamN;
        private readonly int half, size;
        private readonly int window;
        private readonly double[][] groupSum = new double[Groups][];
        private readonly int[] groupCount = new int[Groups];
        private readonly Queue<(float[] Crop, int Group)> ring = new Queue<(float[], int)>();
        private long accepted;
        private int total, saturated, edge, noStar;
        private int[][] ringBuf = new int[3][];
        private readonly int[] ringLen = new int[3];

        /// <summary>Netteté de chaque image retenue : pic / flux dans 4 λN (mise au point fine).</summary>
        public readonly List<double> Sharpness = new List<double>();

        public FocusCollector(BayerPattern bayer, FocusOptics optics, int window = 0) {
            this.bayer = bayer;
            this.optics = optics;
            this.window = Math.Max(0, window);
            if (bayer != BayerPattern.None) FrameRenderer.Positions(bayer, out rx, out ry, out bx, out by);
            lamN = optics.LamN;
            half = (int)Math.Ceiling(5 * Math.Max(1, lamN));
            size = 2 * half + 1;
            for (int g = 0; g < Groups; g++) groupSum[g] = new double[size * size];
        }

        public int Count => groupCount.Sum();
        public int Total => total;
        public int Saturated => saturated;
        public double LamN => lamN;

        /// <summary>Raison la plus fréquente des images écartées, pour le message d'erreur.</summary>
        public string RejectReason =>
            saturated >= Math.Max(edge, noStar) && saturated > 0 ? "étoile saturée : réduis la pose ou le gain"
            : edge >= noStar && edge > 0 ? "étoile trop près du bord de l'image (centre-la ou agrandis la zone)"
            : noStar > 0 ? "étoile introuvable ou trop faible" : "";

        private int Channel(int x, int y) {
            if (bayer == BayerPattern.None) return 1;
            int cx = x & 1, cy = y & 1;
            return cx == rx && cy == ry ? 0 : (cx == bx && cy == by ? 2 : 1);
        }

        /// <summary>Ajoute une image ; faux si elle est écartée (pas d'étoile, saturée, trop près du bord).</summary>
        public bool Add(Frame f) {
            total++;
            var px = f.Pixels;
            int w = f.Width, h = f.Height;
            if (px == null || w < size + 8 || h < size + 8) { edge++; return false; }

            // 1. Pic : maximum des paires de pixels voisins (horizontales)
            int best = -1, pxBest = 0, pyBest = 0, max = 0;
            for (int y = 0; y < h; y++) {
                int row = y * w;
                int a = px[row];
                if (a > max) max = a;
                for (int x = 0; x < w - 1; x++) {
                    int b = px[row + x + 1];
                    if (b > max) max = b;
                    int m = a < b ? a : b;
                    if (m > best) { best = m; pxBest = x; pyBest = y; }
                    a = b;
                }
            }
            int ix = pxBest, iy = pyBest;
            if (px[iy * w + ix + 1] > px[iy * w + ix]) ix++;
            int m0 = half + 2;          // marge de la vignette de travail
            if (ix - m0 < 0 || iy - m0 < 0 || ix + m0 >= w || iy + m0 >= h) { edge++; return false; }

            // Saturation : un pixel du cœur au plafond
            int sat = (int)(0.97 * FrameStats.FullScaleOf(f.BitDepth, max));
            for (int y = iy - 1; y <= iy + 1; y++)
                for (int x = ix - 1; x <= ix + 1; x++)
                    if (px[y * w + x] >= sat) { saturated++; return false; }

            // 2. Fond (et bruit) de chaque couleur : carré creux de half + 3 à half + 8 autour du pic
            int rIn = half + 3, rOut = half + 8;
            int cap = (2 * rOut + 1) * (2 * rOut + 1);
            for (int c = 0; c < 3; c++) { if (ringBuf[c] == null || ringBuf[c].Length < cap) ringBuf[c] = new int[cap]; ringLen[c] = 0; }
            for (int y = Math.Max(0, iy - rOut); y <= Math.Min(h - 1, iy + rOut); y++) {
                int dy = Math.Abs(y - iy);
                for (int x = Math.Max(0, ix - rOut); x <= Math.Min(w - 1, ix + rOut); x++) {
                    if (Math.Max(Math.Abs(x - ix), dy) < rIn) continue;
                    int c = Channel(x, y);
                    ringBuf[c][ringLen[c]++] = px[y * w + x];
                }
            }
            var bg = new double[3];
            double noise = 0;
            for (int c = 0; c < 3; c++) {
                if (ringLen[c] == 0) continue;
                Array.Sort(ringBuf[c], 0, ringLen[c]);
                bg[c] = MedianSorted(ringBuf[c], ringLen[c]);
                if (c == 1) {
                    var dev = new double[ringLen[c]];
                    for (int i = 0; i < dev.Length; i++) dev[i] = Math.Abs(ringBuf[c][i] - bg[c]);
                    Array.Sort(dev);
                    noise = 1.4826 * MedianSorted(dev, dev.Length);
                }
            }
            if (ringLen[1] < 20) { edge++; return false; }
            if (bayer == BayerPattern.None) bg[0] = bg[2] = bg[1];
            if (best - bg[1] < 8 * noise + 20) { noStar++; return false; }

            // Gains des couleurs : les trois couleurs de l'étoile ramenées au même niveau (cœur de rayon 2 λN)
            var gain = new[] { 1.0, 1.0, 1.0 };
            if (bayer != BayerPattern.None) {
                var lvl = new double[3];
                var cnt = new int[3];
                int rc = (int)Math.Ceiling(2 * lamN);
                for (int y = iy - rc; y <= iy + rc; y++)
                    for (int x = ix - rc; x <= ix + rc; x++) {
                        if ((x - ix) * (x - ix) + (y - iy) * (y - iy) > rc * rc) continue;
                        int c = Channel(x, y);
                        lvl[c] += px[y * w + x] - bg[c];
                        cnt[c]++;
                    }
                for (int c = 0; c < 3; c++) lvl[c] = cnt[c] > 0 ? lvl[c] / cnt[c] : 0;
                if (lvl.All(v => v > 0)) {
                    double mean = lvl.Average();
                    for (int c = 0; c < 3; c++) gain[c] = mean / lvl[c];
                }
            }

            // 3. Vignette de travail (fond soustrait, couleurs égalisées) autour du pic
            int pm = 2 * m0 + 1;
            var p = new double[pm * pm];
            for (int y = 0; y < pm; y++) {
                int sy = iy - m0 + y;
                for (int x = 0; x < pm; x++) {
                    int sx = ix - m0 + x;
                    int c = Channel(sx, sy);
                    p[y * pm + x] = (px[sy * w + sx] - bg[c]) * gain[c];
                }
            }

            // Netteté : paire du pic / flux dans 4 λN
            int pc = m0, pairX = pc - (ix - pxBest);
            double pair = Math.Min(p[pc * pm + pairX], p[pc * pm + pairX + 1]);
            double flux = 0, r4 = 4 * lamN;
            for (int y = 0; y < pm; y++)
                for (int x = 0; x < pm; x++)
                    if ((x - pc) * (x - pc) + (y - pc) * (y - pc) <= r4 * r4) flux += p[y * pm + x];
            if (flux > 0 && Sharpness.Count < MaxSharpness) Sharpness.Add(pair / flux);

            // 4. Sommet parabolique, recalage bilinéaire
            double sxp = pc + Para(p[pc * pm + pc - 1], p[pc * pm + pc], p[pc * pm + pc + 1]);
            double syp = pc + Para(p[(pc - 1) * pm + pc], p[pc * pm + pc], p[(pc + 1) * pm + pc]);
            var crop = new float[size * size];
            for (int y = 0; y < size; y++) {
                double yy = syp + y - half;
                int y0 = (int)Math.Floor(yy);
                double fy = yy - y0;
                for (int x = 0; x < size; x++) {
                    double xx = sxp + x - half;
                    int x0 = (int)Math.Floor(xx);
                    double fx = xx - x0;
                    int i = y0 * pm + x0;
                    crop[y * size + x] = (float)(p[i] * (1 - fx) * (1 - fy) + p[i + 1] * fx * (1 - fy) + p[i + pm] * (1 - fx) * fy + p[i + pm + 1] * fx * fy);
                }
            }

            // 5. Empilement par sous-paquets (fenêtre glissante : les plus anciennes images sortent)
            int g = (int)(accepted % Groups);
            accepted++;
            var sum = groupSum[g];
            for (int i = 0; i < crop.Length; i++) sum[i] += crop[i];
            groupCount[g]++;
            if (window > 0) {
                ring.Enqueue((crop, g));
                while (ring.Count > window) {
                    var old = ring.Dequeue();
                    var s2 = groupSum[old.Group];
                    for (int i = 0; i < old.Crop.Length; i++) s2[i] -= old.Crop[i];
                    groupCount[old.Group]--;
                }
            }
            return true;
        }

        /// <summary>Sommet d'une parabole passant par trois points (décalage de −0,5 à 0,5).</summary>
        private static double Para(double a, double b, double c) {
            double d = a - 2 * b + c;
            return d >= 0 ? 0 : Math.Max(-0.5, Math.Min(0.5, 0.5 * (a - c) / d));
        }

        private static double MedianSorted(int[] v, int n) => n % 2 == 1 ? v[n / 2] : 0.5 * (v[n / 2 - 1] + v[n / 2]);
        private static double MedianSorted(double[] v, int n) => n % 2 == 1 ? v[n / 2] : 0.5 * (v[n / 2 - 1] + v[n / 2]);

        /// <summary>Netteté moyenne des « keep » images les plus piquées (mise au point fine).</summary>
        public double TopSharpness(double keep = 0.3) {
            if (Sharpness.Count == 0) return double.NaN;
            var s = Sharpness.OrderByDescending(v => v).ToList();
            int n = Math.Max(1, (int)(keep * s.Count));
            return s.Take(n).Average();
        }

        /// <summary>Empilement de toutes les images retenues (ou de la fenêtre) et mesure de la coma.</summary>
        public FocusMeasure Measure() {
            var m = new FocusMeasure {
                FramesTotal = total, Saturated = saturated, LamN = lamN, R1 = 1.02 * lamN, R2 = 2.39 * lamN, StackSize = size
            };
            int n = Count;
            m.FramesUsed = n;
            if (!optics.Valid) { m.Error = "F/D effectif, longueur d'onde ou taille des pixels inconnus"; return m; }
            if (lamN < MinLamN) {
                m.Error = string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                    "échantillonnage trop faible (λN/pixel = {0:0.0}, il faut {1:0} au moins) : mets une Barlow et choisis-la dans la liste", lamN, MinLamN);
                return m;
            }
            if (n < 30) {
                string why = RejectReason;
                m.Error = $"{n} images exploitables seulement (30 au moins){(why.Length > 0 ? " : " + why : "")}";
                return m;
            }
            var st = new double[size * size];
            for (int g = 0; g < Groups; g++) {
                var s = groupSum[g];
                for (int i = 0; i < st.Length; i++) st[i] += s[i];
            }
            for (int i = 0; i < st.Length; i++) st[i] /= n;
            StackMeasure(st, size, half, lamN, out double ax, out double ay, out double pf);
            double reference = Reference(optics, half);
            double strehl = reference > 0 ? pf / reference : double.NaN;
            m.AsymX = ax;
            m.AsymY = ay;
            m.Strehl = strehl;
            // 0.8.2 : hors foyer, la mesure se dégrade puis s'inverse (Python, coma de 0,5 λ : −33 % à 0,55 λ de défocalisation,
            // S = 0,37 ; direction inversée à 0,8 λ, S = 0,22) ; au foyer, S reste au-dessus de 0,45 jusqu'à 0,9 λ de coma (r0 = 100 mm)
            if (!(strehl >= MinStrehl)) {
                m.Error = string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                    "figure trop floue (Strehl de l'empilement {0:0.00}, {1:0.00} au moins) : étoile probablement hors foyer (mise au point fine à refaire), ou turbulence trop forte", strehl, MinStrehl);
                return m;
            }
            double k = 1.24 * Math.Pow(strehl, 1.32);

            // incertitude : dispersion des sous-paquets
            var gx = new List<double>();
            var gy = new List<double>();
            for (int g = 0; g < Groups; g++) {
                if (groupCount[g] < 5) continue;
                var sg = new double[size * size];
                var s = groupSum[g];
                for (int i = 0; i < sg.Length; i++) sg[i] = s[i] / groupCount[g];
                StackMeasure(sg, size, half, lamN, out double a, out double b, out _);
                gx.Add(a);
                gy.Add(b);
            }
            m.Sigma = gx.Count >= 3 ? Math.Sqrt((Variance(gx) + Variance(gy)) / 2 / gx.Count) / k : double.NaN;
            m.W131X = ax / k;
            m.W131Y = ay / k;
            m.Stack = st.Select(v => (float)v).ToArray();
            m.Valid = true;
            return m;
        }

        private static double Variance(List<double> v) {
            double mean = v.Average();
            return v.Sum(x => (x - mean) * (x - mean)) / (v.Count - 1);
        }

        /// <summary>
        /// Mesures sur une image empilée (modifiée : la médiane du bord est soustraite) : dissymétrie (premier harmonique dans
        /// l'anneau de 1,02 à 2,39 λN) et rapport pic / flux dans 4 λN.
        /// </summary>
        internal static void StackMeasure(double[] st, int size, int half, double lamN, out double ax, out double ay, out double pf) {
            var border = new double[4 * size];
            for (int i = 0; i < size; i++) {
                border[i] = st[i];
                border[size + i] = st[(size - 1) * size + i];
                border[2 * size + i] = st[i * size];
                border[3 * size + i] = st[i * size + size - 1];
            }
            Array.Sort(border);
            double med = MedianSorted(border, border.Length);
            for (int i = 0; i < st.Length; i++) st[i] -= med;
            double r1 = 1.02 * lamN, r2 = 2.39 * lamN, r4 = 4 * lamN;
            double sw = 0, sc = 0, ss = 0, flux = 0;
            for (int y = 0; y < size; y++) {
                int dy = y - half;
                for (int x = 0; x < size; x++) {
                    int dx = x - half;
                    double r = Math.Sqrt(dx * dx + dy * dy), v = st[y * size + x];
                    if (r >= r1 && r <= r2) { sw += v; sc += v * dx / r; ss += v * dy / r; }
                    if (r <= r4) flux += v;
                }
            }
            ax = sw != 0 ? sc / sw : 0;
            ay = sw != 0 ? ss / sw : 0;
            pf = flux > 0 ? st[half * size + half] / flux : double.NaN;
        }

        private static readonly Dictionary<string, double> references = new Dictionary<string, double>();

        /// <summary>Rapport pic / flux d'une figure parfaite (sans coma ni turbulence) passée par la même chaîne de mesure.</summary>
        internal static double Reference(FocusOptics o, int half) {
            string key = string.Join("|", o.N.ToString("R"), o.LambdaUm.ToString("R"), o.PixelUm.ToString("R"), o.Obstruction.ToString("R"), half);
            lock (references) { if (references.TryGetValue(key, out double v)) return v; }
            var ws = new WaveSimulator(o.N, o.LambdaUm, o.PixelUm, o.Obstruction, 203, 0, 0);
            var p = ws.Psf(0, 0, 0, false);
            int n = ws.Size;
            for (int i = 0; i < p.Length; i++) p[i] *= 1e6;
            double best = double.MinValue;
            int bxp = 0, byp = 0;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n - 1; x++) {
                    double m = Math.Min(p[y * n + x], p[y * n + x + 1]);
                    if (m > best) { best = m; bxp = x; byp = y; }
                }
            if (p[byp * n + bxp + 1] > p[byp * n + bxp]) bxp++;
            double cx = bxp + Para(p[byp * n + bxp - 1], p[byp * n + bxp], p[byp * n + bxp + 1]);
            double cy = byp + Para(p[(byp - 1) * n + bxp], p[byp * n + bxp], p[(byp + 1) * n + bxp]);
            int size = 2 * half + 1;
            double r4 = 4 * o.LamN, flux = 0, center = 0;
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    double xx = cx + x - half, yy = cy + y - half;
                    int x0 = Math.Max(0, Math.Min(n - 2, (int)Math.Floor(xx))), y0 = Math.Max(0, Math.Min(n - 2, (int)Math.Floor(yy)));
                    double fx = xx - x0, fy = yy - y0;
                    int i = y0 * n + x0;
                    double v = p[i] * (1 - fx) * (1 - fy) + p[i + 1] * fx * (1 - fy) + p[i + n] * (1 - fx) * fy + p[i + n + 1] * fx * fy;
                    if ((x - half) * (x - half) + (y - half) * (y - half) <= r4 * r4) flux += v;
                    if (x == half && y == half) center = v;
                }
            }
            double r = flux > 0 ? center / flux : double.NaN;
            lock (references) references[key] = r;
            return r;
        }
    }

    /// <summary>Mise au point fine (jalon 8) : sommet de la netteté en fonction de la position du moteur.</summary>
    internal static class FocusMath {

        /// <summary>
        /// Position du meilleur foyer : parabole ajustée sur ln(netteté) avec les points d'au moins 30 % du maximum autour du
        /// maximum (3 au moins) ; la netteté décroît comme une gaussienne de la défocalisation. Résultat borné au balayage ;
        /// « edge » : le maximum est au bord (foyer peut-être hors du balayage).
        /// Vérifié en Python (7 positions sur ± 1 λ, 30 images chacune) : ± 0,02 à 0,04 λ selon la turbulence.
        /// </summary>
        public static double PeakOfScan(IList<double> pos, IList<double> val, out bool edge) {
            int n = pos.Count;
            edge = true;
            if (n == 0) return double.NaN;
            int im = 0;
            for (int i = 1; i < n; i++) if (val[i] > val[im]) im = i;
            edge = im == 0 || im == n - 1;
            if (n < 3 || !(val[im] > 0)) return pos[im];
            int lo = Math.Max(0, im - 1), hi = Math.Min(n - 1, im + 1);
            while (lo > 0 && val[lo - 1] >= 0.3 * val[im]) lo--;
            while (hi < n - 1 && val[hi + 1] >= 0.3 * val[im]) hi++;
            if (hi - lo < 2) { if (lo == 0) hi = Math.Min(n - 1, 2); else lo = Math.Max(0, hi - 2); }
            // moindres carrés : ln v = a t² + b t + c, t = position − position du maximum
            double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, y0 = 0, y1 = 0, y2 = 0;
            for (int i = lo; i <= hi; i++) {
                if (!(val[i] > 0)) continue;
                double t = pos[i] - pos[im], y = Math.Log(val[i]);
                s0 += 1; s1 += t; s2 += t * t; s3 += t * t * t; s4 += t * t * t * t;
                y0 += y; y1 += y * t; y2 += y * t * t;
            }
            // système [s4 s3 s2; s3 s2 s1; s2 s1 s0] (a b c) = (y2 y1 y0)
            double det = s4 * (s2 * s0 - s1 * s1) - s3 * (s3 * s0 - s1 * s2) + s2 * (s3 * s1 - s2 * s2);
            if (Math.Abs(det) < 1e-12) return pos[im];
            double a = (y2 * (s2 * s0 - s1 * s1) - s3 * (y1 * s0 - s1 * y0) + s2 * (y1 * s1 - s2 * y0)) / det;
            double b = (s4 * (y1 * s0 - s1 * y0) - y2 * (s3 * s0 - s1 * s2) + s2 * (s3 * y0 - y1 * s2)) / det;
            if (!(a < 0)) return pos[im];
            double est = pos[im] - b / (2 * a);
            return Math.Max(pos[0], Math.Min(pos[n - 1], est));
        }
    }
}
