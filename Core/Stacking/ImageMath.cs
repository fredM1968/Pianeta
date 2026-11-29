using System;
using System.Threading.Tasks;

namespace Pianeta.Core.Stacking {

    /// <summary>Rectangle entier (zone de référence de l'alignement).</summary>
    internal readonly struct IntRect {
        public readonly int X, Y, W, H;
        public IntRect(int x, int y, int w, int h) { X = x; Y = y; W = w; H = h; }
        public IntRect Scale(int factor) => new IntRect(X / factor, Y / factor, Math.Max(8, W / factor), Math.Max(8, H / factor));
        public override string ToString() => $"{W} × {H} en ({X} ; {Y})";
    }

    /// <summary>Calculs d'image de l'empilement (jalon E1) : flou, réductions, masques, corrélation, dématriçage, décalage.</summary>
    internal static class ImageMath {

        // ---------- Luminance et couleurs ----------

        /// <summary>
        /// Luminance pour mesurer et aligner. Bayer brut : moyenne du bloc 2 × 2 qui commence à chaque pixel
        /// (toujours un rouge, deux verts, un bleu) : la grille de la matrice disparaît sans dématriçage.
        /// </summary>
        public static void Luminance(float[] samples, int w, int h, int planes, bool bayer, float[] dst) {
            int n = w * h;
            if (planes == 3) {
                for (int i = 0, s = 0; i < n; i++, s += 3) dst[i] = (samples[s] + samples[s + 1] + samples[s + 2]) * (1f / 3f);
                return;
            }
            if (!bayer) {
                Array.Copy(samples, dst, n);
                return;
            }
            for (int y = 0; y < h; y++) {
                int y1 = y + 1 < h ? y + 1 : y - 1;
                int r0 = y * w, r1 = y1 * w;
                for (int x = 0; x < w; x++) {
                    int x1 = x + 1 < w ? x + 1 : x - 1;
                    dst[r0 + x] = (samples[r0 + x] + samples[r0 + x1] + samples[r1 + x] + samples[r1 + x1]) * 0.25f;
                }
            }
        }

        /// <summary>Couleur (0 rouge, 1 vert, 2 bleu) du pixel (x, y) d'une matrice de Bayer.</summary>
        public static int CfaColor(BayerPattern p, int x, int y) {
            FrameRenderer.Positions(p, out int rx, out int ry, out int bx, out int by);
            int cx = x & 1, cy = y & 1;
            return cx == rx && cy == ry ? 0 : (cx == bx && cy == by ? 2 : 1);
        }

        /// <summary>
        /// Dématriçage bilinéaire vers trois plans entrelacés R, V, B. Aux bords, on prend le reflet à deux pixels :
        /// la couleur du voisin reste la bonne.
        /// </summary>
        public static void Demosaic(float[] raw, int w, int h, BayerPattern p, float[] rgb) {
            FrameRenderer.Positions(p, out int rx, out int ry, out int bx, out int by);
            var color = new int[4];
            for (int cy = 0; cy < 2; cy++)
                for (int cx = 0; cx < 2; cx++)
                    color[cy * 2 + cx] = cx == rx && cy == ry ? 0 : (cx == bx && cy == by ? 2 : 1);

            for (int y = 0; y < h; y++) {
                int ym = Reflect(y - 1, h), yp = Reflect(y + 1, h);
                int row = y * w, rowM = ym * w, rowP = yp * w;
                bool rowHasR = (y & 1) == ry;
                for (int x = 0; x < w; x++) {
                    int xm = Reflect(x - 1, w), xp = Reflect(x + 1, w);
                    int c = color[(y & 1) * 2 + (x & 1)];
                    float v = raw[row + x];
                    float cross = (raw[rowM + x] + raw[rowP + x] + raw[row + xm] + raw[row + xp]) * 0.25f;
                    float diag = (raw[rowM + xm] + raw[rowM + xp] + raw[rowP + xm] + raw[rowP + xp]) * 0.25f;
                    float horiz = (raw[row + xm] + raw[row + xp]) * 0.5f;
                    float vert = (raw[rowM + x] + raw[rowP + x]) * 0.5f;
                    float r, g, b;
                    if (c == 1) {
                        g = v;
                        // vert sur une ligne rouge : rouge à gauche et à droite, bleu au-dessus et au-dessous (et l'inverse)
                        if (rowHasR) { r = horiz; b = vert; } else { r = vert; b = horiz; }
                    } else if (c == 0) {
                        r = v; g = cross; b = diag;
                    } else {
                        b = v; g = cross; r = diag;
                    }
                    int o = (row + x) * 3;
                    rgb[o] = r; rgb[o + 1] = g; rgb[o + 2] = b;
                }
            }
        }

