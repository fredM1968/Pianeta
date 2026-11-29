using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Pianeta.Core.Processing;

namespace Pianeta.Core.Stacking {

    /// <summary>Jalon E2 : alignement local demandé pendant l'empilement.</summary>
    internal sealed class StackLocal {
        /// <summary>Côté des zones (px) ; deux zones voisines se recouvrent de moitié.</summary>
        public int Box = 48;
    }

    /// <summary>
    /// Jalon E2 : alignement local, à la façon d'AutoStakkert. La turbulence ne fait pas que déplacer l'image entière : elle
    /// la déforme, d'environ 0,75 px par zone de 48 px sur la vidéo de Jupiter de Fred (06/02/2026, 2026-02-06-1957_7).
    /// Après l'alignement global (et la dérotation, si elle est demandée), chaque image gardée est recalée zone par zone :
    /// <list type="number">
    /// <item>référence : les 50 meilleures images gardées, luminance recalée (et dérotée) comme pour l'empilement, moyenne
    /// floutée de 2,5 px (1.11.2 : la meilleure de chaque cinquantième de la vidéo, moins nette : gain plus faible sur la
    /// vidéo complète de Fred) ;</item>
    /// <item>zones carrées tous les demi-côtés, gardées si elles sont sur l'objet (75 % au moins au-dessus de 30 % du
    /// niveau ; toute l'image en mode surface) et contrastées ;</item>
    /// <item>pendant l'empilement, dans chaque image : luminance recalée (et dérotée) sur la zone utile, floutée de 2,5 px,
    /// corrélation normalisée de chaque zone en partant de 0 et en montant vers le meilleur score (± 6 px), sous-pixel par
    /// parabole ; mesure écartée sous 0,5 ou au bord de la recherche ;</item>
    /// <item>champ de décalages lissé (gaussienne d'un demi-côté) sur une grille d'un quart de côté, nul hors des zones ;
    /// l'image est relue en chaque pixel au décalage global (plus la dérotation) plus le décalage local (bicubique).</item>
    /// <item>1.11.3, planète : la référence a la géométrie de ses 50 images, souvent prises dans le même moment de bonne
    /// turbulence (et, sans dérotation, à leur instant moyen : la planète tourne). Le champ moyen de 100 images gardées
    /// réparties sur toute la vidéo (au plus le cinquième des images) est retiré du champ de chaque image : l'image
    /// empilée garde la géométrie moyenne des images gardées (milieu de la vidéo). 1.11.4 : aussi avec la dérotation
    /// (déformation fixe de 0,44 px mesurée sans ce recentrage sur la vidéo de Fred).</item>
    /// <item>1.11.3 : décalage local appliqué seulement dans la boîte où le champ n'est pas nul (disque et abords) ; ailleurs,
    /// simple décalage global (plus rapide).</item>
    /// </list>
    /// 1.11.2 : mesure et empilement dans la même lecture de chaque image, flou limité à la zone utile ; combinable avec la
    /// dérotation (le décalage local mesuré sur l'image dérotée s'ajoute à la position de lecture de la dérotation).
    /// Tests de Fred (1.11.0, vidéo complète, 2 206 images) : détails +10 % de 0,7 à 2 px, +6 % de 2 à 4 px, bruit inchangé.
    /// </summary>
    internal sealed class LocalAlign {

        public const double MatchSigma = 2.5;
        public const int Radius = 6;
        public const double MinNcc = 0.5;
        private const int RefFrames = 50;
        private const int MaxPoints = 2500;

        /// <summary>Grille du champ : nœud (i, j) au pixel (i·Step ; j·Step).</summary>
        public int Step, GridW, GridH;
        public int Points, Box;
        /// <summary>Boîte (bornes comprises) hors de laquelle le champ est nul.</summary>
        public int FX0, FY0, FX1, FY1;
        /// <summary>Champ moyen retiré de chaque image (recentrage), ou null.</summary>
        private float[] meanX, meanY;
        /// <summary>Nombre d'images du recentrage (0 : pas de recentrage).</summary>
        public int Recentred;

        private int w, h, srcPlanes;
        private bool bayerLum;
        private int mx0, my0, mw, mh;          // zone utile de la mesure (zones et marges)
        private ImageMath.Template[] templates; // dans le repère de la zone utile
        private (int Node, double W)[][] links;
        private double fadeLevel;
        private readonly object gate = new object();
        private long valid, total;
        private double sumSq;

