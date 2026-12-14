using System;
using System.Diagnostics;

namespace Pianeta.Core {

    /// <summary>Image prête à afficher : octets en niveaux de gris (1 octet par pixel) ou BGR (3 octets par pixel).</summary>
    internal sealed class RenderedFrame {
        public byte[] Pixels;
        public int Width;
        public int Height;
        public bool Color;
        public int Stride => Color ? Width * 3 : Width;
        public int MaxValue;          // valeur brute maximale de l'image
        public int FullScale;         // valeur maximale possible
        public long Index;
        public double White;          // 1.14.0 : niveau du blanc de l'étirement automatique (0 sinon)
    }

    /// <summary>
    /// Mise à l'échelle de l'aperçu : étirement (automatique ou pleine échelle), gamma d'affichage et dématriçage simple.
    /// Le dématriçage donne à chaque pixel les couleurs de son bloc 2 × 2 : rapide, assez bon pour viser et régler,
    /// sans balance des blancs. Les données enregistrées (jalon 3) resteront brutes.
    /// </summary>
    /// <summary>
    /// 1.14.0 : blanc de l'étirement automatique de l'aperçu, lissé d'une image à l'autre (moyenne glissante d'une demi-seconde).
    /// Il saute aussitôt si l'image devient bien plus brillante (× 1,5 : planète qui entre dans le champ), et repart de la
    /// valeur de l'image après un changement de taille ou deux secondes sans image. Une étoile au point d'un Newton à F/5
    /// (presque un seul pixel) faisait varier le blanc de 17 % en moyenne d'une image à l'autre (jusqu'à 50 %) : clignotement
    /// du fond. Avec le bloc 2 × 2 et ce lissage : environ 1 % (3 % au plus), sur 300 images simulées.
    /// Une seule image est rendue à la fois : pas d'accès concurrent.
    /// </summary>
    internal sealed class StretchMemory {
        private double white;
        private long ticks;
        private int width, height;

        public double Filter(double high, int w, int h) {
            long t = Stopwatch.GetTimestamp();
            double dt = (t - ticks) / (double)Stopwatch.Frequency;
            if (white <= 0 || w != width || h != height || dt > 2 || high > 1.5 * white) white = high;
            else white += (1 - Math.Exp(-Math.Max(0, dt) / 0.5)) * (high - white);
            ticks = t;
            width = w;
            height = h;
            return white;
        }
    }

    internal static class FrameRenderer {

        /// <summary>
        /// 1.14.0 : moyenne du bloc de 2 × 2 pixels le plus brillant, parmi les blocs dont le deuxième pixel s'écarte du plus
        /// faible d'au moins 15 % de l'écart du plus fort. Une étoile au point, même presque dans un seul pixel, la donne de
        /// façon stable quelle que soit sa position dans le pixel ; un pixel chaud isolé ne compte pas ; pour une planète,
        /// c'est à peu près son maximum.
        /// </summary>
        private static double BrightBlockMean(ushort[] px, int w, int h) {
            int best = 0;
            for (int y = 0; y + 1 < h; y++) {
                int r0 = y * w, r1 = r0 + w;
                for (int x = 0; x + 1 < w; x++) {
                    int p = px[r0 + x], q = px[r0 + x + 1], r = px[r1 + x], t = px[r1 + x + 1];
                    int sum = p + q + r + t;
                    if (sum <= best) continue;
                    // tri des quatre valeurs : p ≤ q ≤ r ≤ t
                    int u;
                    if (p > q) { u = p; p = q; q = u; }
                    if (r > t) { u = r; r = t; t = u; }
                    if (p > r) { u = p; p = r; r = u; }
                    if (q > t) { u = q; q = t; t = u; }
                    if (q > r) { u = q; q = r; r = u; }
                    if ((r - p) * 100L >= 15L * (t - p)) best = sum;
                }
            }
            return best / 4.0;
        }

