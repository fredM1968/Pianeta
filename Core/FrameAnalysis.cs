using System;

namespace Pianeta.Core {

    /// <summary>
    /// Mesures du jalon 4b sur une image brute, par blocs 2 × 2 de la matrice de Bayer (un bloc = un rouge, deux verts,
    /// un bleu ; pour une caméra monochrome, quatre pixels voisins) :
    /// - netteté : énergie du gradient de la luminance, divisée par l'énergie du signal (indépendante de la luminosité) ;
    /// - écart rouge-bleu : centroïde des pixels rouges moins centroïde des pixels bleus, en pixels de l'image reçue
    ///   (dispersion atmosphérique, réglage de l'ADC) ;
    /// - équilibre des canaux : niveaux moyens rouge, vert, bleu sur l'objet, fond soustrait (mode IR).
    /// L'objet : les blocs plus brillants que le fond + 20 % de l'écart fond-maximum.
    /// Vérifié sur des planètes et des étoiles simulées : écart rouge-bleu retrouvé à 0,03 pixel près, netteté qui baisse
    /// régulièrement avec le flou.
    /// </summary>
    internal sealed class FrameAnalysis {

        public long Index;
        public bool Valid;              // un objet se détache du fond
        public int ObjectBlocks;        // blocs 2 × 2 retenus
        public double Sharpness;        // netteté (unités arbitraires, à comparer d'une image à l'autre)
        public bool Color;              // matrice de Bayer connue : mesures par couleur disponibles
        public double DxRB, DyRB;       // centroïde rouge − centroïde bleu (pixels de l'image reçue)
        public double MeanR, MeanG, MeanB;
        public double Background;       // fond d'un pixel (ADU)
        public double BgR, BgG, BgB;    // fond de chaque couleur (ADU)
        public bool Isolated;           // objet entouré de fond : ne touche pas le bord de la zone de mesure

        [ThreadStatic] private static int[] blockBuffer;

