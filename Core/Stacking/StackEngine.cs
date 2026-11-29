using Pianeta.Core.Processing;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Stacking {

    /// <summary>Lecture des couleurs demandée pour l'empilement.</summary>
    internal enum StackColor { Auto, Mono, MonoEqualized, RGGB, BGGR, GRBG, GBRG }

    internal sealed class StackOptions {
        public StackColor Color = StackColor.Auto;
        /// <summary>Flou appliqué avant de mesurer la qualité (px) : sans lui, le bruit fait paraître toutes les images aussi nettes.</summary>
        public double NoiseSigma = 3;

        public StackOptions Clone() => (StackOptions)MemberwiseClone();
        public bool SameAs(StackOptions o) => o != null && o.Color == Color && Math.Abs(o.NoiseSigma - NoiseSigma) < 1e-9;
    }

    internal readonly struct StackProgress {
        public readonly string Phase;
        public readonly double Fraction;
        public StackProgress(string phase, double fraction) { Phase = phase; Fraction = fraction; }
    }

    /// <summary>Mesures d'une image de la vidéo.</summary>
    internal sealed class FrameMeasure {
        public double Quality;
        public double Cx, Cy;
        public int BoxX0, BoxY0, BoxX1, BoxY1;
        public bool Touches;
        /// <summary>Décalage vers la référence : image(p + D) = référence(p), en pixels.</summary>
        public double Dx, Dy;
        public double Ncc = double.NaN;
        public bool Usable = true;
    }

    /// <summary>Résultat de l'analyse : qualité de chaque image, ordre de tri, décalages.</summary>
    internal sealed class StackAnalysis {
        public VideoSource Source;
        public StackOptions Options;
        /// <summary>Matrice utilisée pour dématricer (None : monochrome ou vidéo déjà en couleur).</summary>
        public BayerPattern Pattern;
        /// <summary>Monochrome à partir d'un capteur couleur (filtre IR) : chaque case de la matrice ramenée au même niveau.</summary>
        public bool Equalize;
        public float[] CfaGains;
        public FrameMeasure[] Frames;
        /// <summary>Images utilisables, de la meilleure à la moins bonne.</summary>
        public int[] Order;
        public int Best;
        /// <summary>Vrai quand l'objet déborde de l'image (Lune, Soleil) : alignement sur le centre de l'image, sans disque.</summary>
        public bool Surface;
        public IntRect Zone;
        public double Drift;
        public double MedianNcc;
        public int Rejected;
        public int OutputPlanes => Source.Planes == 3 || Pattern != BayerPattern.None ? 3 : 1;
    }

    /// <summary>Image empilée : plans entrelacés, dans les unités de la vidéo (0 à la pleine échelle).</summary>
    internal sealed class StackResult {
        public int Width, Height, Planes;
        public float[] Data;
        public int Count;
        public double KeepPercent;
        public StackAnalysis Analysis;
        public double FullScale;
        public float Black, White;
        public DateTime MidUtc = DateTime.MinValue;
        // jalon T4b : dérotation de la vidéo
        public bool Derotated;
        /// <summary>Rotations appliquées aux images gardées (degrés, de la première à la dernière, vers le milieu).</summary>
        public double DerotFrom, DerotTo;
        /// <summary>Contour ajusté sur l'empilement rapide (cadre de la référence).</summary>
        public DiskOutline DerotOutline;
        /// <summary>Pourquoi la dérotation n'a pas été faite, s'il y a lieu.</summary>
        public string DerotNote;
        // jalon E2 : alignement local
        public bool LocalAligned;
        public int LocalPoints, LocalBox;
        /// <summary>Décalage local moyen (px) des mesures retenues, et part des mesures retenues.</summary>
        public double LocalRms, LocalValid;
        /// <summary>Pourquoi l'alignement local n'a pas été fait, s'il y a lieu.</summary>
        public string LocalNote;
    }

    /// <summary>Jalon T4b : dérotation demandée pendant l'empilement.</summary>
    internal sealed class StackDerotation {
        public Planet Planet = Planet.Jupiter;
        public bool NorthDown, Mirror;
    }

    /// <summary>
    /// Empilement rapide (jalon E1, à la façon d'AutoStakkert) : qualité de chaque image (énergie du gradient après un flou
    /// qui écarte le bruit), référence faite des meilleures images, alignement global par corrélation (pyramide grossière
    /// puis fine, sous-pixel), moyenne des X % meilleures images. Jalon E2 (1.11.0 ; par défaut depuis la 1.11.5) : alignement local (<see cref="LocalAlign"/>).
    /// </summary>
    internal static class StackEngine {

        private const int CoarseRadius = 12;   // ± 12 px au niveau le plus réduit (÷ 8) : ± 96 px sur l'image
        private const int FineRadius = 2;
        private const double MinNcc = 0.6;

        public static void Resolve(VideoSource s, StackColor c, out BayerPattern pattern, out bool equalize) {
            equalize = false;
            pattern = BayerPattern.None;
            if (s.Planes == 3) return;   // vidéo déjà en couleur
            switch (c) {
                case StackColor.Auto: pattern = s.Bayer; break;
                case StackColor.Mono: break;
                case StackColor.MonoEqualized: equalize = true; break;
                case StackColor.RGGB: pattern = BayerPattern.RGGB; break;
                case StackColor.BGGR: pattern = BayerPattern.BGGR; break;
                case StackColor.GRBG: pattern = BayerPattern.GRBG; break;
                case StackColor.GBRG: pattern = BayerPattern.GBRG; break;
            }
        }

        private sealed class Worker {
            public readonly FrameReader Reader;
            public readonly float[] Lum, Blur, Tmp;
            public Worker(VideoSource s) {
                Reader = s.CreateReader();
                int n = s.Width * s.Height;
                Lum = new float[n];
                Blur = new float[n];
                Tmp = new float[n];
            }
        }

        private sealed class Level {
            public float[] Img;
            public int W, H;
        }

        // ---------------- Analyse ----------------

        public static StackAnalysis Analyze(VideoSource src, StackOptions opt, IProgress<StackProgress> progress, CancellationToken ct) {
            int n = src.FrameCount, w = src.Width, h = src.Height, planes = src.Planes;
            Resolve(src, opt.Color, out var pattern, out bool equalize);
            bool bayerLum = planes == 1 && (src.Layout == VideoLayout.Bayer || pattern != BayerPattern.None || equalize);
            var a = new StackAnalysis { Source = src, Options = opt.Clone(), Pattern = pattern, Equalize = equalize, Frames = new FrameMeasure[n] };
            var po = ImageMath.Parallelism(ct);

            // 1. Qualité et position de chaque image
            int done = 0;
            Parallel.For(0, n, po, () => new Worker(src), (i, state, wk) => {
                ImageMath.Luminance(wk.Reader.Read(i), w, h, planes, bayerLum, wk.Lum);
                a.Frames[i] = Measure(wk, w, h, opt.NoiseSigma);
                int d = Interlocked.Increment(ref done);
                if (d % 8 == 0 || d == n) progress?.Report(new StackProgress($"Qualité des images : {d} / {n}", 0.45 * d / n));
                return wk;
            }, wk => { });
            ct.ThrowIfCancellationRequested();

            var byQuality = Enumerable.Range(0, n).Where(i => a.Frames[i].Quality > 0).OrderByDescending(i => a.Frames[i].Quality).ToList();
            if (byQuality.Count == 0) throw new InvalidOperationException("Aucune image exploitable (vidéo noire ou uniforme ?).");
            a.Best = byQuality[0];
            a.Surface = a.Frames.Count(f => f.Touches) > n / 2;
            a.Zone = ChooseZone(a.Frames[a.Best], w, h, a.Surface);
            int levels = 0;
            while (levels < 3 && Math.Min(a.Zone.W, a.Zone.H) / (2 << levels) >= 24) levels++;

            // 2. Référence : les meilleures images, recalées sur la toute meilleure, puis moyennées
            var wk0 = new Worker(src);
            ImageMath.Luminance(wk0.Reader.Read(a.Best), w, h, planes, bayerLum, wk0.Lum);
            var bestLum = (float[])wk0.Lum.Clone();
            if (equalize) a.CfaGains = CfaGains(wk0.Reader.Samples, bestLum, w, h);
            var t0 = Templates(Pyramid(Blurred(bestLum, w, h, wk0), w, h, levels), a.Zone, levels);

            int refCount = Math.Min(byQuality.Count, Math.Max(5, Math.Min(50, n / 10)));
            var refAcc = new float[w * h];
            var refWt = new float[w * h];
            object gate = new object();
            var bestMeasure = a.Frames[a.Best];
            Parallel.For(0, refCount, po, () => (wk: new Worker(src), acc: new float[w * h], wt: new float[w * h]), (k, state, t) => {
                int i = byQuality[k];
                ImageMath.Luminance(t.wk.Reader.Read(i), w, h, planes, bayerLum, t.wk.Lum);
                var pyr = Pyramid(Blurred(t.wk.Lum, w, h, t.wk), w, h, levels);
                var g = Guess(a, a.Frames[i], bestMeasure);
                var (dx, dy, _) = Align(t0, pyr, levels, g.X, g.Y);
                ImageMath.AccumulateShifted(t.wk.Lum, w, h, 1, dx, dy, t.acc, t.wt);
                return t;
            }, t => {
                lock (gate) {
                    for (int p = 0; p < refAcc.Length; p++) { refAcc[p] += t.acc[p]; refWt[p] += t.wt[p]; }
                }
            });
            ct.ThrowIfCancellationRequested();
            for (int p = 0; p < refAcc.Length; p++) refAcc[p] = refWt[p] > 0 ? refAcc[p] / refWt[p] : bestLum[p];
            var templates = Templates(Pyramid(Blurred(refAcc, w, h, wk0), w, h, levels), a.Zone, levels);
            progress?.Report(new StackProgress("Référence prête", 0.5));

            // 3. Alignement de chaque image sur la référence
            done = 0;
            Parallel.For(0, n, po, () => new Worker(src), (i, state, wk) => {
                var f = a.Frames[i];
                if (f.Quality > 0) {
                    ImageMath.Luminance(wk.Reader.Read(i), w, h, planes, bayerLum, wk.Lum);
                    var pyr = Pyramid(Blurred(wk.Lum, w, h, wk), w, h, levels);
                    var g = Guess(a, f, bestMeasure);
                    var (dx, dy, score) = Align(templates, pyr, levels, g.X, g.Y);
                    f.Dx = dx;
                    f.Dy = dy;
                    f.Ncc = score;
                    f.Usable = score >= MinNcc;
                } else {
                    f.Usable = false;
                }
                int d = Interlocked.Increment(ref done);
                if (d % 8 == 0 || d == n) progress?.Report(new StackProgress($"Alignement : {d} / {n}", 0.5 + 0.5 * d / n));
                return wk;
            }, wk => { });
            ct.ThrowIfCancellationRequested();

            a.Order = byQuality.Where(i => a.Frames[i].Usable).ToArray();
            if (a.Order.Length == 0) throw new InvalidOperationException("Alignement impossible sur toutes les images.");
            a.Rejected = n - a.Order.Length;
            var nccs = a.Order.Select(i => a.Frames[i].Ncc).OrderBy(v => v).ToArray();
            a.MedianNcc = nccs[nccs.Length / 2];
            a.Drift = a.Order.Max(i => Math.Sqrt(a.Frames[i].Dx * a.Frames[i].Dx + a.Frames[i].Dy * a.Frames[i].Dy));
            return a;
        }

        /// <summary>Qualité (énergie du gradient sur l'objet, après flou), centroïde et cadre de l'objet.</summary>
        private static FrameMeasure Measure(Worker wk, int w, int h, double sigma) {
            var m = new FrameMeasure();
            int n = w * h;
            var lum = wk.Lum;
            var b = wk.Blur;
            ImageMath.Gaussian(lum, b, wk.Tmp, w, h, sigma);
            float top = ImageMath.Percentile(b, n, 99.5), bg = ImageMath.Percentile(b, n, 5);
            if (top - bg > 1e-3f * Math.Max(1f, Math.Abs(top))) {
                float thr = bg + 0.5f * (top - bg);
                var mask = new bool[n];
                for (int i = 0; i < n; i++) mask[i] = b[i] > thr;
                var core = ImageMath.Erode(mask, w, h, 9);
                double e = 0, sum = 0;
                long count = 0;
                for (int pass = 0; pass < 2 && count < 50; pass++) {
                    var use = pass == 0 ? core : mask;
                    e = 0; sum = 0; count = 0;
                    for (int y = 1; y < h - 1; y++) {
                        int row = y * w;
                        for (int x = 1; x < w - 1; x++) {
                            int i = row + x;
                            if (!use[i]) continue;
                            double gx = (b[i + 1] - b[i - 1]) * 0.5, gy = (b[i + w] - b[i - w]) * 0.5;
                            e += gx * gx + gy * gy;
                            sum += b[i];
                            count++;
                        }
                    }
                }
                if (count > 0) {
                    double mean = sum / count;
                    if (mean > 1e-6) m.Quality = e / count / (mean * mean);
                }
            }

            // Centroïde et cadre de l'objet (image non floutée)
            float top2 = ImageMath.Percentile(lum, n, 99.5), bg2 = ImageMath.Percentile(lum, n, 5);
            float thr2 = bg2 + 0.25f * (top2 - bg2);
            double sw = 0, sx = 0, sy = 0;
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            int top0 = 0, bottom = 0, left = 0, right = 0;
            for (int y = 0; y < h; y++) {
                int row = y * w;
                for (int x = 0; x < w; x++) {
                    float v = lum[row + x];
                    if (v <= thr2) continue;
                    double wt = v - bg2;
                    sw += wt; sx += wt * x; sy += wt * y;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                    if (y == 0) top0++;
                    if (y == h - 1) bottom++;
                    if (x == 0) left++;
                    if (x == w - 1) right++;
                }
            }
            if (sw > 0) {
                m.Cx = sx / sw; m.Cy = sy / sw;
                m.BoxX0 = x0; m.BoxY0 = y0; m.BoxX1 = x1; m.BoxY1 = y1;
            } else {
                m.Cx = w / 2.0; m.Cy = h / 2.0;
                m.BoxX0 = 0; m.BoxY0 = 0; m.BoxX1 = w - 1; m.BoxY1 = h - 1;
            }
            m.Touches = top0 > 0.3 * w || bottom > 0.3 * w || left > 0.3 * h || right > 0.3 * h;
            // 1.1.2 : Lune en plein champ (Copernic, vidéo de Fred) : les mers grises restent sous le seuil face aux reflets
            // des remparts, les bords ne comptent pas comme clairs ; mais l'objet couvre presque toute l'image : surface aussi
            if (sw > 0 && x1 - x0 + 1 >= 0.85 * w && y1 - y0 + 1 >= 0.85 * h) m.Touches = true;
            return m;
        }

        /// <summary>Zone de corrélation : la planète et une marge (512 px au plus), ou le centre de l'image en mode surface.</summary>
        private static IntRect ChooseZone(FrameMeasure best, int w, int h, bool surface) {
            IntRect Central() {
                int tw = Math.Max(16, (int)(w * 0.6)), th = Math.Max(16, (int)(h * 0.6));
                tw = Math.Min(tw, w); th = Math.Min(th, h);
                return new IntRect((w - tw) / 2, (h - th) / 2, tw, th);
            }
            if (surface) return Central();
            int x0 = Math.Max(8, best.BoxX0 - 16), y0 = Math.Max(8, best.BoxY0 - 16);
            int x1 = Math.Min(w - 9, best.BoxX1 + 16), y1 = Math.Min(h - 9, best.BoxY1 + 16);
            if (x1 - x0 > 512) { int c = (x0 + x1) / 2; x0 = c - 256; x1 = c + 256; }
            if (y1 - y0 > 512) { int c = (y0 + y1) / 2; y0 = c - 256; y1 = c + 256; }
            if (x1 - x0 < 16 || y1 - y0 < 16) return Central();
            return new IntRect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>Point de départ de la recherche : écart des centroïdes (planète), aucun en mode surface.</summary>
        private static (double X, double Y) Guess(StackAnalysis a, FrameMeasure f, FrameMeasure best) =>
            a.Surface ? (0.0, 0.0) : (f.Cx - best.Cx, f.Cy - best.Cy);

        private static float[] Blurred(float[] lum, int w, int h, Worker wk) {
            var o = new float[w * h];
            ImageMath.Gaussian(lum, o, wk.Tmp, w, h, 1.5);
            return o;
        }

        private static List<Level> Pyramid(float[] img, int w, int h, int levels) {
            var list = new List<Level> { new Level { Img = img, W = w, H = h } };
            for (int l = 0; l < levels; l++) {
                var p = list[l];
                var d = ImageMath.Down2(p.Img, p.W, p.H, out int w2, out int h2);
                list.Add(new Level { Img = d, W = w2, H = h2 });
            }
            return list;
        }

        private static ImageMath.Template[] Templates(List<Level> pyr, IntRect zone, int levels) {
            var t = new ImageMath.Template[levels + 1];
            for (int l = 0; l <= levels; l++) {
                var r = l == 0 ? zone : zone.Scale(1 << l);
                var lv = pyr[l];
                // la zone réduite doit rester dans l'image réduite
                int x = Math.Max(0, Math.Min(r.X, lv.W - 8)), y = Math.Max(0, Math.Min(r.Y, lv.H - 8));
                int ww = Math.Min(r.W, lv.W - x), hh = Math.Min(r.H, lv.H - y);
                t[l] = new ImageMath.Template(lv.Img, lv.W, new IntRect(x, y, ww, hh));
            }
            return t;
        }

        /// <summary>Recherche grossière à fine du décalage, puis sommet de parabole pour le sous-pixel.</summary>
        private static (double Dx, double Dy, double Score) Align(ImageMath.Template[] t, List<Level> f, int levels, double gx, double gy) {
            int scale = 1 << levels;
            int cx = (int)Math.Round(gx / scale), cy = (int)Math.Round(gy / scale);
            (int Dx, int Dy, double Score) r = (cx, cy, -2);
            for (int l = levels; l >= 0; l--) {
                var lv = f[l];
                r = ImageMath.Search(t[l], lv.Img, lv.W, lv.H, cx, cy, l == levels ? CoarseRadius : FineRadius);
                if (l > 0) { cx = r.Dx * 2; cy = r.Dy * 2; }
            }
            var l0 = f[0];
            double ox = ImageMath.Parabola(ImageMath.Ncc(t[0], l0.Img, l0.W, l0.H, r.Dx - 1, r.Dy), r.Score,
                                          ImageMath.Ncc(t[0], l0.Img, l0.W, l0.H, r.Dx + 1, r.Dy));
            double oy = ImageMath.Parabola(ImageMath.Ncc(t[0], l0.Img, l0.W, l0.H, r.Dx, r.Dy - 1), r.Score,
                                          ImageMath.Ncc(t[0], l0.Img, l0.W, l0.H, r.Dx, r.Dy + 1));
            return (r.Dx + ox, r.Dy + oy, r.Score);
        }

        /// <summary>Gains des quatre cases de la matrice (monochrome IR) : chaque case ramenée au niveau moyen, sur l'objet.</summary>
        private static float[] CfaGains(float[] raw, float[] lum, int w, int h) {
            int n = w * h;
            float top = ImageMath.Percentile(lum, n, 99.5), bg = ImageMath.Percentile(lum, n, 5);
            float thr = bg + 0.5f * (top - bg);
            var sum = new double[4];
            var cnt = new long[4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) {
                    int i = y * w + x;
                    if (lum[i] <= thr) continue;
                    int k = (y & 1) * 2 + (x & 1);
                    sum[k] += raw[i] - bg;
                    cnt[k]++;
                }
            var g = new float[] { 1, 1, 1, 1 };
            double all = 0;
            int used = 0;
            for (int k = 0; k < 4; k++) if (cnt[k] > 0) { all += sum[k] / cnt[k]; used++; }
            if (used < 4 || all <= 0) return g;
            all /= 4;
            for (int k = 0; k < 4; k++) {
                double mk = sum[k] / cnt[k];
                if (mk > 0) g[k] = (float)Math.Max(0.25, Math.Min(4, all / mk));
            }
            return g;
        }

        // ---------------- Empilement ----------------

        private sealed class StackWorker {
            public readonly FrameReader Reader;
            public readonly float[] Rgb, Mono, Acc, Wt, MapX, MapY;
            public readonly LocalAlign.Work Local;
            public StackWorker(VideoSource s, int planes, VideoDerotation vd = null, LocalAlign la = null) {
                Reader = s.CreateReader();
                int n = s.Width * s.Height;
                Rgb = planes == 3 && s.Planes == 1 ? new float[n * 3] : null;
                Mono = new float[n];
                Acc = new float[n * planes];
                Wt = new float[n];
                if (vd != null) {
                    MapX = new float[vd.BoxWidth * vd.BoxHeight];
                    MapY = new float[vd.BoxWidth * vd.BoxHeight];
                }
                Local = la?.NewWork();
            }
        }

        /// <summary>
        /// Moyenne des <paramref name="keep"/> meilleures images, recalées sur la référence. Jalon T4b : avec
        /// <paramref name="derot"/>, chaque image est aussi ramenée à l'heure du milieu de l'empilement (dérotation).
        /// Jalon E2 : avec <paramref name="local"/>, chaque image est en plus recalée zone par zone (1.11.2 : aussi avec la dérotation).
        /// </summary>
        public static StackResult Stack(StackAnalysis a, int keep, IProgress<StackProgress> progress, CancellationToken ct, StackDerotation derot = null,
                                        StackLocal local = null) {
            var src = a.Source;
            int w = src.Width, h = src.Height, n = w * h, planes = a.OutputPlanes;
            keep = Math.Max(1, Math.Min(keep, a.Order.Length));
            var sel = a.Order.Take(keep).ToArray();
            var mid = DateTime.MinValue;
            if (src.TimesUtc != null) {
                long t0 = sel.Min(i => src.TimesUtc[i].Ticks), t1 = sel.Max(i => src.TimesUtc[i].Ticks);
                mid = new DateTime(t0 + (t1 - t0) / 2, DateTimeKind.Utc);
            } else if (src.StartUtc > DateTime.MinValue) {
                mid = src.StartUtc;
            }

            // jalon T4b : contour sur un empilement rapide des 40 meilleures images, puis rotation de chaque image
            VideoDerotation vd = null;
            double[] delta = null;
            double dFrom = 0, dTo = 0;
            DiskOutline outline = null;
            string note = null;
            if (derot != null) {
                if (a.Surface) {
                    note = "Dérotation ignorée : vidéo de surface (Lune, paysage), sans disque entier.";
                } else if (src.TimesUtc == null) {
                    note = "Dérotation impossible : la vidéo ne donne pas l'heure de chaque image (SER sans horodatage, ou AVI).";
                } else {
                    progress?.Report(new StackProgress("Dérotation : contour du disque…", 0));
                    var quick = sel.Take(Math.Min(sel.Length, 40)).ToArray();
                    var pre = Accumulate(a, quick, planes, null, null, null, ct, out var pw);
                    var lum = new float[n];
                    for (int p = 0; p < n; p++) {
                        float sum = 0;
                        for (int c = 0; c < planes; c++) sum += pre[p * planes + c];
                        lum[p] = pw[p] > 0 ? sum / (planes * pw[p]) : 0;
                    }
                    var eph0 = PlanetEphemeris.Compute(derot.Planet, mid);
                    outline = LimbFit.Fit(lum, w, h, eph0.AxisRatio, axisFromBelts: derot.Planet == Planet.Jupiter, edgeModel: derot.Planet != Planet.Saturn);
                    if (outline == null) {
                        note = "Dérotation impossible : contour du disque introuvable ; empilement sans dérotation.";
                    } else {
                        // axe ramené dans ]−90° ; 90°] : l'extrémité du haut porte le nord, sauf « nord en bas »
                        double th = ((outline.Theta % 180) + 180) % 180;
                        outline.Theta = th > 90 ? th - 180 : th;
                        vd = new VideoDerotation(outline, eph0, derot.NorthDown, derot.Mirror, w, h);
                        delta = new double[src.FrameCount];
                        dFrom = double.MaxValue;
                        dTo = double.MinValue;
                        foreach (int i in sel) {
                            double d = Derotation.SignedAngle(eph0.GridCm - PlanetEphemeris.Compute(derot.Planet, src.TimesUtc[i]).GridCm);
                            delta[i] = d * Math.PI / 180;
                            dFrom = Math.Min(dFrom, d);
                            dTo = Math.Max(dTo, d);
                        }
                    }
                }
            }

            // jalon E2 : alignement local ; 1.11.2 : mesuré pendant l'empilement, sur les images dérotées s'il y a lieu
            LocalAlign lp = null;
            string localNote = null;
            if (local != null) {
                lp = LocalAlign.Prepare(a, sel, local.Box, vd, delta, progress, ct);
                if (lp == null) localNote = "Alignement local impossible : pas assez de zones contrastées ; empilement global.";
            }

            var acc = Accumulate(a, sel, planes, vd, delta, progress, ct, out var wt, lp);

            float max = 0;
            for (int p = 0; p < n; p++) {
                float c = wt[p];
                for (int k = 0; k < planes; k++) {
                    int o = p * planes + k;
                    acc[o] = c > 0 ? acc[o] / c : 0;
                    if (acc[o] > max) max = acc[o];
                }
            }

            var r = new StackResult {
                Width = w, Height = h, Planes = planes, Data = acc, Count = sel.Length, Analysis = a,
                KeepPercent = 100.0 * sel.Length / src.FrameCount,
                FullScale = max > src.FullScale * 1.001 ? 65535 : src.FullScale,
                MidUtc = mid,
                Derotated = vd != null, DerotFrom = dFrom, DerotTo = dTo, DerotOutline = outline, DerotNote = note,
                LocalAligned = lp != null, LocalPoints = lp?.Points ?? 0, LocalBox = lp?.Box ?? 0,
                LocalRms = lp?.Rms ?? 0, LocalValid = lp?.Valid ?? 0, LocalNote = localNote
            };
            Levels(acc, n, planes, out r.Black, out r.White);
            return r;
        }

        /// <summary>
        /// Somme des images <paramref name="frames"/>, recalées (et dérotées si <paramref name="vd"/>, et recalées zone par
        /// zone si <paramref name="lp"/>), et leurs poids.
        /// </summary>
        private static float[] Accumulate(StackAnalysis a, int[] frames, int planes, VideoDerotation vd, double[] delta,
                                          IProgress<StackProgress> progress, CancellationToken ct, out float[] weights,
                                          LocalAlign lp = null) {
            var src = a.Source;
            int w = src.Width, h = src.Height, n = w * h;
            var acc = new float[n * planes];
            var wt = new float[n];
            object gate = new object();
            int done = 0;
            string phase = vd != null && lp != null ? "Empilement avec dérotation et alignement local"
                         : vd != null ? "Empilement avec dérotation" : lp != null ? "Empilement avec alignement local" : "Empilement";
            // moins de fils qu'à l'analyse : chaque fil garde une image empilée complète
            var po = ImageMath.Parallelism(ct, 6);
            Parallel.For(0, frames.Length, po, () => new StackWorker(src, planes, vd, lp), (k, state, wk) => {
                int i = frames[k];
                var s = wk.Reader.Read(i);
                float[] img = s;
                if (src.Planes == 1 && a.Pattern != BayerPattern.None) {
                    // 1.1.1 : bords francs (Lune, paysage) : dématriçage qui suit les contours ; planète : bilinéaire, moins bruité
                    if (a.Surface) ImageMath.DemosaicMhc(s, w, h, a.Pattern, wk.Rgb);
                    else ImageMath.Demosaic(s, w, h, a.Pattern, wk.Rgb);
                    img = wk.Rgb;
                } else if (src.Planes == 1 && a.Equalize && a.CfaGains != null) {
                    for (int y = 0; y < h; y++) {
                        int row = y * w;
                        float g0 = a.CfaGains[(y & 1) * 2], g1 = a.CfaGains[(y & 1) * 2 + 1];
                        for (int x = 0; x < w; x++) wk.Mono[row + x] = s[row + x] * ((x & 1) == 0 ? g0 : g1);
                    }
                    img = wk.Mono;
                }
                var f = a.Frames[i];
                if (vd != null) vd.Map(delta[i], wk.MapX, wk.MapY);
                if (lp != null) {
                    // jalon E2 (1.11.2) : décalages locaux mesurés dans la même lecture (échantillons bruts : s)
                    lp.Measure(wk.Local, s, f.Dx, f.Dy, vd, wk.MapX, wk.MapY);
                    // 1.11.3 : lecture pixel par pixel seulement dans la boîte du champ (et de la dérotation), simple décalage ailleurs
                    int rx0 = lp.FX0, ry0 = lp.FY0, rx1 = lp.FX1, ry1 = lp.FY1;
                    if (vd != null) {
                        rx0 = Math.Min(rx0, vd.X0);
                        ry0 = Math.Min(ry0, vd.Y0);
                        rx1 = Math.Max(rx1, vd.X1);
                        ry1 = Math.Max(ry1, vd.Y1);
                    }
                    ImageMath.AccumulateShiftedExcept(img, w, h, planes, f.Dx, f.Dy, wk.Acc, wk.Wt, rx0, ry0, rx1, ry1);
                    if (vd != null)
                        ImageMath.AccumulateField(img, w, h, planes, f.Dx, f.Dy, wk.Local.FieldX, wk.Local.FieldY, lp.GridW, lp.Step, wk.Acc, wk.Wt,
                                                  wk.MapX, wk.MapY, vd.X0, vd.Y0, vd.X1, vd.Y1, rx0, ry0, rx1, ry1);
                    else
                        ImageMath.AccumulateField(img, w, h, planes, f.Dx, f.Dy, wk.Local.FieldX, wk.Local.FieldY, lp.GridW, lp.Step, wk.Acc, wk.Wt,
                                                  rx0: rx0, ry0: ry0, rx1: rx1, ry1: ry1);
                } else if (vd != null) {
                    ImageMath.AccumulateShiftedExcept(img, w, h, planes, f.Dx, f.Dy, wk.Acc, wk.Wt, vd.X0, vd.Y0, vd.X1, vd.Y1);
                    ImageMath.AccumulateMapped(img, w, h, planes, f.Dx, f.Dy, wk.MapX, wk.MapY, vd.X0, vd.Y0, vd.X1, vd.Y1, wk.Acc, wk.Wt);
                } else {
                    ImageMath.AccumulateShifted(img, w, h, planes, f.Dx, f.Dy, wk.Acc, wk.Wt);
                }
                int d = Interlocked.Increment(ref done);
                if (progress != null && (d % 4 == 0 || d == frames.Length))
                    progress.Report(new StackProgress($"{phase} : {d} / {frames.Length}", (double)d / frames.Length));
                return wk;
            }, wk => {
                lock (gate) {
                    for (int p = 0; p < acc.Length; p++) acc[p] += wk.Acc[p];
                    for (int p = 0; p < wt.Length; p++) wt[p] += wk.Wt[p];
                }
                if (lp != null) lp.Collect(wk.Local);
            });
            ct.ThrowIfCancellationRequested();
            weights = wt;
            return acc;
        }

        /// <summary>Noir (0,5 %) et blanc (99,99 %) d'une image, tous plans confondus.</summary>
        public static void Levels(float[] data, int pixels, int planes, out float black, out float white) {
            black = float.MaxValue;
            white = 0;
            for (int c = 0; c < planes; c++) {
                black = Math.Min(black, ImageMath.Percentile(data, pixels, 0.5, 200000, planes, c));
                white = Math.Max(white, ImageMath.Percentile(data, pixels, 99.99, 200000, planes, c));
            }
            if (black < 0) black = 0;
            if (white <= black) white = black + 1;
        }
    }
}
