using System;

namespace Pianeta.Core.Collimation {

    /// <summary>Scène du simulateur : étoile (collimation, jalons 5 à 8) ou planète (suivi, jalon 9).</summary>
    internal enum SimScene { Star, Jupiter, TriBahtinov }

    /// <summary>
    /// Simulateur de planète (jalon 9) : Jupiter aplatie (0,935), bandes et zones, Grande Tache rouge, assombrissement du bord ;
    /// floue de la diffraction et de la turbulence (deux images de référence, l'une piquée, l'autre floue, mélangées au hasard à
    /// chaque image), agitée image par image (basculement de Kolmogorov), décalée de la dérive de la monture, bruits de photons et
    /// de lecture. Sert à essayer le suivi de planète de jour.
    /// </summary>
    internal sealed class PlanetSimulator {

        private readonly SimulatorSettings s;
        private readonly Random rng;
        private readonly float[] sharp, soft;
        private readonly int size, center;
        private readonly double tiltPx, maxValue;

        public SimulatorSettings Settings => s;

        /// <summary>Diamètre équatorial de la planète à l'image (px).</summary>
        public double DiameterPx { get; }

        /// <summary>Agitation de la planète (px, écart type par axe) due à la turbulence.</summary>
        public double TiltPx => tiltPx;

        private readonly string opticsKey;

        /// <summary>
        /// « previous » : simulateur précédent ; si seule la position a changé (impulsion de la monture), ses images de référence
        /// sont reprises au lieu d'être recalculées.
        /// </summary>
        public PlanetSimulator(SimulatorSettings settings, int seed, PlanetSimulator previous = null) {
            s = settings;
            rng = new Random(seed);
            opticsKey = string.Join("|", s.PlanetArcsec, s.N, s.PixelUm, s.LambdaUm, s.ApertureMm, s.R0Mm, s.CameraAngleDeg);
            if (previous != null && previous.opticsKey == opticsKey) {
                sharp = previous.sharp; soft = previous.soft; size = previous.size; center = previous.center;
                tiltPx = previous.tiltPx; maxValue = previous.maxValue; DiameterPx = previous.DiameterPx;
                return;
            }
            double scale = Math.Max(1e-3, s.ArcsecPerPx);               // ″ par pixel
            double re = s.PlanetArcsec / 2 / scale, rp = re * 0.935;
            DiameterPx = 2 * re;
            double lam = s.LambdaUm, d = s.ApertureMm, r0 = s.R0AtLambdaMm;
            double diff = 0.42 * lam * s.N / s.PixelUm;                  // diffraction (σ, px)
            double lamOverD = 206.265 * lam / d;                         // ″
            double tiltArc = r0 > 0 ? 0.42 * lamOverD * Math.Pow(d / r0, 5.0 / 6.0) : 0;   // ″ par axe
            double sigLe = r0 > 0 ? 0.98 * 206.265 * lam / r0 / 2.355 : 0;                    // ″, longue pose
            double sigSe = Math.Sqrt(Math.Max(0, sigLe * sigLe - tiltArc * tiltArc));         // ″, pose courte recentrée
            tiltPx = tiltArc / scale;
            double sSharp = Math.Sqrt(diff * diff + Math.Pow(0.6 * sigSe / scale, 2));
            double sSoft = Math.Sqrt(diff * diff + Math.Pow(1.5 * sigSe / scale, 2));
            int margin = (int)Math.Ceiling(4 * sSoft + 4);
            int half = (int)Math.Ceiling(re) + margin;
            size = 2 * half + 1;
            center = half;
            var disk = Disk(re, rp, (s.CameraAngleDeg + 10) * Math.PI / 180);
            sharp = Blur(disk, sSharp);
            soft = Blur(disk, sSoft);
            foreach (float v in sharp) if (v > maxValue) maxValue = v;
        }

