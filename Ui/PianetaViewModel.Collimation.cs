using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pianeta.Ui {

    /// <summary>
    /// Jalon 5 : onglet Collimation, mesure du décentrement de l'ombre du secondaire sur une étoile défocalisée, avec sa marge
    /// d'erreur, la coma et le Strehl qui en découlent ; simulateur d'étoile pour tester sans ciel et chiffrer la précision.
    /// </summary>
    public sealed partial class PianetaViewModel {

        #region Simulateur

        private bool useSimulator;
        /// <summary>Le simulateur d'étoile défocalisée remplace la caméra au prochain démarrage de l'aperçu.</summary>
        public bool UseSimulator {
            get => useSimulator;
            set {
                if (!SetField(ref useSimulator, value)) return;
                UpdatePatternCache();
                RaisePropertyChanged(nameof(SimExpectedText));
                RaisePropertyChanged(nameof(TubeInfoText));   // 1.14.0 : Newton : optique du simulateur ou du profil de NINA
                if (IsRunning) _ = RestartAsync();
            }
        }

        private readonly SimulatorSettings simSettings = new SimulatorSettings();

        private string SimNumber(double v) => v.ToString("0.###", Fr);

        private void SetSim(Action<SimulatorSettings> change, string property) {
            change(simSettings);
            RaisePropertyChanged(property);
            RaisePropertyChanged(nameof(SimFocuserText));
            OnSimOpticsChanged();
        }

        /// <summary>Réglages du simulateur ou longueur d'onde changés : texte mis à jour, simulateur en cours modifié sans arrêt de la vidéo.</summary>
        private void OnSimOpticsChanged() {
            RaisePropertyChanged(nameof(SimExpectedText));
            RaisePropertyChanged(nameof(FocusSamplingText));
            RaisePropertyChanged(nameof(MaskSamplingText));
            if (engine is SimulatorEngine se && IsRunning) se.UpdateSimulation(BuildSimSettings());
        }

        /// <summary>Diamètre du donut simulé (px, Barlow comprise) ; 0 : moteur au foyer.</summary>
        public string SimDiameterText {
            get => simSettings.DonutDiameterPx.ToString("0.#", Fr);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.DonutDiameterPx = Clamp(v, 0, 600), nameof(SimDiameterText)); else RaisePropertyChanged(); }
        }
        /// <summary>Nombre saisi, zéro et négatifs compris (virgule ou point).</summary>
        private static bool TryParseAny(string text, out double v) =>
            double.TryParse((text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);

        public string SimComaText {
            get => SimNumber(simSettings.ComaW131);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.ComaW131 = Clamp(Math.Abs(v), 0, 5), nameof(SimComaText)); else RaisePropertyChanged(); }
        }
        /// <summary>Direction de la coma en heures : 0 et 12 désignent le haut de l'image ; une autre valeur est ramenée sur le cadran.</summary>
        public string SimClockText {
            get => SimNumber(simSettings.ComaClock);
            set {
                if (!TryParseAny(value, out double v)) { RaisePropertyChanged(); return; }
                if (v < 0 || v > 12) { v %= 12; if (v < 0) v += 12; }
                SetSim(s => s.ComaClock = v, nameof(SimClockText));
            }
        }
        public string SimR0Text {
            get => SimNumber(simSettings.R0Mm);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.R0Mm = v <= 0 ? 0 : Clamp(v, 20, 1000), nameof(SimR0Text)); else RaisePropertyChanged(); }
        }
        public string SimFocalRatioText {
            get => SimNumber(simSettings.FocalRatio);
            set {
                // 1.14.0 : Newton : effets des vis, du moteur et de la monture recalculés pour le nouveau F/D
                if (TryParse(value, out double v)) SetSim(s => { s.FocalRatio = Clamp(v, 2, 60); s.UpdateNewtonModel(); }, nameof(SimFocalRatioText));
                else RaisePropertyChanged();
                RaisePropertyChanged(nameof(SimScrewHint));
                RaisePropertyChanged(nameof(TubeInfoText));
            }
        }
        public string SimObstructionText {
            get => SimNumber(simSettings.Obstruction);
            set { if (TryParse(value, out double v)) SetSim(s => s.Obstruction = Clamp(v, 0.05, 0.6), nameof(SimObstructionText)); else RaisePropertyChanged(); }
        }

        public IReadOnlyList<string> SimSides { get; } = new[] { "Intra-focal", "Extra-focal" };
        public string SelectedSimSide {
            get => simSettings.Intra ? SimSides[0] : SimSides[1];
            set { if (value != null && value != SelectedSimSide) SetSim(s => s.Intra = value == SimSides[0], nameof(SelectedSimSide)); }
        }

        public string SimExpectedText {
            get {
                var s = BuildSimSettings();
                if (s.Scene == SimScene.TriBahtinov) {
                    var (ca, cb) = TriBahtinovMask.Coefficients();
                    double kap = 2 * s.LambdaUm * s.N / s.PixelUm;
                    var cm = s.TotalComaUm();
                    double wc = Math.Sqrt(cm.X * cm.X + cm.Y * cm.Y) / s.LambdaUm;
                    return string.Format(Fr,
                        "Étoile brillante derrière le masque tri-Bahtinov orienté à {0:0.#}° (optique ondulatoire, 7 longueurs d'onde) : W020 = {1:+0.00;-0.00;0} λ, soit un décalage moyen des X de {2:+0.00;-0.00;0} px ; coma vue par l'étoile {3:0.000} λ vers {4:0.#} h, soit ± {5:0.00} px d'un secteur à l'autre. {6} Diamètre du donut : 0 pour être au foyer. Le cœur sature, c'est normal : règle la pose pour bien voir les aigrettes.",
                        s.MaskRotDeg, s.W020, ca * kap * s.W020, wc, SimulatorSettings.ClockOf(cm.X, cm.Y), cb * kap * wc,
                        s.R0Mm > 0 ? string.Format(Fr, "Turbulence de {0:0.0}″ (r0 = {1:0} mm).", s.SeeingArcsec, s.R0AtLambdaMm) : "Sans turbulence.");
                }
                if (s.Scene == SimScene.Jupiter) {
                    double arc = s.ArcsecPerPx;
                    return string.Format(Fr,
                        "Jupiter de {0:0}″ : {1:0} px à F/D {2:0.#} ({3:0.###}″ par pixel). Dérive de {4:0.#}″/min ({5:0} px par minute) et erreur périodique de ± {6:0.#}″ (± {7:0} px) en {8:0} s : sans suivi, la planète sort de la zone en quelques minutes.",
                        s.PlanetArcsec, s.PlanetArcsec / arc, s.N, arc, s.DriftArcsecPerMin, s.DriftArcsecPerMin / arc, s.PeriodicArcsec, s.PeriodicArcsec / arc, s.PeriodicSeconds);
                }
                if (Math.Abs(s.W020) < DonutSimulator.WaveLimit) {
                    var c = s.TotalComaUm();
                    return string.Format(Fr,
                        "Près du foyer : W020 = {0:+0.00;-0.00;0} λ à {1:0} nm, figure calculée en optique ondulatoire (F/D {2:0.#}) ; coma vue par l'étoile {3:0.000} λ vers {4:0.#} h. {5}",
                        s.W020, s.LambdaUm * 1000, s.N, Math.Sqrt(c.X * c.X + c.Y * c.Y) / s.LambdaUm, SimulatorSettings.ClockOf(c.X, c.Y),
                        s.R0Mm > 0 ? string.Format(Fr, "Turbulence de {0:0.0}″ à cette longueur d'onde (r0 = {1:0} mm).", s.SeeingArcsec, s.R0AtLambdaMm) : "Sans turbulence.");
                }
                return string.Format(Fr,
                    "Défocalisation W020 = {0:0.0} λ à {1:0} nm ; décentrement attendu {2:0.00} % (ombre vers {3:0.#} h). {4}",
                    Math.Abs(s.W020), s.LambdaUm * 1000, s.ExpectedDecenter * 100, s.ExpectedShadowClock,
                    s.R0Mm > 0 ? string.Format(Fr, "Turbulence de {0:0.0}″ à cette longueur d'onde (r0 = {1:0} mm).", s.SeeingArcsec, s.R0AtLambdaMm)
                               : "Sans turbulence.");
            }
        }

        /// <summary>Direction opposée sur le cadran (en heures, de 0,5 à 12,5).</summary>
        private static double Opposite(double clock) {
            double h = (clock + 6) % 12;
            return h < 0.5 ? h + 12 : h;
        }

        private SimulatorSettings BuildSimSettings() {
            var s = simSettings.Clone();
            if (sensorWidth > 0 && sensorHeight > 0) { s.SensorWidth = sensorWidth; s.SensorHeight = sensorHeight; }
            if (pixelSizeUm > 0) s.PixelUm = pixelSizeUm;
            s.LambdaUm = WavelengthNm / 1000.0;
            s.Barlow = barlow;
            return s;
        }

        #endregion

        #region Mesure

        private readonly ConcurrentQueue<Frame> measureQueue = new ConcurrentQueue<Frame>();
        private volatile bool collecting;
        private bool measuring;

        public ICommand MeasureCommand { get; private set; }
        public ICommand BenchCommand { get; private set; }

        private double measureSeconds = 4;
        public string MeasureSecondsText {
            get => measureSeconds.ToString("0.#", Fr);
            set { if (TryParse(value, out double v)) measureSeconds = Clamp(v, 1, 30); RaisePropertyChanged(); }
        }

        private string collimFocalRatioText = "";
        /// <summary>F/D effectif (Barlow comprise) : convertit le diamètre du donut en défocalisation W020.</summary>
        public string CollimFocalRatioText {
            get {
                if (!string.IsNullOrWhiteSpace(collimFocalRatioText)) return collimFocalRatioText;
                double r = FocalRatio;
                return r > 0 ? (r * barlow).ToString("0.##", Fr) : "10";
            }
            set { collimFocalRatioText = TryParse(value, out double v) ? v.ToString("0.##", Fr) : ""; RaisePropertyChanged(); RaisePropertyChanged(nameof(FocusSamplingText)); RaisePropertyChanged(nameof(MaskSamplingText)); }
        }

        private string measureStatus = "Démarre l'aperçu (onglet Acquisition) sur une étoile défocalisée, ou active le simulateur, puis « Mesurer ».";
        public string MeasureStatus { get => measureStatus; private set => SetField(ref measureStatus, value); }

        private string measureResult = "";
        public string MeasureResult { get => measureResult; private set => SetField(ref measureResult, value); }

        private string measureDetails = "";
        public string MeasureDetails { get => measureDetails; private set => SetField(ref measureDetails, value); }

        private ImageSource stackImage;
        public ImageSource StackImage { get => stackImage; private set => SetField(ref stackImage, value); }

        // Superpositions dans le repère de l'image empilée (pixels)
        private double stackSize = 100, outerLeft, outerTop, outerDiam, innerLeft, innerTop, innerDiam, arrowX1, arrowY1, arrowX2, arrowY2;
        public double StackSizePx {
            get => stackSize;
            private set { if (SetField(ref stackSize, value)) RaisePropertyChanged(nameof(OverlayStroke)); }
        }
        /// <summary>Épaisseur des tracés, en pixels de l'image empilée (environ 1,5 pixel d'écran).</summary>
        public double OverlayStroke => Math.Max(0.4, stackSize / 150);
        public double OuterLeft { get => outerLeft; private set => SetField(ref outerLeft, value); }
        public double OuterTop { get => outerTop; private set => SetField(ref outerTop, value); }
        public double OuterDiam { get => outerDiam; private set => SetField(ref outerDiam, value); }
        public double InnerLeft { get => innerLeft; private set => SetField(ref innerLeft, value); }
        public double InnerTop { get => innerTop; private set => SetField(ref innerTop, value); }
        public double InnerDiam { get => innerDiam; private set => SetField(ref innerDiam, value); }
        public double ArrowX1 { get => arrowX1; private set => SetField(ref arrowX1, value); }
        public double ArrowY1 { get => arrowY1; private set => SetField(ref arrowY1, value); }
        public double ArrowX2 { get => arrowX2; private set => SetField(ref arrowX2, value); }
        public double ArrowY2 { get => arrowY2; private set => SetField(ref arrowY2, value); }

        private double lastObstruction;     // obstruction mesurée sur le dernier donut (pour la mesure au foyer)

        private bool hasMeasure;
        public bool HasMeasure { get => hasMeasure; private set => SetField(ref hasMeasure, value); }

        private void InitCollimation() {
            MeasureCommand = new PianetaCommand(async _ => await MeasureAsync(), _ => IsRunning && !measuring && !benchRunning && !actionRunning);
            BenchCommand = new PianetaCommand(async _ => await BenchAsync(), _ => !measuring && !benchRunning);
        }

        /// <summary>Appelé pour chaque image reçue (fil de capture) : mise en file pendant une mesure.</summary>
        private void CollectForMeasure(Frame frame) {
            // file courte : si l'analyse ne suit pas (caméra très rapide), les images en trop sont sautées
            if (collecting && measureQueue.Count < 8) measureQueue.Enqueue(frame);
        }

        private async Task MeasureAsync() => await AcquireMeasureAsync();

        /// <summary>
        /// Acquisition pendant la durée choisie, empilement et mesure ; le résultat est affiché et renvoyé (Measure null en cas d'échec),
        /// avec les réglages du simulateur s'il est la source des images.
        /// </summary>
        private async Task<(DonutMeasure Measure, SimulatorSettings Sim)> AcquireMeasureAsync() {
            if (!IsRunning || measuring) return (null, null);
            measuring = true;
            CommandManager.InvalidateRequerySuggested();
            var simRun = (engine as SimulatorEngine)?.Settings;
            var bayer = simRun != null ? BayerPattern.None : (BayerPattern)Volatile.Read(ref bayerCache);
            var collector = new DonutCollector(bayer);
            while (measureQueue.TryDequeue(out _)) { }
            try {
                MeasureStatus = string.Format(Fr, "Acquisition pendant {0:0.#} s…", measureSeconds);
                if (simRun != null) await Task.Delay(150);   // réglage du simulateur tout juste changé : laisser passer l'image en cours
                collecting = true;
                // les images sont traitées au fil de l'eau sur un autre fil, pour ne pas ralentir la capture
                var clock = Stopwatch.StartNew();
                int added = 0;
                var worker = Task.Run(async () => {
                    while (collecting || !measureQueue.IsEmpty) {
                        if (measureQueue.TryDequeue(out var f)) { if (collector.Add(f)) added++; }
                        else await Task.Delay(5).ConfigureAwait(false);
                    }
                });
                while (clock.Elapsed.TotalSeconds < measureSeconds && IsRunning) {
                    await Task.Delay(200);
                    MeasureStatus = string.Format(Fr, "Acquisition : {0:0.0} / {1:0.#} s · {2} images avec étoile", clock.Elapsed.TotalSeconds, measureSeconds, added);
                }
                collecting = false;
                await worker;
                MeasureStatus = "Empilement et mesure…";
                var m = await Task.Run(() => collector.Measure());
                var simNow = (engine as SimulatorEngine)?.Settings;
                if (simRun != null && simNow != simRun) {
                    MeasureStatus = "Réglages du simulateur changés pendant la mesure : recommencer la mesure.";
                    return (null, simRun);
                }
                ShowMeasure(m, collector, simRun);
                return (m != null && m.Valid ? m : null, simRun);
            } catch (Exception ex) {
                Logger.Error(ex);
                MeasureStatus = $"Mesure impossible : {ex.Message}";
                return (null, simRun);
            } finally {
                collecting = false;
                measuring = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>Paramètres de conversion : F/D effectif, λ (µm), taille des pixels de l'image (µm).</summary>
        private (double N, double Lambda, double Pixel) OpticsForMeasure(SimulatorSettings simRun) {
            if (simRun != null) return (simRun.N, simRun.LambdaUm, simRun.PixelUm);
            double n = TryParse(CollimFocalRatioText, out double v) ? v : 0;
            int bin = Math.Max(1, lastFrame?.Binning ?? 1);
            return (n, WavelengthNm / 1000.0, pixelSizeUm * bin);
        }

        private void ShowMeasure(DonutMeasure m, DonutCollector collector, SimulatorSettings simRun) {
            if (m == null || !m.Valid) {
                HasMeasure = false;
                MeasureStatus = $"Mesure impossible : {m?.Error ?? "aucun résultat"} ({collector.Count} images avec étoile sur {collector.Total}).";
                MeasureResult = "";
                MeasureDetails = "";
                return;
            }
            var (n, lam, pix) = OpticsForMeasure(simRun);
            double eps = m.Obstruction;
            lastObstruction = eps;
            if (CollimationMath.Coma(m, n, lam, pix, out double rcx, out double rcy, out double rw, out double rs)) donutRef = (true, rcx, rcy, rw, rs);
            double shadow = m.ShadowClock;
            double thick = Opposite(shadow);
            bool known = !double.IsNaN(m.Sigma);
            bool significant = !known || m.Decenter > 2 * m.Sigma;

            var res = new StringBuilder();
            res.AppendFormat(Fr, known ? "Décentrement {0:0.00} % ± {1:0.00} %" : "Décentrement {0:0.00} % (incertitude non calculée)", m.Decenter * 100, m.Sigma * 100);
            res.Append(significant
                ? string.Format(Fr, " · ombre décalée vers {0:0.#} h, côté épais vers {1:0.#} h", shadow, thick)
                : " · non significatif (moins de deux fois l'incertitude)");
            MeasureResult = res.ToString();

            var det = new StringBuilder();
            if (2 * m.OuterR < 36) det.AppendLine("Donut petit : défocalise davantage (50 à 250 px de diamètre) pour une mesure plus précise.");
            det.AppendFormat(Fr, "Donut de {0:0.0} px de diamètre, ombre de {1:0.0} px : obstruction mesurée {2:0.000}. {3} images retenues sur {4} (les plus nettes).",
                2 * m.OuterR, 2 * m.InnerR, eps, m.FramesUsed, m.FramesTotal);
            if (n > 0 && lam > 0 && pix > 0 && eps < 0.95) {
                double w020 = m.OuterR * pix / (4 * n * lam);
                double w131 = 2.0 / 3.0 * m.Decenter * w020 / (1 - eps * eps);
                double sw131 = 2.0 / 3.0 * m.Sigma * w020 / (1 - eps * eps);
                double rms = w131 / (3 * Math.Sqrt(8));
                double strehl = Math.Exp(-Math.Pow(2 * Math.PI * rms, 2));
                det.AppendLine();
                det.AppendFormat(Fr, "Défocalisation W020 = {0:0.0} λ (F/D {1:0.#}, {2:0} nm). Coma W131 = {3:0.000} ± {4:0.000} λ, soit {5:0.000} λ RMS : Strehl ≈ {6:0.00} (coma de collimation seule).",
                    w020, n, lam * 1000, w131, sw131, rms, strehl);
            } else {
                det.AppendLine();
                det.Append("Coma non calculée : indiquer le F/D effectif (Barlow comprise).");
            }
            if (simRun != null) {
                double expected = simRun.ExpectedDecenter;
                det.AppendLine();
                det.AppendFormat(Fr, "Simulateur : décentrement simulé {0:0.00} %, ombre vers {1:0.#} h ; écart de la mesure {2:+0.00;-0.00} %.",
                    expected * 100, simRun.ExpectedShadowClock, (m.Decenter - expected) * 100);
            }
            MeasureDetails = det.ToString();
            MeasureStatus = string.Format(Fr, "Mesure du {0:HH:mm:ss}.", DateTime.Now);

            // Image empilée et superpositions
            StackImage = ToBitmap(m.Stack, m.StackSize);
            StackSizePx = m.StackSize;
            // le pixel i de l'image empilée couvre [i ; i + 1] à l'écran : centre en i + 0,5
            OuterLeft = m.OuterX - m.OuterR + 0.5; OuterTop = m.OuterY - m.OuterR + 0.5; OuterDiam = 2 * m.OuterR;
            InnerLeft = m.InnerX - m.InnerR + 0.5; InnerTop = m.InnerY - m.InnerR + 0.5; InnerDiam = 2 * m.InnerR;
            // flèche : du centre du bord vers le centre de l'ombre, agrandie 5 fois
            ArrowX1 = m.OuterX + 0.5; ArrowY1 = m.OuterY + 0.5;
            ArrowX2 = m.OuterX + 0.5 + 5 * m.Vx; ArrowY2 = m.OuterY + 0.5 + 5 * m.Vy;
            HasMeasure = true;
            JournalDonut(m, simRun, n, lam, pix);   // jalon 10a
        }

        private static ImageSource ToBitmap(float[] st, int size) {
            if (st == null || size <= 0) return null;
            float max = 0;
            foreach (float v in st) if (v > max) max = v;
            var px = new byte[size * size];
            for (int i = 0; i < px.Length; i++) {
                double t = max > 0 ? st[i] / max : 0;
                px[i] = (byte)Math.Round(255 * Math.Pow(Math.Max(0, Math.Min(1, t)), 1 / 1.4));
            }
            var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size);
            bmp.Freeze();
            return bmp;
        }

        #endregion

        #region Banc d'essai

        private bool benchRunning;
        private string benchText = "";
        public string BenchText { get => benchText; private set => SetField(ref benchText, value); }

        /// <summary>
        /// Banc d'essai : 8 mesures complètes sur des vidéos simulées (120 images chacune) avec les réglages du simulateur,
        /// comparées à la valeur simulée. Donne le biais, l'erreur réelle et l'incertitude annoncée.
        /// </summary>
        private async Task BenchAsync() {
            if (benchRunning) return;
            benchRunning = true;
            CommandManager.InvalidateRequerySuggested();
            var settings = BuildSimSettings();
            if (settings.Scene == SimScene.TriBahtinov) {
                // masque tri-Bahtinov dans le simulateur : banc d'essai de la mesure au masque (jalon 9b)
                try {
                    await BenchMaskAsync(settings);
                } catch (Exception ex4) {
                    Logger.Error(ex4);
                    BenchText = $"Banc d'essai interrompu : {ex4.Message}";
                } finally {
                    benchRunning = false;
                    CommandManager.InvalidateRequerySuggested();
                }
                return;
            }
            if (Math.Abs(settings.W020) < DonutSimulator.WaveLimit) {
                // étoile au foyer dans le simulateur : banc d'essai de la mesure au foyer (jalon 8)
                try {
                    await BenchFocusAsync(settings);
                } catch (Exception ex3) {
                    Logger.Error(ex3);
                    BenchText = $"Banc d'essai interrompu : {ex3.Message}";
                } finally {
                    benchRunning = false;
                    CommandManager.InvalidateRequerySuggested();
                }
                return;
            }
            settings.SensorWidth = settings.SensorHeight = (int)(settings.DonutDiameterPx * 1.6) + 60;
            settings.StarX = settings.StarY = 0;   // étoile centrée
            double expected = settings.ExpectedDecenter;
            // vecteur attendu : l'ombre part à l'opposé de la coma ; en fraction du rayon
            var coma = settings.TotalComaUm();
            double cm = Math.Sqrt(coma.X * coma.X + coma.Y * coma.Y);
            double ex = cm > 0 ? -expected * coma.X / cm : 0, ey = cm > 0 ? -expected * coma.Y / cm : 0;
            const int runs = 8;
            var errs = new List<double>();
            var ds = new List<double>();
            var sigmas = new List<double>();
            try {
                for (int run = 0; run < runs; run++) {
                    BenchText = string.Format(Fr, "Banc d'essai : mesure {0} sur {1}…", run + 1, runs);
                    int seed = 1000 + run;
                    var m = await Task.Run(() => {
                        var sim = new DonutSimulator(settings, seed);
                        var col = new DonutCollector(BayerPattern.None);
                        int w = settings.SensorWidth;
                        for (int i = 0; i < 120; i++) {
                            var px = sim.Frame(0, 0, w, w, 30000);
                            col.Add(new Frame { Pixels = px, Width = w, Height = w, BitDepth = 16, Index = i });
                        }
                        return col.Measure();
                    });
                    if (m == null || !m.Valid) continue;
                    double mx = m.Vx / m.OuterR, my = m.Vy / m.OuterR;
                    errs.Add(Math.Sqrt((mx - ex) * (mx - ex) + (my - ey) * (my - ey)));
                    ds.Add(m.Decenter);
                    sigmas.Add(m.Sigma);
                }
                if (ds.Count == 0) { BenchText = "Banc d'essai : aucune mesure valide."; return; }
                // erreur par axe (comparable à l'incertitude annoncée, valable aussi sans coma)
                double rmsErr = Math.Sqrt(errs.Average(e => e * e) / 2);
                BenchText = string.Format(Fr,
                    "Banc d'essai ({0} mesures de 120 images simulées, donut {1:0} px, turbulence r0 = {2:0} mm) : décentrement simulé {3:0.00} %, mesuré {4:0.00} % en moyenne ; erreur réelle ± {5:0.00} % pour ± {6:0.00} % annoncés.",
                    ds.Count, settings.DonutDiameterPx, settings.R0Mm, expected * 100, ds.Average() * 100, rmsErr * 100, sigmas.Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Average() * 100);
            } catch (Exception ex2) {
                Logger.Error(ex2);
                BenchText = $"Banc d'essai interrompu : {ex2.Message}";
            } finally {
                benchRunning = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Banc d'essai au foyer (jalon 8) : 6 mesures de 200 images simulées en optique ondulatoire avec les réglages du
        /// simulateur (Barlow comprise), comparées à la coma simulée : biais, erreur réelle et incertitude annoncée.
        /// </summary>
        private async Task BenchFocusAsync(SimulatorSettings settings) {
            var optics = new FocusOptics(settings.N, settings.LambdaUm, settings.PixelUm, settings.Obstruction);
            if (optics.LamN < FocusCollector.MinLamN) {
                BenchText = string.Format(Fr, "Banc d'essai au foyer : λN/pixel = {0:0.0}, il faut 3 au moins (choisis une Barlow dans la liste).", optics.LamN);
                return;
            }
            settings.StarX = settings.StarY = 0;
            int w = Math.Max(128, 2 * (int)Math.Ceiling(12 * optics.LamN));
            settings.SensorWidth = settings.SensorHeight = w;
            var c = settings.TotalComaUm();
            double ex = c.X / settings.LambdaUm, ey = c.Y / settings.LambdaUm;
            const int runs = 6, frames = 200;
            var mx = new List<double>();
            var my = new List<double>();
            var errs = new List<double>();
            var sigmas = new List<double>();
            var strehls = new List<double>();
            for (int run = 0; run < runs; run++) {
                BenchText = string.Format(Fr, "Banc d'essai au foyer : mesure {0} sur {1}…", run + 1, runs);
                int seed = 2000 + run;
                var m = await Task.Run(() => {
                    var sim = new DonutSimulator(settings, seed);
                    var col = new FocusCollector(BayerPattern.None, optics);
                    for (int i = 0; i < frames; i++) {
                        var px = sim.Frame(0, 0, w, w, 30000);
                        col.Add(new Frame { Pixels = px, Width = w, Height = w, BitDepth = 16, Index = i });
                    }
                    return col.Measure();
                });
                if (m == null || !m.Valid) { BenchText = "Banc d'essai au foyer : " + (m?.Error ?? "mesure impossible"); continue; }
                mx.Add(m.W131X);
                my.Add(m.W131Y);
                errs.Add(Math.Sqrt((m.W131X - ex) * (m.W131X - ex) + (m.W131Y - ey) * (m.W131Y - ey)));
                if (!double.IsNaN(m.Sigma)) sigmas.Add(m.Sigma);
                strehls.Add(m.Strehl);
            }
            if (mx.Count == 0) return;
            double ax = mx.Average(), ay = my.Average();
            double rmsErr = Math.Sqrt(errs.Average(e => e * e) / 2);
            BenchText = string.Format(Fr,
                "Banc d'essai au foyer ({0} mesures de {1} images simulées, F/D {2:0.#}, λN/pixel {3:0.0}, r0 = {4:0} mm, W020 = {5:+0.00;-0.00;0} λ) : coma simulée {6:0.000} λ vers {7:0.#} h, mesurée {8:0.000} λ vers {9:0.#} h en moyenne (Strehl de l'empilement {10:0.00}) ; erreur réelle ± {11:0.000} λ pour ± {12:0.000} λ annoncés.",
                mx.Count, frames, settings.N, optics.LamN, settings.R0Mm, settings.W020,
                Math.Sqrt(ex * ex + ey * ey), SimulatorSettings.ClockOf(ex, ey), Math.Sqrt(ax * ax + ay * ay), SimulatorSettings.ClockOf(ax, ay),
                strehls.Average(), rmsErr, sigmas.DefaultIfEmpty(double.NaN).Average());
        }

        #endregion
    }
}
