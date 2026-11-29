using System;
using System.Collections.Generic;
using System.Linq;

namespace Pianeta.Core.Processing {

    /// <summary>Contour ajusté du disque : ellipse d'aplatissement connu.</summary>
    internal sealed class DiskOutline {
        public double Cx, Cy;
        /// <summary>Demi-grand axe (rayon équatorial apparent), en pixels : bord réel si <see cref="EdgeModel"/>, sinon mi-hauteur.</summary>
        public double A;
        /// <summary>Rayon équatorial à mi-hauteur du bord (premier ajustement), en pixels.</summary>
        public double A50;
        /// <summary>Vrai si <see cref="A"/> vient du modèle du bord : disque assombri vers le bord (I0·μ^k), flouté (σ).</summary>
        public bool EdgeModel;
        public double EdgeSigma, EdgeK, EdgeRms;
        /// <summary>Rapport polaire / équatorial apparent.</summary>
        public double Q;
        /// <summary>Direction de l'axe polaire, en degrés depuis le haut de l'image, sens horaire, dans [0 ; 180[.</summary>
        public double Theta;
        public double Rms;
        public int Points, Kept;
        /// <summary>Direction de l'axe polaire déduite des bandes (Jupiter, Saturne), même convention ; NaN si inconnue.</summary>
        public double BeltsTheta = double.NaN;
        public double BeltsCoherence;
        /// <summary>Angle trouvé par le seul contour ; vaut <see cref="Theta"/> sauf si l'axe retenu vient des bandes.</summary>
        public double LimbTheta = double.NaN;
        public bool AxisFromBelts;

        public DiskOutline Clone() => (DiskOutline)MemberwiseClone();
    }

    /// <summary>
    /// Ajustement du contour du disque (jalon T3), comme dans WinJUPOS mais automatique : bord trouvé le long de 360 rayons
    /// (dernier passage au-dessus de la moitié entre le ciel et le disque près du bord), puis ellipse dont le rapport des axes
    /// vient des éphémérides ; centre, rayon et angle sont ajustés. Sur la vidéo de Fred du 24/02/2026 : 301 points, écart
    /// de 1,1 px, axe à 0,5° de celui que donnent les bandes, pour un angle P de 7,8°.
    /// 1.4.1 : le rayon à mi-hauteur tombe à l'intérieur du vrai bord (Jupiter s'assombrit vers le bord, et la turbulence
    /// étale ce bord). Le profil moyen du bord est donc ajusté par un disque assombri et flouté : 180,6 px au lieu de 168,3
    /// sur l'empilement de mauvaise.ser (le contour automatique de WinJUPOS : 179,2 px), 172,9 au lieu de 161,0 sur celui
    /// de 21h21 ; les deux soirées donnent alors le même échantillonnage, 0,1253″/px (F/30,4). Sur une image turbulente,
    /// l'inclinaison de l'ellipse est mal tenue (l'aplatissement ne fait que 11 px) : pour Jupiter, l'axe est pris sur les
    /// bandes quand elles sont nettes.
    /// </summary>
    internal static class LimbFit {

        /// <summary>Cohérence du tenseur de structure à partir de laquelle le sens des bandes est jugé fiable.</summary>
        public const double MinBeltsCoherence = 0.3;

