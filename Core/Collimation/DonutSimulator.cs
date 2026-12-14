using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Collimation {

    /// <summary>Réglages du simulateur d'étoile défocalisée (jalon 5).</summary>
    internal sealed class SimulatorSettings {
        public double FocalRatio = 10;          // F/D du télescope (sans Barlow)
        public double Barlow = 1;               // Barlow choisie dans Pianeta (jalon 8)
        public double BarlowFocusShift = 1500;  // pas de moteur à ajouter pour retrouver le foyer, par unité de grossissement de la Barlow

        /// <summary>F/D effectif, Barlow comprise.</summary>
        public double N => FocalRatio * Barlow;

        /// <summary>
        /// Barlow changée dans Pianeta : l'image grandit (position de l'étoile, déplacements des vis et de la monture en pixels),
        /// le foyer se déplace ; le moteur suit (mise au point grossière faite d'office), à la même défocalisation en pas.
        /// </summary>
        public void SetBarlow(double b) {
            if (!(b > 0) || Math.Abs(b - Barlow) < 1e-9) return;
            double ratio = b / Barlow, shift = BarlowFocusShift * (b - Barlow);
            StarX *= ratio;
            StarY *= ratio;
            FocuserPos += shift;
            Barlow = b;
        }
        private double EffFocusPos => FocusPos + BarlowFocusShift * (Barlow - 1);
        private double EffPxPerStep => PxPerStep * Barlow;   // avec une Barlow, le donut grossit plus vite par pas
        public double EffectiveFocusPos => EffFocusPos;
        public double LambdaUm = 0.55;
        public double PixelUm = 3.75;
        public double Obstruction = 0.37;       // ε : diamètre du secondaire / diamètre du primaire
        public double ApertureMm = 203;
        // 1.14.0 : araignée d'un Newton (0 branche pour le SCT) : branches partant du centre, régulièrement espacées
        public int Vanes = 0;
        public double VaneMm = 0;               // largeur d'une branche
        public double VaneAngleDeg = 10;        // direction de la première branche dans l'image (0 en haut, sens horaire)
        public bool Newton;                     // vis du primaire (sinon : vis du secondaire d'un SCT)
        // Mise au point (jalon 7) : le donut vient de l'écart entre la position du moteur et le foyer (positions basses = intra-focal)
        public double FocusPos = 25000;          // position du foyer (pas du moteur), déplacée par le serrage des vis
        public double FocuserPos = 24880;        // position du moteur simulé
        public double PxPerStep = 0.5;           // croissance du diamètre du donut par pas de moteur

        /// <summary>Diamètre du donut (px) : |position − foyer| × px par pas ; le régler déplace le moteur simulé du même côté du foyer.</summary>
        public double DonutDiameterPx {
            get => Math.Abs(FocuserPos - EffFocusPos) * EffPxPerStep;
            set => FocuserPos = EffFocusPos + (Intra ? -1 : 1) * Math.Max(0, value) / EffPxPerStep;
        }

        /// <summary>Intra-focal : moteur sous le foyer. Le changer passe de l'autre côté du foyer, à la même distance.</summary>
        public bool Intra {
            get => FocuserPos <= EffFocusPos;
            set { if (value != Intra) FocuserPos = 2 * EffFocusPos - FocuserPos; }
        }
        public double ComaW131 = 0.3;           // coma de collimation (λ à 550 nm, coefficient de Seidel)
        public double ComaClock = 2;            // direction de la coma, en heures (12 h en haut de l'image)
        public double R0Mm = 100;               // paramètre de Fried à 550 nm : 100 mm ≈ 1,1″ de turbulence ; 0 : pas de turbulence
        public int SensorWidth = 1304, SensorHeight = 976;

        // Jalon 9 : scène du simulateur (étoile ou planète) et dérive de la monture (scène planète)
        public SimScene Scene = SimScene.Star;
        public double PlanetArcsec = 44;          // diamètre équatorial apparent de Jupiter (″)
        public double DriftArcsecPerMin = 6;      // dérive du suivi en ascension droite (″ par minute) ; un tiers en déclinaison
        public double PeriodicArcsec = 10;        // amplitude de l'erreur périodique (″)
        public double PeriodicSeconds = 479;      // période de la vis sans fin (s), celle d'une EQ6
        public double MaskRotDeg = 20;            // jalon 9b : orientation du masque tri-Bahtinov (PA de l'axe d'un secteur, degrés)

        /// <summary>Échelle de l'image (″ par pixel), Barlow comprise.</summary>
        public double ArcsecPerPx => 206.265 * PixelUm / (ApertureMm * N);

        // Jalon 6 : position de l'étoile et vis de collimation du secondaire simulées
        public double StarX, StarY;                         // position de l'étoile par rapport au centre du capteur (px)
        public double CameraAngleDeg = 20;                  // orientation de la caméra (sens dans lequel chaque vis pousse l'étoile)
        public double[] ScrewClock = { 12, 4, 8 };          // positions des vis A, B, C sur le tube, vue de face (heures)
        public double[] ScrewGain = { 1.0, 0.85, 1.15 };    // les vis ne poussent pas toutes autant
        public double[] ScrewTurns = new double[3];         // position de chaque vis (tours, + = serrée)
        public double ScrewStepPx = 120;                    // déplacement de l'étoile pour 1/16 de tour
        public double ComaUmPerPx = 0.0025;                 // la coma diminue de 0,0025 µm par pixel de déplacement vers le côté épais
        public double FieldComaUmPerPx = 0.00025;           // coma de champ quand l'étoile n'est pas au centre
        public double PistonPxPerTurn = 48;                 // variation du diamètre d'un donut intra-focal pour un tour d'une vis

        // Monture simulée (jalon 7) : impulsions de guidage en ascension droite et en déclinaison
        public double RaPxPerMs = 0.020;                    // ≈ 0,5 × sidéral à 0,38″/px
        public double DecPxPerMs = 0.018;
        public double DecBacklashMs = 800;                  // jeu en déclinaison à chaque inversion

        /// <summary>
        /// 1.14.0 : réglages du tube simulé. SCT : valeurs d'origine (LXD55 SC-8). Newton (200/1000 PDS par défaut) : vis du
        /// primaire. Basculer le primaire de δ déplace l'étoile de 2 δ f et l'axe optique de δ (angle de champ) ; la coma d'un
        /// paraboloïde vaut W131 = θ D / (32 N²) : la coma corrigée par pixel de déplacement de l'étoile est donc
        /// pixel / (64 N³), la coma de champ pixel / (32 N³) par pixel d'écart au centre. 1/16 de tour d'une vis au pas de 1 mm,
        /// à 95 mm du centre : environ 0,4 mrad, soit 0,8 mm (≈ 200 px) au foyer d'un 1000 mm. Le miroir avance d'un tiers du
        /// déplacement de la vis : environ 18 px de diamètre de donut par tour à F/5. Moteur : environ 5 µm par pas.
        /// La position de l'étoile et les vis repartent de zéro.
        /// </summary>
        public void ApplyTube(bool newton, double apertureMm = 200, double focalRatio = 5) {
            var d = new SimulatorSettings();
            Newton = newton;
            StarX = StarY = 0;
            ScrewTurns = new double[3];
            if (!newton) {
                FocalRatio = d.FocalRatio; Obstruction = d.Obstruction; ApertureMm = d.ApertureMm;
                ScrewStepPx = d.ScrewStepPx; ComaUmPerPx = d.ComaUmPerPx; FieldComaUmPerPx = d.FieldComaUmPerPx;
                PistonPxPerTurn = d.PistonPxPerTurn; PxPerStep = d.PxPerStep; RaPxPerMs = d.RaPxPerMs; DecPxPerMs = d.DecPxPerMs;
                Vanes = 0; VaneMm = 0;
            } else {
                FocalRatio = Math.Max(2, focalRatio);
                ApertureMm = apertureMm > 0 ? apertureMm : 200;
                Obstruction = 0.29;                       // secondaire de 58 mm sur 200 mm (200PDS)
                Vanes = 4;
                VaneMm = 0.5;
                UpdateNewtonModel();
            }
            // donut de départ de 60 px intra-focal (dans les deux cas)
            FocusPos = d.FocusPos;
            FocuserPos = EffFocusPos - 60 / EffPxPerStep;
        }

        /// <summary>Newton : effets des vis, du moteur et de la monture recalculés d'après le diamètre et le F/D (voir ApplyTube).</summary>
        public void UpdateNewtonModel() {
            if (!Newton) return;
            var d = new SimulatorSettings();
            double n = FocalRatio, n3 = n * n * n;
            ComaUmPerPx = PixelUm / (64 * n3);
            FieldComaUmPerPx = PixelUm / (32 * n3);
            ScrewStepPx = 0.83e3 / PixelUm * ApertureMm * n / 1000;   // 0,83 mm pour 1000 mm de focale
            PistonPxPerTurn = 330 / n / PixelUm;
            PxPerStep = 5 / n / PixelUm;
            // impulsions de guidage : même vitesse sur le ciel (″/ms) que pour le SCT, à la nouvelle échelle
            double arc = 206.265 * PixelUm / (ApertureMm * FocalRatio), arcSct = 206.265 * PixelUm / (d.ApertureMm * d.FocalRatio);   // sans Barlow
            RaPxPerMs = d.RaPxPerMs * arcSct / arc;
            DecPxPerMs = d.DecPxPerMs * arcSct / arc;
        }

        /// <summary>Demi-largeur d'une branche de l'araignée, en rayon de pupille (0 : pas d'araignée).</summary>
        public double VaneHalfWidth => Vanes > 0 && VaneMm > 0 && ApertureMm > 0 ? VaneMm / ApertureMm : 0;

        /// <summary>Point de la pupille (rayon 1, y vers le bas) caché par une branche de l'araignée.</summary>
        public bool UnderVane(double x, double y) {
            double hw = VaneHalfWidth;
            if (hw <= 0) return false;
            for (int k = 0; k < Vanes; k++) {
                double a = (VaneAngleDeg + 360.0 * k / Vanes) * Math.PI / 180;
                double ux = Math.Sin(a), uy = -Math.Cos(a);   // 0 en haut, sens horaire
                if (x * ux + y * uy > 0 && Math.Abs(-x * uy + y * ux) < hw) return true;
            }
            return false;
        }

        public SimulatorSettings Clone() {
            var c = (SimulatorSettings)MemberwiseClone();
            c.ScrewClock = (double[])ScrewClock.Clone();
            c.ScrewGain = (double[])ScrewGain.Clone();
            c.ScrewTurns = (double[])ScrewTurns.Clone();
            return c;
        }

        /// <summary>Direction (heures, 12 h en haut, de 0,5 à 12,5) d'un vecteur de l'image (y vers le bas).</summary>
        public static double ClockOf(double x, double y) {
            double a = Math.Atan2(x, -y) * 180 / Math.PI;
            if (a < 0) a += 360;
            double h = a / 30;
            return h < 0.5 ? h + 12 : h;
        }

        /// <summary>Coma de collimation en vecteur (µm, repère de l'image, y vers le bas).</summary>
        public (double X, double Y) CollimComaUm() {
            double a = ComaClock / 12.0 * 2 * Math.PI, m = ComaW131 * 0.55;
            return (m * Math.Sin(a), -m * Math.Cos(a));
        }

        public void SetCollimComaUm(double x, double y) {
            double m = Math.Sqrt(x * x + y * y);
            ComaW131 = m / 0.55;
            if (m > 1e-9) ComaClock = ClockOf(x, y);
        }

        /// <summary>Coma vue par l'étoile : collimation + coma de champ si l'étoile n'est pas centrée (µm).</summary>
        public (double X, double Y) TotalComaUm() {
            var c = CollimComaUm();
            // coma de champ : proportionnelle à l'angle, donc aux pixels divisés par la Barlow
            return (c.X + FieldComaUmPerPx / Barlow * StarX, c.Y + FieldComaUmPerPx / Barlow * StarY);
        }

        /// <summary>Direction attendue du décalage de l'ombre : à l'opposé de la coma (heures).</summary>
        public double ExpectedShadowClock {
            get { var c = TotalComaUm(); return ClockOf(-c.X, -c.Y); }
        }

        /// <summary>
        /// Une vis tournée de « turns » tours (+ = serrer) : le secondaire (ou le primaire d'un Newton) bascule, l'étoile se déplace dans une direction propre
        /// à la vis, la coma de collimation change d'autant (elle diminue quand l'étoile va vers le côté épais du donut) et la
        /// mise au point bouge un peu.
        /// </summary>
        public void TurnScrew(int i, double turns, Random rng = null) {
            if (i < 0 || i > 2 || turns == 0) return;
            double ang = (ScrewClock[i] * 30 + CameraAngleDeg) * Math.PI / 180;
            // en pixels de l'image : la Barlow agrandit le déplacement de l'étoile, pas l'effet sur la coma
            double amp = turns * 16 * ScrewStepPx * Barlow * ScrewGain[i] * (1 + (rng != null ? 0.04 * (rng.NextDouble() - 0.5) : 0));
            double dx = amp * Math.Sin(ang), dy = -amp * Math.Cos(ang);
            StarX += dx;
            StarY += dy;
            var c = CollimComaUm();
            SetCollimComaUm(c.X - ComaUmPerPx / Barlow * dx, c.Y - ComaUmPerPx / Barlow * dy);
            FocusPos += turns * PistonPxPerTurn / PxPerStep;   // le miroir avance : le foyer se déplace
            ScrewTurns[i] += turns;
        }

        /// <summary>r0 à la longueur d'onde simulée : r0 croît comme λ^(6/5) (turbulence plus faible dans l'infrarouge).</summary>
        public double R0AtLambdaMm => R0Mm > 0 ? R0Mm * Math.Pow(LambdaUm / 0.55, 1.2) : 0;

        /// <summary>Largeur de la turbulence à la longueur d'onde simulée (″) : 0,98 λ / r0.</summary>
        public double SeeingArcsec => R0Mm > 0 ? 0.98 * LambdaUm * 1e-6 / (R0AtLambdaMm * 1e-3) * 206265 : 0;

        /// <summary>Défocalisation en λ pour le diamètre de donut demandé : rayon = 4 N λ W020.</summary>
        public double W020 => (Intra ? -1 : 1) * Math.Abs(FocuserPos - EffFocusPos) * EffPxPerStep / 2 * PixelUm / (4 * N * LambdaUm);

        /// <summary>Décentrement attendu (fraction du rayon) : d = 1,5 W131 (1 − ε²) / |W020|, W131 et W020 en λ à la longueur d'onde simulée.</summary>
        public double ExpectedDecenter {
            get {
                var c = TotalComaUm();
                return 1.5 * Math.Sqrt(c.X * c.X + c.Y * c.Y) / LambdaUm * (1 - Obstruction * Obstruction) / Math.Max(1e-3, Math.Abs(W020));
            }
        }
    }

    /// <summary>
    /// Fabrique des images réalistes d'une étoile défocalisée vue par un Schmidt-Cassegrain (ou un Newton et son araignée, 1.14.0), pour mesurer la précision des
    /// algorithmes et tester l'onglet Collimation par temps couvert. Optique géométrique : chaque point (x, y) d'une pupille
    /// annulaire arrive dans l'image en 2 N λ ∇W, avec W = W020 ρ² + coma + astigmatisme. À chaque image, la turbulence
    /// ajoute une coma et un astigmatisme aléatoires (statistique de Kolmogorov, Noll 1976), une agitation et un flou.
    /// Vérifié en Python : la mesure retrouve la coma simulée sans biais (d = 1,5 W131 (1 − ε²) / W020).
    /// </summary>
    internal sealed class DonutSimulator {

        // Table de tirages gaussiens, pour le bruit de chaque pixel (un tirage complet par pixel serait trop lent en plein capteur)
        internal static readonly double[] NormalTable = BuildNormalTable();

        private static double[] BuildNormalTable() {
            var r = new Random(12345);
            var t = new double[1 << 16];
            for (int i = 0; i < t.Length; i++) {
                double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
                t[i] = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            }
            return t;
        }

        private readonly SimulatorSettings s;
        private readonly Random rng;
        private readonly double[] px, py;        // points de la pupille (tirage uniforme en surface, fixe)
        private readonly double k;               // pixels par unité de gradient de W
        private readonly double comaSigma, astigSigma, tiltSigma, blurMean, diffraction;
        private readonly double comaX, comaY;

        // Près du foyer (jalon 8) : optique ondulatoire, l'optique géométrique ne donne plus ni anneaux ni tache d'Airy
        private readonly WaveSimulator wave;
        private readonly double waveMax;

        /// <summary>Défocalisation (λ) sous laquelle l'image est calculée en optique ondulatoire.</summary>
        public const double WaveLimit = 2.0;

        public SimulatorSettings Settings => s;
        public bool IsWave => wave != null;

        public DonutSimulator(SimulatorSettings settings, int seed) {
            s = settings.Clone();
            rng = new Random(seed);
            double dd = Math.Max(4, s.DonutDiameterPx);
            double area = Math.PI * dd * dd / 4 * (1 - s.Obstruction * s.Obstruction);
            int n = (int)Math.Max(60000, Math.Min(400000, area * 12));
            var lx = new List<double>(n);
            var ly = new List<double>(n);
            double e2 = s.Obstruction * s.Obstruction;
            for (int i = 0; i < n; i++) {
                // suite de Fibonacci sur l'anneau : échantillonnage régulier, sans bruit de tirage
                double u = (i + 0.5) / n;
                double r = Math.Sqrt(e2 + (1 - e2) * u);
                double t = i * 2.399963229728653;   // angle d'or
                double x = r * Math.Cos(t), y = r * Math.Sin(t);
                if (s.UnderVane(x, y)) continue;    // 1.14.0 : branches de l'araignée d'un Newton
                lx.Add(x);
                ly.Add(y);
            }
            px = lx.ToArray();
            py = ly.ToArray();
            k = 2 * s.N * s.LambdaUm / s.PixelUm;

            // Coma de collimation (et de champ si l'étoile n'est pas centrée), en λ à la longueur d'onde simulée
            var coma = s.TotalComaUm();
            comaX = coma.X / s.LambdaUm;
            comaY = coma.Y / s.LambdaUm;

            // Turbulence : coefficients de Zernike (Noll) convertis en Seidel ; 1 rad = λ / 2π
            double rad2 = s.R0Mm > 0 ? Math.Pow(s.ApertureMm / s.R0AtLambdaMm, 5.0 / 3.0) : 0;
            comaSigma = 3 * Math.Sqrt(8) * Math.Sqrt(0.00619 * rad2) / (2 * Math.PI);
            astigSigma = Math.Sqrt(6) * Math.Sqrt(0.0232 * rad2) / (2 * Math.PI);
            // agitation et flou : largeur de la turbulence 0,98 λ / r0, à l'échelle de l'image
            double seeingArcsec = s.SeeingArcsec;
            double pxPerArcsec = s.ApertureMm * s.N * 1000 / 206265 / s.PixelUm;
            tiltSigma = 0.6 * seeingArcsec * pxPerArcsec / 2.355;
            blurMean = 0.5 * seeingArcsec * pxPerArcsec / 2.355;
            diffraction = 0.42 * s.LambdaUm * s.N / s.PixelUm;

            // Près du foyer : figure de diffraction (transformée de Fourier de la pupille), turbulence en modes de Zernike.
            // Luminosité : le maximum de la figure sans turbulence à cette défocalisation vaut « peak », comme le donut géométrique.
            if (Math.Abs(s.W020) < WaveLimit) {
                wave = new WaveSimulator(s.N, s.LambdaUm, s.PixelUm, s.Obstruction, s.ApertureMm, s.R0AtLambdaMm, seed + 7,
                                         s.Vanes, s.VaneHalfWidth, s.VaneAngleDeg);
                var p0 = wave.Psf(s.W020, 0, 0, false);
                for (int i = 0; i < p0.Length; i++) if (p0[i] > waveMax) waveMax = p0[i];
            }
        }

        private double Normal() {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }

        /// <summary>
        /// Une image : la zone [x0 ; x0 + w[ × [y0 ; y0 + h[ du capteur simulé, en ADU (16 bits), avec un pic proche de « peak »
        /// (au-delà de 65 535 : saturé), un fond « bias » et le bruit de lecture et de photons.
        /// </summary>
        public ushort[] Frame(int x0, int y0, int w, int h, double peak, double bias = 500, double readNoise = 8) {
            double[] canvas;
            int size, center;
            double scale;
            if (wave != null) {
                // part fractionnaire de la position de l'étoile : décalage par une pente de phase dans la pupille
                double fx = s.StarX - Math.Round(s.StarX), fy = s.StarY - Math.Round(s.StarY);
                canvas = wave.Psf(s.W020, comaX, comaY, s.R0Mm > 0, fx, fy);
                size = wave.Size;
                center = size / 2;
                scale = waveMax > 0 ? peak * (0.85 + 0.15 * rng.NextDouble()) / waveMax : 0;   // scintillation
            } else {
                canvas = Geometric(peak, out size, out center, out scale);
            }
            return Render(canvas, size, center, scale, x0, y0, w, h, bias, readNoise);
        }

        /// <summary>Donut en optique géométrique (tracé des rayons), vignette size × size centrée en « center ».</summary>
        private double[] Geometric(double peak, out int size, out int center, out double scale) {
            bool turb = s.R0Mm > 0;
            double cx = comaX + (turb ? Normal() * comaSigma : 0), cy = comaY + (turb ? Normal() * comaSigma : 0);
            double ax = turb ? Normal() * astigSigma : 0, ay = turb ? Normal() * astigSigma : 0;
            double sx = turb ? Normal() * tiltSigma : 0, sy = turb ? Normal() * tiltSigma : 0;
            double blur = Math.Sqrt(diffraction * diffraction + Math.Pow(turb ? Math.Abs(blurMean + 0.25 * blurMean * Normal()) : 0, 2));
            double w020 = s.W020;
            double fracX = s.StarX - Math.Round(s.StarX), fracY = s.StarY - Math.Round(s.StarY);

            // Tracé des rayons dans une vignette autour du donut
            int margin = (int)Math.Ceiling(4 * blur + 4 * tiltSigma + 6);
            int half = Math.Min(1500, (int)Math.Ceiling(Math.Max(4, s.DonutDiameterPx) / 2 * 1.25) + margin);   // borne : mémoire
            size = 2 * half + 1;
            center = half;
            var canvas = new double[size * size];
            for (int i = 0; i < px.Length; i++) {
                double x = px[i], y = py[i], r2 = x * x + y * y;
                double gx = 2 * w020 * x + cx * (r2 + 2 * x * x) + cy * (2 * x * y) + 2 * ax * x + 2 * ay * y;
                double gy = 2 * w020 * y + cx * (2 * x * y) + cy * (r2 + 2 * y * y) - 2 * ax * y + 2 * ay * x;
                Splat(canvas, size, half + gx * k + sx + fracX, half + gy * k + sy + fracY);
            }
            GaussianBlur(canvas, size, blur);

            double max = 0;
            for (int i = 0; i < canvas.Length; i++) if (canvas[i] > max) max = canvas[i];
            scale = max > 0 ? peak * (0.85 + 0.15 * rng.NextDouble()) / max : 0;   // scintillation
            return canvas;
        }

        /// <summary>Image : fond, figure au centre du capteur décalée de la position de l'étoile, bruits de photons et de lecture.</summary>
        private ushort[] Render(double[] canvas, int size, int center, double scale, int x0, int y0, int w, int h, double bias, double readNoise) {
            var img = new ushort[w * h];
            int ox = s.SensorWidth / 2 + (int)Math.Round(s.StarX) - center - x0, oy = s.SensorHeight / 2 + (int)Math.Round(s.StarY) - center - y0;
            int mask = NormalTable.Length - 1, ni = rng.Next(NormalTable.Length), stride = 2 * rng.Next(1, 16000) + 1;
            for (int y = 0; y < h; y++) {
                int cyy = y - oy;
                for (int x = 0; x < w; x++) {
                    int cxx = x - ox;
                    double v = 0;
                    if (cxx >= 0 && cxx < size && cyy >= 0 && cyy < size) v = canvas[cyy * size + cxx] * scale;
                    // bruit de photons (gain de 0,25 e⁻/ADU) et de lecture
                    ni = (ni + stride) & mask;
                    double noise = Math.Sqrt(readNoise * readNoise + 4 * v) * NormalTable[ni];
                    double total = bias + v + noise;
                    img[y * w + x] = (ushort)Math.Max(0, Math.Min(65535, Math.Round(total)));
                }
            }
            return img;
        }

        private static void Splat(double[] img, int size, double x, double y) {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            if (x0 < 0 || y0 < 0 || x0 >= size - 1 || y0 >= size - 1) return;
            double fx = x - x0, fy = y - y0;
            int i = y0 * size + x0;
            img[i] += (1 - fx) * (1 - fy);
            img[i + 1] += fx * (1 - fy);
            img[i + size] += (1 - fx) * fy;
            img[i + size + 1] += fx * fy;
        }

        /// <summary>Flou gaussien séparable, en place.</summary>
        internal static void GaussianBlur(double[] img, int size, double sigma) {
            if (sigma < 0.05) return;
            int r = (int)Math.Ceiling(3.5 * sigma);
            var kern = new double[2 * r + 1];
            double sum = 0;
            for (int i = -r; i <= r; i++) { kern[i + r] = Math.Exp(-i * i / (2 * sigma * sigma)); sum += kern[i + r]; }
            for (int i = 0; i < kern.Length; i++) kern[i] /= sum;
            var tmp = new double[img.Length];
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    double acc = 0;
                    for (int j = -r; j <= r; j++) {
                        int xx = x + j;
                        if (xx >= 0 && xx < size) acc += img[y * size + xx] * kern[j + r];
                    }
                    tmp[y * size + x] = acc;
                }
            }
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    double acc = 0;
                    for (int j = -r; j <= r; j++) {
                        int yy = y + j;
                        if (yy >= 0 && yy < size) acc += tmp[yy * size + x] * kern[j + r];
                    }
                    img[y * size + x] = acc;
                }
            }
        }
    }

    /// <summary>
    /// Source vidéo simulée, à la place de la caméra : 30 images par seconde au plus. La pose et le gain règlent la luminosité
    /// (pic de 3 000 ADU à 10 ms et gain 0, multiplié par 10^(gain/200)) : le réglage automatique et l'histogramme marchent
    /// comme avec la caméra. La zone (ROI) découpe le capteur simulé, qui fait la taille de celui de l'ASI224MC.
    /// </summary>
    internal sealed class SimulatorEngine : IPreviewEngine {

        private volatile SimulatorSettings settings;
        private volatile bool settingsChanged;
        private CaptureSettings pending;
        private CancellationTokenSource cts;
        private Task loopTask;
        private long frames;
        private readonly Queue<long> ticks = new Queue<long>();
        private readonly object statsLock = new object();
        private int lastW, lastH;

        public event Action<Frame> FrameReady;
        public event Action<string> Ended;
        public event Action<string> Info;

        private volatile IFrameRecorder recorder;
        public IFrameRecorder Recorder { get => recorder; set => recorder = value; }

        public SimulatorEngine(SimulatorSettings settings) {
            this.settings = settings.Clone();
        }

        // Dérive de la monture simulée (scène planète), en px du capteur depuis le démarrage
        private double accX, accY, driftX, driftY;

        /// <summary>Décalage actuel dû à la dérive de la monture (px) : à retrancher pour recentrer la planète.</summary>
        public (double X, double Y) Drift => (driftX, driftY);

        private static string DescribePlanet(PlanetSimulator p) {
            var s = p.Settings;
            return string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                "Simulateur : Jupiter de {0:0}″ ({1:0} px, F/D {2:0.#}), dérive de {3:0.#}″/min et erreur périodique de ± {4:0.#}″ en {5:0} s, turbulence r0 = {6:0} mm à 550 nm (agitation {7:0.0} px).",
                s.PlanetArcsec, p.DiameterPx, s.N, s.DriftArcsecPerMin, s.PeriodicArcsec, s.PeriodicSeconds, s.R0Mm, p.TiltPx);
        }

        /// <summary>Réglages de la simulation en cours (copie) : valeur attendue de la mesure.</summary>
        public SimulatorSettings Settings => settings;

        /// <summary>Nouveaux réglages du simulateur, appliqués dès l'image suivante (sans arrêter la vidéo).</summary>
        public void UpdateSimulation(SimulatorSettings s) {
            settings = s.Clone();
            settingsChanged = true;
        }

        private static string Describe(SimulatorSettings s) => Math.Abs(s.W020) < DonutSimulator.WaveLimit
            ? string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                "Simulateur : étoile près du foyer (W020 = {0:+0.00;-0.00;0} λ, optique ondulatoire, F/D {1:0.#}), coma {2:0.00} λ (550 nm) vers {3:0.#} h, turbulence r0 = {4:0} mm à 550 nm.",
                s.W020, s.N, s.ComaW131, s.ComaClock, s.R0Mm)
            : string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                "Simulateur : donut de {0:0} px ({1}), coma {2:0.00} λ (550 nm) vers {3:0.#} h, turbulence r0 = {4:0} mm à 550 nm, décentrement attendu {5:0.00} %.",
                s.DonutDiameterPx, s.Intra ? "intra-focal" : "extra-focal", s.ComaW131, s.ComaClock, s.R0Mm, s.ExpectedDecenter * 100);

        private static string DescribeMask(TriBahtinovSimulator m) {
            var s = m.Settings;
            var c = s.TotalComaUm();
            return string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"),
                "Simulateur : étoile brillante derrière le masque tri-Bahtinov (orientation {0:0.#}°, optique ondulatoire en 7 longueurs d'onde, grille {1}), W020 = {2:+0.00;-0.00;0} λ, coma {3:0.000} λ vers {4:0.#} h, turbulence r0 = {5:0} mm à 550 nm.",
                s.MaskRotDeg, m.Size, s.W020, Math.Sqrt(c.X * c.X + c.Y * c.Y) / s.LambdaUm, SimulatorSettings.ClockOf(c.X, c.Y), s.R0Mm);
        }

        public bool IsRunning => loopTask != null && !loopTask.IsCompleted;

        public void Start(CaptureSettings s) {
            if (IsRunning) return;
            Update(s);
            cts = new CancellationTokenSource();
            var token = cts.Token;
            loopTask = Task.Factory.StartNew(() => Run(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Update(CaptureSettings s) => Volatile.Write(ref pending, s.Clone());

        public async Task StopAsync() {
            var t = loopTask;
            try { cts?.Cancel(); } catch (Exception) { }
            if (t != null) { try { await Task.WhenAny(t, Task.Delay(3000)).ConfigureAwait(false); } catch (Exception) { } }
        }

        public void StopNow() {
            try { cts?.Cancel(); loopTask?.Wait(2000); } catch (Exception) { }
        }

        public EngineStats GetStats() {
            lock (statsLock) {
                var st = new EngineStats { Frames = frames, Mode = settings.Scene == SimScene.Jupiter ? "simulateur de planète (Jupiter)" : settings.Scene == SimScene.TriBahtinov ? "simulateur d'étoile avec masque tri-Bahtinov" : "simulateur d'étoile défocalisée", Width = lastW, Height = lastH, Dropped = 0 };
                if (ticks.Count >= 2) {
                    double sec = (ticks.Last() - ticks.Peek()) / (double)Stopwatch.Frequency;
                    if (sec > 0) st.CameraFps = (ticks.Count - 1) / sec;
                }
                return st;
            }
        }

        private void Run(CancellationToken token) {
            string reason = null;
            try {
                settingsChanged = false;
                DonutSimulator sim = null;
                PlanetSimulator planet = null;
                TriBahtinovSimulator mask = null;
                void Build() {
                    var st = settings;
                    if (st.Scene == SimScene.Jupiter) { planet = new PlanetSimulator(st, Environment.TickCount, planet); sim = null; mask = null; Info?.Invoke(DescribePlanet(planet)); }
                    else if (st.Scene == SimScene.TriBahtinov) {
                        if (mask == null) Info?.Invoke("Simulateur : préparation du masque tri-Bahtinov (quelques secondes la première fois)…");
                        mask = new TriBahtinovSimulator(st, Environment.TickCount); sim = null; planet = null; Info?.Invoke(DescribeMask(mask));
                    }
                    else { sim = new DonutSimulator(st, Environment.TickCount); planet = null; mask = null; Info?.Invoke(Describe(sim.Settings)); }
                }
                Build();
                var clock = Stopwatch.StartNew();
                double lastT = 0;
                while (!token.IsCancellationRequested) {
                    if (settingsChanged) {
                        settingsChanged = false;
                        Build();
                    }
                    var c = Volatile.Read(ref pending);
                    double frameMs = Math.Max(1000.0 / 30, c.ExposureMs);
                    long start = clock.ElapsedTicks;
                    var ss = planet != null ? planet.Settings : mask != null ? mask.Settings : sim.Settings;

                    // Dérive de la monture (scène planète) : vitesse constante, un tiers en déclinaison, plus l'erreur périodique
                    double t = clock.Elapsed.TotalSeconds, dt = t - lastT;
                    lastT = t;
                    if (planet != null) {
                        double ang = ss.CameraAngleDeg * Math.PI / 180, arc = Math.Max(1e-3, ss.ArcsecPerPx);
                        double rate = ss.DriftArcsecPerMin / 60 / arc;    // px/s
                        accX += rate * dt * (Math.Cos(ang) + Math.Sin(ang) / 3);
                        accY += rate * dt * (Math.Sin(ang) - Math.Cos(ang) / 3);
                        double pe = ss.PeriodicSeconds > 0 ? ss.PeriodicArcsec / arc * Math.Sin(2 * Math.PI * t / ss.PeriodicSeconds) : 0;
                        driftX = accX + pe * Math.Cos(ang);
                        driftY = accY + pe * Math.Sin(ang);
                    }

                    int x0 = 0, y0 = 0, w = ss.SensorWidth, h = ss.SensorHeight;
                    if (c.Roi != null) { x0 = c.Roi.X; y0 = c.Roi.Y; w = c.Roi.Width; h = c.Roi.Height; }
                    double peak = 3000 * c.ExposureMs / 10.0 * Math.Pow(10, Math.Max(0, c.Gain) / 200.0);
                    var px = planet != null ? planet.Frame(x0, y0, w, h, peak, driftX, driftY)
                           : mask != null ? mask.Frame(x0, y0, w, h, peak) : sim.Frame(x0, y0, w, h, peak);

                    long now = Stopwatch.GetTimestamp();
                    lock (statsLock) {
                        frames++;
                        lastW = w; lastH = h;
                        ticks.Enqueue(now);
                        while (ticks.Count > 2 && (now - ticks.Peek()) / (double)Stopwatch.Frequency > 2.0) ticks.Dequeue();
                    }
                    var rec = recorder;
                    if (rec != null) PushFrame(rec, px);
                    var frame = new Frame {
                        Pixels = px, Width = w, Height = h, BitDepth = 16, TimeUtc = DateTime.UtcNow, ExposureMs = c.ExposureMs,
                        Gain = c.Gain, SettledFrames = int.MaxValue, SensorX = x0, SensorY = y0, Binning = 1
                    };
                    lock (statsLock) { frame.Index = frames; }
                    try { FrameReady?.Invoke(frame); } catch (Exception ex) { Logger.Error(ex); }

                    double spent = (clock.ElapsedTicks - start) * 1000.0 / Stopwatch.Frequency;
                    int wait = (int)(frameMs - spent);
                    if (wait > 0) token.WaitHandle.WaitOne(wait);
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                reason = $"Simulateur : {ex.Message}";
            } finally {
                try { Ended?.Invoke(reason); } catch (Exception) { }
            }
        }

        private static void PushFrame(IFrameRecorder rec, ushort[] px) {
            try { rec.Push(MemoryMarshal.AsBytes(px.AsSpan()), DateTime.UtcNow); } catch (Exception ex) { Logger.Error(ex); }
        }
    }
}