        /// <summary>Disque de Jupiter (luminance relative), suréchantillonné 3 × 3 au bord.</summary>
        private float[] Disk(double re, double rp, double phi) {
            var img = new float[size * size];
            double c = Math.Cos(phi), sn = Math.Sin(phi);
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    double dx = x - center, dy = y - center;
                    double r2 = (dx * dx + dy * dy) / (re * re);
                    if (r2 > 1.1) continue;
                    double sum = 0;
                    int n = r2 > 0.85 ? 3 : 1;
                    for (int j = 0; j < n; j++) {
                        for (int i = 0; i < n; i++) {
                            double sx = dx + (n > 1 ? (i - 1) / 3.0 : 0), sy = dy + (n > 1 ? (j - 1) / 3.0 : 0);
                            double u = sx * c + sy * sn, v = -sx * sn + sy * c;   // u le long de l'équateur, v vers le pôle
                            double e = 1 - (u / re) * (u / re) - (v / rp) * (v / rp);
                            if (e <= 0) continue;
                            double mu = Math.Sqrt(e);
                            double lat = Math.Asin(Math.Max(-1, Math.Min(1, -v / rp)));
                            double cl = Math.Cos(lat);
                            double lon = cl > 1e-3 ? Math.Asin(Math.Max(-1, Math.Min(1, u / (re * cl)))) : 0;
                            sum += Bands(lat * 180 / Math.PI, lon * 180 / Math.PI) * Math.Pow(mu, 0.6);
                        }
                    }
                    img[y * size + x] = (float)(sum / (n * n));
                }
            }
            return img;
        }

        /// <summary>Luminance des bandes selon la latitude et la longitude (degrés) : zones claires, bandes sombres, Grande Tache rouge.</summary>
        private static double Bands(double lat, double lon) {
            double w = 1.5 * Math.Sin(6 * lon * Math.PI / 180);           // bords ondulés des bandes équatoriales
            double b = 1.0;
            b -= 0.36 * Belt(lat, 7 + 0.5 * w, 18 + w);                   // bande équatoriale nord
            b -= 0.34 * Belt(lat, -20 + w, -7 + 0.5 * w);                 // bande équatoriale sud
            b -= 0.22 * Belt(lat, 24, 31);                                // bande tempérée nord
            b -= 0.18 * Belt(lat, -33, -27);                              // bande tempérée sud
            b -= 0.10 * (Belt(lat, 36, 42) + Belt(lat, -42, -36));
            b -= 0.30 * Smooth((Math.Abs(lat) - 45) / 8);                 // régions polaires
            double gl = (lon - 25) / 12, gp = (lat + 22.5) / 6;
            b -= 0.25 * Math.Exp(-2 * (gl * gl + gp * gp));               // Grande Tache rouge
            b *= 1 + 0.04 * Math.Sin(13 * lon * Math.PI / 180 + 0.7 * lat) * Math.Sin(9 * lat * Math.PI / 180);   // festons
            return Math.Max(0.05, b);
        }

        private static double Belt(double lat, double lo, double hi) => Smooth((lat - lo) / 1.5) * Smooth((hi - lat) / 1.5);
        private static double Smooth(double x) => 0.5 * (1 + Math.Tanh(x));

        /// <summary>Flou gaussien séparable.</summary>
        private float[] Blur(float[] src, double sigma) {
            if (sigma < 0.3) return (float[])src.Clone();
            int r = (int)Math.Ceiling(3 * sigma);
            var k = new double[2 * r + 1];
            double ks = 0;
            for (int i = -r; i <= r; i++) { k[i + r] = Math.Exp(-0.5 * i * i / (sigma * sigma)); ks += k[i + r]; }
            for (int i = 0; i < k.Length; i++) k[i] /= ks;
            var tmp = new float[src.Length];
            var dst = new float[src.Length];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) {
                    double a = 0;
                    for (int i = -r; i <= r; i++) { int xx = x + i; if (xx >= 0 && xx < size) a += k[i + r] * src[y * size + xx]; }
                    tmp[y * size + x] = (float)a;
                }
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) {
                    double a = 0;
                    for (int i = -r; i <= r; i++) { int yy = y + i; if (yy >= 0 && yy < size) a += k[i + r] * tmp[yy * size + x]; }
                    dst[y * size + x] = (float)a;
                }
            return dst;
        }

        private double Gauss() {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        /// <summary>
        /// Image de la zone (x0, y0, w, h) du capteur : planète au centre du capteur décalée de la position simulée (StarX, StarY),
        /// de la dérive de la monture (driftX, driftY) et de l'agitation ; « peak » : niveau du centre de la planète (ADU).
        /// </summary>
        public ushort[] Frame(int x0, int y0, int w, int h, double peak, double driftX, double driftY, double bias = 500, double readNoise = 8) {
            double jx = tiltPx * Gauss(), jy = tiltPx * Gauss();
            float a = (float)rng.NextDouble(), b = 1 - a;
            double cx = s.SensorWidth / 2.0 + s.StarX + driftX + jx, cy = s.SensorHeight / 2.0 + s.StarY + driftY + jy;
            double scale = maxValue > 0 ? peak * (0.92 + 0.08 * rng.NextDouble()) / maxValue : 0;
            double ox = cx - center, oy = cy - center;      // position (capteur) du pixel (0, 0) de l'image de référence
            var img = new ushort[w * h];
            var table = DonutSimulator.NormalTable;
            int mask = table.Length - 1, ni = rng.Next(table.Length), stride = 2 * rng.Next(1, 16000) + 1;
            for (int y = 0; y < h; y++) {
                double ty = y0 + y - oy;
                int ty0 = (int)Math.Floor(ty);
                double fy = ty - ty0;
                bool rowIn = ty0 >= 0 && ty0 < size - 1;
                for (int x = 0; x < w; x++) {
                    double v = 0;
                    if (rowIn) {
                        double tx = x0 + x - ox;
                        int tx0 = (int)Math.Floor(tx);
                        if (tx0 >= 0 && tx0 < size - 1) {
                            double fx = tx - tx0;
                            int i = ty0 * size + tx0;
                            double p00 = a * sharp[i] + b * soft[i], p10 = a * sharp[i + 1] + b * soft[i + 1];
                            double p01 = a * sharp[i + size] + b * soft[i + size], p11 = a * sharp[i + size + 1] + b * soft[i + size + 1];
                            v = scale * ((p00 * (1 - fx) + p10 * fx) * (1 - fy) + (p01 * (1 - fx) + p11 * fx) * fy);
                        }
                    }
                    ni = (ni + stride) & mask;
                    double noise = Math.Sqrt(readNoise * readNoise + 4 * Math.Max(0, v)) * table[ni];
                    img[y * w + x] = (ushort)Math.Max(0, Math.Min(65535, Math.Round(bias + v + noise)));
                }
            }
            return img;
        }
    }
}