        /// <param name="saturation">Renforcement des couleurs (1 = aucun ; 3 pour voir les franges de dispersion, réglage de l'ADC).</param>
        /// <param name="grayBayer">Matrice réelle du capteur quand l'image est affichée en monochrome (mode IR).</param>
        /// <param name="channelGains">Gains rouge, vert, bleu puis fonds rouge, vert, bleu, appliqués en monochrome pour effacer
        /// la grille de la matrice (mode IR) : valeur affichée = fond moyen + (valeur − fond de sa couleur) × gain de sa couleur.</param>
        /// <param name="strong">Étirement fort (jalon 9b, masque tri-Bahtinov) : blanc à 99,5 % des pixels, sans tenir compte du
        /// cœur saturé de l'étoile ; les aigrettes, à quelques dizaines d'ADU du fond, deviennent visibles.</param>
        /// <param name="memory">1.14.0 : blanc de l'étirement automatique lissé d'une image à l'autre (voir StretchMemory).</param>
        public static RenderedFrame Render(Frame f, BayerPattern pattern, bool autoStretch, double gamma,
                                           double saturation = 1, BayerPattern grayBayer = BayerPattern.None, double[] channelGains = null,
                                           bool strong = false, StretchMemory memory = null) {
            int w = f.Width, h = f.Height, n = w * h;
            var px = f.Pixels;
            if (px == null || n <= 0 || px.Length < n) return null;

            // Valeur maximale de l'image (saturation) et pleine échelle du capteur
            int max = 0;
            for (int i = 0; i < n; i++) {
                int v = px[i];
                if (v > max) max = v;
            }
            int fullScale = f.BitDepth >= 1 && f.BitDepth < 16 ? (1 << f.BitDepth) - 1 : 65535;
            if (max > fullScale) fullScale = 65535;   // pilote qui renvoie des données déjà mises sur 16 bits

            double low = 0, high = fullScale;
            if (strong) {
                int step = Math.Max(1, n / 60000);
                int count = (n + step - 1) / step;
                var sample = new ushort[count];
                int k = 0;
                for (int i = 0; i < n && k < count; i += step) sample[k++] = px[i];
                Array.Sort(sample, 0, k);
                low = sample[(int)(k * 0.5)];                         // fond (médiane) au noir
                high = sample[Math.Min(k - 1, (int)(k * 0.995))];
                MinimumRange(ref low, ref high, 24, fullScale);
            } else if (autoStretch) {
                // centiles sur un échantillon : 0,5 % pour le noir, 99,95 % pour le blanc (le disque d'une planète reste visible) ;
                // blanc au moins à 90 % de la moyenne du bloc de 2 × 2 pixels le plus brillant : une étoile au point (quelques
                // pixels, souvent absente de l'échantillon) ne laisse plus le fond s'étirer jusqu'au blanc (clignotement) ;
                // 1.14.0 : bloc 2 × 2 au lieu du plus faible de deux voisins, et blanc lissé d'une image à l'autre
                int step = Math.Max(1, n / 60000);
                int count = (n + step - 1) / step;
                var sample = new ushort[count];
                int k = 0;
                for (int i = 0; i < n && k < count; i += step) sample[k++] = px[i];
                Array.Sort(sample, 0, k);
                low = sample[(int)(k * 0.005)];
                high = Math.Max(sample[Math.Min(k - 1, (int)(k * 0.9995))], 0.9 * BrightBlockMean(px, w, h));
                if (memory != null) high = Math.Min(memory.Filter(high, w, h), fullScale);
                MinimumRange(ref low, ref high, 16, fullScale);
            }
            double white = autoStretch && !strong ? high : 0;

            // Table de correspondance : 4096 niveaux suffisent pour l'écran
            double g = gamma <= 0.05 ? 1 : gamma;
            var lut = new byte[4096];
            for (int i = 0; i < lut.Length; i++) lut[i] = (byte)Math.Round(255.0 * Math.Pow(i / 4095.0, 1.0 / g));
            double scale = 4095.0 / Math.Max(1e-6, high - low);

            if (pattern == BayerPattern.None) {
                var gray = new byte[n];
                if (grayBayer != BayerPattern.None && channelGains != null && channelGains.Length == 6) {
                    double floor = (channelGains[3] + channelGains[4] + channelGains[5]) / 3;
                    // Mode IR : chaque pixel est corrigé du gain de sa couleur, la grille de la matrice disparaît
                    Positions(grayBayer, out int prx, out int pry, out int pbx, out int pby);
                    for (int y = 0; y < h; y++) {
                        int row = y * w, cy = y & 1;
                        for (int x = 0; x < w; x++) {
                            int cx = x & 1;
                            int c = cx == prx && cy == pry ? 0 : (cx == pbx && cy == pby ? 2 : 1);
                            gray[row + x] = lut[Level((int)(floor + (px[row + x] - channelGains[3 + c]) * channelGains[c]), low, scale)];
                        }
                    }
                } else {
                    for (int i = 0; i < n; i++) gray[i] = lut[Level(px[i], low, scale)];
                }
                return new RenderedFrame { Pixels = gray, Width = w, Height = h, Color = false, MaxValue = max, FullScale = fullScale, Index = f.Index, White = white };
            }

            // Position du rouge et du bleu dans le bloc 2 × 2
            Positions(pattern, out int rx, out int ry, out int bx, out int by);
            bool boost = Math.Abs(saturation - 1) > 0.01;
            // Les deux verts sont les deux autres positions du bloc
            int g1x = 1 - rx, g1y = ry, g2x = rx, g2y = 1 - ry;

            var bgr = new byte[n * 3];
            for (int y0 = 0; y0 < h; y0 += 2) {
                int y1 = Math.Min(y0 + 1, h - 1);
                for (int x0 = 0; x0 < w; x0 += 2) {
                    int x1 = Math.Min(x0 + 1, w - 1);
                    int R = px[Idx(x0, y0, x1, y1, rx, ry, w)];
                    int B = px[Idx(x0, y0, x1, y1, bx, by, w)];
                    int G = (px[Idx(x0, y0, x1, y1, g1x, g1y, w)] + px[Idx(x0, y0, x1, y1, g2x, g2y, w)]) >> 1;
                    byte r = lut[Level(R, low, scale)], gg = lut[Level(G, low, scale)], b = lut[Level(B, low, scale)];
                    if (boost) {
                        // couleurs renforcées autour de la luminance : les franges rouges et bleues ressortent
                        double yl = (r + gg + b) / 3.0;
                        r = Clamp8(yl + saturation * (r - yl));
                        gg = Clamp8(yl + saturation * (gg - yl));
                        b = Clamp8(yl + saturation * (b - yl));
                    }
                    Put(bgr, w, x0, y0, b, gg, r);
                    if (x1 != x0) Put(bgr, w, x1, y0, b, gg, r);
                    if (y1 != y0) {
                        Put(bgr, w, x0, y1, b, gg, r);
                        if (x1 != x0) Put(bgr, w, x1, y1, b, gg, r);
                    }
                }
            }
            return new RenderedFrame { Pixels = bgr, Width = w, Height = h, Color = true, MaxValue = max, FullScale = fullScale, Index = f.Index, White = white };
        }