        /// <param name="fraction">Zone de mesure : côté de la zone centrale rapporté à celui de l'image (1 : image entière).</param>
        public static FrameAnalysis Compute(Frame f, BayerPattern bayer, double fraction = 1) {
            var px = f.Pixels;
            int w = f.Width, h = f.Height;
            if (px == null || w < 8 || h < 8 || px.Length < w * h) return null;
            int bw = w / 2, bh = h / 2, nb = bw * bh;

            // Zone de mesure, en blocs : centrée
            var (zx0, zy0, zx1, zy1) = FrameStats.CentralWindow(w, h, fraction);
            int bx0 = zx0 / 2, by0 = zy0 / 2, bx1 = Math.Min(bw, zx1 / 2), by1 = Math.Min(bh, zy1 / 2);
            if (bx1 - bx0 < 4 || by1 - by0 < 4) return null;
            int zb = (bx1 - bx0) * (by1 - by0);

            var L = blockBuffer;
            if (L == null || L.Length < nb) { L = new int[nb]; blockBuffer = L; }

            // Luminance des blocs et maximum
            int max = 0;
            for (int by = by0; by < by1; by++) {
                int r0 = 2 * by * w, r1 = r0 + w, bi = by * bw;
                for (int bx = bx0; bx < bx1; bx++) {
                    int x = 2 * bx;
                    int v = px[r0 + x] + px[r0 + x + 1] + px[r1 + x] + px[r1 + x + 1];
                    L[bi + bx] = v;
                    if (v > max) max = v;
                }
            }

            // Fond : médiane d'un échantillon de blocs de la zone
            int step = Math.Max(1, zb / 4000);
            var sample = new int[zb / step + 1];
            int k = 0, idx = 0;
            for (int by = by0; by < by1; by++) {
                for (int bx = bx0; bx < bx1; bx++, idx++) {
                    if (idx % step == 0 && k < sample.Length) sample[k++] = L[by * bw + bx];
                }
            }
            Array.Sort(sample, 0, k);
            double bg = sample[k / 2];

            var a = new FrameAnalysis { Index = f.Index, Background = bg / 4 };
            // pleine échelle d'un bloc : quatre pixels (max / 4 ne dépasse jamais le plus fort pixel)
            int fullScale4 = 4 * FrameStats.FullScaleOf(f.BitDepth, max / 4);
            if (max - bg < 0.02 * fullScale4) return a;   // rien ne se détache du fond
            double thr = bg + 0.2 * (max - bg);

            // Position du rouge et du bleu dans le bloc
            bool color = bayer != BayerPattern.None;
            int rx = 0, ry = 0, bxo = 1, byo = 1;
            switch (bayer) {
                case BayerPattern.BGGR: rx = 1; ry = 1; bxo = 0; byo = 0; break;
                case BayerPattern.GRBG: rx = 1; ry = 0; bxo = 0; byo = 1; break;
                case BayerPattern.GBRG: rx = 0; ry = 1; bxo = 1; byo = 0; break;
            }
            double bg1 = bg / 4;   // fond d'un pixel

            // Fond de chaque couleur : médiane de ses pixels dans la zone (sous une lampe jaune, le bleu est bien plus faible
            // que la moyenne des quatre pixels : un fond commun le rendrait négatif)
            double bgR = bg1, bgG = bg1, bgB = bg1;
            if (color) {
                var sr = new int[k]; var sgr = new int[k]; var sb = new int[k];
                int kk = 0; idx = 0;
                for (int by = by0; by < by1 && kk < k; by++) {
                    for (int bx = bx0; bx < bx1 && kk < k; bx++, idx++) {
                        if (idx % step != 0) continue;
                        int x0 = 2 * bx, y0 = 2 * by;
                        int R = px[(y0 + ry) * w + x0 + rx], B = px[(y0 + byo) * w + x0 + bxo];
                        sr[kk] = R;
                        sb[kk] = B;
                        sgr[kk] = (L[by * bw + bx] - R - B) / 2;
                        kk++;
                    }
                }
                if (kk > 0) {
                    Array.Sort(sr, 0, kk); Array.Sort(sgr, 0, kk); Array.Sort(sb, 0, kk);
                    bgR = sr[kk / 2]; bgG = sgr[kk / 2]; bgB = sb[kk / 2];
                }
            }
            a.BgR = bgR; a.BgG = bgG; a.BgB = bgB;

            // Objet : netteté, boîte englobante, niveaux moyens par couleur
            double sumG2 = 0, sumS2 = 0;
            double sR = 0, sG = 0, sB = 0;
            int maxR = 0, maxB = 0;
            int minBx = int.MaxValue, maxBx = -1, minBy = int.MaxValue, maxBy = -1;
            int n = 0;
            for (int by = by0; by < by1 - 1; by++) {
                int bi = by * bw;
                for (int bx = bx0; bx < bx1 - 1; bx++) {
                    int i = bi + bx;
                    int v = L[i];
                    if (v <= thr) continue;
                    n++;
                    double s = v - bg;
                    sumS2 += s * s;
                    double gx = L[i + 1] - v, gy = L[i + bw] - v;
                    sumG2 += gx * gx + gy * gy;
                    if (bx < minBx) minBx = bx;
                    if (bx > maxBx) maxBx = bx;
                    if (by < minBy) minBy = by;
                    if (by > maxBy) maxBy = by;
                    if (!color) continue;
                    int x0 = 2 * bx, y0 = 2 * by;
                    int R = px[(y0 + ry) * w + x0 + rx];
                    int B = px[(y0 + byo) * w + x0 + bxo];
                    if (R > maxR) maxR = R;
                    if (B > maxB) maxB = B;
                    sR += R - bgR;
                    sB += B - bgB;
                    sG += (v - R - B) / 2.0 - bgG;
                }
            }
            if (n < 4 || sumS2 <= 0) return a;

            a.Valid = true;
            a.ObjectBlocks = n;
            a.Sharpness = 1000.0 * sumG2 / sumS2;
            // isolé : ne touche pas le bord de la zone et n'en occupe pas plus de la moitié
            a.Isolated = minBx > bx0 + 1 && maxBx < bx1 - 3 && minBy > by0 + 1 && maxBy < by1 - 3 && n < zb / 2;
            if (!color) return a;
            a.MeanR = sR / n;
            a.MeanG = sG / n;
            a.MeanB = sB / n;

            // Centroïdes : chaque couleur avec son propre seuil (20 % de son maximum au-dessus du fond), dans la boîte de
            // l'objet élargie de 6 blocs. Un seuil commun couperait les bords décalés de chaque couleur et réduirait l'écart
            // mesuré ; ainsi, un décalage d'une couleur se retrouve tel quel dans son centroïde.
            const int margin = 6;
            int ax0 = Math.Max(bx0, minBx - margin), ax1 = Math.Min(bx1 - 1, maxBx + margin);
            int ay0 = Math.Max(by0, minBy - margin), ay1 = Math.Min(by1 - 1, maxBy + margin);
            double tR = bgR + 0.2 * (maxR - bgR), tB = bgB + 0.2 * (maxB - bgB);
            double wR = 0, xR = 0, yR = 0, wB = 0, xB = 0, yB = 0;
            for (int by = ay0; by <= ay1; by++) {
                int y0 = 2 * by;
                for (int bx = ax0; bx <= ax1; bx++) {
                    int x0 = 2 * bx;
                    double R = px[(y0 + ry) * w + x0 + rx] - tR;
                    double B = px[(y0 + byo) * w + x0 + bxo] - tB;
                    if (R > 0) { wR += R; xR += R * (x0 + rx); yR += R * (y0 + ry); }
                    if (B > 0) { wB += B; xB += B * (x0 + bxo); yB += B * (y0 + byo); }
                }
            }
            if (wR > 0 && wB > 0) {
                a.Color = true;
                a.DxRB = xR / wR - xB / wB;
                a.DyRB = yR / wR - yB / wB;
            }
            return a;
        }
    }
}