        /// <summary>Décalage local moyen (px, quadratique) des mesures retenues.</summary>
        public double Rms { get { lock (gate) return valid > 0 ? Math.Sqrt(sumSq / valid) : 0; } }
        /// <summary>Part des mesures retenues.</summary>
        public double Valid { get { lock (gate) return total > 0 ? (double)valid / total : 0; } }

        /// <summary>Mémoire de travail d'un fil d'empilement.</summary>
        internal sealed class Work {
            public readonly float[] Lum, Warp, Blur, Tmp, FieldX, FieldY;
            public readonly double[] Scores = new double[(2 * Radius + 3) * (2 * Radius + 3)];
            public readonly double[] Sx, Sy, Sw;
            public long Valid, Total;
            public double SumSq;
            public Work(LocalAlign la) {
                Lum = new float[la.w * la.h];
                int m = la.mw * la.mh, nodes = la.GridW * la.GridH;
                Warp = new float[m];
                Blur = new float[m];
                Tmp = new float[m];
                FieldX = new float[nodes];
                FieldY = new float[nodes];
                Sx = new double[nodes];
                Sy = new double[nodes];
                Sw = new double[nodes];
            }
        }

        public Work NewWork() => new Work(this);

        /// <summary>Ajoute le bilan d'un fil (fin de l'empilement).</summary>
        public void Collect(Work wk) {
            lock (gate) {
                valid += wk.Valid;
                total += wk.Total;
                sumSq += wk.SumSq;
            }
            wk.Valid = wk.Total = 0;
            wk.SumSq = 0;
        }