        /// <summary>Position du rouge et du bleu dans le bloc 2 × 2 de la matrice.</summary>
        public static void Positions(BayerPattern pattern, out int rx, out int ry, out int bx, out int by) {
            switch (pattern) {
                case BayerPattern.BGGR: rx = 1; ry = 1; bx = 0; by = 0; break;
                case BayerPattern.GRBG: rx = 1; ry = 0; bx = 0; by = 1; break;
                case BayerPattern.GBRG: rx = 0; ry = 1; bx = 1; by = 0; break;
                default: rx = 0; ry = 0; bx = 1; by = 1; break;   // RGGB
            }
        }

        private static byte Clamp8(double v) => v <= 0 ? (byte)0 : (v >= 255 ? (byte)255 : (byte)Math.Round(v));

        /// <summary>
        /// Plage minimale entre le noir et le blanc, sans saut (0.10.1) : une image uniforme reste lisible (toute saturée : blanche) et,
        /// quand les centiles tombent dans le bruit (étoile défocalisée et faible derrière le masque), le blanc ne bascule plus
        /// d'une image à l'autre entre le bruit et la pleine échelle (clignotement). Remplace la bascule à pleine échelle de la 0.9.5.
        /// </summary>
        private static void MinimumRange(ref double low, ref double high, double range, int fullScale) {
            if (high - low >= range) return;
            high = low + range;
            if (high > fullScale) { high = fullScale; low = Math.Max(0, fullScale - range); }
        }

        private static int Level(int v, double low, double scale) {
            double t = (v - low) * scale;
            return t <= 0 ? 0 : (t >= 4095 ? 4095 : (int)t);
        }

        private static int Idx(int x0, int y0, int x1, int y1, int dx, int dy, int w) => (dy == 0 ? y0 : y1) * w + (dx == 0 ? x0 : x1);

        private static void Put(byte[] bgr, int w, int x, int y, byte b, byte g, byte r) {
            int i = (y * w + x) * 3;
            bgr[i] = b;
            bgr[i + 1] = g;
            bgr[i + 2] = r;
        }
    }
}