        /// <summary>
        /// Dématriçage de Malvar, He et Cutler (2004) : filtres 5 × 5 qui corrigent l'interpolation par le gradient des autres
        /// couleurs. Franges colorées nettement réduites sur les bords francs (Lune, paysage), mais un peu plus de bruit et
        /// pas de gain sur un disque planétaire doux (essais du 25/11/2026) : réservé au mode surface.
        /// </summary>
        public static void DemosaicMhc(float[] raw, int w, int h, BayerPattern p, float[] rgb) {
            if (w < 5 || h < 5) { Demosaic(raw, w, h, p, rgb); return; }
            FrameRenderer.Positions(p, out int rx, out int ry, out int bx, out int by);
            var color = new int[4];
            for (int cy = 0; cy < 2; cy++)
                for (int cx = 0; cx < 2; cx++)
                    color[cy * 2 + cx] = cx == rx && cy == ry ? 0 : (cx == bx && cy == by ? 2 : 1);

            for (int y = 0; y < h; y++) {
                int rM2 = Reflect(y - 2, h) * w, rM1 = Reflect(y - 1, h) * w, r0 = y * w, rP1 = Reflect(y + 1, h) * w, rP2 = Reflect(y + 2, h) * w;
                bool rowHasR = (y & 1) == ry;
                for (int x = 0; x < w; x++) {
                    int xM2 = Reflect(x - 2, w), xM1 = Reflect(x - 1, w), xP1 = Reflect(x + 1, w), xP2 = Reflect(x + 2, w);
                    int c = color[(y & 1) * 2 + (x & 1)];
                    float C = raw[r0 + x];
                    float n1 = raw[rM1 + x], s1 = raw[rP1 + x], w1 = raw[r0 + xM1], e1 = raw[r0 + xP1];
                    float n2 = raw[rM2 + x], s2 = raw[rP2 + x], w2 = raw[r0 + xM2], e2 = raw[r0 + xP2];
                    float diag = raw[rM1 + xM1] + raw[rM1 + xP1] + raw[rP1 + xM1] + raw[rP1 + xP1];
                    float r, g, b;
                    if (c == 1) {
                        g = C;
                        // vert : la couleur voisine à gauche et à droite, l'autre au-dessus et au-dessous
                        float horiz = (5 * C + 4 * (w1 + e1) - (w2 + e2) - diag + 0.5f * (n2 + s2)) * 0.125f;
                        float vert = (5 * C + 4 * (n1 + s1) - (n2 + s2) - diag + 0.5f * (w2 + e2)) * 0.125f;
                        if (rowHasR) { r = horiz; b = vert; } else { r = vert; b = horiz; }
                    } else {
                        g = (4 * C + 2 * (n1 + s1 + w1 + e1) - (n2 + s2 + w2 + e2)) * 0.125f;
                        float other = (6 * C + 2 * diag - 1.5f * (n2 + s2 + w2 + e2)) * 0.125f;
                        if (c == 0) { r = C; b = other; } else { b = C; r = other; }
                    }
                    int o = (r0 + x) * 3;
                    rgb[o] = r; rgb[o + 1] = g; rgb[o + 2] = b;
                }
            }
        }

        private static int Reflect(int i, int n) => i < 0 ? (n > 2 ? i + 2 : 0) : (i >= n ? (n > 2 ? i - 2 : n - 1) : i);

        // ---------- Flou, réduction, statistiques ----------

