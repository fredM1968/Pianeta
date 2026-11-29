using Pianeta.Core.Stacking;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Processing {

    /// <summary>Une image de la série (jalon T4a) : empilement, contour ajusté, éphémérides à son heure.</summary>
    internal sealed class DerotationInput {
        public FloatImage Image;
        public DiskOutline Outline;
        public PhysicalEphemeris Eph;
        public double Weight = 1;
        /// <summary>Gain qui ramène la luminosité du disque à celle de l'image de référence.</summary>
        public double Gain = 1;
        /// <summary>Correction du centre du contour trouvée par le recalage fin (pixels de l'image).</summary>
        public double ShiftX, ShiftY;
        /// <summary>Corrélation des détails avec la référence après recalage (NaN si pas mesurée).</summary>
        public double Match = double.NaN;
        /// <summary>Image de référence (1.5.1) : seule à compter loin du disque quand les satellites sont gardés nets.</summary>
        public bool IsReference;
    }

    internal sealed class DerotationOptions {
        public bool NorthDown, Mirror;
        /// <summary>
        /// Compensation de l'assombrissement du bord : chaque détail prend la luminosité qu'a le disque à sa nouvelle place,
        /// d'après le profil du bord mesuré par le contour (disque assombri μ^k et flouté σ).
        /// </summary>
        public bool LimbProfile;
        /// <summary>
        /// 1.5.1 : satellites nets. Au-delà de 1,12 rayon du centre, seule l'image de référence compte (fondu depuis 1,03) :
        /// un satellite qui a bougé pendant la série n'y laisse plus de traînée.
        /// </summary>
        public bool SharpSatellites;
    }

    /// <summary>
    /// Dérotation d'images (jalon T4a), comme « De-rotation of images » dans WinJUPOS : chaque empilement est ramené à une
    /// même heure, dans la géométrie d'une image de référence, puis les images sont moyennées. Pour chaque pixel du disque
    /// à l'heure choisie : latitude et longitude (projection inverse), puis position du même détail dans chaque image (la
    /// longitude ne change pas, le méridien central si), lue en bicubique. Poids nul près du bord de chaque image (μ &lt; 0,15),
    /// plein au-delà de μ = 0,6. Assombrissement du bord compensé par le profil mesuré (rapport du profil à la nouvelle place
    /// et à l'ancienne) : la loi μ^k seule, sans le flou, laissait un anneau sombre près du bord. Hors du disque et tout près
    /// du bord, les images sont simplement superposées (même place relative sur le contour), avec un fondu entre μ₀ = 0 et 0,35.
    /// Prototype sur les vidéos de Fred du 24/02/2026 (20h45 et 21h21, 21,8° de rotation) : après dérotation, les détails des
    /// deux cartes en longitude coïncident à 0,5° près ; la moyenne a 25 % de bruit fin en moins.
    /// </summary>
    internal static class Derotation {

        /// <summary>
        /// Image ramenée à l'heure de <paramref name="target"/>, dans le cadre <paramref name="frame"/> (contour de l'image de
        /// référence, de taille <paramref name="width"/> × <paramref name="height"/>). <paramref name="planes"/> : 1 (luminance)
        /// ou 3 (une image monochrome est alors recopiée dans les trois couleurs).
        /// </summary>
        public static float[] Run(IList<DerotationInput> inputs, DiskOutline frame, int width, int height, PhysicalEphemeris target,
                                  DerotationOptions opt, int planes, CancellationToken ct) {
            int n = inputs.Count, w = width, h = height, P = planes;
            var v0 = new PlanetView(frame, target, opt.NorthDown, opt.Mirror);
            var views = new PlanetView[n];
            var dLon = new double[n];
            for (int i = 0; i < n; i++) {
                var o = inputs[i].Outline.Clone();
                o.Cx += inputs[i].ShiftX;
                o.Cy += inputs[i].ShiftY;
                views[i] = new PlanetView(o, inputs[i].Eph, opt.NorthDown, opt.Mirror);
                // le détail de longitude L est à L − MC de chaque image : l'écart change de MC(heure choisie) − MC(image)
                dLon[i] = SignedAngle(target.GridCm - inputs[i].Eph.GridCm) * Math.PI / 180;
            }
            // profils du bord (rayon elliptique en unités du rayon équatorial), normalisés au centre
            double[] t0 = opt.LimbProfile ? LimbTable(frame) : null;
            var ti = new double[n][];
            for (int i = 0; i < n && opt.LimbProfile; i++) ti[i] = LimbTable(inputs[i].Outline);
            double q0 = frame.Q > 0 ? frame.Q : 1;
            bool satRef = false;
            for (int i = 0; i < n; i++) satRef |= opt.SharpSatellites && inputs[i].IsReference && inputs[i].Weight > 0;
            var output = new float[w * h * P];
            Parallel.For(0, h, new ParallelOptions { CancellationToken = ct }, y => {
                var accD = new double[P];
                var accS = new double[P];
                var val = new double[P];
                for (int x = 0; x < w; x++) {
                    bool inside = v0.Inverse(x, y, out double lat, out double dl0, out double mu0) && mu0 > 0;
                    double du = ((x - v0.Cx) * v0.Ex + (y - v0.Cy) * v0.Ey) / v0.A;
                    double dv = ((x - v0.Cx) * v0.Nx + (y - v0.Cy) * v0.Ny) / v0.A;
                    double rho0 = Math.Sqrt(du * du + dv * dv / (q0 * q0));
                    double m0 = t0 != null ? Lookup(t0, rho0) : 1;
                    // loin du disque, les autres images s'effacent devant la référence (satellites nets)
                    double far = 1;
                    if (satRef && rho0 > 1.03) {
                        double u = Math.Min(1, (rho0 - 1.03) / 0.09);
                        far = 1 - u * u * (3 - 2 * u);
                    }
                    Array.Clear(accD, 0, P);
                    Array.Clear(accS, 0, P);
                    double wD = 0, wS = 0;
                    for (int i = 0; i < n; i++) {
                        var d = inputs[i];
                        var vi = views[i];
                        double wi0 = d.Weight;
                        if (wi0 <= 0) continue;
                        // même place relative sur le contour (hors du disque et tout près du bord)
                        double ws = d.IsReference || !satRef ? wi0 : wi0 * far;
                        if (ws > 0) {
                            double sx = vi.Cx + vi.A * (du * vi.Ex + dv * vi.Nx), sy = vi.Cy + vi.A * (du * vi.Ey + dv * vi.Ny);
                            Sample(d.Image, sx, sy, val, P);
                            for (int c = 0; c < P; c++) accS[c] += ws * d.Gain * val[c];
                            wS += ws;
                        }
                        if (!inside) continue;
                        // même détail, à l'heure de l'image
                        vi.Forward(lat, dl0 + dLon[i], out double px, out double py, out double mui);
                        if (mui <= 0.15) continue;
                        double t = Math.Min(1, (mui - 0.15) / 0.45), wi = wi0 * t * t * (3 - 2 * t);
                        double ld = 1;
                        if (t0 != null) {
                            double dui = ((px - vi.Cx) * vi.Ex + (py - vi.Cy) * vi.Ey) / vi.A;
                            double dvi = ((px - vi.Cx) * vi.Nx + (py - vi.Cy) * vi.Ny) / vi.A;
                            double qi = d.Outline.Q > 0 ? d.Outline.Q : 1;
                            double mi = Lookup(ti[i], Math.Sqrt(dui * dui + dvi * dvi / (qi * qi)));
                            ld = Math.Max(0.2, Math.Min(5, m0 / Math.Max(mi, 1e-6)));
                        }
                        Sample(d.Image, px, py, val, P);
                        for (int c = 0; c < P; c++) accD[c] += wi * d.Gain * ld * val[c];
                        wD += wi;
                    }
                    double b = inside && wD > 1e-9 ? Math.Min(1, mu0 / 0.35) : 0;
                    int ob = (y * w + x) * P;
                    for (int c = 0; c < P; c++) {
                        double s = wS > 0 ? accS[c] / wS : 0;
                        double dd = wD > 1e-9 ? accD[c] / wD : s;
                        output[ob + c] = (float)Math.Max(0, b * dd + (1 - b) * s);
                    }
                }
            });
            return output;
        }

        /// <summary>Luminosité moyenne du disque (μ &gt; 0,5), pour ramener les images à la même luminosité.</summary>
        public static double DiskMean(FloatImage img, DiskOutline o, PhysicalEphemeris eph, DerotationOptions opt) {
            var v = new PlanetView(o, eph, opt.NorthDown, opt.Mirror);
            int w = img.Width, h = img.Height, p = img.Planes;
            int x0 = Math.Max(0, (int)(o.Cx - o.A) - 1), x1 = Math.Min(w - 1, (int)(o.Cx + o.A) + 1);
            int y0 = Math.Max(0, (int)(o.Cy - o.A) - 1), y1 = Math.Min(h - 1, (int)(o.Cy + o.A) + 1);
            double sum = 0;
            long count = 0;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) {
                    if (!v.Inverse(x, y, out _, out _, out double mu) || mu <= 0.5) continue;
                    int i = (y * w + x) * p;
                    double s = 0;
                    for (int c = 0; c < p; c++) s += img.Data[i + c];
                    sum += s / p;
                    count++;
                }
            return count > 0 ? sum / count : 0;
        }

        /// <summary>
        /// Recalage fin : chaque image dérotée seule est comparée à la référence dérotée (détails de 1,5 à 6 px, μ &gt; 0,6),
        /// décalage entier jusqu'à ±4 px puis sous-pixel (parabole), reporté sur le centre de son contour ; deux passes.
        /// Sur 20h45 contre 21h21 : (−2,5 ; +1,25) px, la corrélation passe de 0,940 à 0,951.
        /// </summary>
        public static void Register(IList<DerotationInput> inputs, int refIndex, DiskOutline frame, int width, int height,
                                    PhysicalEphemeris target, DerotationOptions opt, CancellationToken ct) {
            int w = width, h = height, n = w * h;
            var refList = new[] { inputs[refIndex] };
            var refLum = Run(refList, frame, w, h, target, opt, 1, ct);
            var tmp = new float[n];
            var refDog = Dog(refLum, w, h, tmp);
            var v0 = new PlanetView(frame, target, opt.NorthDown, opt.Mirror);
            var mask = new List<int>();
            for (int y = 5; y < h - 5; y++)
                for (int x = 5; x < w - 5; x++)
                    if (v0.Inverse(x, y, out _, out _, out double mu) && mu > 0.6) mask.Add(y * w + x);
            if (mask.Count < 1000) return;
            inputs[refIndex].Match = 1;
            for (int i = 0; i < inputs.Count; i++) {
                if (i == refIndex || inputs[i].Weight <= 0) continue;
                var d = inputs[i];
                double scale = d.Outline.A / frame.A;
                for (int pass = 0; pass < 2; pass++) {
                    ct.ThrowIfCancellationRequested();
                    var lum = Run(new[] { d }, frame, w, h, target, opt, 1, ct);
                    var dog = Dog(lum, w, h, tmp);
                    double best = double.NegativeInfinity;
                    int bx = 0, by = 0;
                    var c = new double[9, 9];
                    for (int sy = -4; sy <= 4; sy++)
                        for (int sx = -4; sx <= 4; sx++) {
                            double v = Ncc(dog, refDog, mask, w, sx, sy);
                            c[sy + 4, sx + 4] = v;
                            if (v > best) { best = v; bx = sx; by = sy; }
                        }
                    double fx = bx, fy = by;
                    if (bx > -4 && bx < 4) fx += Parabola(c[by + 4, bx + 3], c[by + 4, bx + 4], c[by + 4, bx + 5]);
                    if (by > -4 && by < 4) fy += Parabola(c[by + 3, bx + 4], c[by + 4, bx + 4], c[by + 5, bx + 4]);
                    d.Match = best;
                    // le contenu doit glisser de (fx, fy) : le centre du contour se déplace d'autant, en sens inverse
                    d.ShiftX = Math.Max(-8, Math.Min(8, d.ShiftX - fx * scale));
                    d.ShiftY = Math.Max(-8, Math.Min(8, d.ShiftY - fy * scale));
                    if (Math.Abs(fx) < 0.1 && Math.Abs(fy) < 0.1) break;
                }
            }
        }

        /// <summary>Bruit fin du disque (écart robuste de l'image moins son flou de 1 px, μ &gt; 0,5).</summary>
        public static double FineNoise(float[] data, int w, int h, int planes, DiskOutline o, PhysicalEphemeris eph, DerotationOptions opt) {
            int n = w * h;
            var lum = new float[n];
            for (int i = 0; i < n; i++) {
                float s = 0;
                for (int c = 0; c < planes; c++) s += data[i * planes + c];
                lum[i] = s / planes;
            }
            var blur = new float[n];
            var tmp = new float[n];
            ImageMath.Gaussian(lum, blur, tmp, w, h, 1.0);
            var v = new PlanetView(o, eph, opt.NorthDown, opt.Mirror);
            var d = new List<double>();
            for (int y = 0; y < h; y += 1)
                for (int x = 0; x < w; x++) {
                    if (!v.Inverse(x, y, out _, out _, out double mu) || mu <= 0.5) continue;
                    int i = y * w + x;
                    d.Add(lum[i] - blur[i]);
                }
            if (d.Count < 100) return double.NaN;
            var a = d.ToArray();
            Array.Sort(a);
            double med = a[a.Length / 2];
            for (int i = 0; i < a.Length; i++) a[i] = Math.Abs(a[i] - med);
            Array.Sort(a);
            return 1.4826 * a[a.Length / 2];
        }

        // ---------------- outils ----------------

        /// <summary>
        /// Profil du bord du disque, normalisé au centre : μ^k flouté par la gaussienne σ trouvés par le modèle du bord (T3) ;
        /// à défaut, k = 1 et σ = 5 % du rayon.
        /// </summary>
        private static double[] LimbTable(DiskOutline o) {
            double sig = o.EdgeModel && o.EdgeSigma > 0 ? o.EdgeSigma / o.A : 0.05;
            double k = o.EdgeModel && o.EdgeK > 0 ? o.EdgeK : 1.0;
            return LimbFit.ProfileTable(sig, k);
        }

        private static double Lookup(double[] t, double rho) => LimbFit.Lookup(t, rho);

        /// <summary>Angle ramené dans ]−180 ; 180].</summary>
        public static double SignedAngle(double a) {
            a %= 360;
            if (a > 180) a -= 360;
            if (a <= -180) a += 360;
            return a;
        }

        private static float[] Dog(float[] lum, int w, int h, float[] tmp) {
            var a = new float[lum.Length];
            var b = new float[lum.Length];
            ImageMath.Gaussian(lum, a, tmp, w, h, 1.5);
            ImageMath.Gaussian(lum, b, tmp, w, h, 6.0);
            for (int i = 0; i < a.Length; i++) a[i] -= b[i];
            return a;
        }

        /// <summary>Corrélation de <paramref name="mov"/> décalé de (sx, sy) avec <paramref name="fix"/>, sur le masque.</summary>
        private static double Ncc(float[] mov, float[] fix, List<int> mask, int w, int sx, int sy) {
            double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
            int cnt = 0, off = -sy * w - sx;
            foreach (int i in mask) {
                double a = mov[i + off], b = fix[i];
                sa += a; sb += b; saa += a * a; sbb += b * b; sab += a * b;
                cnt++;
            }
            if (cnt < 2) return double.NegativeInfinity;
            double cov = sab - sa * sb / cnt, va = saa - sa * sa / cnt, vb = sbb - sb * sb / cnt;
            return va > 0 && vb > 0 ? cov / Math.Sqrt(va * vb) : double.NegativeInfinity;
        }

        private static double Parabola(double a, double b, double c) {
            double den = a - 2 * b + c;
            if (Math.Abs(den) < 1e-12) return 0;
            return Math.Max(-0.5, Math.Min(0.5, 0.5 * (a - c) / den));
        }

        /// <summary>Lecture bicubique (Catmull-Rom), bords prolongés ; 1 plan demandé : moyenne des couleurs.</summary>
        private static void Sample(FloatImage img, double x, double y, double[] val, int planes) {
            int w = img.Width, h = img.Height, ip = img.Planes;
            var data = img.Data;
            if (x < 0) x = 0; else if (x > w - 1) x = w - 1;
            if (y < 0) y = 0; else if (y > h - 1) y = h - 1;
            int x0 = (int)x, y0 = (int)y;
            double fx = x - x0, fy = y - y0;
            for (int c = 0; c < planes; c++) val[c] = 0;
            for (int j = 0; j < 4; j++) {
                int yy = y0 - 1 + j;
                yy = yy < 0 ? 0 : (yy >= h ? h - 1 : yy);
                double wy = Cr(fy, j);
                if (wy == 0) continue;
                for (int i = 0; i < 4; i++) {
                    int xx = x0 - 1 + i;
                    xx = xx < 0 ? 0 : (xx >= w ? w - 1 : xx);
                    double wgt = wy * Cr(fx, i);
                    int o = (yy * w + xx) * ip;
                    if (ip == 1) {
                        double v = data[o] * wgt;
                        for (int c = 0; c < planes; c++) val[c] += v;
                    } else if (planes == 1) {
                        val[0] += (data[o] + data[o + 1] + data[o + 2]) / 3.0 * wgt;
                    } else {
                        for (int c = 0; c < planes; c++) val[c] += data[o + c] * wgt;
                    }
                }
            }
        }

        /// <summary>Poids de Catmull-Rom du voisin <paramref name="i"/> (0 à 3) pour la fraction <paramref name="t"/>.</summary>
        private static double Cr(double t, int i) {
            switch (i) {
                case 0: return ((-t + 2) * t - 1) * t * 0.5;
                case 1: return ((3 * t - 5) * t * t + 2) * 0.5;
                case 2: return ((-3 * t + 4) * t + 1) * t * 0.5;
                default: return (t - 1) * t * t * 0.5;
            }
        }
    }
}