        /// <param name="axisFromBelts">Prendre l'axe sur les bandes quand elles sont nettes (Jupiter).</param>
        /// <param name="edgeModel">Chercher le vrai bord par le modèle du profil (pas pour Saturne : les anneaux).</param>
        public static DiskOutline Fit(float[] lum, int w, int h, double axisRatio, bool axisFromBelts, bool edgeModel) {
            int n = w * h;
            float top = Stacking.ImageMath.Percentile(lum, n, 99.9);
            // centre et rayon approchés
            double sx = 0, sy = 0; long count = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    if (lum[y * w + x] > 0.3f * top) { sx += x; sy += y; count++; }
            if (count < 50) return null;
            double cx = sx / count, cy = sy / count, r0 = Math.Sqrt(count / Math.PI);

            var blur = new float[n];
            var tmp = new float[n];
            Stacking.ImageMath.Gaussian(lum, blur, tmp, w, h, 1.0);
            var pts = new List<(double X, double Y)>();
            const double step = 0.25;
            int ns = (int)((1.5 - 0.5) * r0 / step);
            var prof = new double[ns];
            var rs = new double[ns];
            for (int i = 0; i < ns; i++) rs[i] = 0.5 * r0 + i * step;
            for (int k = 0; k < 360; k++) {
                double an = 2 * Math.PI * k / 360, dx = Math.Cos(an), dy = Math.Sin(an);
                bool inside = true;
                for (int i = 0; i < ns && inside; i++) {
                    double X = cx + rs[i] * dx, Y = cy + rs[i] * dy;
                    if (X < 1 || Y < 1 || X > w - 2 || Y > h - 2) { inside = false; break; }
                    prof[i] = Sample(blur, w, X, Y);
                }
                if (!inside) continue;
                double reference = Median(prof, rs, 0.8 * r0, 0.9 * r0), sky = Median(prof, rs, 1.3 * r0, double.MaxValue);
                if (reference - sky < 0.1 * top) continue;
                double thr = sky + 0.5 * (reference - sky);
                int last = -1;
                for (int i = 0; i < ns; i++) if (prof[i] > thr) last = i;
                if (last < 0 || last >= ns - 1) continue;
                double f = (prof[last] - thr) / (prof[last] - prof[last + 1]);
                double r = rs[last] + f * step;
                pts.Add((cx + r * dx, cy + r * dy));
            }
            if (pts.Count < 20) return null;

            double q = Math.Max(0.3, Math.Min(1, axisRatio));
            var best = Scan(pts, q, 0, 180, 0.25);
            if (best == null) return null;
            // points écartés (au-delà de 3 écarts robustes), puis balayage fin autour du meilleur angle
            var res = Residuals(pts, q, best);
            double med = Median(res.ToArray());
            double mad = Median(res.Select(v => Math.Abs(v - med)).ToArray());
            var kept = new List<(double X, double Y)>();
            for (int i = 0; i < pts.Count; i++) if (Math.Abs(res[i] - med) < 3 * 1.4826 * mad + 0.5) kept.Add(pts[i]);
            var used = kept.Count >= 20 ? kept : pts;
            var fine = Scan(used, q, best.Theta - 5, best.Theta + 5, 0.05) ?? best;
            Belts(lum, blur, tmp, w, h, fine);
            var o = fine;
            if (axisFromBelts && !double.IsNaN(fine.BeltsTheta) && fine.BeltsCoherence >= MinBeltsCoherence) {
                // axe imposé par les bandes : centre et rayon réajustés à cet angle
                var b = FitAt(used, q, fine.BeltsTheta);
                if (b != null) {
                    b.BeltsTheta = fine.BeltsTheta;
                    b.BeltsCoherence = fine.BeltsCoherence;
                    b.AxisFromBelts = true;
                    o = b;
                }
            }
            o.LimbTheta = fine.Theta;
            o.Points = pts.Count;
            o.Kept = used.Count;
            o.A50 = o.A;
            if (edgeModel) FitEdge(lum, w, h, o);
            return o;
        }

        // ---------------- vrai bord : modèle du profil (1.4.1) ----------------

        /// <summary>Noyau gaussien échantillonné tous les σ/8, de −6σ à +6σ (97 points), normalisé.</summary>
        private static readonly double[] Kernel = BuildKernel();

        private static double[] BuildKernel() {
            var k = new double[97];
            double sum = 0;
            for (int j = -48; j <= 48; j++) { k[j + 48] = Math.Exp(-0.5 * (j / 8.0) * (j / 8.0)); sum += k[j + 48]; }
            for (int j = 0; j < k.Length; j++) k[j] /= sum;
            return k;
        }