        /// <summary>
        /// Référence, zones et grille, avant l'empilement des images <paramref name="frames"/> (de la meilleure à la moins
        /// bonne) ; <paramref name="vd"/> et <paramref name="delta"/> : dérotation, ou null. Null s'il y a moins de 3 zones.
        /// </summary>
        public static LocalAlign Prepare(StackAnalysis a, int[] frames, int box, VideoDerotation vd, double[] delta,
                                         IProgress<StackProgress> progress, CancellationToken ct) {
            var src = a.Source;
            var la = new LocalAlign {
                w = src.Width, h = src.Height, srcPlanes = src.Planes,
                bayerLum = src.Planes == 1 && (src.Layout == VideoLayout.Bayer || a.Pattern != BayerPattern.None || a.Equalize)
            };
            int w = la.w, h = la.h, n = w * h;
            box = Math.Max(16, Math.Min(256, box & ~1));
            int half = box / 2;
            la.Box = box;
            var po = ImageMath.Parallelism(ct);

            // 1. Référence : les meilleures images gardées, recalées (et dérotées) comme pour l'empilement
            progress?.Report(new StackProgress("Alignement local : référence…", 0));
            var refs = frames.Take(Math.Min(frames.Length, RefFrames)).ToArray();
            var acc = new double[n];
            object gate = new object();
            int bw = vd?.BoxWidth ?? 0, bh = vd?.BoxHeight ?? 0;
            Parallel.For(0, refs.Length, po, () => (rd: src.CreateReader(), lum: new float[n], warp: new float[n], acc: new double[n],
                                                    mapX: vd != null ? new float[bw * bh] : null, mapY: vd != null ? new float[bw * bh] : null),
                (k, state, t) => {
                    int i = refs[k];
                    var f = a.Frames[i];
                    ImageMath.Luminance(t.rd.Read(i), w, h, la.srcPlanes, la.bayerLum, t.lum);
                    if (vd != null) vd.Map(delta[i], t.mapX, t.mapY);
                    WarpLum(t.lum, w, h, f.Dx, f.Dy, vd, t.mapX, t.mapY, 0, 0, w, h, t.warp);
                    for (int p = 0; p < n; p++) t.acc[p] += t.warp[p];
                    return t;
                }, t => {
                    lock (gate) {
                        for (int p = 0; p < n; p++) acc[p] += t.acc[p];
                    }
                });
            ct.ThrowIfCancellationRequested();
            var mean = new float[n];
            for (int p = 0; p < n; p++) mean[p] = (float)(acc[p] / refs.Length);
            var rb = new float[n];
            ImageMath.Gaussian(mean, rb, new float[n], w, h, MatchSigma);

            // 2. Zones : sur l'objet (sauf en mode surface) et contrastées
            float top = ImageMath.Percentile(rb, n, 99.5), bg = ImageMath.Percentile(rb, n, 5);
            float thr = bg + 0.3f * (top - bg);
            double minStd = 0.01 * (top - bg);
            int W1 = w + 1;
            var inMask = new double[W1 * (h + 1)];
            var sum = new double[W1 * (h + 1)];
            var sum2 = new double[W1 * (h + 1)];
            for (int y = 0; y < h; y++) {
                double rm = 0, rs = 0, rs2 = 0;
                for (int x = 0; x < w; x++) {
                    double v = rb[y * w + x];
                    rm += a.Surface || v > thr ? 1 : 0;
                    rs += v;
                    rs2 += v * v;
                    int j = (y + 1) * W1 + x + 1, up = y * W1 + x + 1;
                    inMask[j] = inMask[up] + rm;
                    sum[j] = sum[up] + rs;
                    sum2[j] = sum2[up] + rs2;
                }
            }
            double Area(double[] ii, int x0, int y0, int x1, int y1) => ii[y1 * W1 + x1] - ii[y0 * W1 + x1] - ii[y1 * W1 + x0] + ii[y0 * W1 + x0];

            int margin = half + Radius + 2;
            if (w - 2 * margin < 1 || h - 2 * margin < 1) return null;
            int step = Math.Max(4, half);
            while (((w - 2 * margin) / step + 1) * (long)((h - 2 * margin) / step + 1) > MaxPoints) step += Math.Max(1, half / 2);
            var pts = new List<(int X, int Y)>();
            double area = (double)box * box;
            for (int y = margin; y < h - margin; y += step)
                for (int x = margin; x < w - margin; x += step) {
                    int x0 = x - half, y0 = y - half, x1 = x0 + box, y1 = y0 + box;
                    if (Area(inMask, x0, y0, x1, y1) < 0.75 * area) continue;
                    double m = Area(sum, x0, y0, x1, y1) / area, v = Area(sum2, x0, y0, x1, y1) / area - m * m;
                    if (v < minStd * minStd) continue;
                    pts.Add((x, y));
                }
            if (pts.Count < 3) return null;
            la.Points = pts.Count;

            // 3. Zone utile : les zones et la marge de recherche ; modèles pris dans la référence recadrée
            int reach0 = half + Radius + 2;
            la.mx0 = Math.Max(0, pts.Min(p => p.X) - reach0);
            la.my0 = Math.Max(0, pts.Min(p => p.Y) - reach0);
            la.mw = Math.Min(w, pts.Max(p => p.X) + reach0 + 1) - la.mx0;
            la.mh = Math.Min(h, pts.Max(p => p.Y) + reach0 + 1) - la.my0;
            var crop = new float[la.mw * la.mh];
            for (int y = 0; y < la.mh; y++) Array.Copy(rb, (la.my0 + y) * w + la.mx0, crop, y * la.mw, la.mw);
            la.templates = pts.Select(p => new ImageMath.Template(crop, la.mw, new IntRect(p.X - half - la.mx0, p.Y - half - la.my0, box, box))).ToArray();

            // 4. Grille du champ et poids de chaque zone sur ses nœuds (gaussienne d'un demi-côté, coupée à 3 σ)
            int gstep = Math.Max(4, box / 4);
            int gw = (w - 1) / gstep + 2, gh = (h - 1) / gstep + 2, nodes = gw * gh;
            la.Step = gstep;
            la.GridW = gw;
            la.GridH = gh;
            double sig = Math.Max(half, step);
            int reach = (int)Math.Ceiling(3 * sig / gstep);
            la.links = new (int Node, double W)[pts.Count][];
            var full = new double[nodes];
            for (int k = 0; k < pts.Count; k++) {
                var list = new List<(int, double)>();
                int cx = pts[k].X / gstep, cy = pts[k].Y / gstep;
                for (int j = Math.Max(0, cy - reach); j <= Math.Min(gh - 1, cy + reach); j++)
                    for (int i = Math.Max(0, cx - reach); i <= Math.Min(gw - 1, cx + reach); i++) {
                        double dx = i * gstep - pts[k].X, dy = j * gstep - pts[k].Y;
                        double q = Math.Exp(-(dx * dx + dy * dy) / (2 * sig * sig));
                        if (q < 0.011) continue;
                        list.Add((j * gw + i, q));
                        full[j * gw + i] += q;
                    }
                la.links[k] = list.ToArray();
            }
            la.fadeLevel = 0.5 * full.Max();

            // 5. Boîte du champ : nœuds touchés par une zone, plus une maille (interpolation bilinéaire)
            int ni0 = gw, ni1 = -1, nj0 = gh, nj1 = -1;
            for (int j = 0; j < gh; j++)
                for (int i = 0; i < gw; i++) {
                    if (full[j * gw + i] <= 0) continue;
                    if (i < ni0) ni0 = i;
                    if (i > ni1) ni1 = i;
                    if (j < nj0) nj0 = j;
                    if (j > nj1) nj1 = j;
                }
            la.FX0 = Math.Max(0, (ni0 - 1) * gstep);
            la.FX1 = Math.Min(w - 1, (ni1 + 1) * gstep);
            la.FY0 = Math.Max(0, (nj0 - 1) * gstep);
            la.FY1 = Math.Min(h - 1, (nj1 + 1) * gstep);

            // 6. Recentrage (planète, avec ou sans dérotation) : champ moyen d'images réparties sur toute la vidéo
            if (!a.Surface) {
                var sample = Spread(frames, Math.Min(100, Math.Max(1, frames.Length / 5)));
                var sx = new double[nodes];
                var sy = new double[nodes];
                int done = 0;
                Parallel.For(0, sample.Length, po, () => (rd: src.CreateReader(), wk: la.NewWork(),
                                                          mapX: vd != null ? new float[bw * bh] : null, mapY: vd != null ? new float[bw * bh] : null),
                    (k, state, t) => {
                    int i = sample[k];
                    if (vd != null) vd.Map(delta[i], t.mapX, t.mapY);
                    la.Measure(t.wk, t.rd.Read(i), a.Frames[i].Dx, a.Frames[i].Dy, vd, t.mapX, t.mapY);
                    lock (gate) {
                        for (int j = 0; j < nodes; j++) { sx[j] += t.wk.FieldX[j]; sy[j] += t.wk.FieldY[j]; }
                    }
                    int d = Interlocked.Increment(ref done);
                    if (d % 4 == 0 || d == sample.Length)
                        progress?.Report(new StackProgress($"Alignement local : recentrage {d} / {sample.Length}", (double)d / sample.Length));
                    return t;
                }, t => { });
                ct.ThrowIfCancellationRequested();
                la.meanX = new float[nodes];
                la.meanY = new float[nodes];
                for (int j = 0; j < nodes; j++) {
                    la.meanX[j] = (float)(sx[j] / sample.Length);
                    la.meanY[j] = (float)(sy[j] / sample.Length);
                }
                la.Recentred = sample.Length;
            }
            return la;
        }