        /// <summary>Flou gaussien séparable (bords prolongés). <paramref name="tmp"/> : tampon de même taille.</summary>
        public static void Gaussian(float[] src, float[] dst, float[] tmp, int w, int h, double sigma) {
            if (sigma < 0.3) { Array.Copy(src, dst, w * h); return; }
            int r = (int)Math.Ceiling(3 * sigma);
            var k = new float[2 * r + 1];
            double sum = 0;
            for (int i = -r; i <= r; i++) { k[i + r] = (float)Math.Exp(-i * i / (2 * sigma * sigma)); sum += k[i + r]; }
            for (int i = 0; i < k.Length; i++) k[i] = (float)(k[i] / sum);

            // horizontal
            for (int y = 0; y < h; y++) {
                int row = y * w;
                for (int x = 0; x < w; x++) {
                    float acc = 0;
                    if (x >= r && x < w - r) {
                        int o = row + x - r;
                        for (int i = 0; i < k.Length; i++) acc += k[i] * src[o + i];
                    } else {
                        for (int i = -r; i <= r; i++) {
                            int xx = x + i;
                            xx = xx < 0 ? 0 : (xx >= w ? w - 1 : xx);
                            acc += k[i + r] * src[row + xx];
                        }
                    }
                    tmp[row + x] = acc;
                }
            }
            // vertical
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    float acc = 0;
                    if (y >= r && y < h - r) {
                        int o = (y - r) * w + x;
                        for (int i = 0; i < k.Length; i++, o += w) acc += k[i] * tmp[o];
                    } else {
                        for (int i = -r; i <= r; i++) {
                            int yy = y + i;
                            yy = yy < 0 ? 0 : (yy >= h ? h - 1 : yy);
                            acc += k[i + r] * tmp[yy * w + x];
                        }
                    }
                    dst[y * w + x] = acc;
                }
            }
        }

        /// <summary>Image réduite de moitié (moyenne de blocs 2 × 2).</summary>
        public static float[] Down2(float[] a, int w, int h, out int w2, out int h2) {
            w2 = Math.Max(1, w / 2);
            h2 = Math.Max(1, h / 2);
            var o = new float[w2 * h2];
            for (int y = 0; y < h2; y++) {
                int r0 = (2 * y) * w, r1 = Math.Min(2 * y + 1, h - 1) * w;
                for (int x = 0; x < w2; x++) {
                    int x0 = 2 * x, x1 = Math.Min(2 * x + 1, w - 1);
                    o[y * w2 + x] = (a[r0 + x0] + a[r0 + x1] + a[r1 + x0] + a[r1 + x1]) * 0.25f;
                }
            }
            return o;
        }

        /// <summary>Centile (0–100) estimé sur un échantillon régulier d'au plus <paramref name="maxSamples"/> valeurs.</summary>
        public static float Percentile(float[] a, int count, double p, int maxSamples = 120000, int stride = 1, int offset = 0) {
            int n = count;
            if (n <= 0) return 0;
            int step = Math.Max(1, n / maxSamples);
            int m = (n + step - 1) / step;
            var s = new float[m];
            int k = 0;
            for (int i = 0; i < n && k < m; i += step) s[k++] = a[offset + i * stride];
            Array.Sort(s, 0, k);
            int idx = (int)Math.Round((k - 1) * Math.Max(0, Math.Min(100, p)) / 100.0);
            return s[idx];
        }

        /// <summary>Érosion d'un masque par un carré de côté <paramref name="size"/> (impair), par table de sommes.</summary>
        public static bool[] Erode(bool[] mask, int w, int h, int size) {
            int r = size / 2;
            var ii = new int[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++) {
                int rowSum = 0;
                for (int x = 0; x < w; x++) {
                    rowSum += mask[y * w + x] ? 1 : 0;
                    ii[(y + 1) * (w + 1) + x + 1] = ii[y * (w + 1) + x + 1] + rowSum;
                }
            }
            var o = new bool[w * h];
            for (int y = 0; y < h; y++) {
                int y0 = Math.Max(0, y - r), y1 = Math.Min(h, y + r + 1);
                for (int x = 0; x < w; x++) {
                    if (!mask[y * w + x]) continue;
                    int x0 = Math.Max(0, x - r), x1 = Math.Min(w, x + r + 1);
                    int s = ii[y1 * (w + 1) + x1] - ii[y0 * (w + 1) + x1] - ii[y1 * (w + 1) + x0] + ii[y0 * (w + 1) + x0];
                    o[y * w + x] = s == (y1 - y0) * (x1 - x0);
                }
            }
            return o;
        }

        // ---------- Corrélation (alignement) ----------

        /// <summary>Modèle de corrélation : zone de la référence, centrée (moyenne retirée), et sa variance.</summary>
        public sealed class Template {
            public readonly IntRect Rect;
            public readonly float[] Values;
            public readonly double Variance;

            public Template(float[] img, int w, IntRect rect) {
                Rect = rect;
                Values = new float[rect.W * rect.H];
                double sum = 0;
                for (int y = 0; y < rect.H; y++) {
                    int src = (rect.Y + y) * w + rect.X;
                    for (int x = 0; x < rect.W; x++) { float v = img[src + x]; Values[y * rect.W + x] = v; sum += v; }
                }
                float mean = (float)(sum / Values.Length);
                double sumSq = 0;
                for (int i = 0; i < Values.Length; i++) { Values[i] -= mean; sumSq += Values[i] * (double)Values[i]; }
                Variance = sumSq;
            }
        }

        /// <summary>
        /// Corrélation normalisée entre le modèle et la même zone de l'image décalée de (dx, dy) ;
        /// −2 si la zone décalée sort de l'image.
        /// </summary>
        public static double Ncc(Template t, float[] img, int w, int h, int dx, int dy) {
            var r = t.Rect;
            int x0 = r.X + dx, y0 = r.Y + dy;
            if (x0 < 0 || y0 < 0 || x0 + r.W > w || y0 + r.H > h) return -2;
            double sb = 0, sbb = 0, sab = 0;
            var tv = t.Values;
            for (int y = 0; y < r.H; y++) {
                int src = (y0 + y) * w + x0, tr = y * r.W;
                for (int x = 0; x < r.W; x++) {
                    double b = img[src + x];
                    sb += b; sbb += b * b; sab += tv[tr + x] * b;
                }
            }
            int n = r.W * r.H;
            double varB = sbb - sb * sb / n;
            if (varB <= 1e-9 || t.Variance <= 1e-9) return -1;
            return sab / Math.Sqrt(t.Variance * varB);
        }

        /// <summary>Recherche du meilleur décalage entier autour de (cx, cy), à ± <paramref name="radius"/> pixels.</summary>
        public static (int Dx, int Dy, double Score) Search(Template t, float[] img, int w, int h, int cx, int cy, int radius) {
            int bdx = cx, bdy = cy;
            double best = -3;
            for (int dy = cy - radius; dy <= cy + radius; dy++)
                for (int dx = cx - radius; dx <= cx + radius; dx++) {
                    double s = Ncc(t, img, w, h, dx, dy);
                    if (s > best) { best = s; bdx = dx; bdy = dy; }
                }
            return (bdx, bdy, best);
        }

        /// <summary>Sommet de la parabole passant par trois scores (décalage sous-pixel dans [−0,5 ; 0,5]).</summary>
        public static double Parabola(double a, double b, double c) {
            if (a < -1.5 || c < -1.5) return 0;
            double d = a - 2 * b + c;
            if (d >= 0) return 0;
            double o = 0.5 * (a - c) / d;
            return o < -0.5 ? -0.5 : (o > 0.5 ? 0.5 : o);
        }

        // ---------- Décalage et accumulation ----------

        /// <summary>
        /// Ajoute à <paramref name="acc"/> l'image décalée : acc(x, y) += src(x + sx, y + sy), interpolation bicubique
        /// (Catmull-Rom ; 1.1.1 : garde environ 20 % de fins détails de plus que le bilinéaire, mesuré sur la vidéo de Jupiter
        /// de Fred) ; <paramref name="weight"/> compte les apports de chaque pixel (les bords non couverts restent à zéro).
        /// </summary>
        public static void AccumulateShifted(float[] src, int w, int h, int planes, double sx, double sy, float[] acc, float[] weight) {
            int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
            Cubic((float)(sx - ix), out float wx0, out float wx1, out float wx2, out float wx3);
            Cubic((float)(sy - iy), out float wy0, out float wy1, out float wy2, out float wy3);
            int xStart = Math.Max(0, 1 - ix), xEnd = Math.Min(w - 1, w - 3 - ix);
            int yStart = Math.Max(0, 1 - iy), yEnd = Math.Min(h - 1, h - 3 - iy);
            if (xEnd < xStart || yEnd < yStart) return;
            int rowStride = w * planes;
            for (int y = yStart; y <= yEnd; y++) {
                int s0 = (y + iy - 1) * rowStride, s1 = s0 + rowStride, s2 = s1 + rowStride, s3 = s2 + rowStride;
                int dRow = y * w;
                for (int x = xStart; x <= xEnd; x++) {
                    int col = (x + ix - 1) * planes;
                    int d = (dRow + x) * planes;
                    for (int c = 0; c < planes; c++) {
                        int k = col + c;
                        float v0 = wx0 * src[s0 + k] + wx1 * src[s0 + k + planes] + wx2 * src[s0 + k + 2 * planes] + wx3 * src[s0 + k + 3 * planes];
                        float v1 = wx0 * src[s1 + k] + wx1 * src[s1 + k + planes] + wx2 * src[s1 + k + 2 * planes] + wx3 * src[s1 + k + 3 * planes];
                        float v2 = wx0 * src[s2 + k] + wx1 * src[s2 + k + planes] + wx2 * src[s2 + k + 2 * planes] + wx3 * src[s2 + k + 3 * planes];
                        float v3 = wx0 * src[s3 + k] + wx1 * src[s3 + k + planes] + wx2 * src[s3 + k + 2 * planes] + wx3 * src[s3 + k + 3 * planes];
                        acc[d + c] += wy0 * v0 + wy1 * v1 + wy2 * v2 + wy3 * v3;
                    }
                    weight[dRow + x] += 1f;
                }
            }
        }

        /// <summary>
        /// Jalon T4b : comme <see cref="AccumulateShifted"/>, sauf dans la boîte [bx0 ; bx1] × [by0 ; by1], laissée à
        /// <see cref="AccumulateMapped"/>.
        /// </summary>
        public static void AccumulateShiftedExcept(float[] src, int w, int h, int planes, double sx, double sy, float[] acc, float[] weight,
                                                   int bx0, int by0, int bx1, int by1) {
            int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
            Cubic((float)(sx - ix), out float wx0, out float wx1, out float wx2, out float wx3);
            Cubic((float)(sy - iy), out float wy0, out float wy1, out float wy2, out float wy3);
            int xStart = Math.Max(0, 1 - ix), xEnd = Math.Min(w - 1, w - 3 - ix);
            int yStart = Math.Max(0, 1 - iy), yEnd = Math.Min(h - 1, h - 3 - iy);
            if (xEnd < xStart || yEnd < yStart) return;
            int rowStride = w * planes;
            for (int y = yStart; y <= yEnd; y++) {
                int s0 = (y + iy - 1) * rowStride, s1 = s0 + rowStride, s2 = s1 + rowStride, s3 = s2 + rowStride;
                int dRow = y * w;
                bool inBox = y >= by0 && y <= by1;
                for (int x = xStart; x <= xEnd; x++) {
                    if (inBox && x >= bx0 && x <= bx1) { x = bx1; continue; }
                    int col = (x + ix - 1) * planes;
                    int d = (dRow + x) * planes;
                    for (int c = 0; c < planes; c++) {
                        int k = col + c;
                        float v0 = wx0 * src[s0 + k] + wx1 * src[s0 + k + planes] + wx2 * src[s0 + k + 2 * planes] + wx3 * src[s0 + k + 3 * planes];
                        float v1 = wx0 * src[s1 + k] + wx1 * src[s1 + k + planes] + wx2 * src[s1 + k + 2 * planes] + wx3 * src[s1 + k + 3 * planes];
                        float v2 = wx0 * src[s2 + k] + wx1 * src[s2 + k + planes] + wx2 * src[s2 + k + 2 * planes] + wx3 * src[s2 + k + 3 * planes];
                        float v3 = wx0 * src[s3 + k] + wx1 * src[s3 + k + planes] + wx2 * src[s3 + k + 2 * planes] + wx3 * src[s3 + k + 3 * planes];
                        acc[d + c] += wy0 * v0 + wy1 * v1 + wy2 * v2 + wy3 * v3;
                    }
                    weight[dRow + x] += 1f;
                }
            }
        }

        /// <summary>
        /// Jalon T4b : dans la boîte, chaque pixel lit la source en (mapX + sx ; mapY + sy), en bicubique (Catmull-Rom), avec
        /// la même règle de bord que <see cref="AccumulateShifted"/>.
        /// </summary>
        public static void AccumulateMapped(float[] src, int w, int h, int planes, double sx, double sy, float[] mapX, float[] mapY,
                                            int bx0, int by0, int bx1, int by1, float[] acc, float[] weight) {
            int bw = bx1 - bx0 + 1, rowStride = w * planes;
            for (int y = by0; y <= by1; y++)
                for (int x = bx0; x <= bx1; x++) {
                    int j = (y - by0) * bw + (x - bx0);
                    double fx = mapX[j] + sx, fy = mapY[j] + sy;
                    int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
                    if (ix < 1 || iy < 1 || ix > w - 3 || iy > h - 3) continue;
                    Cubic((float)(fx - ix), out float wx0, out float wx1, out float wx2, out float wx3);
                    Cubic((float)(fy - iy), out float wy0, out float wy1, out float wy2, out float wy3);
                    int s0 = (iy - 1) * rowStride, s1 = s0 + rowStride, s2 = s1 + rowStride, s3 = s2 + rowStride;
                    int col = (ix - 1) * planes;
                    int d = (y * w + x) * planes;
                    for (int c = 0; c < planes; c++) {
                        int k = col + c;
                        float v0 = wx0 * src[s0 + k] + wx1 * src[s0 + k + planes] + wx2 * src[s0 + k + 2 * planes] + wx3 * src[s0 + k + 3 * planes];
                        float v1 = wx0 * src[s1 + k] + wx1 * src[s1 + k + planes] + wx2 * src[s1 + k + 2 * planes] + wx3 * src[s1 + k + 3 * planes];
                        float v2 = wx0 * src[s2 + k] + wx1 * src[s2 + k + planes] + wx2 * src[s2 + k + 2 * planes] + wx3 * src[s2 + k + 3 * planes];
                        float v3 = wx0 * src[s3 + k] + wx1 * src[s3 + k + planes] + wx2 * src[s3 + k + 2 * planes] + wx3 * src[s3 + k + 3 * planes];
                        acc[d + c] += wy0 * v0 + wy1 * v1 + wy2 * v2 + wy3 * v3;
                    }
                    weight[y * w + x] += 1f;
                }
        }

        /// <summary>
        /// Jalon E2 : comme <see cref="AccumulateShifted"/>, plus un décalage local lu en chaque pixel sur une grille grossière
        /// (nœud (i, j) au pixel (i·<paramref name="step"/> ; j·<paramref name="step"/>), interpolation bilinéaire) :
        /// acc(x, y) += src(x + sx + fx, y + sy + fy), bicubique, même règle de bord. 1.11.2 : avec <paramref name="mapX"/>,
        /// <paramref name="mapY"/> (dérotation, boîte <paramref name="bx0"/>…<paramref name="by1"/> comprise), la position de
        /// lecture de la dérotation remplace (x, y) dans la boîte, comme dans <see cref="AccumulateMapped"/>. 1.11.3 : limité à
        /// une région (bornes comprises), le reste étant laissé à <see cref="AccumulateShiftedExcept"/>.
        /// </summary>
        public static void AccumulateField(float[] src, int w, int h, int planes, double sx, double sy, float[] fieldX, float[] fieldY,
                                           int gridW, int step, float[] acc, float[] weight,
                                           float[] mapX = null, float[] mapY = null, int bx0 = 0, int by0 = 0, int bx1 = -1, int by1 = -1,
                                           int rx0 = 0, int ry0 = 0, int rx1 = int.MaxValue, int ry1 = int.MaxValue) {
            // 1.11.3 : seulement dans la région [rx0 ; rx1] × [ry0 ; ry1] (le reste par AccumulateShiftedExcept)
            rx0 = Math.Max(0, rx0);
            ry0 = Math.Max(0, ry0);
            rx1 = Math.Min(w - 1, rx1);
            ry1 = Math.Min(h - 1, ry1);
            int rowStride = w * planes;
            int bw = bx1 - bx0 + 1;
            float inv = 1f / step;
            for (int y = ry0; y <= ry1; y++) {
                float gyf = y * inv;
                int gy = (int)gyf;
                float ty = gyf - gy;
                int r0 = gy * gridW, r1 = r0 + gridW;
                bool rowIn = mapX != null && y >= by0 && y <= by1;
                for (int x = rx0; x <= rx1; x++) {
                    float gxf = x * inv;
                    int gx = (int)gxf;
                    float tx = gxf - gx;
                    int a00 = r0 + gx, a01 = r1 + gx;
                    float lx = (1 - ty) * ((1 - tx) * fieldX[a00] + tx * fieldX[a00 + 1]) + ty * ((1 - tx) * fieldX[a01] + tx * fieldX[a01 + 1]);
                    float ly = (1 - ty) * ((1 - tx) * fieldY[a00] + tx * fieldY[a00 + 1]) + ty * ((1 - tx) * fieldY[a01] + tx * fieldY[a01 + 1]);
                    double bx = x, by = y;
                    if (rowIn && x >= bx0 && x <= bx1) {
                        int j = (y - by0) * bw + (x - bx0);
                        bx = mapX[j];
                        by = mapY[j];
                    }
                    double fx = bx + sx + lx, fy = by + sy + ly;
                    int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
                    if (ix < 1 || iy < 1 || ix > w - 3 || iy > h - 3) continue;
                    Cubic((float)(fx - ix), out float wx0, out float wx1, out float wx2, out float wx3);
                    Cubic((float)(fy - iy), out float wy0, out float wy1, out float wy2, out float wy3);
                    int s0 = (iy - 1) * rowStride, s1 = s0 + rowStride, s2 = s1 + rowStride, s3 = s2 + rowStride;
                    int col = (ix - 1) * planes;
                    int d = (y * w + x) * planes;
                    for (int c = 0; c < planes; c++) {
                        int k = col + c;
                        float v0 = wx0 * src[s0 + k] + wx1 * src[s0 + k + planes] + wx2 * src[s0 + k + 2 * planes] + wx3 * src[s0 + k + 3 * planes];
                        float v1 = wx0 * src[s1 + k] + wx1 * src[s1 + k + planes] + wx2 * src[s1 + k + 2 * planes] + wx3 * src[s1 + k + 3 * planes];
                        float v2 = wx0 * src[s2 + k] + wx1 * src[s2 + k + planes] + wx2 * src[s2 + k + 2 * planes] + wx3 * src[s2 + k + 3 * planes];
                        float v3 = wx0 * src[s3 + k] + wx1 * src[s3 + k + planes] + wx2 * src[s3 + k + 2 * planes] + wx3 * src[s3 + k + 3 * planes];
                        acc[d + c] += wy0 * v0 + wy1 * v1 + wy2 * v2 + wy3 * v3;
                    }
                    weight[y * w + x] += 1f;
                }
            }
        }

        /// <summary>Poids de Catmull-Rom (a = −0,5) des pixels −1, 0, +1 et +2 pour une position fractionnaire t ∈ [0 ; 1[.</summary>
        private static void Cubic(float t, out float w0, out float w1, out float w2, out float w3) {
            float t2 = t * t, t3 = t2 * t;
            w0 = -0.5f * t3 + t2 - 0.5f * t;
            w1 = 1.5f * t3 - 2.5f * t2 + 1f;
            w2 = -1.5f * t3 + 2f * t2 + 0.5f * t;
            w3 = 0.5f * t3 - 0.5f * t2;
        }

        /// <summary>Image décalée (même règle que <see cref="AccumulateShifted"/>) ; les bords non couverts prennent la valeur du fond.</summary>
        public static float[] Shifted(float[] src, int w, int h, double sx, double sy, float fill) {
            var acc = new float[w * h];
            var wt = new float[w * h];
            AccumulateShifted(src, w, h, 1, sx, sy, acc, wt);
            for (int i = 0; i < acc.Length; i++) if (wt[i] <= 0) acc[i] = fill;
            return acc;
        }

        /// <summary>Exécution parallèle bornée (le mini-PC n'a que quelques cœurs, la mémoire compte aussi).</summary>
        public static ParallelOptions Parallelism(System.Threading.CancellationToken ct, int maxThreads = 8) =>
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Math.Min(maxThreads, Environment.ProcessorCount)) };
    }
}