        /// <summary>
        /// Profil moyen du bord (médiane par anneau elliptique de 0,5 px, de 0,7 à 1,4 fois le rayon à mi-hauteur), ajusté
        /// par fond + I0·μ^k flouté par une gaussienne σ, avec μ = √(1 − (ρ/R)²) (Levenberg-Marquardt). R est le vrai bord.
        /// En cas d'échec (borne atteinte, profil trop court), le rayon à mi-hauteur est gardé.
        /// </summary>
        private static void FitEdge(float[] lum, int w, int h, DiskOutline o) {
            if (!FitEdgeCore(lum, w, h, o, false, out var par, out double rms)) return;
            o.A = par[0];
            o.EdgeModel = true;
            o.EdgeSigma = par[1];
            o.EdgeK = par[4];
            o.EdgeRms = rms;
        }

        /// <summary>
        /// Jalon T5 : flou (σ, px) et assombrissement (k) du bord d'une image traitée, au rayon connu du contour. Sur la
        /// dérotation de Fred traitée par ondelettes : σ 1,65 px et k 1,35, contre 7,8 px et 1,18 sur l'empilement brut.
        /// </summary>
        public static bool EdgeShape(float[] lum, int w, int h, DiskOutline o, out double sigma, out double k) {
            sigma = k = 0;
            if (!FitEdgeCore(lum, w, h, o, true, out var par, out _)) return false;
            sigma = par[1];
            k = par[4];
            return true;
        }