        /// <summary>
        /// Champ de décalages locaux d'une image (dans <see cref="Work.FieldX"/>, <see cref="Work.FieldY"/>) :
        /// <paramref name="raw"/> = échantillons lus, (<paramref name="gx"/> ; <paramref name="gy"/>) = décalage global,
        /// <paramref name="mapX"/>, <paramref name="mapY"/> = positions de lecture de la dérotation pour cette image (ou null).
        /// </summary>
        public void Measure(Work wk, float[] raw, double gx, double gy, VideoDerotation vd, float[] mapX, float[] mapY) {
            ImageMath.Luminance(raw, w, h, srcPlanes, bayerLum, wk.Lum);
            WarpLum(wk.Lum, w, h, gx, gy, vd, mapX, mapY, mx0, my0, mw, mh, wk.Warp);
            ImageMath.Gaussian(wk.Warp, wk.Blur, wk.Tmp, mw, mh, MatchSigma);
            int nodes = GridW * GridH;
            Array.Clear(wk.Sx, 0, nodes);
            Array.Clear(wk.Sy, 0, nodes);
            Array.Clear(wk.Sw, 0, nodes);
            for (int p = 0; p < templates.Length; p++) {
                wk.Total++;
                if (!MeasureZone(templates[p], wk.Blur, mw, mh, wk.Scores, out double lx, out double ly)) continue;
                wk.Valid++;
                wk.SumSq += lx * lx + ly * ly;
                foreach (var (node, q) in links[p]) {
                    wk.Sw[node] += q;
                    wk.Sx[node] += q * lx;
                    wk.Sy[node] += q * ly;
                }
            }
            var mx = meanX;
            var my = meanY;
            for (int j = 0; j < nodes; j++) {
                double s = wk.Sw[j];
                double fx = 0, fy = 0;
                if (s >= 1e-9) {
                    double fade = Math.Min(1, s / fadeLevel);
                    fx = wk.Sx[j] / s * fade;
                    fy = wk.Sy[j] / s * fade;
                }
                // recentrage : la géométrie moyenne des images gardées, et non celle de la référence
                if (mx != null) {
                    fx -= mx[j];
                    fy -= my[j];
                }
                wk.FieldX[j] = (float)fx;
                wk.FieldY[j] = (float)fy;
            }
        }

