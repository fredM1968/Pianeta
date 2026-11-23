using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Pianeta.Core.Collimation {

    /// <summary>
    /// Géométrie du masque tri-Bahtinov de Fred (imprimé en 3D, 204 mm de diamètre), mesurée sur la photo ; coordonnées de
    /// pupille normalisées (rayon 1), y vers le bas comme l'image, angles de position (PA) de 0 en haut, sens horaire.
    /// Trois secteurs de 120° ; dans chacun, une couronne intérieure (fentes parallèles à l'axe du secteur) et une couronne
    /// extérieure en deux moitiés (fentes à −50° et +50° de l'axe). Chaque zone donne une aigrette perpendiculaire à ses fentes :
    /// 9 aigrettes. Le masque est symétrique par rapport à l'axe de chaque secteur (une image retournée ne change rien).
    /// </summary>
    internal sealed class TriBahtinovMask {
        public readonly double Eps, RMid, RingBar, SectorBar, Period, Duty, XAngDeg, RotDeg;

        public TriBahtinovMask(double rotDeg = 20, double eps = 0.37, double rMid = 0.68, double ringBar = 0.012, double sectorBar = 0.012,
                               double period = 0.099, double duty = 0.5, double xAngDeg = 50) {
            RotDeg = rotDeg; Eps = eps; RMid = rMid; RingBar = ringBar; SectorBar = sectorBar; Period = period; Duty = duty; XAngDeg = xAngDeg;
        }

        public TriBahtinovMask WithRotation(double rotDeg) => new TriBahtinovMask(rotDeg, Eps, RMid, RingBar, SectorBar, Period, Duty, XAngDeg);

        /// <summary>Vecteur unitaire de l'angle de position pa (degrés) : (sin, −cos), y vers le bas.</summary>
        public static (double X, double Y) Unit(double paDeg) {
            double a = paDeg * Math.PI / 180;
            return (Math.Sin(a), -Math.Cos(a));
        }

        internal static double Mod(double v, double m) {
            double r = v % m;
            return r < 0 ? r + m : r;
        }

        /// <summary>Zone ouverte du point (x, y) sans les fentes : 3 k + partie (0 couronne intérieure, 1 moitié avant l'axe, 2 après), −1 si fermé.</summary>
        public int Region(double x, double y) {
            double r = Math.Sqrt(x * x + y * y);
            if (r > 1 || r < Eps) return -1;
            if (Math.Abs(r - RMid) <= RingBar / 2) return -1;
            double pa = Math.Atan2(x, -y) * 180 / Math.PI;
            double rel = Mod(pa - RotDeg + 60, 360);
            int k = Math.Min(2, (int)Math.Floor(rel / 120));
            double a = Mod(pa - RotDeg + 60, 120);            // 60 : axe du secteur
            double dist = Math.Min(Math.Sin(a * Math.PI / 180), Math.Sin((120 - a) * Math.PI / 180)) * r;
            if (dist <= SectorBar / 2) return -1;
            int part = r < RMid ? 0 : (a < 60 ? 1 : 2);
            return 3 * k + part;
        }

        /// <summary>Direction des fentes de la zone j (PA, degrés).</summary>
        public double SlotDir(int j) {
            int k = j / 3, part = j % 3;
            return RotDeg + 120 * k + (part == 1 ? -XAngDeg : part == 2 ? XAngDeg : 0);
        }

        /// <summary>Direction de l'aigrette de la zone j (PA modulo 180, degrés) : perpendiculaire aux fentes.</summary>
        public double SpikeDir(int j) => Mod(SlotDir(j) + 90, 180);

        /// <summary>Transmission du masque en (x, y) : zone ouverte et fente ouverte ; region reçoit la zone (−1 si fermé).</summary>
        public bool Open(double x, double y, out int region) {
            region = Region(x, y);
            if (region < 0) return false;
            var (dx, dy) = Unit(SlotDir(region));
            double p = (x * -dy + y * dx) / Period;        // coordonnée le long de la normale aux fentes
            return p - Math.Floor(p) < Duty;
        }

        /// <summary>
        /// Moments de chaque zone (sans les fentes) : surface (fraction), moyennes de x, y, ρ² + 2x², 2xy, ρ² + 2y², et gradients
        /// moyens des modes de Zernike 2 à 11 (ceux du simulateur ondulatoire), sur une grille de grid × grid points.
        /// </summary>
        public ZoneMoments Moments(int grid = 300) {
            var m = new ZoneMoments();
            for (int y = 0; y < grid; y++) {
                double py = (y + 0.5) / (grid / 2.0) - 1;
                for (int x = 0; x < grid; x++) {
                    double px = (x + 0.5) / (grid / 2.0) - 1;
                    int j = Region(px, py);
                    if (j < 0) continue;
                    double r2 = px * px + py * py;
                    m.Count[j]++;
                    m.X[j] += px; m.Y[j] += py;
                    m.Cxx[j] += r2 + 2 * px * px; m.Cxy[j] += 2 * px * py; m.Cyy[j] += r2 + 2 * py * py;
                    var g = ZernikeGradients(px, py);
                    for (int q = 0; q < 10; q++) { m.Gx[j, q] += g[2 * q]; m.Gy[j, q] += g[2 * q + 1]; }
                }
            }
            double total = 0;
            for (int j = 0; j < 9; j++) total += m.Count[j];
            for (int j = 0; j < 9; j++) {
                double n = Math.Max(1, m.Count[j]);
                m.Area[j] = m.Count[j] / Math.Max(1, total);
                m.X[j] /= n; m.Y[j] /= n; m.Cxx[j] /= n; m.Cxy[j] /= n; m.Cyy[j] /= n;
                for (int q = 0; q < 10; q++) { m.Gx[j, q] /= n; m.Gy[j, q] /= n; }
            }
            return m;
        }

        /// <summary>Gradients (∂x, ∂y) des modes de Zernike 2 à 11 en (x, y), normalisés comme dans WaveSimulator.</summary>
        internal static double[] ZernikeGradients(double x, double y) {
            double r2 = x * x + y * y, s3 = Math.Sqrt(3), s6 = Math.Sqrt(6), s8 = Math.Sqrt(8), s5 = Math.Sqrt(5);
            return new[] {
                2.0, 0.0,                                                  // 2 r cos θ = 2x
                0.0, 2.0,                                                  // 2 r sin θ = 2y
                s3 * 4 * x, s3 * 4 * y,                                    // √3 (2r² − 1)
                s6 * 2 * y, s6 * 2 * x,                                    // √6 r² sin 2θ = √6 · 2xy
                s6 * 2 * x, -s6 * 2 * y,                                   // √6 r² cos 2θ = √6 (x² − y²)
                s8 * 6 * x * y, s8 * (3 * x * x + 9 * y * y - 2),          // √8 (3r² − 2) y
                s8 * (9 * x * x + 3 * y * y - 2), s8 * 6 * x * y,          // √8 (3r² − 2) x
                s8 * 6 * x * y, s8 * (3 * x * x - 3 * y * y),              // √8 (3x²y − y³)
                s8 * (3 * x * x - 3 * y * y), -s8 * 6 * x * y,             // √8 (x³ − 3xy²)
                s5 * (24 * r2 * x - 12 * x), s5 * (24 * r2 * y - 12 * y)   // √5 (6r⁴ − 6r² + 1)
            };
        }

        /// <summary>
        /// Décalages o_k des trois secteurs à partir des 9 droites n·X = c (n normale à l'aigrette, PA pa + 90) : distance du
        /// croisement du X (aigrettes extérieures) à l'aigrette centrale, comptée le long de l'axe du secteur.
        /// </summary>
        public double[] SectorOffsets(double[] pa, double[] c) {
            var o = new double[3];
            for (int k = 0; k < 3; k++) {
                var n0 = Unit(pa[3 * k] + 90);
                var n1 = Unit(pa[3 * k + 1] + 90);
                var n2 = Unit(pa[3 * k + 2] + 90);
                double det = n1.X * n2.Y - n1.Y * n2.X;
                if (Math.Abs(det) < 1e-9) { o[k] = double.NaN; continue; }
                double xx = (c[3 * k + 1] * n2.Y - c[3 * k + 2] * n1.Y) / det;
                double yy = (n1.X * c[3 * k + 2] - n2.X * c[3 * k + 1]) / det;
                var u = Unit(RotDeg + 120 * k);
                double s = Math.Sign(n0.X * u.X + n0.Y * u.Y);
                if (s == 0) s = 1;
                o[k] = s * (n0.X * xx + n0.Y * yy - c[3 * k]);
            }
            return o;
        }

        /// <summary>Décalages géométriques (κ = 1) pour W = w020 ρ² + ρ² (cx x + cy y), en λ.</summary>
        public double[] GeomOffsets(ZoneMoments m, double w020, double cx, double cy) {
            var pa = new double[9];
            var c = new double[9];
            for (int j = 0; j < 9; j++) {
                double gx = 2 * w020 * m.X[j] + cx * m.Cxx[j] + cy * m.Cxy[j];
                double gy = 2 * w020 * m.Y[j] + cx * m.Cxy[j] + cy * m.Cyy[j];
                pa[j] = SpikeDir(j);
                var n = Unit(pa[j] + 90);
                c[j] = n.X * gx + n.Y * gy;
            }
            return SectorOffsets(pa, c);
        }

        /// <summary>Premier harmonique des décalages : (2/3) Σ o_k u_k (vecteur de l'image).</summary>
        public (double X, double Y) Harmonic(double[] o) {
            double hx = 0, hy = 0;
            for (int k = 0; k < 3; k++) {
                var u = Unit(RotDeg + 120 * k);
                hx += o[k] * u.X;
                hy += o[k] * u.Y;
            }
            return (2.0 / 3 * hx, 2.0 / 3 * hy);
        }

        private static readonly object coefLock = new object();
        private static (double A, double B)? coefs;

        /// <summary>
        /// Coefficients géométriques (κ = 1) : décalage moyen par λ de défocalisation (A) et premier harmonique par λ de coma (B).
        /// Indépendants de la rotation du masque. Pour le masque de Fred : A ≈ 1,49, B ≈ 1,69 (o = κ (A W020 + B W131 cos …)).
        /// </summary>
        public static (double A, double B) Coefficients() {
            lock (coefLock) {
                if (coefs == null) {
                    var mk = new TriBahtinovMask(0);
                    var m = mk.Moments(400);
                    double a = mk.GeomOffsets(m, 1, 0, 0).Average();
                    var h = mk.Harmonic(mk.GeomOffsets(m, 0, 1, 0));
                    coefs = (a, Math.Sqrt(h.X * h.X + h.Y * h.Y));
                }
                return coefs.Value;
            }
        }
    }

    /// <summary>Moments des 9 zones du masque (voir TriBahtinovMask.Moments).</summary>
    internal sealed class ZoneMoments {
        public readonly double[] Count = new double[9], Area = new double[9], X = new double[9], Y = new double[9];
        public readonly double[] Cxx = new double[9], Cxy = new double[9], Cyy = new double[9];
        public readonly double[,] Gx = new double[9, 10], Gy = new double[9, 10];
    }

    /// <summary>Résultat d'une mesure au masque tri-Bahtinov (jalon 9b).</summary>
    internal sealed class TriBahtinovMeasure {
        public bool Valid;
        public string Error = "";
        public double W020;                 // défocalisation (λ) ; le signe dépend de l'orientation du masque (ambiguïté de 60°)
        public double ComaX, ComaY;         // coma (λ, coefficient de Seidel), vecteur de l'image (y vers le bas), vers l'aigrette
        public double Sigma, SigmaW020;     // incertitudes (1 σ) : par axe pour la coma (λ), défocalisation (λ)
        public double RotDeg;               // orientation trouvée du masque (axe du secteur 0, PA modulo 120)
        public double[] Offsets = new double[3];   // o_k (px)
        public double[] LinePa = new double[9], LineC = new double[9];   // droites n·X = c (repère de l'empilement)
        public double CenterX, CenterY;     // centre de l'étoile dans l'empilement
        public double LamN, R1, R2, Kappa;
        public double MinContrast;          // aigrette la plus faible : amplitude / bruit du profil
        public bool Coarse;                 // aigrettes larges (loin du foyer) : défocalisation mesurée, coma peu fiable
        public int FramesUsed, FramesTotal, Saturated, GroupsUsed;
        public int StackSize;
        public float[] Stack;               // empilement, fond soustrait

        public double W131 => Math.Sqrt(ComaX * ComaX + ComaY * ComaY);
        public double Clock => SimulatorSettings.ClockOf(ComaX, ComaY);
    }

    /// <summary>
    /// Mesure au masque tri-Bahtinov (jalon 9b), prototype Python (optique ondulatoire polychromatique, turbulence de
    /// Kolmogorov) porté ici :
    /// 1. chaque image : cœur de l'étoile (il peut saturer), vignette recalée sur son barycentre, empilée par sous-paquets ;
    /// 2. orientation du masque : profil angulaire de l'empilement entre r1 et r2, ajusté au gabarit des 9 aigrettes ;
    /// 3. chaque aigrette : profils perpendiculaires moyens de chaque côté du centre, ajustement d'une gaussienne et d'un fond,
    ///    position et angle affinés trois fois ;
    /// 4. chaque secteur : distance o_k du croisement du X à l'aigrette centrale, le long de l'axe ; o_k = κ (A W020 + B W131 cos(φ_k − φ_c)),
    ///    κ = 2 N λ / pixel : défocalisation = moyenne, coma = premier harmonique (test du zéro sans biais, symétrie d'ordre 3) ;
    /// 5. incertitude : 5 sous-paquets.
    /// En Python : coma retrouvée à 0,95–0,99 fois sa valeur, direction exacte ; au-delà de 0,5 λ de défocalisation elle est
    /// surestimée (×1,2 à ×1,4 à 1 λ), le zéro restant juste. Les aigrettes sont mesurées entre 68 et 156 λN/pixel du centre :
    /// plus près, les aigrettes voisines (à 10°) se mêlent quand la turbulence les élargit.
    /// </summary>
    internal sealed class TriBahtinovCollector {
        public const int Groups = 5;
        public const double R1LamN = 68, R2LamN = 156;

        private readonly BayerPattern bayer;
        private readonly TriBahtinovMask mask;
        private readonly double lamN, kappa;
        private readonly double half;              // demi-largeur du profil perpendiculaire (px)
        private int r = -1, size;                  // demi-taille de la vignette (fixée à la première image)
        private double[][] groupSum;
        private readonly int[] groupCount = new int[Groups];
        private long accepted;
        private int total, saturated, edge, noStar, tooSmall;
        private bool capped;                       // vignette bornée par l'image (Barlow) : peu de marge pour l'étoile
        private double[] buf;
        private readonly List<int> sample = new List<int>();

        public double? RotHint;                    // orientation retenue à la mesure précédente (garde le même signe de défocalisation)

        public TriBahtinovCollector(BayerPattern bayer, FocusOptics optics, TriBahtinovMask mask = null) {
            this.bayer = bayer;
            this.mask = mask ?? new TriBahtinovMask();
            lamN = optics.LamN;
            kappa = 2 * lamN;                       // 2 N λ / pixel
            half = Math.Max(8, 5.5 * lamN);
        }

        public int Count => groupCount.Sum();
        public int Total => total;
        public double LamN => lamN;
        public double R1 => R1LamN * lamN;
        public double R2Wanted => R2LamN * lamN;

        public string RejectReason =>
            tooSmall > 0 && tooSmall >= Math.Max(edge, noStar) ? string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                "zone trop petite pour les aigrettes (il faut ± {0:0} px autour de l'étoile : agrandis la zone ou retire la Barlow)", R1 + 40 * lamN + half + 6)
            : edge >= noStar && edge > 0 ? (capped
                ? string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                    "étoile pas assez centrée : à {0:0.#} λN par pixel les aigrettes couvrent presque toute l'image (retire la Barlow : le masque n'en a pas besoin)", lamN)
                : "étoile trop près du bord de l'image (centre-la ou agrandis la zone)")
            : noStar > 0 ? "étoile introuvable ou trop faible" : "";

        /// <summary>Ajoute une image ; faux si elle est écartée.</summary>
        public bool Add(Frame f) {
            total++;
            var px = f.Pixels;
            int w = f.Width, h = f.Height;
            if (px == null || lamN <= 0 || w < 32 || h < 32) { edge++; return false; }

            // vignette : jusqu'à R2 + profil + marge, bornée par l'image (fixée à la première image retenue).
            // 0.10.1 : quand l'image la borne (Barlow : à F/25 les aigrettes vont jusqu'à 460 px), elle laisse à l'étoile une marge
            // de déplacement (12 % de la demi-image, autant que possible) ; avant, il fallait l'étoile au pixel près au centre et
            // la plupart des images étaient écartées (« étoile trop près du bord ») dès qu'elle s'en écartait un peu.
            if (r < 0) {
                int want = (int)Math.Ceiling(R2Wanted + half + 6);
                int avail = (Math.Min(w, h) - 1) / 2 - 3;
                int need = (int)Math.Ceiling(R1 + 40 * lamN + half + 6);
                int margin = Math.Max(0, Math.Min(avail - need, (int)Math.Max(16, 0.12 * avail)));
                int rr = Math.Min(want, avail - margin);
                capped = want > avail - margin;
                if (rr < need) { tooSmall++; return false; }
                r = rr;
                size = 2 * r + 1;
                groupSum = new double[Groups][];
                for (int g = 0; g < Groups; g++) groupSum[g] = new double[size * size];
            }

            // fond : médiane d'un échantillon de l'image (les aigrettes en couvrent une faible part)
            int step = Math.Max(1, w * h / 20000);
            sample.Clear();
            for (int i = 0; i < w * h; i += step) sample.Add(px[i]);
            sample.Sort();
            double bg = sample[sample.Count / 2];

            // cœur : maximum des paires de pixels voisins, puis barycentre au-dessus de mi-hauteur (cœur saturé compris)
            int best = -1, bx = 0, by = 0, max = 0;
            for (int y = 0; y < h; y++) {
                int row = y * w;
                int a = px[row];
                if (a > max) max = a;
                for (int x = 0; x < w - 1; x++) {
                    int b = px[row + x + 1];
                    if (b > max) max = b;
                    int m = a < b ? a : b;
                    if (m > best) { best = m; bx = x; by = y; }
                    a = b;
                }
            }
            if (best - bg < 100) { noStar++; return false; }
            int fs = FrameStats.FullScaleOf(f.BitDepth, max);
            if (best >= 0.97 * fs) saturated++;
            int box = (int)Math.Ceiling(Math.Max(10, 6 * lamN));
            double thr = bg + 0.5 * (best - bg), sw = 0, sx = 0, sy = 0;
            for (int y = Math.Max(0, by - box); y <= Math.Min(h - 1, by + box); y++)
                for (int x = Math.Max(0, bx - box); x <= Math.Min(w - 1, bx + box); x++) {
                    int v = px[y * w + x];
                    if (v <= thr) continue;
                    sw += v - bg; sx += (v - bg) * x; sy += (v - bg) * y;
                }
            if (sw <= 0) { noStar++; return false; }
            double cx = sx / sw, cy = sy / sw;
            int ix = (int)Math.Floor(cx), iy = (int)Math.Floor(cy);
            double fx = cx - ix, fy = cy - iy;
            // zone lue : [ix − r, ix + r + 1] (+1 pour la moyenne 2 × 2 d'une matrice de Bayer)
            int extra = bayer != BayerPattern.None ? 1 : 0;
            int x0 = ix - r, y0 = iy - r, bw = size + 1 + extra;
            if (x0 < 0 || y0 < 0 || x0 + bw > w || y0 + bw > h) { edge++; return false; }

            // zone, fond soustrait ; caméra couleur : moyenne 2 × 2 (efface la matrice, décale tout de 0,5 px, sans effet sur la mesure)
            int bl = size + 1;
            if (buf == null || buf.Length < bl * bl) buf = new double[bl * bl];
            for (int y = 0; y < bl; y++) {
                int sy0 = (y0 + y) * w + x0;
                for (int x = 0; x < bl; x++) {
                    double v = px[sy0 + x];
                    if (extra == 1) v = 0.25 * (v + px[sy0 + x + 1] + px[sy0 + w + x] + px[sy0 + w + x + 1]);
                    buf[y * bl + x] = v - bg;
                }
            }
            // recalage bilinéaire : mêmes poids pour tous les pixels
            double w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            int g0 = (int)(accepted % Groups);
            accepted++;
            var sum = groupSum[g0];
            for (int y = 0; y < size; y++) {
                int i0 = y * bl;
                for (int x = 0; x < size; x++) {
                    int i = i0 + x;
                    sum[y * size + x] += w00 * buf[i] + w10 * buf[i + 1] + w01 * buf[i + bl] + w11 * buf[i + bl + 1];
                }
            }
            groupCount[g0]++;
            return true;
        }

        /// <summary>Empilement, orientation du masque, aigrettes, défocalisation et coma avec leur incertitude.</summary>
        public TriBahtinovMeasure Measure() {
            var res = new TriBahtinovMeasure { FramesTotal = total, Saturated = saturated, LamN = lamN, Kappa = kappa };
            int n = Count;
            res.FramesUsed = n;
            if (lamN <= 0) { res.Error = "F/D effectif, longueur d'onde ou taille des pixels inconnus"; return res; }
            if (n < 20) {
                string why = RejectReason;
                res.Error = $"{n} images exploitables seulement (20 au moins){(why.Length > 0 ? " : " + why : "")}";
                return res;
            }
            var st = new double[size * size];
            for (int g = 0; g < Groups; g++) {
                var s = groupSum[g];
                for (int i = 0; i < st.Length; i++) st[i] += s[i];
            }
            for (int i = 0; i < st.Length; i++) st[i] /= n;
            double r1 = R1, r2 = r - half - 6;
            res.R1 = r1; res.R2 = r2; res.StackSize = size;
            res.Stack = st.Select(v => (float)v).ToArray();

            var fit = TriBahtinovAnalyzer.Fit(st, size, mask, r1, r2, half, RotHint, null);
            if (!fit.Ok) { res.Error = fit.Error; return res; }
            var (a, b) = TriBahtinovMask.Coefficients();
            res.RotDeg = fit.RotDeg;
            res.Offsets = fit.Offsets;
            res.LinePa = fit.Pa;
            res.LineC = fit.C;
            res.CenterX = fit.CenterX;
            res.CenterY = fit.CenterY;
            res.MinContrast = fit.MinContrast;
            res.Coarse = fit.Coarse;
            res.W020 = fit.Offsets.Average() / (kappa * a);
            var hm = fit.Mask.Harmonic(fit.Offsets);
            res.ComaX = hm.X / (kappa * b);
            res.ComaY = hm.Y / (kappa * b);

            // incertitude : chaque sous-paquet mesuré avec la même orientation
            var gx = new List<double>();
            var gy = new List<double>();
            var gw = new List<double>();
            for (int g = 0; g < Groups; g++) {
                if (groupCount[g] < 4) continue;
                var gs = new double[size * size];
                var s = groupSum[g];
                for (int i = 0; i < gs.Length; i++) gs[i] = s[i] / groupCount[g];
                var gf = TriBahtinovAnalyzer.Fit(gs, size, mask, r1, r2, half, null, fit.RotDeg);
                if (!gf.Ok) continue;
                var gh = gf.Mask.Harmonic(gf.Offsets);
                gx.Add(gh.X / (kappa * b));
                gy.Add(gh.Y / (kappa * b));
                gw.Add(gf.Offsets.Average() / (kappa * a));
            }
            res.GroupsUsed = gx.Count;
            if (gx.Count >= 3) {
                double k = gx.Count;
                res.Sigma = Math.Sqrt((Variance(gx) + Variance(gy)) / 2 / k);
                res.SigmaW020 = Math.Sqrt(Variance(gw) / k);
            } else {
                res.Sigma = res.SigmaW020 = double.NaN;
            }
            res.Valid = true;
            return res;
        }

        private static double Variance(List<double> v) {
            if (v.Count < 2) return double.NaN;
            double m = v.Average();
            return v.Sum(x => (x - m) * (x - m)) / (v.Count - 1);
        }
    }

    /// <summary>Ajustement des 9 aigrettes sur une image empilée (étoile près du centre).</summary>
    internal static class TriBahtinovAnalyzer {

        internal sealed class Result {
            public bool Ok;
            public string Error = "";
            public double RotDeg, CenterX, CenterY, MinContrast;
            public bool Coarse;            // aigrettes larges (loin du foyer) : positions de la passe large seulement
            public double[] Pa = new double[9], C = new double[9], Offsets = new double[3];
            public TriBahtinovMask Mask;
        }

        /// <summary>
        /// rotFixed : orientation imposée (sous-paquets) ; sinon recherche sur le profil angulaire, entre les deux orientations
        /// possibles (θ et θ + 60°, même image au foyer) la plus proche de rotHint, à défaut θ dans [0 ; 60[.
        /// </summary>
        public static Result Fit(double[] img, int size, TriBahtinovMask mask, double r1, double r2, double half, double? rotHint, double? rotFixed) {
            var res = new Result();
            if (r2 - r1 < 20) { res.Error = "aigrettes trop courtes dans la zone (agrandis la zone)"; return res; }
            // centre : barycentre des pixels au-dessus de mi-hauteur près du centre de l'empilement
            int c0 = size / 2, box = 12;
            double max = double.MinValue;
            for (int y = c0 - box; y <= c0 + box; y++)
                for (int x = c0 - box; x <= c0 + box; x++)
                    if (img[y * size + x] > max) max = img[y * size + x];
            double sw = 0, sx = 0, sy = 0;
            for (int y = c0 - box; y <= c0 + box; y++)
                for (int x = c0 - box; x <= c0 + box; x++) {
                    double v = img[y * size + x];
                    if (v <= 0.5 * max) continue;
                    sw += v; sx += v * x; sy += v * y;
                }
            double cx = sw > 0 ? sx / sw : c0, cy = sw > 0 ? sy / sw : c0;
            res.CenterX = cx; res.CenterY = cy;

            double rot;
            if (rotFixed.HasValue) {
                rot = rotFixed.Value;
            } else {
                // profil angulaire (0 à 180°, pas de 0,25°) : moyenne des deux côtés entre r1 et r2
                const double da = 0.25;
                int na = (int)(180 / da);
                var prof = new double[na];
                for (int i = 0; i < na; i++) {
                    var u = TriBahtinovMask.Unit(i * da);
                    double s = 0;
                    int cnt = 0;
                    for (double t = r1; t < r2; t += 1) {
                        s += Bilinear(img, size, cx + t * u.X, cy + t * u.Y) + Bilinear(img, size, cx - t * u.X, cy - t * u.Y);
                        cnt += 2;
                    }
                    prof[i] = s / cnt;
                }
                var sorted = (double[])prof.Clone();
                Array.Sort(sorted);
                double med = sorted[na / 2];
                for (int i = 0; i < na; i++) prof[i] -= med;
                double Score(double th) {
                    var mk = mask.WithRotation(th);
                    double sc = 0;
                    for (int j = 0; j < 9; j++) sc += Interp(prof, da, mk.SpikeDir(j));
                    return sc;
                }
                double bestT = 0, bestS = double.MinValue;
                for (double th = 0; th < 60; th += 0.25) { double sc = Score(th); if (sc > bestS) { bestS = sc; bestT = th; } }
                double t0 = bestT;
                for (double th = t0 - 0.5; th <= t0 + 0.5; th += 0.02) { double sc = Score(th); if (sc > bestS) { bestS = sc; bestT = th; } }
                rot = TriBahtinovMask.Mod(bestT, 60);
                if (rotHint.HasValue) {
                    double h = TriBahtinovMask.Mod(rotHint.Value, 120);
                    double d0 = Math.Abs(TriBahtinovMask.Mod(rot - h + 60, 120) - 60), d1 = Math.Abs(TriBahtinovMask.Mod(rot + 60 - h + 60, 120) - 60);
                    if (d1 < d0) rot += 60;
                }
            }
            var mr = mask.WithRotation(rot);
            res.RotDeg = rot;
            res.Mask = mr;

            // 1. passe large : moitié extérieure des aigrettes (voisines à 10° bien séparées), fenêtre de ± 0,12 t : suit les
            //    aigrettes décalées et élargies hors du foyer ; 2. passe fine de r1 à r2, fenêtre de ± half, retenue si l'aigrette
            //    y tient (gaussienne d'écart type ≤ 0,6 half) ; sinon (au-delà d'environ 1,5 λ de défocalisation) passe large seule
            double minContrast = double.MaxValue;
            bool weakLine = false;
            double tc = (r1 + r2) / 2, halfC = Math.Min(3 * half, Math.Max(half, 0.12 * tc));
            const string weak = "aigrettes trop faibles ou introuvables : allonge la pose ou monte le gain (le cœur de l'étoile peut saturer), vérifie que le masque couvre bien le tube et que l'étoile est proche du foyer (les X doivent croiser la ligne du milieu)";
            for (int j = 0; j < 9; j++) {
                double pa0 = mr.SpikeDir(j);
                double pa = pa0, off = 0, contrast = 0;
                bool coarse = true;
                for (int it = 0; it < 2 && coarse; it++) {
                    if (!MeasureLine(img, size, cx, cy, pa, off, tc, r2, halfC, out double o2, out double sl, out contrast, out _)) coarse = false;
                    else { off = o2; pa += sl * 180 / Math.PI; }
                }
                double paF = coarse ? pa : pa0, offF = coarse ? off : 0, contrastF = 0, sigmaF = 0;
                bool fine = true;
                for (int it = 0; it < 3 && fine; it++) {
                    if (!MeasureLine(img, size, cx, cy, paF, offF, r1, r2, half, out double o3, out double sl, out contrastF, out sigmaF)) fine = false;
                    else { offF = o3; paF += sl * 180 / Math.PI; }
                }
                if (fine && sigmaF <= 0.6 * half) {
                    pa = paF; off = offF; contrast = contrastF;
                    if (contrast < 3) weakLine = true;
                } else if (coarse) {
                    res.Coarse = true;
                    if (contrast < 2) weakLine = true;
                } else {
                    res.Error = weak;
                    return res;
                }
                var n = TriBahtinovMask.Unit(pa + 90);
                res.Pa[j] = pa;
                res.C[j] = off + n.X * cx + n.Y * cy;
                minContrast = Math.Min(minContrast, contrast);
            }
            res.MinContrast = minContrast;
            if (weakLine) {
                res.Error = string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                    "aigrettes trop faibles (contraste {0:0.0}) : allonge la pose ou monte le gain (le cœur de l'étoile peut saturer)", minContrast);
                return res;
            }
            res.Offsets = mr.SectorOffsets(res.Pa, res.C);
            if (res.Offsets.Any(double.IsNaN)) { res.Error = "croisement des aigrettes introuvable"; return res; }
            res.Ok = true;
            return res;
        }

        /// <summary>
        /// Profil perpendiculaire moyen de chaque côté du centre (de center − half à center + half par 0,25 px, moyenne de r1 à
        /// r2 par 0,5 px), position du pic par une gaussienne avec fond ; renvoie le décalage moyen (le long de la normale
        /// PA + 90), la pente (rad) et le contraste (amplitude / bruit du profil, le plus faible des deux côtés).
        /// </summary>
        private static bool MeasureLine(double[] img, int size, double cx, double cy, double pa, double center, double r1, double r2, double half,
                                        out double offset, out double slope, out double contrast, out double sigma) {
            offset = slope = contrast = sigma = 0;
            var d = TriBahtinovMask.Unit(pa);
            var nrm = TriBahtinovMask.Unit(pa + 90);
            int no = (int)Math.Round(2 * half / 0.25) + 1;
            var offs = new double[no];
            for (int i = 0; i < no; i++) offs[i] = center - half + 0.25 * i;
            var pos = new double[2];
            contrast = double.MaxValue;
            int nt = 0;
            for (double t = r1; t < r2; t += 0.5) nt++;
            for (int side = 0; side < 2; side++) {
                double sg = side == 0 ? 1 : -1;
                var x = (double[])offs.Clone();
                var prof = new double[no];
                bool ok = false;
                double mu = 0, amp = 0, noise = 0, sg2 = 0;
                for (int attempt = 0; attempt < 3 && !ok; attempt++) {
                    for (int i = 0; i < no; i++) {
                        double s = 0, o = x[i];
                        for (double t = r1; t < r2; t += 0.5) {
                            double tt = t * sg;
                            s += Bilinear(img, size, cx + tt * d.X + o * nrm.X, cy + tt * d.Y + o * nrm.Y);
                        }
                        prof[i] = s / nt;
                    }
                    ok = GaussFit(x, prof, out mu, out amp, out noise, out sg2) && mu > x[0] + 1 && mu < x[no - 1] - 1;
                    if (!ok) {
                        // aigrette au bord de la fenêtre (première itération, angle encore approché) : fenêtre recentrée sur le maximum
                        int im = 0;
                        for (int i = 1; i < no; i++) if (prof[i] > prof[im]) im = i;
                        double shift = x[im] - (x[0] + x[no - 1]) / 2;
                        if (Math.Abs(shift) < 0.5) break;
                        for (int i = 0; i < no; i++) x[i] += shift;
                    }
                }
                if (!ok) return false;
                pos[side] = mu;
                sigma = Math.Max(sigma, sg2);
                contrast = Math.Min(contrast, noise > 0 ? amp / noise : 1e9);
            }
            double tm = (r1 + r2) / 2;
            offset = (pos[0] + pos[1]) / 2;
            slope = (pos[0] - pos[1]) / (2 * tm);
            return true;
        }

        /// <summary>
        /// Gaussienne + fond a exp(−(x − μ)² / 2s²) + c par Levenberg-Marquardt ; départ au maximum du profil. Bruit : écart
        /// type des résidus. Faux si l'ajustement n'a pas de sens (amplitude négative, pic hors du profil).
        /// </summary>
        internal static bool GaussFit(double[] x, double[] y, out double mu, out double amp, out double noise, out double sigma) {
            int n = x.Length;
            mu = amp = noise = sigma = 0;
            if (n < 8) return false;
            double edgeBg = 0.5 * ((y[0] + y[1] + y[2] + y[3]) / 4 + (y[n - 1] + y[n - 2] + y[n - 3] + y[n - 4]) / 4);
            int im = 0;
            for (int i = 1; i < n; i++) if (y[i] > y[im]) im = i;
            double ymin = y.Min();
            var p = new[] { y[im] - Math.Min(ymin, edgeBg), x[im], Math.Max(0.5, (x[n - 1] - x[0]) / 8), Math.Min(ymin, edgeBg) };
            double lambda = 1e-3;
            double Cost(double[] q) {
                double s = 0;
                for (int i = 0; i < n; i++) {
                    double e = q[0] * Math.Exp(-0.5 * (x[i] - q[1]) * (x[i] - q[1]) / (q[2] * q[2])) + q[3] - y[i];
                    s += e * e;
                }
                return s;
            }
            double cost = Cost(p);
            var jtj = new double[4, 4];
            var jtr = new double[4];
            for (int iter = 0; iter < 60; iter++) {
                Array.Clear(jtj, 0, 16);
                Array.Clear(jtr, 0, 4);
                for (int i = 0; i < n; i++) {
                    double dx = x[i] - p[1], s2 = p[2] * p[2], ex = Math.Exp(-0.5 * dx * dx / s2);
                    double res = p[0] * ex + p[3] - y[i];
                    double j0 = ex, j1 = p[0] * ex * dx / s2, j2 = p[0] * ex * dx * dx / (s2 * p[2]), j3 = 1;
                    double[] jr = { j0, j1, j2, j3 };
                    for (int a = 0; a < 4; a++) {
                        jtr[a] += jr[a] * res;
                        for (int b = 0; b < 4; b++) jtj[a, b] += jr[a] * jr[b];
                    }
                }
                bool improved = false;
                for (int tries = 0; tries < 8 && !improved; tries++) {
                    var m = new double[4, 5];
                    for (int a = 0; a < 4; a++) {
                        for (int b = 0; b < 4; b++) m[a, b] = jtj[a, b] * (a == b ? 1 + lambda : 1);
                        m[a, 4] = -jtr[a];
                    }
                    var step = Solve4(m);
                    if (step == null) { lambda *= 10; continue; }
                    var q = new[] { p[0] + step[0], p[1] + step[1], Math.Abs(p[2] + step[2]), p[3] + step[3] };
                    if (q[2] < 0.2) q[2] = 0.2;
                    double c2 = Cost(q);
                    if (c2 < cost) {
                        bool done = cost - c2 < 1e-10 * Math.Max(1e-30, cost);
                        p = q; cost = c2; lambda = Math.Max(1e-7, lambda / 10); improved = true;
                        if (done) iter = 1000;
                    } else lambda *= 10;
                }
                if (!improved) break;
            }
            mu = p[1];
            amp = p[0];
            sigma = p[2];
            noise = Math.Sqrt(cost / Math.Max(1, n - 4));
            return amp > 0 && mu > x[0] && mu < x[n - 1] && p[2] < (x[n - 1] - x[0]);
        }

        /// <summary>Système 4 × 4 (matrice augmentée), pivot partiel ; null si singulier.</summary>
        private static double[] Solve4(double[,] m) {
            for (int c = 0; c < 4; c++) {
                int piv = c;
                for (int r = c + 1; r < 4; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[piv, c])) piv = r;
                if (Math.Abs(m[piv, c]) < 1e-300) return null;
                if (piv != c) for (int k = 0; k < 5; k++) { double t = m[c, k]; m[c, k] = m[piv, k]; m[piv, k] = t; }
                for (int r = c + 1; r < 4; r++) {
                    double f = m[r, c] / m[c, c];
                    for (int k = c; k < 5; k++) m[r, k] -= f * m[c, k];
                }
            }
            var s = new double[4];
            for (int r = 3; r >= 0; r--) {
                double v = m[r, 4];
                for (int k = r + 1; k < 4; k++) v -= m[r, k] * s[k];
                s[r] = v / m[r, r];
            }
            return s;
        }

        /// <summary>Valeur du profil angulaire (période 180°) à l'angle a, par interpolation linéaire.</summary>
        private static double Interp(double[] prof, double da, double a) {
            int na = prof.Length;
            double t = TriBahtinovMask.Mod(a, 180) / da;
            int i0 = (int)Math.Floor(t);
            double f = t - i0;
            return prof[i0 % na] * (1 - f) + prof[(i0 + 1) % na] * f;
        }

        internal static double Bilinear(double[] img, int size, double x, double y) {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            if (x0 < 0) x0 = 0; else if (x0 > size - 2) x0 = size - 2;
            if (y0 < 0) y0 = 0; else if (y0 > size - 2) y0 = size - 2;
            double fx = x - x0, fy = y - y0;
            if (fx < 0) fx = 0; else if (fx > 1) fx = 1;
            if (fy < 0) fy = 0; else if (fy > 1) fy = 1;
            int i = y0 * size + x0;
            return img[i] * (1 - fx) * (1 - fy) + img[i + 1] * fx * (1 - fy) + img[i + size] * (1 - fx) * fy + img[i + size + 1] * fx * fy;
        }
    }
}