        /// <summary>Modèle du profil du bord ; rayon libre, ou fixé à celui du contour (<paramref name="fixedRadius"/>).</summary>
        private static bool FitEdgeCore(float[] lum, int w, int h, DiskOutline o, bool fixedRadius, out double[] best, out double rms) {
            best = null;
            rms = double.NaN;
            double a = o.A, t = o.Theta * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t), q2 = o.Q * o.Q;
            const double bin = 0.5;
            double r0 = 0.7 * a, r1 = 1.4 * a;
            int nb = (int)((r1 - r0) / bin);
            if (nb < 40) return false;
            var lists = new List<float>[nb];
            for (int i = 0; i < nb; i++) lists[i] = new List<float>();
            int x0 = Math.Max(0, (int)(o.Cx - r1) - 1), x1 = Math.Min(w - 1, (int)(o.Cx + r1) + 1);
            int y0 = Math.Max(0, (int)(o.Cy - r1) - 1), y1 = Math.Min(h - 1, (int)(o.Cy + r1) + 1);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) {
                    double dx = x - o.Cx, dy = y - o.Cy;
                    double u = -dx * c - dy * s, v = dx * s - dy * c;
                    double rho = Math.Sqrt(u * u + v * v / q2);
                    if (rho < r0 || rho >= r1) continue;
                    int b = (int)((rho - r0) / bin);
                    if (b < nb) lists[b].Add(lum[y * w + x]);
                }
            var rr = new List<double>();
            var pp = new List<double>();
            for (int i = 0; i < nb; i++) {
                if (lists[i].Count < 5) continue;
                rr.Add(r0 + (i + 0.5) * bin);
                pp.Add(Median(lists[i].Select(v => (double)v).ToArray()));
            }
            if (rr.Count < 40) return false;
            var r = rr.ToArray();
            var p = pp.ToArray();
            var sky = new List<double>();
            double peak = 0;
            for (int i = 0; i < r.Length; i++) {
                if (r[i] > 1.3 * a) sky.Add(p[i]);
                if (p[i] > peak) peak = p[i];
            }
            if (peak <= 0) return false;
            double sky0 = sky.Count > 0 ? Median(sky.ToArray()) : 0.0;
            var lo = new[] { fixedRadius ? a : 0.8 * a, 0.3, 0.0, -1.0, 0.05 };
            var hi = new[] { fixedRadius ? a : 1.3 * a, 30.0, 10 * peak, 1.0, 3.0 };
            // trois départs (rayon, flou, assombrissement) ; sur les empilements de Fred, ils aboutissent au même minimum
            var starts = fixedRadius
                ? new[] { (1.0, 2.0, 0.8), (1.0, 5.0, 1.0), (1.0, 10.0, 1.3) }
                : new[] { (1.05, 4.0, 0.8), (1.07, 8.0, 1.0), (1.09, 12.0, 1.3) };
            double[] par = null;
            foreach (var (fr, s0, k0) in starts) {
                var trial = new[] { fr * a, s0, peak, sky0, k0 };
                double e = Levenberg(r, p, trial, lo, hi);
                if (!double.IsNaN(e) && (double.IsNaN(rms) || e < rms)) { rms = e; par = trial; }
            }
            if (par == null) return false;
            // borne atteinte : ajustement douteux, on garde la mi-hauteur
            if (!fixedRadius && (par[0] < lo[0] + 0.5 || par[0] > hi[0] - 0.5)) return false;
            if (par[1] > hi[1] - 0.1 || par[4] > hi[4] - 0.01) return false;
            best = par;
            return true;
        }

        // ---------------- profil du bord, partagé avec la dérotation (T4a) et les finitions (T5) ----------------

        private const double TableStep = 0.001;

        /// <summary>
        /// Profil du disque (sans le fond), de ρ = 0 à 1,5 rayon équatorial, normalisé au centre : μ^k flouté par une
        /// gaussienne d'écart-type <paramref name="sigmaRel"/> (en rayons).
        /// </summary>
        public static double[] ProfileTable(double sigmaRel, double k) {
            int n = (int)(1.5 / TableStep);
            var t = new double[n];
            double st = Math.Max(1e-6, sigmaRel) / 8;
            for (int i = 0; i < n; i++) {
                double r = i * TableStep, sum = 0;
                for (int j = -48; j <= 48; j++) {
                    double x = r - j * st;
                    if (x >= 1 || x <= -1) continue;
                    sum += Kernel[j + 48] * Math.Pow(Math.Sqrt(1 - x * x), k);
                }
                t[i] = sum;
            }
            double c0 = t[0] > 0 ? t[0] : 1;
            for (int i = 0; i < n; i++) t[i] /= c0;
            return t;
        }

        /// <summary>Profil de <see cref="ProfileTable"/> au rayon elliptique <paramref name="rho"/> (en rayons).</summary>
        public static double Lookup(double[] t, double rho) {
            double f = rho / TableStep;
            if (f <= 0) return t[0];
            int i = (int)f;
            if (i >= t.Length - 1) return t[t.Length - 1];
            double a = f - i;
            return t[i] * (1 - a) + t[i + 1] * a;
        }

        /// <summary>Profil modèle aux rayons <paramref name="r"/> : fond + I0·Σ G(j) μ(r − jσ/8)^k.</summary>
        private static void EdgeProfile(double[] par, double[] r, double[] m) {
            double R = par[0], st = par[1] / 8, i0 = par[2], sky = par[3], k = par[4];
            for (int n = 0; n < r.Length; n++) {
                double sum = 0;
                for (int j = -48; j <= 48; j++) {
                    double x = (r[n] - j * st) / R;
                    if (x >= 1 || x <= -1) continue;
                    sum += Kernel[j + 48] * Math.Pow(Math.Sqrt(1 - x * x), k);
                }
                m[n] = sky + i0 * sum;
            }
        }

        /// <summary>Levenberg-Marquardt borné, jacobien par différences centrées. Rend l'écart quadratique moyen, ou NaN.</summary>
        private static double Levenberg(double[] r, double[] data, double[] par, double[] lo, double[] hi) {
            int n = r.Length, np = par.Length;
            double[] hstep = { 0.05, 0.02, 1e-3 * Math.Max(par[2], 1e-3), 1e-4, 0.01 };
            var m = new double[n];
            var ma = new double[n];
            var mb = new double[n];
            var jac = new double[n, np];
            double Cost(double[] pr, double[] buf) {
                EdgeProfile(pr, r, buf);
                double sum = 0;
                for (int i = 0; i < n; i++) { double d = buf[i] - data[i]; sum += d * d; }
                return sum;
            }
            double cost = Cost(par, m);
            double lambda = 1e-3;
            for (int it = 0; it < 100; it++) {
                for (int k = 0; k < np; k++) {
                    var pa = (double[])par.Clone();
                    var pb = (double[])par.Clone();
                    pa[k] += hstep[k];
                    pb[k] -= hstep[k];
                    EdgeProfile(pa, r, ma);
                    EdgeProfile(pb, r, mb);
                    for (int i = 0; i < n; i++) jac[i, k] = (ma[i] - mb[i]) / (2 * hstep[k]);
                }
                EdgeProfile(par, r, m);
                var jtj = new double[np, np];
                var jtr = new double[np];
                for (int i = 0; i < n; i++) {
                    double d = m[i] - data[i];
                    for (int a = 0; a < np; a++) {
                        jtr[a] -= jac[i, a] * d;
                        for (int b = 0; b < np; b++) jtj[a, b] += jac[i, a] * jac[i, b];
                    }
                }
                bool improved = false;
                double gain = 0;
                while (lambda < 1e10) {
                    var mat = (double[,])jtj.Clone();
                    for (int a = 0; a < np; a++) mat[a, a] += lambda * (jtj[a, a] + 1e-12);
                    var delta = Solve(mat, jtr);
                    if (delta == null) { lambda *= 10; continue; }
                    var trial = new double[np];
                    for (int a = 0; a < np; a++) trial[a] = Math.Max(lo[a], Math.Min(hi[a], par[a] + delta[a]));
                    double c2 = Cost(trial, ma);
                    if (c2 < cost) {
                        gain = (cost - c2) / Math.Max(cost, 1e-300);
                        Array.Copy(trial, par, np);
                        cost = c2;
                        lambda = Math.Max(lambda / 10, 1e-9);
                        improved = true;
                        break;
                    }
                    lambda *= 10;
                }
                if (!improved || gain < 1e-9) break;
            }
            return double.IsNaN(cost) ? double.NaN : Math.Sqrt(cost / n);
        }

        /// <summary>Meilleure ellipse pour des angles de <paramref name="from"/> à <paramref name="to"/>.</summary>
        private static DiskOutline Scan(List<(double X, double Y)> pts, double q, double from, double to, double step) {
            DiskOutline best = null;
            for (double th = from; th < to; th += step) {
                var o = FitAt(pts, q, ((th % 180) + 180) % 180);
                if (o != null && (best == null || o.Rms < best.Rms)) best = o;
            }
            return best;
        }

        /// <summary>
        /// Ellipse d'angle imposé : dans le repère (u vers l'est, v vers le nord), (u − cu)² + (v − cv)²/q² = a²,
        /// linéaire en (2cu, 2cv, a² − cu² − cv²/q²) : moindres carrés directs.
        /// </summary>
        private static DiskOutline FitAt(List<(double X, double Y)> pts, double q, double thetaDeg) {
            double t = thetaDeg * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t), q2 = q * q;
            var m = new double[3, 3];
            var b = new double[3];
            foreach (var p in pts) {
                double u = -p.X * c - p.Y * s, v = p.X * s - p.Y * c;
                double r0 = u, r1 = v / q2, rhs = u * u + v * v / q2;
                var row = new[] { r0, r1, 1.0 };
                for (int i = 0; i < 3; i++) {
                    b[i] += row[i] * rhs;
                    for (int j = 0; j < 3; j++) m[i, j] += row[i] * row[j];
                }
            }
            var sol = Solve(m, b);
            if (sol == null) return null;
            double cu = sol[0] / 2, cv = sol[1] / 2, a2 = sol[2] + cu * cu + cv * cv / q2;
            if (a2 <= 0) return null;
            double a = Math.Sqrt(a2);
            double sum = 0;
            foreach (var p in pts) {
                double u = -p.X * c - p.Y * s, v = p.X * s - p.Y * c;
                double r = Math.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv) / q2) - a;
                sum += r * r;
            }
            return new DiskOutline {
                Cx = -cu * c + cv * s, Cy = -cu * s - cv * c, A = a, Q = q, Theta = thetaDeg, Rms = Math.Sqrt(sum / pts.Count)
            };
        }

        private static List<double> Residuals(List<(double X, double Y)> pts, double q, DiskOutline o) {
            double t = o.Theta * Math.PI / 180, c = Math.Cos(t), s = Math.Sin(t), q2 = q * q;
            double cu = -o.Cx * c - o.Cy * s, cv = o.Cx * s - o.Cy * c;
            var list = new List<double>(pts.Count);
            foreach (var p in pts) {
                double u = -p.X * c - p.Y * s, v = p.X * s - p.Y * c;
                list.Add(Math.Sqrt((u - cu) * (u - cu) + (v - cv) * (v - cv) / q2) - o.A);
            }
            return list;
        }

        /// <summary>Sens des bandes : tenseur de structure des gradients dans 70 % du disque.</summary>
        private static void Belts(float[] lum, float[] blur, float[] tmp, int w, int h, DiskOutline o) {
            Stacking.ImageMath.Gaussian(lum, blur, tmp, w, h, 2.0);
            double sxx = 0, syy = 0, sxy = 0, r2 = Math.Pow(0.7 * o.A, 2);
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++) {
                    double dx = x - o.Cx, dy = y - o.Cy;
                    if (dx * dx + dy * dy > r2) continue;
                    int i = y * w + x;
                    double gx = blur[i + 1] - blur[i - 1], gy = blur[i + w] - blur[i - w];
                    sxx += gx * gx; syy += gy * gy; sxy += gx * gy;
                }
            if (sxx + syy <= 0) return;
            double ang = 0.5 * Math.Atan2(2 * sxy, sxx - syy) * 180 / Math.PI;
            o.BeltsTheta = ((ang + 90) % 180 + 180) % 180;
            o.BeltsCoherence = Math.Sqrt((sxx - syy) * (sxx - syy) + 4 * sxy * sxy) / (sxx + syy);
        }

        private static double Sample(float[] img, int w, double x, double y) {
            int x0 = (int)x, y0 = (int)y;
            double fx = x - x0, fy = y - y0;
            int i = y0 * w + x0;
            return (1 - fx) * (1 - fy) * img[i] + fx * (1 - fy) * img[i + 1] + (1 - fx) * fy * img[i + w] + fx * fy * img[i + w + 1];
        }

        private static double Median(double[] prof, double[] rs, double from, double to) {
            var v = new List<double>();
            for (int i = 0; i < prof.Length; i++) if (rs[i] >= from && rs[i] <= to) v.Add(prof[i]);
            return v.Count == 0 ? 0 : Median(v.ToArray());
        }

        private static double Median(double[] v) {
            if (v.Length == 0) return 0;
            var c = (double[])v.Clone();
            Array.Sort(c);
            return c.Length % 2 == 1 ? c[c.Length / 2] : 0.5 * (c[c.Length / 2 - 1] + c[c.Length / 2]);
        }

        /// <summary>Système linéaire carré (Gauss-Jordan, pivot partiel) ; null si singulier.</summary>
        private static double[] Solve(double[,] m, double[] b) {
            int n = b.Length;
            var a = new double[n, n + 1];
            for (int i = 0; i < n; i++) { for (int j = 0; j < n; j++) a[i, j] = m[i, j]; a[i, n] = b[i]; }
            for (int col = 0; col < n; col++) {
                int piv = col;
                for (int r = col + 1; r < n; r++) if (Math.Abs(a[r, col]) > Math.Abs(a[piv, col])) piv = r;
                if (Math.Abs(a[piv, col]) < 1e-300) return null;
                if (piv != col) for (int j = 0; j <= n; j++) { double t = a[col, j]; a[col, j] = a[piv, j]; a[piv, j] = t; }
                for (int r = 0; r < n; r++) {
                    if (r == col) continue;
                    double f = a[r, col] / a[col, col];
                    for (int j = col; j <= n; j++) a[r, j] -= f * a[col, j];
                }
            }
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = a[i, n] / a[i, i];
            return x;
        }
    }
}
