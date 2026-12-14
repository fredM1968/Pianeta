using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>Repère d'une vis sur le schéma du tube (vue de face).</summary>
    public sealed class ScrewMark {
        public string Name { get; set; }
        public double Left { get; set; }
        public double Top { get; set; }
        public Brush Fill { get; set; }
    }

    /// <summary>
    /// Jalon 6 : collimation guidée. Mesure, puis vis à tourner et cible sur l'image ; l'étoile suivie en direct doit atteindre
    /// la cible ; recentrage ; nouvelle mesure ; jusqu'au seuil. Calibration des vis, apprentissage de l'effet d'un déplacement,
    /// bip, voix, mode nuit. Le simulateur a des vis et une monture simulées pour tout essayer sans ciel.
    /// </summary>
    public sealed partial class PianetaViewModel {

        private enum GuideState { Off, CalibRef, CalibScrew, Measure, Adjust, Recenter, Done }

        /// <summary>Mesures de la collimation guidée : donut (jalon 6), au foyer avec une Barlow (jalon 8), au masque tri-Bahtinov (jalon 9b).</summary>
        private enum GuideSource { Donut, Focus, Mask }

        private GuideState guideState = GuideState.Off;
        private DispatcherTimer guideTimer;
        private volatile bool guideActive;                       // lu par le fil de rendu : repérer l'étoile à chaque image affichée
        private readonly ConcurrentQueue<StarSpot> spotQueue = new ConcurrentQueue<StarSpot>();
        private readonly List<StarSpot> spots = new List<StarSpot>();
        private int lostCount;
        private long lastSpotTicks, spotResetTicks;
        private const string LostText = "Étoile introuvable : elle doit rester visible en entier (zone, pose, nuage ?).";
        private readonly GuideSound sound = new GuideSound();
        private readonly GuideVoice voice = new GuideVoice();
        private readonly Random simRng = new Random();

        private ScrewCalibration calibration;
        private ScrewCalibration calibrating;
        private int calibIndex;
        private bool calibMoved;
        private (double X, double Y) refPos, stepStart, adjustStart, target;
        private double targetTol, stepLength;
        private bool hasTarget, recenterThenMeasure;
        private long reachedSince, stableSince;
        private GuidePlan plan;
        private int stepIndex;
        private bool hasBefore;
        private double beforeX, beforeY, moveX, moveY;
        private int iteration;

        #region Propriétés affichées

        public ICommand GuideCommand { get; private set; }
        public ICommand CalibrateCommand { get; private set; }
        public ICommand SkipCommand { get; private set; }
        public ICommand SimRecenterCommand { get; private set; }
        public ICommand SimMisalignCommand { get; private set; }
        public ICommand SimScrewsZeroCommand { get; private set; }

        private bool guideRunning;
        public bool GuideRunning {
            get => guideRunning;
            private set {
                if (SetField(ref guideRunning, value)) { RaisePropertyChanged(nameof(GuideButtonText)); RaisePropertyChanged(nameof(FocusGuideButtonText)); RaisePropertyChanged(nameof(MaskGuideButtonText)); }
                // 1.0.1 : « Étape suivante » est dans la rubrique Collimation guidée : on l'ouvre
                if (value) Folds.Open("ColGuide");
            }
        }
        public string GuideButtonText => guideRunning ? "Arrêter la collimation guidée" : "Démarrer la collimation guidée";

        private string guideTitle = "";
        public string GuideTitle { get => guideTitle; private set => SetField(ref guideTitle, value); }

        private string guideDetail = "Démarre l'aperçu sur une étoile défocalisée (donut de 50 à 250 px), calibre les vis une fois, puis « Démarrer ».";
        public string GuideDetail { get => guideDetail; private set => SetField(ref guideDetail, value); }

        private string guideInfo = "";
        public string GuideInfo { get => guideInfo; private set => SetField(ref guideInfo, value); }

        // Superpositions sur la vidéo, en pixels de l'image affichée
        private double overlayW = 100, overlayH = 100, targetLeft, targetTop, targetDiam, starLeft, starTop, starDiam = 8,
            lineX1, lineY1, lineX2, lineY2;
        private bool overlayVisible;
        public double OverlayW { get => overlayW; private set { if (SetField(ref overlayW, value)) RaisePropertyChanged(nameof(OverlayStrokeVideo)); } }
        public double OverlayH { get => overlayH; private set => SetField(ref overlayH, value); }
        public double TargetLeft { get => targetLeft; private set => SetField(ref targetLeft, value); }
        public double TargetTop { get => targetTop; private set => SetField(ref targetTop, value); }
        public double TargetDiam { get => targetDiam; private set => SetField(ref targetDiam, value); }
        public double StarLeft { get => starLeft; private set => SetField(ref starLeft, value); }
        public double StarTop { get => starTop; private set => SetField(ref starTop, value); }
        public double StarDiam { get => starDiam; private set => SetField(ref starDiam, value); }
        public double LineX1 { get => lineX1; private set => SetField(ref lineX1, value); }
        public double LineY1 { get => lineY1; private set => SetField(ref lineY1, value); }
        public double LineX2 { get => lineX2; private set => SetField(ref lineX2, value); }
        public double LineY2 { get => lineY2; private set => SetField(ref lineY2, value); }
        public bool OverlayVisible { get => overlayVisible; private set => SetField(ref overlayVisible, value); }
        /// <summary>Épaisseur des tracés sur la vidéo (environ 2 pixels d'écran).</summary>
        public double OverlayStrokeVideo => Math.Max(1, overlayW / 500);

        private bool nightMode = PianetaSettings.NightMode;
        public bool NightMode {
            get => nightMode;
            set {
                if (!SetField(ref nightMode, value)) return;
                PianetaSettings.NightMode = value;
                RaisePropertyChanged(nameof(GuideBrush));
                RaisePropertyChanged(nameof(GuidePanelBrush));
                RaisePropertyChanged(nameof(TargetBrush));
                UpdateScrewMarks(-1);
            }
        }
        public Brush GuideBrush => nightMode ? NightRed : DayText;
        public Brush GuidePanelBrush => nightMode ? Brushes.Black : DayPanel;
        public Brush TargetBrush => nightMode ? NightRed : DayTarget;
        private static readonly Brush NightRed = Frozen(Color.FromRgb(0xFF, 0x30, 0x20));
        private static readonly Brush DayText = Frozen(Color.FromRgb(0xFF, 0xC8, 0x57));
        private static readonly Brush DayPanel = Frozen(Color.FromRgb(0x1E, 0x26, 0x29));
        private static readonly Brush DayTarget = Frozen(Color.FromRgb(0x00, 0xE6, 0x76));
        private static readonly Brush ScrewIdle = Frozen(Color.FromRgb(0x5A, 0x6A, 0x70));
        private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        private bool guideSoundOn = PianetaSettings.GuideSound;
        public bool GuideSoundOn {
            get => guideSoundOn;
            set { if (SetField(ref guideSoundOn, value)) { PianetaSettings.GuideSound = value; sound.Enabled = value; } }
        }

        private bool guideVoiceOn = PianetaSettings.GuideVoice;
        public bool GuideVoiceOn {
            get => guideVoiceOn;
            set { if (SetField(ref guideVoiceOn, value)) { PianetaSettings.GuideVoice = value; voice.Enabled = value; } }
        }

        public string ThresholdText {
            get => PianetaSettings.CollimThreshold.ToString("0.###", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.CollimThreshold = Clamp(v, 0.02, 1); RaisePropertyChanged(); }
        }

        public string AggressivenessText {
            get => PianetaSettings.CollimAggressiveness.ToString("0", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.CollimAggressiveness = Clamp(v, 20, 120); RaisePropertyChanged(); }
        }

        public string GainText {
            get => CollimGainSetting.ToString(CollimGainSetting < 0.001 ? "0.######" : "0.####", Fr);
            // 1.14.0 : borne basse abaissée (Newton à F/5 : environ 0,0006 µm/″)
            set { if (TryParse(value, out double v)) CollimGainSetting = Clamp(v, 0.00005, 0.05); RaisePropertyChanged(); RaisePropertyChanged(nameof(TubeInfoText)); }
        }

        private double[] screwClock = { 12, 4, 8 };
        public string ScrewPositionsText {
            get => string.Join(" ; ", screwClock.Select(v => v.ToString("0.#", Fr)));
            set {
                var parts = (value ?? "").Split(new[] { ';', '/', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var vals = new List<double>();
                foreach (var p in parts) if (TryParseAny(p, out double v)) vals.Add(((v % 12) + 12) % 12);
                if (vals.Count == 3) {
                    screwClock = vals.Select(v => v < 0.5 ? v + 12 : v).ToArray();
                    ScrewPositionsSetting = string.Join(";", screwClock.Select(v => v.ToString(CultureInfo.InvariantCulture)));
                    UpdateScrewMarks(-1);
                }
                RaisePropertyChanged();
            }
        }

        public ObservableCollection<ScrewMark> ScrewMarks { get; } = new ObservableCollection<ScrewMark>();

        private string calibrationText = "";
        public string CalibrationText { get => calibrationText; private set => SetField(ref calibrationText, value); }

        #endregion

        #region Simulateur : vis et monture

        public string SimScrewAText => ScrewTurnText(0);
        public string SimScrewBText => ScrewTurnText(1);
        public string SimScrewCText => ScrewTurnText(2);
        private string ScrewTurnText(int i) => string.Format(Fr, "{0:+0.000;-0.000;0} tour", simSettings.ScrewTurns[i]);

        public double SimScrewA { get => simSettings.ScrewTurns[0]; set => SimTurn(0, value); }
        public double SimScrewB { get => simSettings.ScrewTurns[1]; set => SimTurn(1, value); }
        public double SimScrewC { get => simSettings.ScrewTurns[2]; set => SimTurn(2, value); }

        /// <summary>Glissière d'une vis simulée : sa position absolue (tours) ; le changement tourne la vis d'autant.</summary>
        private void SimTurn(int i, double turns) {
            double delta = turns - simSettings.ScrewTurns[i];
            if (Math.Abs(delta) < 1e-6) return;
            simSettings.TurnScrew(i, delta, simRng);
            RaiseSimState();
        }

        private void RaiseSimState() {
            RaisePropertyChanged(nameof(SimScrewA)); RaisePropertyChanged(nameof(SimScrewB)); RaisePropertyChanged(nameof(SimScrewC));
            RaisePropertyChanged(nameof(SimScrewAText)); RaisePropertyChanged(nameof(SimScrewBText)); RaisePropertyChanged(nameof(SimScrewCText));
            RaisePropertyChanged(nameof(SimComaText)); RaisePropertyChanged(nameof(SimClockText)); RaisePropertyChanged(nameof(SimDiameterText));
            RaisePropertyChanged(nameof(SimFocuserText)); RaisePropertyChanged(nameof(SelectedSimSide));
            OnSimOpticsChanged();
        }

        /// <summary>Monture simulée : l'étoile revient au centre de l'image affichée (à 1 px près), les vis restent en place.</summary>
        private void SimRecenter() {
            var sim = (engine as SimulatorEngine)?.Settings ?? BuildSimSettings();
            double cx = sim.SensorWidth / 2.0, cy = sim.SensorHeight / 2.0;
            if (engine is SimulatorEngine) { var fc = FrameCenter(); cx = fc.X; cy = fc.Y; }
            var drift = (engine as SimulatorEngine)?.Drift ?? (0.0, 0.0);   // scène planète : dérive de la monture simulée
            simSettings.StarX = cx - sim.SensorWidth / 2.0 - drift.Item1 + 1.5 * (simRng.NextDouble() - 0.5);
            simSettings.StarY = cy - sim.SensorHeight / 2.0 - drift.Item2 + 1.5 * (simRng.NextDouble() - 0.5);
            RaiseSimState();
        }

        /// <summary>0.10.3 : les trois vis simulées reviennent à zéro (la coma redevient celle du champ « Coma W131 »).</summary>
        private void SimScrewsZero() {
            for (int i = 0; i < 3; i++)
                if (Math.Abs(simSettings.ScrewTurns[i]) > 1e-9) simSettings.TurnScrew(i, -simSettings.ScrewTurns[i], simRng);
            RaiseSimState();
        }

        private void SimMisalign() {
            simSettings.ComaW131 = 0.3 + 0.6 * simRng.NextDouble();
            simSettings.ComaClock = 0.5 + 12 * simRng.NextDouble();
            RaiseSimState();
        }

        #endregion

        private void InitGuide() {
            // 1.14.0 : calibration et positions des vis du tube choisi (SCT ou Newton), simulateur du même tube
            if (IsNewton) simSettings.ApplyTube(true);
            calibration = ScrewCalibration.Parse(ScrewCalibrationSetting);
            var parts = ScrewPositionsSetting.Split(';');
            if (parts.Length == 3 && parts.All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                screwClock = parts.Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            sound.Enabled = guideSoundOn;
            voice.Enabled = guideVoiceOn;
            GuideCommand = new PianetaCommand(_ => ToggleGuide(),
                _ => (guideRunning && !assistantRunning) || (IsRunning && !measuring && !benchRunning && !assistantRunning && !actionRunning));
            CalibrateCommand = new PianetaCommand(_ => StartCalibration(), _ => IsRunning && !guideRunning && !measuring && !assistantRunning && !actionRunning);
            SkipCommand = new PianetaCommand(_ => Skip(),
                _ => userContinue != null || (guideRunning && (guideState == GuideState.Adjust || guideState == GuideState.Recenter)));
            SimRecenterCommand = new PianetaCommand(_ => SimRecenter());
            SimMisalignCommand = new PianetaCommand(_ => SimMisalign());
            SimScrewsZeroCommand = new PianetaCommand(_ => SimScrewsZero());
            guideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            guideTimer.Tick += (s, e) => { try { GuideTick(); } catch (Exception ex) { Logger.Error(ex); } };
            UpdateScrewMarks(-1);
            UpdateCalibrationText();
        }

        /// <summary>Fil de rendu : repérage de l'étoile sur l'image affichée (au plus 30 fois par seconde).</summary>
        private void LocateForGuide(Frame frame) {
            if (!guideActive && !trackingStar) return;
            var sp = StarLocator.Locate(frame, Stopwatch.GetTimestamp());
            if (spotQueue.Count < 64) spotQueue.Enqueue(sp);
        }

        #region Déroulé

        /// <summary>Démarre ou arrête la collimation guidée ; source : mesures sur donut, au foyer (jalon 8) ou au masque (jalon 9b).</summary>
        private void ToggleGuide(GuideSource source = GuideSource.Donut) {
            if (guideRunning) { StopGuide("Collimation guidée arrêtée."); return; }
            if (!IsRunning) { GuideDetail = "Démarre d'abord l'aperçu."; return; }
            liveCts?.Cancel();   // le point de coma en direct s'arrête : la mesure attend la fin
            guideSource = source;
            BeginGuide();
            JournalGuideStart(source);   // jalon 10a
            iteration = 0;
            hasBefore = false;
            GuideInfo = "";
            RaisePropertyChanged(nameof(FocusGuideButtonText));
            RaisePropertyChanged(nameof(MaskGuideButtonText));
            Say(source == GuideSource.Focus ? "Collimation au foyer. Mesure." : source == GuideSource.Mask ? "Collimation au masque. Mesure." : "Collimation guidée. Mesure.");
            StartGuideMeasure();
        }

        private void StartCalibration() {
            if (!IsRunning) return;
            BeginGuide();
            calibrating = new ScrewCalibration();
            guideState = GuideState.CalibRef;
            stableSince = 0;
            GuideTitle = "Calibration : ne touche à rien";
            GuideDetail = "Repère de départ de l'étoile (donut ou étoile au point, visible en entier).";
            GuideInfo = "";
            Say("Calibration des vis. Ne touche à rien.");
        }

        private void BeginGuide() {
            guideActive = true;
            GuideRunning = true;
            BannerVisible = true;
            guideCts?.Dispose();
            guideCts = new System.Threading.CancellationTokenSource();
            spots.Clear();
            while (spotQueue.TryDequeue(out _)) { }
            lostCount = 0;
            spotResetTicks = Stopwatch.GetTimestamp();
            hasTarget = false;
            guideTimer.Start();
            CommandManager.InvalidateRequerySuggested();
        }

        private void StopGuide(string message) {
            JournalGuideEnd(lastW131, lastSigma, message);   // jalon 10a : collimation guidée arrêtée (rien si calibration)
            guideState = GuideState.Off;
            guideSource = GuideSource.Donut;
            RaisePropertyChanged(nameof(FocusGuideButtonText));
            RaisePropertyChanged(nameof(MaskGuideButtonText));
            guideActive = false;
            GuideRunning = false;
            autoCentering = false;
            try { guideCts?.Cancel(); } catch (ObjectDisposedException) { }
            if (!trackingStar) { guideTimer?.Stop(); BannerVisible = false; }
            guideCompletion?.TrySetResult(false);
            sound.Silence();
            hasTarget = false;
            OverlayVisible = false;
            GuideTitle = "";
            GuideDetail = message;
            UpdateScrewMarks(-1);
            CommandManager.InvalidateRequerySuggested();
        }

        private void Say(string text) => voice.Say(text);

        private void Skip() {
            if (userContinue != null) { userContinue.TrySetResult(true); return; }
            if (guideState == GuideState.Adjust) { reachedSince = 1; StepReached(true); }
            else if (guideState == GuideState.Recenter) RecenterDone();
        }

        /// <summary>Échelle du capteur (″ par pixel non binné) : focale du profil × Barlow, ou F/D × 203 mm.</summary>
        private double ArcsecPerSensorPx(SimulatorSettings sim) {
            if (sim != null) return 206.265 * sim.PixelUm / (sim.ApertureMm * sim.N);
            double focal = FocalLengthMm > 0 ? FocalLengthMm * barlow : (TryParse(CollimFocalRatioText, out double n) ? n * 203 : 0);
            return focal > 0 && pixelSizeUm > 0 ? 206.265 * pixelSizeUm / focal : 0;
        }

        /// <summary>Centre de l'image affichée (centre du réticule), dans le repère du capteur : là où l'étoile doit être recentrée.</summary>
        private (double X, double Y) FrameCenter() {
            var f = lastFrame;
            if (f != null) {
                int bin = Math.Max(1, f.Binning);
                return (f.SensorX + f.Width * bin / 2.0, f.SensorY + f.Height * bin / 2.0);
            }
            var sim = (engine as SimulatorEngine)?.Settings;
            if (sim != null) return (sim.SensorWidth / 2.0, sim.SensorHeight / 2.0);
            return (sensorWidth / 2.0, sensorHeight / 2.0);
        }

        // 0.10.3 : mesures répétées sans toucher aux vis quand la coma n'est pas significative, moyennées (µm, poids 1/σ²)
        private double repSumX, repSumY, repSumW;
        private int repCount;
        private const int MaxRepeats = 2;

        private async void StartGuideMeasure(bool repeat = false) {
            guideState = GuideState.Measure;
            hasTarget = false;
            sound.Silence();
            if (!repeat) {
                iteration++;
                repCount = 0;
                repSumX = repSumY = repSumW = 0;
            }
            GuideTitle = "Mesure en cours…";
            GuideDetail = string.Format(Fr, "Itération {0}{1} : ne touche à rien pendant {2:0.#} s.", iteration,
                guideSource == GuideSource.Focus ? " (au foyer)" : guideSource == GuideSource.Mask ? " (au masque)" : "",
                guideSource == GuideSource.Focus ? PianetaSettings.FocusMeasureSeconds : guideSource == GuideSource.Mask ? PianetaSettings.MaskSeconds : measureSeconds);
            UpdateScrewMarks(-1);
            // la mesure en cours (bouton « Mesurer ») se termine d'abord
            while (measuring && guideState == GuideState.Measure) await Task.Delay(200);
            if (guideState != GuideState.Measure) return;
            if (guideAtFocus && !await RefocusForGuideAsync()) return;
            var r = await AcquireComaAsync();
            if (guideState != GuideState.Measure) return;
            if (!r.Ok) {
                StopGuide(r.Error);
                return;
            }
            var sim = r.Sim;
            double cx = r.X, cy = r.Y, w131 = r.W131, sw131 = r.Sigma;
            // moyenne avec les mesures précédentes de la même itération (vis non touchées), pondérée par 1/σ²
            double lamUm = w131 > 1e-9 ? Math.Sqrt(cx * cx + cy * cy) / w131 : FocusOpticsNow(sim).LambdaUm;
            bool canAverage = !double.IsNaN(sw131) && sw131 > 0 && lamUm > 0;
            if (canAverage) {
                double s = sw131 * lamUm, wgt = 1 / (s * s);
                repSumX += wgt * cx; repSumY += wgt * cy; repSumW += wgt; repCount++;
                if (repCount > 1) {
                    cx = repSumX / repSumW; cy = repSumY / repSumW;
                    w131 = Math.Sqrt(cx * cx + cy * cy) / lamUm;
                    sw131 = 1 / Math.Sqrt(repSumW) / lamUm;
                }
            }
            string avg = repCount > 1 ? string.Format(Fr, ", moyenne de {0} mesures", repCount) : "";
            double scale = ArcsecPerSensorPx(sim);
            // Apprentissage : effet réel du déplacement précédent
            if (hasBefore) {
                double g0 = CollimGainSetting;
                double g = CollimationMath.UpdateGain(g0, scale, beforeX, beforeY, cx, cy, moveX, moveY, out double observed);
                if (!double.IsNaN(observed) && observed > 0) {
                    CollimGainSetting = g;
                    RaisePropertyChanged(nameof(GainText));
                    RaisePropertyChanged(nameof(TubeInfoText));
                    GuideInfo = string.Format(Fr, "Effet mesuré du déplacement : {0:0.######} µm de coma par seconde d'arc (retenu : {1:0.######}).", observed, g);
                } else if (!double.IsNaN(observed) &&
                           w131 > Math.Sqrt(beforeX * beforeX + beforeY * beforeY) / lamUm + 2 * (double.IsNaN(sw131) ? 0 : sw131)) {
                    // 1.14.0 : la coma a nettement augmenté après le déplacement demandé (vis ou sens de rotation inversé ?)
                    GuideInfo = "Attention : la coma n'a pas baissé dans le sens prévu. Vérifie que la bonne vis a été tournée, dans le bon sens ; refais la calibration des vis si cela se répète.";
                }
            }
            hasBefore = false;
            lastComaX = cx; lastComaY = cy; lastW131 = w131; lastSigma = sw131;
            JournalGuideMeasured(w131);
            double threshold = thresholdOverride ?? (guideSource == GuideSource.Focus ? PianetaSettings.FocusThreshold
                                                     : guideSource == GuideSource.Mask ? PianetaSettings.MaskThreshold : PianetaSettings.CollimThreshold);
            double upper = w131 + (double.IsNaN(sw131) ? 0 : sw131);
            // 0.10.3 : coma au-dessus du seuil mais sous deux fois son incertitude (non significative) : on ne règle pas les vis
            // sur du bruit, la mesure est refaite et moyennée (deux fois au plus). Au test du 22/11, sur un masque aux aigrettes
            // faibles (± 0,03 à 0,05 λ), la collimation a tourné les vis six fois de suite autour de 0,03 λ.
            bool significant = double.IsNaN(sw131) || w131 >= 2 * sw131;
            if (upper > threshold && !significant && canAverage && repCount <= MaxRepeats) {
                GuideInfo = string.Format(Fr, "Coma {0:0.000} ± {1:0.000} λ, non significative : pas de réglage des vis sur du bruit ; mesure refaite et moyennée ({2} sur {3} au plus).",
                    w131, sw131, repCount + 1, MaxRepeats + 1);
                StartGuideMeasure(true);
                return;
            }
            // 0.10.4 : toujours non significative après la moyenne de toutes les mesures permises : la coma est sous la précision
            // de la mesure, le seuil ne peut pas être vérifié ; régler les vis serait encore tourner sur du bruit. Au test du 22/11
            // (seuil 0,02 λ, ± 0,03 λ par mesure), la collimation ne finissait jamais.
            bool limit = upper > threshold && !significant && canAverage && repCount > MaxRepeats;
            if (upper <= threshold || limit) {
                var doneSource = guideSource;
                bool atFocus = doneSource == GuideSource.Focus;
                guideState = GuideState.Done;
                guideSource = GuideSource.Donut;
                guideActive = false;
                if (!trackingStar) { guideTimer.Stop(); BannerVisible = false; }
                GuideRunning = false;
                OverlayVisible = false;
                GuideTitle = (atFocus ? "Collimation au foyer terminée" : doneSource == GuideSource.Mask ? "Collimation au masque terminée" : "Collimation terminée")
                             + (limit ? " (limite de précision)" : "");
                GuideDetail = limit
                    ? string.Format(Fr,
                        "Coma {0:0.000} ± {1:0.000} λ ({2}) : non significative, sous la précision de la mesure (environ {3:0.000} λ). Le seuil de {4:0.###} λ ne peut pas être vérifié ainsi : pour aller plus loin, allonge la pose ou la durée de mesure.{5}",
                        w131, sw131, avg.Length > 2 ? avg.Substring(2) : "itération " + iteration, 2 * sw131, threshold, doneSource == GuideSource.Mask ? " Retire le masque." : "")
                    : atFocus
                    ? string.Format(Fr, "Coma au foyer {0:0.000} ± {1:0.000} λ, sous le seuil de {2:0.###} λ (itération {3}{4}).",
                        w131, double.IsNaN(sw131) ? 0 : sw131, threshold, iteration, avg)
                    : doneSource == GuideSource.Mask
                    ? string.Format(Fr, "Coma au masque {0:0.000} ± {1:0.000} λ, sous le seuil de {2:0.###} λ (itération {3}{4}). Retire le masque.",
                        w131, double.IsNaN(sw131) ? 0 : sw131, threshold, iteration, avg)
                    : string.Format(Fr,
                        "Coma {0:0.000} ± {1:0.000} λ, sous le seuil de {2:0.###} λ (itération {3}{4}). {5}",
                        w131, double.IsNaN(sw131) ? 0 : sw131, threshold, iteration, avg,
                        IsNewton ? "Étape suivante conseillée : donut plus petit (60 px), puis resserrer doucement les vis de blocage du primaire et refaire une mesure."
                                 : "Étape suivante conseillée : donut plus petit (60 px), ou contrôle au foyer avec une Barlow.");
                RaisePropertyChanged(nameof(FocusGuideButtonText));
                RaisePropertyChanged(nameof(MaskGuideButtonText));
                sound.Reached();
                JournalGuideEnd(w131, sw131, limit ? string.Format(Fr, "limite de précision (coma non significative, ± {0:0.000} λ)", sw131) : "seuil atteint");
                Say(limit ? "Collimation terminée, à la limite de précision." : guideCompletion != null ? "Seuil atteint." : "Collimation terminée.");
                CommandManager.InvalidateRequerySuggested();
                guideCompletion?.TrySetResult(true);
                return;
            }
            if (scale <= 0) {
                StopGuide("Échelle inconnue : renseigne la focale du télescope dans le profil NINA (ou le F/D effectif).");
                return;
            }
            plan = CollimationMath.Plan(cx, cy, w131, sw131, CollimGainSetting, scale,
                PianetaSettings.CollimAggressiveness / 100.0, calibration);
            // 1.14.0 : déplacement borné à 40 % du petit côté de l'image, pour que la cible reste visible (un Newton rapide
            // mal réglé demanderait plus que le capteur) ; le reste est corrigé aux itérations suivantes
            string capped = "";
            planNote = "";
            var lf = lastFrame;
            if (lf != null && plan.MoveLength > 0) {
                double maxMove = 0.4 * Math.Min(lf.Width, lf.Height) * Math.Max(1, lf.Binning);
                if (maxMove > 20 && plan.MoveLength > maxMove) {
                    double k = maxMove / plan.MoveLength;
                    capped = string.Format(Fr, " Déplacement limité à {0:0} px pour garder la cible dans l'image.", maxMove);
                    // la ligne d'information est remplacée par « Encore … px » pendant le réglage : le message va dans le détail
                    planNote = string.Format(Fr, "Déplacement limité à {0:0} px (sur {1:0}) pour garder la cible dans l'image ; la suite à l'itération suivante.",
                                             maxMove, plan.MoveLength);
                    plan.MoveX *= k;
                    plan.MoveY *= k;
                    foreach (var st in plan.Steps) { st.Dx *= k; st.Dy *= k; st.Steps *= k; }
                }
            }
            beforeX = cx; beforeY = cy;
            var pos = CurrentPos();
            if (pos == null) { StopGuide("Étoile introuvable pour le suivi : vérifie qu'elle est visible en entier."); return; }
            adjustStart = pos.Value;
            stepStart = pos.Value;
            stepIndex = 0;
            GuideInfo = string.Format(Fr, "Coma {0:0.000} ± {1:0.000} λ{6}, {2} vers {3:0.#} h : déplacement voulu de l'étoile {4:0} px ({5:0.#}″).{7}",
                w131, double.IsNaN(sw131) ? 0 : sw131, guideSource != GuideSource.Donut ? "aigrette" : "côté épais", plan.ThickClock, plan.MoveLength, plan.MoveLength * scale,
                avg.Length > 0 ? " (" + avg.Substring(2) + ")" : "", capped);
            EnterAdjustStep();
        }

        private void EnterAdjustStep() {
            var step = plan.Steps[stepIndex];
            guideState = GuideState.Adjust;
            double dx = step.Dx, dy = step.Dy, turnsRatio = 1;
            if (stepIndex > 0) {
                // 0.9.3 : à partir de la deuxième vis, cible = point de sa ligne le plus proche de l'arrivée prévue. L'écart laissé
                // par la vis précédente (dans sa tolérance) ou une direction de calibration un peu fausse pouvait la rendre
                // inaccessible (l'étoile passait à côté du cercle) ; l'écart restant est corrigé à l'itération suivante.
                double ex = adjustStart.X + plan.Steps.Sum(st => st.Dx) - stepStart.X;
                double ey = adjustStart.Y + plan.Steps.Sum(st => st.Dy) - stepStart.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-9) {
                    double ux = dx / len, uy = dy / len, proj = Math.Max(0, ex * ux + ey * uy);
                    dx = proj * ux;
                    dy = proj * uy;
                    turnsRatio = proj / len;
                }
            }
            target = (stepStart.X + dx, stepStart.Y + dy);
            stepLength = Math.Sqrt(dx * dx + dy * dy);
            targetTol = Math.Max(3, 0.12 * stepLength);
            hasTarget = true;
            reachedSince = 0;
            string more = plan.Steps.Count > 1 ? string.Format(Fr, " (étape {0} sur {1})", stepIndex + 1, plan.Steps.Count) : "";
            if (step.Screw >= 0) {
                string name = ScrewName(step.Screw);
                GuideTitle = $"{name} : serrer{more}";
                GuideDetail = string.Format(Fr, "Environ {0} : amène l'étoile dans le cercle.",
                    CollimationMath.TurnsText(step.Steps * turnsRatio * ScrewCalibration.StepTurns));
                Say($"{name}, serrer.");
                UpdateScrewMarks(step.Screw);
                if (planNote.Length > 0) GuideDetail += " " + planNote;
            } else {
                GuideTitle = "Amène l'étoile dans le cercle";
                GuideDetail = string.Format(Fr,
                    "Avec la vis qui la pousse vers {0:0.#} h ({1}), en serrant de préférence. Calibrer les vis donnera la vis et le sens.",
                    plan.ThickClock, guideSource != GuideSource.Donut ? "côté de l'aigrette" : "côté épais du donut");
                Say("Amène l'étoile dans le cercle.");
                UpdateScrewMarks(-1);
                if (planNote.Length > 0) GuideDetail += " " + planNote;
            }
        }

        private string planNote = "";

        private string ScrewName(int i) => string.Format(Fr, "Vis {0} ({1:0.#} h)", ScrewCalibration.Name(i), screwClock[i]);

        private void StepReached(bool skipped = false) {
            sound.Reached();
            focusStale = true;   // une vis a tourné : le secondaire a avancé, le foyer a bougé
            stepIndex++;
            var pos = CurrentPos() ?? target;
            if (plan != null && stepIndex < plan.Steps.Count) {
                stepStart = skipped ? target : pos;
                EnterAdjustStep();
                return;
            }
            moveX = pos.X - adjustStart.X;
            moveY = pos.Y - adjustStart.Y;
            hasBefore = !skipped;
            EnterRecenter(true);
            Say("Cible atteinte. Recentre l'étoile.");
        }

        private void EnterRecenter(bool thenMeasure) {
            guideState = GuideState.Recenter;
            recenterThenMeasure = thenMeasure;
            target = FrameCenter();
            var f = lastFrame;
            targetTol = Math.Max(10, 0.02 * (f != null ? Math.Min(f.Width, f.Height) * Math.Max(1, f.Binning) : 1000));
            stepLength = 0;
            hasTarget = true;
            reachedSince = 0;
            GuideTitle = "Recentre l'étoile";
            GuideDetail = engine is SimulatorEngine
                ? "Bouton « Recentrer (monture simulée) » du simulateur, ou « Étape suivante »."
                : "Au centre de l'image (réticule), avec la raquette de la monture, sans toucher aux vis (ou « Étape suivante » pour mesurer sur place).";
            UpdateScrewMarks(-1);
            var mount = Mount;
            if (PianetaSettings.AutoRecenter && mount != null && mount.Available) {
                GuideTitle = "Recentrage par la monture";
                GuideDetail = "Ne touche à rien.";
                RecenterByMount();
            }
        }

        private void RecenterDone() {
            sound.Reached();
            if (recenterThenMeasure) StartGuideMeasure();
            else StopGuide(calibNote + CalibrationText + " Tu peux démarrer la collimation guidée.");
        }

        #endregion

        #region Suivi en direct

        /// <summary>Position lissée de l'étoile (moyenne des 0,4 dernière seconde), ou null si elle est perdue.</summary>
        private (double X, double Y)? CurrentPos() {
            if (spots.Count == 0 || lostCount > 15) return null;
            long now = Stopwatch.GetTimestamp(), win = Stopwatch.Frequency * 4 / 10;
            var recent = spots.Where(s => now - s.Ticks <= win).ToList();
            if (recent.Count == 0) recent.Add(spots[spots.Count - 1]);
            return (recent.Average(s => s.X), recent.Average(s => s.Y));
        }

        /// <summary>
        /// Étoile immobile (personne ne tourne de vis ni ne bouge la monture) : la position moyenne de la première demi-seconde et
        /// celle de la seconde demi-seconde diffèrent de moins de 2 px (ou 3 % du donut), ou de moins de 2,5 fois l'écart attendu
        /// du seul fait de l'agitation (turbulence) mesurée dans ces deux demi-secondes. 0.8.1 : au foyer avec une Barlow,
        /// l'agitation atteint 2 à 3 px par image et le seuil fixe de 2 px faisait attendre longtemps.
        /// </summary>
        private bool IsStable() {
            long now = Stopwatch.GetTimestamp(), half = Stopwatch.Frequency / 2;
            var a = spots.Where(s => now - s.Ticks <= 2 * half && now - s.Ticks > half).ToList();
            var b = spots.Where(s => now - s.Ticks <= half).ToList();
            if (a.Count < 3 || b.Count < 3) return false;
            double ax = a.Average(s => s.X), ay = a.Average(s => s.Y), bx = b.Average(s => s.X), by = b.Average(s => s.Y);
            double drift = Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
            // variance de la position autour de sa moyenne (deux axes), puis écart type de la différence des deux moyennes
            double ss = a.Sum(s => (s.X - ax) * (s.X - ax) + (s.Y - ay) * (s.Y - ay)) + b.Sum(s => (s.X - bx) * (s.X - bx) + (s.Y - by) * (s.Y - by));
            double jitter = Math.Sqrt(ss / (a.Count + b.Count - 2) * (1.0 / a.Count + 1.0 / b.Count));
            return drift <= Math.Max(Math.Max(2, 0.03 * b.Average(s => s.Diameter)), 2.5 * jitter);
        }

        private bool StableFor(double seconds) {
            long now = Stopwatch.GetTimestamp();
            if (!IsStable()) { stableSince = 0; return false; }
            if (stableSince == 0) stableSince = now;
            return now - stableSince >= seconds * Stopwatch.Frequency;
        }

        private void GuideTick() {
            if (!IsRunning) { if (guideRunning) StopGuide("Aperçu arrêté : collimation guidée interrompue."); return; }
            long now = Stopwatch.GetTimestamp();
            while (spotQueue.TryDequeue(out var sp)) {
                if (sp.Ok) { spots.Add(sp); lostCount = 0; lastSpotTicks = sp.Ticks; } else lostCount++;
            }
            spots.RemoveAll(s => now - s.Ticks > 2 * Stopwatch.Frequency);
            var pos = CurrentPos();
            UpdateOverlay(pos);
            if (pos == null) {
                // juste après un déplacement (suivi remis à zéro), l'étoile n'est pas encore repérée : pas d'alerte avant 1,5 s
                bool lost = now - Math.Max(lastSpotTicks, spotResetTicks) > 1.5 * Stopwatch.Frequency;
                if (lost && guideState != GuideState.Measure) {
                    sound.Silence();
                    GuideInfo = LostText;
                }
                return;
            }
            if (GuideInfo == LostText) GuideInfo = "";
            var p = pos.Value;
            switch (guideState) {
                case GuideState.CalibRef:
                    if (StableFor(1.5)) {
                        refPos = p;
                        calibIndex = 0;
                        EnterCalibScrew();
                    }
                    break;

                case GuideState.CalibScrew: {
                    double dist = Dist(p, refPos);
                    double diam = spots.Count > 0 ? spots[spots.Count - 1].Diameter : 50;
                    // 1.14.0 : un cran partiel (vis tournée peu à peu, pause en route) ne doit pas passer pour le cran entier :
                    // déplacement minimal attendu (vis B et C : 40 % de celui de A ; Newton : 30 % de l'effet calculé), et 2,5 s
                    // d'immobilité au lieu de 1,5 s
                    double minMove = Math.Max(Math.Max(8, 0.1 * diam), CalibMinMovePx());
                    if (dist > minMove) calibMoved = true;
                    GuideInfo = string.Format(Fr, "Déplacement de l'étoile : {0:0} px{1}", dist,
                        calibMoved ? " — attends qu'elle s'immobilise"
                        : dist > Math.Max(8, 0.1 * diam) ? string.Format(Fr, " — continue : 1/16 de tour devrait la pousser d'au moins {0:0} px", minMove) : "");
                    if (calibMoved && StableFor(2.5)) {
                        calibrating.Vx[calibIndex] = p.X - refPos.X;
                        calibrating.Vy[calibIndex] = p.Y - refPos.Y;
                        sound.Reached();
                        refPos = p;
                        calibIndex++;
                        if (calibIndex < 3) EnterCalibScrew();
                        else FinishCalibration();
                    }
                    break;
                }

                case GuideState.Adjust: {
                    double dist = Dist(p, target);
                    double total = Math.Max(stepLength, targetTol);
                    if (guideSoundOn) sound.Approach(1 - Math.Min(1, dist / total));
                    GuideInfo = string.Format(Fr, "Encore {0:0} px (tolérance {1:0} px).", dist, targetTol);
                    if (dist <= targetTol) {
                        if (reachedSince == 0) reachedSince = now;
                        if (now - reachedSince >= Stopwatch.Frequency && IsStable()) StepReached();
                    } else reachedSince = 0;
                    break;
                }

                case GuideState.Recenter: {
                    if (autoCentering) break;
                    double dist = Dist(p, target);
                    GuideInfo = string.Format(Fr, "À {0:0} px du centre (tolérance {1:0} px).", dist, targetTol);
                    if (dist <= targetTol) {
                        if (reachedSince == 0) reachedSince = now;
                        if (now - reachedSince >= 1.5 * Stopwatch.Frequency && IsStable()) RecenterDone();
                    } else reachedSince = 0;
                    break;
                }
            }
        }

        private static double Dist((double X, double Y) a, (double X, double Y) b) =>
            Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        /// <summary>
        /// 1.14.0 : déplacement minimal (px du capteur) pour accepter le cran de calibration de la vis en cours. Vis B et C : 40 %
        /// de celui de la vis A. Newton, vis A : 30 % de l'effet calculé de 1/16 de tour (vis au pas de 1 mm à 0,45 D du centre,
        /// trois points : l'étoile tourne de 2,96 h / D, soit 0,185 mm / D radian ; environ 190″ pour 200 mm).
        /// </summary>
        private double CalibMinMovePx() {
            if (calibIndex > 0 && calibrating != null) return 0.4 * calibrating.Length(0);
            if (!IsNewton) return 0;
            var (d, _, _) = NewtonOptics();
            double scale = ArcsecPerSensorPx((engine as SimulatorEngine)?.Settings);
            if (!(d > 0) || !(scale > 0)) return 0;
            return 0.3 * (0.185 / d * 206265) / scale;
        }

        private void EnterCalibScrew() {
            guideState = GuideState.CalibScrew;
            calibMoved = false;
            stableSince = 0;
            string name = ScrewName(calibIndex);
            GuideTitle = $"{name} : serrer d'environ 1/16 de tour";
            GuideDetail = engine is SimulatorEngine
                ? "D'un seul geste (simulateur : un clic sur la piste, côté droit), puis lâche : la mesure se fait quand l'étoile est immobile."
                : "D'un seul geste, puis lâche la vis : la mesure se fait quand l'étoile est immobile.";
            Say($"{name}, serrer d'un seizième de tour.");
            UpdateScrewMarks(calibIndex);
        }

        private void FinishCalibration() {
            focusStale = true;   // trois vis serrées : le foyer a bougé
            string problem = calibrating.Check();
            // 1.14.0 : deux vis qui poussent l'étoile dans la même direction : calibration refusée (avant : gardée avec un
            // simple avertissement, et la collimation guidée envoyait alors l'étoile à côté de la cible)
            bool refused = calibrating.Valid && calibrating.SameDirection;
            if (calibrating.Valid && !refused) {
                calibration = calibrating;
                ScrewCalibrationSetting = calibration.Serialize();
            }
            UpdateCalibrationText();
            // le message reste affiché à la fin du recentrage (pendant le recentrage, la ligne d'information donne la distance)
            calibNote = refused
                ? "Calibration refusée : " + problem + ". L'ancienne calibration est gardée ; recommence en tournant chaque vis de 1/16 de tour d'un seul geste. "
                : problem != null ? "Attention : " + problem + ". " : "";
            Say(refused ? "Calibration refusée. Recentre l'étoile." : "Calibration terminée. Recentre l'étoile.");
            EnterRecenter(false);
            GuideTitle = refused ? "Calibration refusée : recentre l'étoile" : "Calibration terminée : recentre l'étoile";
        }

        private string calibNote = "";

        private void UpdateCalibrationText() {
            if (calibration == null || !calibration.Valid) { CalibrationText = "Vis non calibrées."; return; }
            var parts = Enumerable.Range(0, 3).Select(i => string.Format(Fr, "{0} pousse l'étoile de {1:0} px vers {2:0.#} h",
                ScrewCalibration.Name(i), calibration.Length(i), SimulatorSettings.ClockOf(calibration.Vx[i], calibration.Vy[i])));
            CalibrationText = "Calibration (1/16 de tour serré) : " + string.Join(", ", parts) + ".";
        }

        /// <summary>Cible, étoile et trait sur la vidéo (repère de l'image affichée).</summary>
        private void UpdateOverlay((double X, double Y)? pos) {
            var f = lastFrame;
            if (f == null || !hasTarget || !(guideActive || trackingStar)) { OverlayVisible = false; return; }
            int bin = Math.Max(1, f.Binning);
            OverlayW = f.Width;
            OverlayH = f.Height;
            double tx = (target.X - f.SensorX) / bin, ty = (target.Y - f.SensorY) / bin, tr = Math.Max(3, targetTol / bin);
            TargetLeft = tx - tr; TargetTop = ty - tr; TargetDiam = 2 * tr;
            if (pos != null) {
                double sx = (pos.Value.X - f.SensorX) / bin, sy = (pos.Value.Y - f.SensorY) / bin;
                double sd = Math.Max(6, f.Width / 120.0);
                StarLeft = sx - sd / 2; StarTop = sy - sd / 2; StarDiam = sd;
                LineX1 = sx; LineY1 = sy; LineX2 = tx; LineY2 = ty;
            }
            OverlayVisible = true;
        }

        /// <summary>Schéma du tube vu de face : les trois vis, celle à tourner en couleur.</summary>
        private void UpdateScrewMarks(int active) {
            ScrewMarks.Clear();
            for (int i = 0; i < 3; i++) {
                double a = screwClock[i] / 12 * 2 * Math.PI;
                ScrewMarks.Add(new ScrewMark {
                    Name = ScrewCalibration.Name(i),
                    Left = 50 + 36 * Math.Sin(a) - 10,
                    Top = 50 - 36 * Math.Cos(a) - 10,
                    Fill = i == active ? TargetBrush : ScrewIdle
                });
            }
        }

        #endregion
    }
}