        /// <summary>Meilleure image de chaque tranche (numéro d'image = ordre du temps), complétée par les meilleures restantes.</summary>
        private static int[] Spread(int[] frames, int k) {
            if (k <= 0) return Array.Empty<int>();
            int lo = frames.Min(), hi = frames.Max();
            double span = hi - lo + 1;
            var taken = new bool[k];
            var chosen = new List<int>(k);
            var used = new HashSet<int>();
            foreach (int i in frames) {
                int b = (int)Math.Min(k - 1, (i - lo) * k / span);
                if (taken[b]) continue;
                taken[b] = true;
                chosen.Add(i);
                used.Add(i);
                if (chosen.Count == k) break;
            }
            foreach (int i in frames) {
                if (chosen.Count >= k) break;
                if (used.Add(i)) chosen.Add(i);
            }
            return chosen.ToArray();
        }

        /// <summary>
        /// Luminance relue (bilinéaire, bords prolongés) sur la zone (<paramref name="x0"/>, <paramref name="y0"/>,
        /// <paramref name="ww"/> × <paramref name="hh"/>) : position de la dérotation dans sa boîte (sinon le pixel lui-même)
        /// plus le décalage global.
        /// </summary>
        private static void WarpLum(float[] lum, int w, int h, double sx, double sy, VideoDerotation vd, float[] mapX, float[] mapY,
                                    int x0, int y0, int ww, int hh, float[] dst) {
            int bw = vd?.BoxWidth ?? 0;
            double xmax = w - 1.001, ymax = h - 1.001;
            for (int y = 0; y < hh; y++) {
                int yy = y0 + y;
                bool rowIn = vd != null && mapX != null && yy >= vd.Y0 && yy <= vd.Y1;
                for (int x = 0; x < ww; x++) {
                    int xx = x0 + x;
                    double bx = xx, by = yy;
                    if (rowIn && xx >= vd.X0 && xx <= vd.X1) {
                        int j = (yy - vd.Y0) * bw + (xx - vd.X0);
                        bx = mapX[j];
                        by = mapY[j];
                    }
                    double fx = bx + sx, fy = by + sy;
                    if (fx < 0) fx = 0; else if (fx > xmax) fx = xmax;
                    if (fy < 0) fy = 0; else if (fy > ymax) fy = ymax;
                    int ix = (int)fx, iy = (int)fy;
                    float tx = (float)(fx - ix), ty = (float)(fy - iy);
                    int p = iy * w + ix;
                    dst[y * ww + x] = (1 - ty) * ((1 - tx) * lum[p] + tx * lum[p + 1]) + ty * ((1 - tx) * lum[p + w] + tx * lum[p + w + 1]);
                }
            }
        }

        /// <summary>
        /// Décalage local qui fait coïncider l'image recalée avec la zone de référence : montée vers le meilleur score en
        /// partant de 0, puis parabole.
        /// </summary>
        private static bool MeasureZone(ImageMath.Template t, float[] img, int w, int h, double[] cache, out double lx, out double ly) {
            lx = ly = 0;
            int side = 2 * Radius + 3, c = Radius + 1;
            for (int j = 0; j < cache.Length; j++) cache[j] = double.NaN;
            double Score(int dx, int dy) {
                int j = (dy + c) * side + (dx + c);
                double v = cache[j];
                if (double.IsNaN(v)) cache[j] = v = ImageMath.Ncc(t, img, w, h, dx, dy);
                return v;
            }
            int cx = 0, cy = 0;
            double best = Score(0, 0);
            for (int it = 0; it < 2 * Radius; it++) {
                int bx = cx, by = cy;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++) {
                        if (dx == 0 && dy == 0) continue;
                        int nx = cx + dx, ny = cy + dy;
                        if (Math.Abs(nx) > Radius || Math.Abs(ny) > Radius) continue;
                        double s = Score(nx, ny);
                        if (s > best) { best = s; bx = nx; by = ny; }
                    }
                if (bx == cx && by == cy) break;
                cx = bx;
                cy = by;
            }
            // au bord de la recherche, ou trop peu ressemblant : mesure écartée
            if (best < MinNcc || Math.Abs(cx) >= Radius || Math.Abs(cy) >= Radius) return false;
            lx = cx + ImageMath.Parabola(Score(cx - 1, cy), best, Score(cx + 1, cy));
            ly = cy + ImageMath.Parabola(Score(cx, cy - 1), best, Score(cx, cy + 1));
            return true;
        }
    }
}
