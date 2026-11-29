using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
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
    /// Jalon 8 : contrôle au foyer. Avec une Barlow (λN/pixel ≥ 3) : préparation (centrage, courbe en V, mise au point fine par
    /// balayage de la netteté), mesure de la coma sur la dissymétrie du premier anneau de diffraction, « point de coma » en direct
    /// (à la manière de MetaGuide), collimation guidée au foyer, enregistrement SER de 10 s. Le simulateur calcule l'étoile en
    /// optique ondulatoire près du foyer.
    /// </summary>
    public sealed partial class PianetaViewModel {

        private GuideSource guideSource;           // mesures de la collimation guidée (donut, au foyer, au masque)
        private bool guideAtFocus => guideSource == GuideSource.Focus;
        private CancellationTokenSource liveCts;
        private bool liveRunning;
        private (bool Known, double X, double Y, double W131, double Sigma) donutRef;   // dernière coma mesurée sur donut (µm, λ)
        private readonly List<(double X, double Y)> comaTrail = new List<(double X, double Y)>();
        private const int LiveWindow = 200;        // images de la fenêtre glissante du point de coma en direct
        private const double ComaPlotScale = 220;  // pixels du schéma par λ de coma
        private const double ComaPlotCenter = 60;
        private bool focusStale = true;            // vis tournées depuis la dernière mise au point fine
        private DateTime lastFineFocusUtc = DateTime.MinValue;

        #region Propriétés affichées

        public ICommand PrepareFocusCommand { get; private set; }
        public ICommand FineFocusCommand { get; private set; }
        public ICommand FocusMeasureCommand { get; private set; }
        public ICommand FocusGuideCommand { get; private set; }
        public ICommand FocusLiveCommand { get; private set; }
        public ICommand SerShotCommand { get; private set; }
        public ICommand StopActionCommand { get; private set; }

        public string FocusGuideButtonText => guideRunning && guideAtFocus ? "Arrêter la collimation" : "Collimation au foyer";
        public string LiveButtonText => liveRunning ? "Arrêter le point de coma" : "Point de coma en direct";

        private string focusStatus = "Avec une Barlow : « Préparer le foyer » (centrage, courbe en V, mise au point fine), puis « Mesurer au foyer » ou le point de coma en direct.";
        public string FocusStatus { get => focusStatus; private set => SetField(ref focusStatus, value); }

        private string focusResult = "";
        public string FocusResult { get => focusResult; private set => SetField(ref focusResult, value); }

        private string focusDetails = "";
        public string FocusDetails { get => focusDetails; private set => SetField(ref focusDetails, value); }

        private string fineFocusText = "";
        public string FineFocusText { get => fineFocusText; private set => SetField(ref fineFocusText, value); }

        private PointCollection fineFocusPoints = new PointCollection();
        public PointCollection FineFocusPoints { get => fineFocusPoints; private set => SetField(ref fineFocusPoints, value); }
        private double fineFocusMarkX = -10;
        public double FineFocusMarkX { get => fineFocusMarkX; private set => SetField(ref fineFocusMarkX, value); }
        private bool hasFineFocus;
        public bool HasFineFocus { get => hasFineFocus; private set => SetField(ref hasFineFocus, value); }

        // Image empilée au foyer et superpositions (pixels de l'image empilée)
        private ImageSource focusStackImage;
        public ImageSource FocusStackImage { get => focusStackImage; private set => SetField(ref focusStackImage, value); }
        private double focusStackSize = 40, ring1Left, ring1Diam, ring2Left, ring2Diam, fArrowX1, fArrowY1, fArrowX2, fArrowY2;
        public double FocusStackSizePx { get => focusStackSize; private set { if (SetField(ref focusStackSize, value)) RaisePropertyChanged(nameof(FocusStroke)); } }
        public double FocusStroke => Math.Max(0.15, focusStackSize / 160);
        public double Ring1Left { get => ring1Left; private set => SetField(ref ring1Left, value); }
        public double Ring1Diam { get => ring1Diam; private set => SetField(ref ring1Diam, value); }
        public double Ring2Left { get => ring2Left; private set => SetField(ref ring2Left, value); }
        public double Ring2Diam { get => ring2Diam; private set => SetField(ref ring2Diam, value); }
        public double FocusArrowX1 { get => fArrowX1; private set => SetField(ref fArrowX1, value); }
        public double FocusArrowY1 { get => fArrowY1; private set => SetField(ref fArrowY1, value); }
        public double FocusArrowX2 { get => fArrowX2; private set => SetField(ref fArrowX2, value); }
        public double FocusArrowY2 { get => fArrowY2; private set => SetField(ref fArrowY2, value); }
        private bool hasFocusMeasure;
        public bool HasFocusMeasure { get => hasFocusMeasure; private set => SetField(ref hasFocusMeasure, value); }

        // Point de coma (schéma de 120 × 120, 220 px par λ)
        private double comaDotLeft = 55, comaDotTop = 55, comaErrLeft = 60, comaErrTop = 60, comaErrDiam;
        public double ComaDotLeft { get => comaDotLeft; private set => SetField(ref comaDotLeft, value); }
        public double ComaDotTop { get => comaDotTop; private set => SetField(ref comaDotTop, value); }
        public double ComaErrLeft { get => comaErrLeft; private set => SetField(ref comaErrLeft, value); }
        public double ComaErrTop { get => comaErrTop; private set => SetField(ref comaErrTop, value); }
        public double ComaErrDiam { get => comaErrDiam; private set => SetField(ref comaErrDiam, value); }
        private PointCollection comaTrailPoints = new PointCollection();
        public PointCollection ComaTrailPoints { get => comaTrailPoints; private set => SetField(ref comaTrailPoints, value); }
        public double ComaThresholdLeft => ComaPlotCenter - ComaPlotScale * PianetaSettings.FocusThreshold;
        public double ComaThresholdDiam => 2 * ComaPlotScale * PianetaSettings.FocusThreshold;

        public string FocusSecondsText {
            get => PianetaSettings.FocusMeasureSeconds.ToString("0.#", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.FocusMeasureSeconds = Clamp(v, 2, 60); RaisePropertyChanged(); }
        }

        public string FocusThresholdText {
            get => PianetaSettings.FocusThreshold.ToString("0.###", Fr);
            set {
                if (TryParse(value, out double v)) PianetaSettings.FocusThreshold = Clamp(v, 0.02, 0.5);
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(ComaThresholdLeft));
                RaisePropertyChanged(nameof(ComaThresholdDiam));
            }
        }

        public bool FocusCheck { get => PianetaSettings.FocusCheck; set { PianetaSettings.FocusCheck = value; RaisePropertyChanged(); } }

        /// <summary>Réglages du simulateur s'il est (ou sera) la source des images, sinon null.</summary>
        private SimulatorSettings SimForOptics => engine is SimulatorEngine se ? se.Settings : (useSimulator ? BuildSimSettings() : null);

        /// <summary>Échantillonnage de la figure de diffraction : λN/pixel ≥ 3 pour mesurer au foyer.</summary>
        public string FocusSamplingText {
            get {
                var o = FocusOpticsNow(SimForOptics);
                if (!o.Valid) return "Échantillonnage inconnu : F/D effectif (section Mesure du décentrement) ou taille des pixels manquants.";
                string barlowText = barlow > 1.001 ? "Barlow ×" + barlow.ToString("0.##", Fr) : "sans Barlow";
                if (o.LamN >= FocusCollector.MinLamN)
                    return string.Format(Fr, "F/D {0:0.#} ({1}), {2:0} nm, pixels de {3:0.##} µm : λN/pixel = {4:0.0}, mesure au foyer possible.",
                        o.N, barlowText, o.LambdaUm * 1000, o.PixelUm, o.LamN);
                double need = Math.Ceiling(FocusCollector.MinLamN / o.LamN * Math.Max(1, barlow) * 2) / 2;
                return string.Format(Fr, "F/D {0:0.#} ({1}), {2:0} nm, pixels de {3:0.##} µm : λN/pixel = {4:0.0}, trop peu (3 au moins) : Barlow ×{5:0.#} au moins, à choisir dans la liste.",
                    o.N, barlowText, o.LambdaUm * 1000, o.PixelUm, o.LamN, need);
            }
        }

        #endregion

        private void InitFocus() {
            simSettings.SetBarlow(barlow);
            PrepareFocusCommand = new PianetaCommand(async _ => await RunFocusActionAsync(ct => PrepareFocusAsync(ct)), _ => CanAct);
            FineFocusCommand = new PianetaCommand(async _ => await RunFocusActionAsync(ct => FineFocusAsync(ct)), _ => CanAct && vcurve.Valid);
            FocusMeasureCommand = new PianetaCommand(async _ => await AcquireFocusMeasureAsync(), _ => IsRunning && !measuring && !actionRunning && !benchRunning);
            FocusGuideCommand = new PianetaCommand(_ => ToggleFocusGuide(),
                _ => (guideRunning && guideAtFocus && !assistantRunning)
                     || (IsRunning && !guideRunning && (!measuring || liveRunning) && !assistantRunning && !actionRunning));
            FocusLiveCommand = new PianetaCommand(async _ => await ToggleLiveAsync(),
                _ => liveRunning || (IsRunning && !measuring && !actionRunning && !guideRunning && !assistantRunning));
            SerShotCommand = new PianetaCommand(_ => StartRecording(true, 10, "Collimation"), _ => IsRunning && !IsRecording && !SeriesRunning && autoCts == null);
            StopActionCommand = new PianetaCommand(_ => StopAll(), _ => actionRunning || assistantRunning || liveRunning || guideRunning);
            UpdateComaPlot(null);
        }

        /// <summary>Arrête l'action, l'assistant, le point de coma en direct ou la collimation guidée en cours.</summary>
        private void StopAll() {
            assistantCts?.Cancel();
            userContinue?.TrySetCanceled();
            liveCts?.Cancel();
            if (guideRunning) StopGuide("Arrêté.");
        }

        /// <summary>
        /// Barlow changée dans la liste : l'image grandit d'autant. Calibrations de la monture et des vis mises à l'échelle,
        /// courbe en V oubliée (foyer et pente changent), F/D effectif recalculé, simulateur adapté.
        /// </summary>
        private void OnBarlowChanged(double oldB, double newB) {
            if (!(oldB > 0) || !(newB > 0) || Math.Abs(oldB - newB) < 1e-9) return;
            double r = newB / oldB;
            if (mountCalibration != null && mountCalibration.Valid) {
                mountCalibration.Scale(r);
                PianetaSettings.MountCalibration = mountCalibration.Serialize();
                UpdateMountText();
            }
            if (calibration != null && calibration.Valid) {
                calibration.Scale(r);
                PianetaSettings.ScrewCalibration = calibration.Serialize();
                UpdateCalibrationText();
            }
            simSettings.SetBarlow(newB);
            vcurve.Reset();
            maskFocusSlope = double.NaN;      // la défocalisation par pas change avec le F/D
            UpdateVCurveText();
            HasFineFocus = false;
            FineFocusText = "";
            collimFocalRatioText = "";
            RaisePropertyChanged(nameof(CollimFocalRatioText));
            RaiseSimState();
            RaisePropertyChanged(nameof(FocusSamplingText));
            RaisePropertyChanged(nameof(MaskSamplingText));
            CommandManager.InvalidateRequerySuggested();
        }

        private FocusOptics FocusOpticsNow(SimulatorSettings sim) {
            var (n, lam, pix) = OpticsForMeasure(sim);
            double eps = sim != null ? sim.Obstruction : (lastObstruction >= 0.25 && lastObstruction <= 0.5 ? lastObstruction : 0.37);
            return new FocusOptics(n, lam, pix, eps);
        }

        /// <summary>Diamètre minimal des points de la courbe en V : 2 λ de défocalisation (16 λN/pixel), 15 px au moins.</summary>
        private void UpdateVCurveMinimum() {
            var o = FocusOpticsNow(SimForOptics);
            vcurve.MinDiameter = o.Valid ? Math.Max(15, 16 * o.LamN) : 15;
        }

        #region Actions

        /// <summary>Action du contrôle au foyer : suivi de l'étoile, consignes sur la vidéo, résultat dans la section Au foyer (ou status).</summary>
        private async Task RunFocusActionAsync(Func<CancellationToken, Task<string>> action, Action<string> status = null) {
            Action<string> setStatus = status ?? (t => FocusStatus = t);
            if (!CanAct) return;
            ActionRunning = true;
            assistantCts = new CancellationTokenSource();
            StartTracking();
            CommandManager.InvalidateRequerySuggested();
            try {
                string done = await action(assistantCts.Token);
                setStatus(done);
                ShowGuideMessage("Terminé", done);
                JournalFocusAction(TrimAdvice(done));   // jalon 10a
            } catch (OperationCanceledException) {
                setStatus("Arrêté.");
            } catch (Exception ex) {
                Logger.Error(ex);
                setStatus(ex.Message);
                ShowGuideMessage("Interrompu", ex.Message);
                JournalFocusAction("Interrompue : " + ex.Message);
            } finally {
                ActionRunning = false;
                StopTracking();
                hasTarget = false;
                OverlayVisible = false;
                userContinue = null;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Préparation du foyer avec la Barlow : étoile trouvée et centrée, courbe en V refaite (pente et foyer changent avec la
        /// Barlow) sur un donut de 3 λ de défocalisation, retour au foyer, mise au point fine, recentrage.
        /// </summary>
        private async Task<string> PrepareFocusAsync(CancellationToken ct) {
            var optics = FocusOpticsNow((engine as SimulatorEngine)?.Settings);
            if (optics.LamN < FocusCollector.MinLamN)
                throw new InvalidOperationException(FocusSamplingText);
            ShowGuideMessage("Préparation du foyer", "Recherche de l'étoile : ne touche à rien.");
            ResetSpots();
            if (await WaitStableAsync(1.0, 6, ct) == null)
                await WaitUserAsync("Étoile introuvable", "Mets la Barlow, fais une mise au point grossière (étoile ou petit donut visible en entier) et centre l'étoile.", ct);
            await CenterOrAskAsync(ct);

            var foc = Focuser;
            if (!PianetaSettings.AutoDefocus || foc == null || !foc.Available) {
                await WaitUserAsync("Mise au point", "Fais la mise au point la plus fine possible (étoile la plus piquée), sans toucher aux vis.", ct);
                await CenterOrAskAsync(ct);
                return "Foyer prêt (mise au point à la main). Lance « Mesurer au foyer » ou le point de coma en direct.";
            }
            UpdateVCurveMinimum();
            double d = Math.Max(80, 24 * optics.LamN);   // 3 λ de défocalisation : courbe en V linéaire
            await DefocusAsync(d, true, ct);
            await ReturnToFocusAsync(ct);
            await CenterOrAskAsync(ct);
            string fine = await FineFocusAsync(ct);
            await CenterOrAskAsync(ct);
            return "Foyer prêt. " + fine + " Lance « Mesurer au foyer », le point de coma en direct ou la collimation guidée au foyer.";
        }

        /// <summary>
        /// Mise au point fine : 7 positions sur ± 1 λ de défocalisation (pas tirés de la pente de la courbe en V), à chacune 2 s
        /// d'images et la netteté moyenne des 30 % les plus piquées (pic / flux) ; sommet d'une parabole sur ln(netteté).
        /// Si le maximum est au bord, nouveau balayage centré sur lui. Vérifié en Python : ± 0,02 à 0,04 λ.
        /// </summary>
        private async Task<string> FineFocusAsync(CancellationToken ct) {
            var foc = Focuser;
            if (foc == null || !foc.Available) throw new InvalidOperationException("Moteur de mise au point non connecté dans NINA : mise au point fine à faire à la main.");
            var sim = (engine as SimulatorEngine)?.Settings;
            var optics = FocusOpticsNow(sim);
            if (optics.LamN < FocusCollector.MinLamN) throw new InvalidOperationException(FocusSamplingText);
            if (!vcurve.Valid) throw new InvalidOperationException("Pente de la courbe en V inconnue : lance d'abord « Préparer le foyer ».");
            double spl = optics.StepsPerLambda(vcurve.Slope);
            int step = Math.Max(1, (int)Math.Round(spl / 3));
            int center = foc.Position;
            var bayer = sim != null ? BayerPattern.None : (BayerPattern)Volatile.Read(ref bayerCache);
            for (int pass = 0; pass < 3; pass++) {
                var pos = new List<double>();
                var val = new List<double>();
                HasFineFocus = true;
                FineFocusMarkX = -10;
                for (int k = -3; k <= 3; k++) {
                    int p = center + k * step;
                    ShowGuideMessage("Mise au point fine",
                        string.Format(Fr, "Position {0} sur 7 ({1:N0}, pas de {2} = 1/3 λ de défocalisation) : ne touche à rien.", k + 4, p, step));
                    await MoveFocuserToAsync(foc, p, ct);
                    await Task.Delay(400, ct);
                    var col = new FocusCollector(bayer, optics);
                    await CollectAsync(col.Add, 2.0, (t, n) => GuideInfo = string.Format(Fr, "{0:0.0} s · {1} images", t, n), ct);
                    double v = col.TopSharpness(0.3);
                    if (double.IsNaN(v)) throw new InvalidOperationException("Mise au point fine : " + (col.RejectReason.Length > 0 ? col.RejectReason : "étoile introuvable") + ".");
                    pos.Add(p);
                    val.Add(v);
                    ShowFineScan(pos, val, double.NaN, center - 3 * step, center + 3 * step);
                }
                double best = FocusMath.PeakOfScan(pos, val, out bool edge);
                if (edge && pass < 2) { center = (int)Math.Round(best); continue; }
                int target = (int)Math.Round(best);
                ShowFineScan(pos, val, best, center - 3 * step, center + 3 * step);
                await MoveFocuserToAsync(foc, target, ct);
                focusStale = false;
                lastFineFocusUtc = DateTime.UtcNow;
                FineFocusText = string.Format(Fr,
                    "Mise au point fine : foyer à {0:N0} ({1:0.#} pas par λ de défocalisation ; netteté de {2:0.000} au mieux).{3}",
                    target, spl, val.Max(), edge ? " Maximum au bord du balayage : à refaire si l'étoile n'est pas piquée." : "");
                return string.Format(Fr, "Foyer fin à {0:N0}.", target);
            }
            throw new InvalidOperationException("Mise au point fine impossible.");
        }

        private void ShowFineScan(List<double> pos, List<double> val, double best, double lo, double hi) {
            var pts = new PointCollection();
            double max = val.Count > 0 ? val.Max() : 1, span = Math.Max(1, hi - lo);
            for (int i = 0; i < pos.Count; i++)
                pts.Add(new Point(10 + 220 * (pos[i] - lo) / span, 46 - 42 * (max > 0 ? val[i] / max : 0)));
            pts.Freeze();
            FineFocusPoints = pts;
            if (!double.IsNaN(best)) FineFocusMarkX = 10 + 220 * (best - lo) / span;
        }

        /// <summary>
        /// Images de la vidéo passées à « add » pendant « seconds » secondes, sur un autre fil (la capture n'est pas ralentie) ;
        /// renvoie le nombre d'images retenues.
        /// </summary>
        private async Task<int> CollectAsync(Func<Frame, bool> add, double seconds, Action<double, int> progress, CancellationToken ct) {
            while (measureQueue.TryDequeue(out _)) { }
            var count = new int[1];
            collecting = true;
            var clock = Stopwatch.StartNew();
            var worker = Task.Run(async () => {
                while (collecting || !measureQueue.IsEmpty) {
                    if (measureQueue.TryDequeue(out var f)) { if (add(f)) count[0]++; }
                    else await Task.Delay(5).ConfigureAwait(false);
                }
            });
            try {
                while (clock.Elapsed.TotalSeconds < seconds && IsRunning) {
                    await Task.Delay(200, ct);
                    progress?.Invoke(clock.Elapsed.TotalSeconds, count[0]);
                }
            } finally {
                collecting = false;
                await worker;
            }
            return count[0];
        }

        #endregion

        #region Mesure au foyer

        /// <summary>Mesure au foyer pendant la durée choisie : toutes les images empilées ; résultat affiché et renvoyé (null si échec).</summary>
        private async Task<(FocusMeasure Measure, SimulatorSettings Sim)> AcquireFocusMeasureAsync() {
            if (!IsRunning || measuring) return (null, null);
            measuring = true;
            CommandManager.InvalidateRequerySuggested();
            var simRun = (engine as SimulatorEngine)?.Settings;
            var bayer = simRun != null ? BayerPattern.None : (BayerPattern)Volatile.Read(ref bayerCache);
            var optics = FocusOpticsNow(simRun);
            try {
                if (optics.LamN < FocusCollector.MinLamN) {
                    FocusStatus = "Mesure au foyer impossible : " + FocusSamplingText;
                    return (null, simRun);
                }
                var collector = new FocusCollector(bayer, optics);
                double secs = PianetaSettings.FocusMeasureSeconds;
                FocusStatus = string.Format(Fr, "Acquisition au foyer pendant {0:0.#} s…", secs);
                if (simRun != null) await Task.Delay(150);
                await CollectAsync(collector.Add, secs,
                    (t, n) => FocusStatus = string.Format(Fr, "Acquisition au foyer : {0:0.0} / {1:0.#} s · {2} images", t, secs, n), CancellationToken.None);
                FocusStatus = "Empilement et mesure…";
                var m = await Task.Run(() => collector.Measure());
                var simNow = (engine as SimulatorEngine)?.Settings;
                if (simRun != null && simNow != simRun) {
                    FocusStatus = "Réglages du simulateur changés pendant la mesure : recommencer la mesure.";
                    return (null, simRun);
                }
                ShowFocusMeasure(m, collector, simRun, optics, false);
                return (m.Valid ? m : null, simRun);
            } catch (Exception ex) {
                Logger.Error(ex);
                FocusStatus = $"Mesure au foyer impossible : {ex.Message}";
                return (null, simRun);
            } finally {
                collecting = false;
                measuring = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>Résultat d'une mesure au foyer (ou d'un point du direct) : texte, image empilée, point de coma.</summary>
        private void ShowFocusMeasure(FocusMeasure m, FocusCollector collector, SimulatorSettings sim, FocusOptics optics, bool live) {
            if (m == null || !m.Valid) {
                if (!live) {
                    HasFocusMeasure = false;
                    FocusResult = "";
                    FocusDetails = "";
                }
                FocusStatus = string.Format(Fr, "{0}Mesure impossible : {1} ({2} images retenues sur {3}).",
                    live ? "En direct : " : "", m?.Error ?? "aucun résultat", collector.Count, collector.Total);
                return;
            }
            double sig = double.IsNaN(m.Sigma) ? 0 : m.Sigma;
            bool significant = double.IsNaN(m.Sigma) || m.W131 > 2 * m.Sigma;
            FocusResult = string.Format(Fr, "{0}Coma au foyer {1:0.000} ± {2:0.000} λ{3}",
                live ? "● En direct : " : "", m.W131, sig,
                significant ? string.Format(Fr, ", aigrette vers {0:0.#} h", m.Clock) : " (non significative)");

            var det = new StringBuilder();
            double rms = m.W131 / (3 * Math.Sqrt(8));
            det.AppendFormat(Fr,
                "{0} images empilées sur {1}{2} ; λN/pixel = {3:0.0} ; Strehl de l'empilement {4:0.00} (turbulence comprise) ; dissymétrie du premier anneau {5:0.000}. Coma seule : {6:0.000} λ RMS, Strehl ≈ {7:0.000}.",
                m.FramesUsed, m.FramesTotal, m.Saturated > 0 ? string.Format(Fr, " ({0} saturées écartées)", m.Saturated) : "",
                m.LamN, m.Strehl, Math.Sqrt(m.AsymX * m.AsymX + m.AsymY * m.AsymY), rms, Math.Exp(-Math.Pow(2 * Math.PI * rms, 2)));
            if (m.Strehl < 0.4) det.Append(" Strehl assez bas : vérifie la mise au point fine (au-delà de 0,15 λ de défocalisation, la coma est sous-estimée).");
            double lam = optics.LambdaUm;
            if (donutRef.Known && lam > 0) {
                double dx = m.W131X - donutRef.X / lam, dy = m.W131Y - donutRef.Y / lam;
                double diff = Math.Sqrt(dx * dx + dy * dy);
                double comb = Math.Sqrt(sig * sig + (double.IsNaN(donutRef.Sigma) ? 0 : donutRef.Sigma * donutRef.Sigma));
                det.AppendLine();
                det.AppendFormat(Fr, "Dernière mesure sur donut : {0:0.000} ± {1:0.000} λ vers {2:0.#} h ; écart {3:0.000} λ : {4}.",
                    donutRef.W131, double.IsNaN(donutRef.Sigma) ? 0 : donutRef.Sigma, SimulatorSettings.ClockOf(donutRef.X, donutRef.Y), diff,
                    diff <= Math.Max(3 * comb, 0.05) ? "cohérent" : "écart notable (étoile déplacée ou recentrée depuis, turbulence, tube pas en température ?)");
            }
            if (sim != null) {
                var c = sim.TotalComaUm();
                double ex = c.X / sim.LambdaUm, ey = c.Y / sim.LambdaUm;
                det.AppendLine();
                det.AppendFormat(Fr, "Simulateur : coma vue par l'étoile {0:0.000} λ vers {1:0.#} h ; écart de la mesure {2:0.000} λ ; défocalisation W020 = {3:+0.00;-0.00;0} λ.",
                    Math.Sqrt(ex * ex + ey * ey), SimulatorSettings.ClockOf(ex, ey), Math.Sqrt(Math.Pow(m.W131X - ex, 2) + Math.Pow(m.W131Y - ey, 2)), sim.W020);
            }
            FocusDetails = det.ToString();
            if (!live) FocusStatus = string.Format(Fr, "Mesure au foyer du {0:HH:mm:ss}.", DateTime.Now);

            // image empilée (étirement logarithmique : les anneaux ressortent), anneau analysé, flèche de la coma
            FocusStackImage = ToLogBitmap(m.Stack, m.StackSize);
            FocusStackSizePx = m.StackSize;
            double c0 = m.StackSize / 2.0;     // centre du pixel central
            Ring1Left = c0 - m.R1; Ring1Diam = 2 * m.R1;
            Ring2Left = c0 - m.R2; Ring2Diam = 2 * m.R2;
            double len = Math.Min(m.StackSize / 2.0 - 1, 10 * m.LamN * m.W131);
            double ux = m.W131 > 0 ? m.W131X / m.W131 : 0, uy = m.W131 > 0 ? m.W131Y / m.W131 : 0;
            FocusArrowX1 = c0; FocusArrowY1 = c0;
            FocusArrowX2 = c0 + ux * len; FocusArrowY2 = c0 + uy * len;
            HasFocusMeasure = true;
            UpdateComaPlot(m);
            if (!live) JournalFocus(m, sim, optics);   // jalon 10a : le point de coma en direct n'est pas noté
        }

        /// <summary>Point de coma : position = vecteur de coma (220 px par λ, borné au schéma), cercle d'incertitude, traînée.</summary>
        private void UpdateComaPlot(FocusMeasure m) {
            if (m == null) {
                ComaDotLeft = ComaPlotCenter - 5; ComaDotTop = ComaPlotCenter - 5;
                ComaErrDiam = 0;
                return;
            }
            double x = m.W131X * ComaPlotScale, y = m.W131Y * ComaPlotScale, r = Math.Sqrt(x * x + y * y);
            if (r > 56) { x *= 56 / r; y *= 56 / r; }
            double cx = ComaPlotCenter + x, cy = ComaPlotCenter + y;
            ComaDotLeft = cx - 5; ComaDotTop = cy - 5;
            double er = double.IsNaN(m.Sigma) ? 0 : Math.Min(56, 2 * m.Sigma * ComaPlotScale);   // 2 σ
            ComaErrLeft = cx - er; ComaErrTop = cy - er; ComaErrDiam = 2 * er;
            comaTrail.Add((cx, cy));
            while (comaTrail.Count > 20) comaTrail.RemoveAt(0);
            var pts = new PointCollection(comaTrail.Select(p => new Point(p.X, p.Y)));
            pts.Freeze();
            ComaTrailPoints = pts;
        }

        private static ImageSource ToLogBitmap(float[] st, int size) {
            if (st == null || size <= 0) return null;
            float max = 0;
            foreach (float v in st) if (v > max) max = v;
            var px = new byte[size * size];
            for (int i = 0; i < px.Length; i++) {
                double t = max > 0 ? Math.Max(0, st[i]) / max : 0;
                px[i] = (byte)Math.Round(255 * Math.Min(1, Math.Log10(1 + 1000 * t) / 3));
            }
            var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size);
            bmp.Freeze();
            return bmp;
        }

        /// <summary>
        /// Point de coma en direct (à la manière de MetaGuide) : fenêtre glissante des 200 dernières images, mesure chaque seconde.
        /// Tourner une vis déplace le point ; le but est de l'amener au centre (puis recentrer l'étoile).
        /// </summary>
        private async Task ToggleLiveAsync() {
            if (liveRunning) { liveCts?.Cancel(); return; }
            if (!IsRunning || measuring) return;
            var sim = (engine as SimulatorEngine)?.Settings;
            var optics = FocusOpticsNow(sim);
            if (optics.LamN < FocusCollector.MinLamN) { FocusStatus = "Point de coma impossible : " + FocusSamplingText; return; }
            var bayer = sim != null ? BayerPattern.None : (BayerPattern)Volatile.Read(ref bayerCache);
            liveRunning = true;
            measuring = true;
            liveCts = new CancellationTokenSource();
            var ct = liveCts.Token;
            RaisePropertyChanged(nameof(LiveButtonText));
            CommandManager.InvalidateRequerySuggested();
            comaTrail.Clear();
            FocusStatus = "Point de coma en direct : mesure sur les 200 dernières images, chaque seconde.";
            while (measureQueue.TryDequeue(out _)) { }
            collecting = true;
            try {
                await Task.Run(async () => {
                    var col = new FocusCollector(bayer, optics, LiveWindow);
                    var clock = Stopwatch.StartNew();
                    double next = 1.0;
                    while (!ct.IsCancellationRequested && IsRunning) {
                        if (measureQueue.TryDequeue(out var f)) col.Add(f);
                        else await Task.Delay(5).ConfigureAwait(false);
                        if (clock.Elapsed.TotalSeconds >= next) {
                            next = clock.Elapsed.TotalSeconds + 1.0;
                            var m = col.Count >= 30 ? col.Measure() : null;
                            var simNow = (engine as SimulatorEngine)?.Settings;
                            RunOnUi(() => {
                                if (m != null) ShowFocusMeasure(m, col, simNow, optics, true);
                                else FocusStatus = string.Format(Fr, "Point de coma en direct : {0} images retenues{1}…", col.Count,
                                    col.RejectReason.Length > 0 ? " (" + col.RejectReason + ")" : "");
                            });
                        }
                    }
                });
            } catch (Exception ex) {
                Logger.Error(ex);
                FocusStatus = "Point de coma en direct interrompu : " + ex.Message;
            } finally {
                collecting = false;
                measuring = false;
                liveRunning = false;
                RaisePropertyChanged(nameof(LiveButtonText));
                if (FocusStatus.StartsWith("Point de coma en direct :", StringComparison.Ordinal)) FocusStatus = "Point de coma en direct arrêté.";
                CommandManager.InvalidateRequerySuggested();
            }
        }

        #endregion

        #region Collimation guidée au foyer et assistant

        private void ToggleFocusGuide() {
            if (guideRunning) { if (guideAtFocus) StopGuide("Collimation au foyer arrêtée."); return; }
            var optics = FocusOpticsNow((engine as SimulatorEngine)?.Settings);
            if (optics.LamN < FocusCollector.MinLamN) { GuideDetail = "Collimation au foyer impossible : " + FocusSamplingText; return; }
            var foc = Focuser;
            if (PianetaSettings.AutoDefocus && foc != null && foc.Available && !vcurve.Valid) {
                // sans courbe en V, pas de mise au point fine avant chaque mesure : le foyer dériverait à chaque serrage de vis
                GuideTitle = "Prépare d'abord le foyer";
                GuideDetail = "Courbe en V inconnue (Barlow changée ou NINA relancé) : lance « Préparer le foyer », puis la collimation au foyer.";
                FocusStatus = GuideDetail;
                return;
            }
            ToggleGuide(GuideSource.Focus);
        }

        /// <summary>
        /// Collimation guidée au foyer (0.8.1) : serrer une vis avance le secondaire et déplace le foyer (environ 0,25 λ de
        /// défocalisation pour 1/16 de tour), et au-delà de 0,15 λ la coma est sous-estimée. Avant chaque mesure, si une vis a
        /// tourné ou si la dernière mise au point fine date de plus de 5 min, nouvelle mise au point fine par le moteur.
        /// Faux si la collimation a été arrêtée ou si la mise au point a échoué (collimation arrêtée avec le message).
        /// </summary>
        private async Task<bool> RefocusForGuideAsync() {
            bool old = DateTime.UtcNow - lastFineFocusUtc > TimeSpan.FromMinutes(5);
            if (!focusStale && !old) return true;
            var foc = Focuser;
            if (!PianetaSettings.AutoDefocus || foc == null || !foc.Available || !vcurve.Valid) {
                GuideInfo = "Mise au point fine non refaite (moteur non connecté ou courbe en V inconnue) : vérifie que l'étoile est bien piquée.";
                return true;
            }
            try {
                string fine = await FineFocusAsync(guideCts?.Token ?? CancellationToken.None);
                if (guideState != GuideState.Measure) return false;
                GuideTitle = "Mesure en cours…";
                GuideDetail = string.Format(Fr, "Itération {0} (au foyer) : ne touche à rien pendant {1:0.#} s.", iteration, PianetaSettings.FocusMeasureSeconds);
                GuideInfo = fine;
                return true;
            } catch (OperationCanceledException) {
                return false;
            } catch (Exception ex) {
                Logger.Error(ex);
                if (guideRunning) StopGuide("Mise au point fine impossible : " + ex.Message);
                return false;
            }
        }

        /// <summary>Coma mesurée pour la collimation guidée : sur donut (jalon 6) ou au foyer (jalon 8), en µm et en λ.</summary>
        private async Task<(bool Ok, double X, double Y, double W131, double Sigma, SimulatorSettings Sim, string Error)> AcquireComaAsync() {
            if (guideSource == GuideSource.Mask) return await AcquireMaskComaAsync();
            if (guideAtFocus) {
                var (fm, sim) = await AcquireFocusMeasureAsync();
                if (fm == null) return (false, 0, 0, 0, 0, sim, "Mesure au foyer impossible (" + FocusStatus + "). Vérifie l'étoile et la mise au point, puis relance.");
                double lam = FocusOpticsNow(sim).LambdaUm;
                return (true, fm.W131X * lam, fm.W131Y * lam, fm.W131, fm.Sigma, sim, "");
            }
            var (m, s2) = await AcquireMeasureAsync();
            if (m == null) return (false, 0, 0, 0, 0, s2, "Mesure impossible (" + MeasureStatus + "). Vérifie l'étoile et relance.");
            var (n, lam2, pix) = OpticsForMeasure(s2);
            if (!CollimationMath.Coma(m, n, lam2, pix, out double cx, out double cy, out double w, out double sw))
                return (false, 0, 0, 0, 0, s2, "Coma non calculable : indique le F/D effectif (Barlow comprise).");
            donutRef = (true, cx, cy, w, sw);
            return (true, cx, cy, w, sw, s2, "");
        }

        /// <summary>
        /// Dernière étape de l'assistant : Barlow, préparation du foyer, mesure au foyer comparée à celle du donut fin ; collimation
        /// guidée au foyer si la coma dépasse le seuil.
        /// </summary>
        private async Task<string> FocusCheckAsync(CancellationToken ct) {
            if (FocusOpticsNow((engine as SimulatorEngine)?.Settings).LamN < FocusCollector.MinLamN)
                await WaitUserAsync("Mets la Barlow", "Choisis-la dans la liste « Barlow » (section Au foyer), insère-la et fais une mise au point grossière.", ct);
            if (FocusOpticsNow((engine as SimulatorEngine)?.Settings).LamN < FocusCollector.MinLamN)
                return "Barlow absente de la liste : contrôle au foyer non fait";
            var refBefore = donutRef;
            await PrepareFocusAsync(ct);
            ShowGuideMessage("Mesure au foyer", "Ne touche à rien.");
            journalContext = "Contrôle au foyer";
            FocusMeasure fm;
            try { (fm, _) = await AcquireFocusMeasureAsync(); } finally { journalContext = null; }
            ct.ThrowIfCancellationRequested();
            if (fm == null) return "mesure au foyer impossible (" + FocusStatus + ")";
            double sig = double.IsNaN(fm.Sigma) ? 0 : fm.Sigma;
            string text = string.Format(Fr, "coma au foyer {0:0.000} ± {1:0.000} λ ({2})", fm.W131, sig,
                refBefore.Known ? string.Format(Fr, "donut fin {0:0.000} λ", refBefore.W131) : "pas de mesure sur donut");
            if (fm.W131 - sig > PianetaSettings.FocusThreshold) {
                bool ok = await RunGuidedLoopAsync(PianetaSettings.FocusThreshold, ct, true);
                ct.ThrowIfCancellationRequested();
                text += ok ? string.Format(Fr, " ; collimation au foyer : {0:0.000} ± {1:0.000} λ", lastW131, double.IsNaN(lastSigma) ? 0 : lastSigma)
                           : " ; collimation au foyer interrompue";
            }
            return text;
        }

        #endregion
    }
}
