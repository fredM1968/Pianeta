using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace Pianeta.Ui {

    /// <summary>Étape de l'assistant, affichée dans la liste.</summary>
    public sealed class AssistantStep : System.ComponentModel.INotifyPropertyChanged {
        private string mark = "·", text;
        public string Name { get; set; }
        public string Mark { get => mark; set { mark = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Mark))); } }
        public string Text { get => text; set { text = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Text))); } }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>
    /// Jalon 7 : automatisation. Recentrage par la monture (calibration automatique, impulsions de guidage), défocalisation par le
    /// moteur jusqu'à un diamètre de donut (courbe en V), assistant complet : centrage, donut grossier intra-focal, collimation
    /// guidée, contrôle extra-focal, donut fin, collimation guidée, contrôle, retour au foyer, puis contrôle au foyer avec une Barlow
    /// (jalon 8). Seules les vis restent à la main.
    /// </summary>
    public sealed partial class PianetaViewModel {

        private NinaCollimMount ninaMount;
        private NinaCollimFocuser ninaFocuser;
        private SimCollimMount simMount;
        private SimCollimFocuser simFocuser;
        private MountCalibration mountCalibration;
        private readonly VCurve vcurve = new VCurve();
        private bool trackingStar;            // repérage de l'étoile hors collimation guidée (centrage, défocalisation)
        private bool autoCentering;           // recentrage par la monture en cours : le suivi n'interprète pas l'arrivée au centre
        private PulseDir? lastDecPulse;
        private CancellationTokenSource assistantCts;
        private CancellationTokenSource guideCts;          // annule le recentrage automatique quand la collimation guidée s'arrête
        private TaskCompletionSource<bool> guideCompletion;
        private TaskCompletionSource<bool> userContinue;
        private double? thresholdOverride;
        private double lastComaX, lastComaY, lastW131 = double.NaN, lastSigma = double.NaN;

        private ICollimMount Mount => engine is SimulatorEngine ? (ICollimMount)simMount : ninaMount;
        private ICollimFocuser Focuser => engine is SimulatorEngine ? (ICollimFocuser)simFocuser : ninaFocuser;

        #region Propriétés affichées

        public ICommand AssistantCommand { get; private set; }
        public ICommand CenterCommand { get; private set; }
        public ICommand MountCalibrateCommand { get; private set; }
        public ICommand CoarseDonutCommand { get; private set; }
        public ICommand FineDonutCommand { get; private set; }
        public ICommand FocusReturnCommand { get; private set; }

        private bool assistantRunning, actionRunning;
        public bool AssistantRunning {
            get => assistantRunning;
            private set {
                if (SetField(ref assistantRunning, value)) RaisePropertyChanged(nameof(AssistantButtonText));
                // 1.0.1 : la liste des étapes et « Étape suivante » restent visibles
                if (value) Folds.Open("ColAssistant", "ColGuide");
            }
        }
        private bool ActionRunning { get => actionRunning; set { actionRunning = value; RaisePropertyChanged(nameof(AssistantButtonText)); } }
        public string AssistantButtonText => assistantRunning ? "Arrêter l'assistant" : actionRunning ? "Arrêter" : "Lancer l'assistant complet";

        public ObservableCollection<AssistantStep> AssistantSteps { get; } = new ObservableCollection<AssistantStep>();

        private string assistantText = "Déroulé complet : centrage, donut grossier, collimation, contrôle extra-focal, donut fin, collimation, contrôle, retour au foyer, contrôle au foyer avec la Barlow. Seules les vis restent à la main.";
        public string AssistantText { get => assistantText; private set => SetField(ref assistantText, value); }

        private string mountText = "", focusText2 = "";
        public string MountText { get => mountText; private set => SetField(ref mountText, value); }
        public string VCurveText { get => focusText2; private set => SetField(ref focusText2, value); }

        public string SimFocuserText {
            get {
                var s = BuildSimSettings();
                return string.Format(Fr, "Moteur simulé : position {0:N0} (foyer {1:N0}{2}, {3:0.##} px par pas)",
                    s.FocuserPos, s.EffectiveFocusPos, s.Barlow > 1.001 ? string.Format(Fr, " avec la Barlow ×{0:0.#}", s.Barlow) : "", s.PxPerStep * s.Barlow);
            }
        }

        public bool AutoRecenter { get => PianetaSettings.AutoRecenter; set { PianetaSettings.AutoRecenter = value; RaisePropertyChanged(); } }
        public bool AutoDefocus { get => PianetaSettings.AutoDefocus; set { PianetaSettings.AutoDefocus = value; RaisePropertyChanged(); } }
        public bool IntraIsLow { get => PianetaSettings.IntraIsLow; set { PianetaSettings.IntraIsLow = value; RaisePropertyChanged(); } }
        public bool ExtraCheck { get => PianetaSettings.ExtraCheck; set { PianetaSettings.ExtraCheck = value; RaisePropertyChanged(); } }

        public string CoarseDonutText {
            get => PianetaSettings.CoarseDonutPx.ToString("0", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.CoarseDonutPx = Clamp(v, 30, 600); RaisePropertyChanged(); }
        }
        public string FineDonutText {
            get => PianetaSettings.FineDonutPx.ToString("0", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.FineDonutPx = Clamp(v, 20, 400); RaisePropertyChanged(); }
        }
        public string CoarseThresholdText {
            get => PianetaSettings.CoarseThreshold.ToString("0.###", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.CoarseThreshold = Clamp(v, 0.02, 2); RaisePropertyChanged(); }
        }
        public string FineThresholdText {
            get => PianetaSettings.FineThreshold.ToString("0.###", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.FineThreshold = Clamp(v, 0.02, 1); RaisePropertyChanged(); }
        }

        #endregion

        private void InitAssistant() {
            ninaMount = telescopeMediator != null ? new NinaCollimMount(telescopeMediator) : null;
            ninaFocuser = focuserMediator != null ? new NinaCollimFocuser(focuserMediator) : null;
            simMount = new SimCollimMount(() => simSettings, (dx, dy) => RunOnUi(() => {
                simSettings.StarX += dx;
                simSettings.StarY += dy;
                RaiseSimState();
            }));
            simFocuser = new SimCollimFocuser(() => simSettings, pos => RunOnUi(() => {
                simSettings.FocuserPos = pos;
                RaiseSimState();
                RaisePropertyChanged(nameof(SelectedSimSide));
            }));
            mountCalibration = MountCalibration.Parse(PianetaSettings.MountCalibration);
            AssistantCommand = new PianetaCommand(_ => ToggleAssistant(), _ => assistantRunning || actionRunning || (IsRunning && !guideRunning && !measuring));
            CenterCommand = new PianetaCommand(async _ => await RunActionAsync(ct => CenterStarAsync(ct), "Étoile centrée."), _ => CanAct);
            MountCalibrateCommand = new PianetaCommand(async _ => await RunActionAsync(async ct => {
                await CalibrateMountAsync(ct);
                await CenterStarAsync(ct);   // la calibration a poussé l'étoile vers l'Ouest et le Nord
            }, "Monture calibrée, étoile recentrée."), _ => CanAct);
            CoarseDonutCommand = new PianetaCommand(async _ => await RunActionAsync(ct => DefocusAsync(PianetaSettings.CoarseDonutPx, true, ct), "Donut grossier atteint."), _ => CanAct);
            FineDonutCommand = new PianetaCommand(async _ => await RunActionAsync(ct => DefocusAsync(PianetaSettings.FineDonutPx, true, ct), "Donut fin atteint."), _ => CanAct);
            FocusReturnCommand = new PianetaCommand(async _ => await RunActionAsync(ct => ReturnToFocusAsync(ct), "Retour au foyer."), _ => CanAct && vcurve.Valid);
            UpdateMountText();
            BuildSteps();
            assistantText = DefaultAssistantText;   // 1.14.0 : déroulé du tube choisi
        }

        /// <summary>1.14.0 : déroulé annoncé, selon le tube.</summary>
        private string DefaultAssistantText => IsNewton
            ? "Déroulé complet : contrôles (secondaire, vis de blocage), centrage, donut grossier, collimation, contrôle extra-focal, donut fin, collimation, contrôle, blocage du primaire et vérification, retour au foyer. Seules les vis restent à la main."
            : "Déroulé complet : centrage, donut grossier, collimation, contrôle extra-focal, donut fin, collimation, contrôle, retour au foyer, contrôle au foyer avec la Barlow. Seules les vis restent à la main.";

        private bool CanAct => IsRunning && !assistantRunning && !guideRunning && !measuring && !actionRunning;

        private static void RunOnUi(Action a) {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) a();
            else d.Invoke(a);
        }

        /// <summary>Action isolée (bouton) : suivi de l'étoile pendant l'action, message à la fin, arrêt possible avec « Arrêter l'assistant ».</summary>
        private async Task RunActionAsync(Func<CancellationToken, Task> action, string done) {
            if (!CanAct) return;
            ActionRunning = true;
            assistantCts = new CancellationTokenSource();
            StartTracking();
            CommandManager.InvalidateRequerySuggested();
            try {
                await action(assistantCts.Token);
                AssistantText = done;
            } catch (OperationCanceledException) {
                AssistantText = "Arrêté.";
            } catch (Exception ex) {
                Logger.Error(ex);
                AssistantText = ex.Message;
            } finally {
                ActionRunning = false;
                StopTracking();
                hasTarget = false;
                OverlayVisible = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool bannerVisible;
        /// <summary>Consigne en grand sur la vidéo : pendant la collimation guidée, l'assistant ou une action automatique.</summary>
        public bool BannerVisible { get => bannerVisible; private set => SetField(ref bannerVisible, value); }

        private void StartTracking() {
            trackingStar = true;
            BannerVisible = true;
            spots.Clear();
            while (spotQueue.TryDequeue(out _)) { }
            lostCount = 0;
            spotResetTicks = Stopwatch.GetTimestamp();
            guideTimer.Start();
            RaisePropertyChanged(nameof(BacklashText));
        }

        private void StopTracking() {
            trackingStar = false;
            if (!guideRunning) { guideTimer.Stop(); BannerVisible = false; }
        }

        private void ResetSpots() {
            spots.Clear();
            while (spotQueue.TryDequeue(out _)) { }
            stableSince = 0;
            spotResetTicks = Stopwatch.GetTimestamp();
        }

        /// <summary>Position de l'étoile une fois immobile (ou la dernière connue au bout du délai), null si elle est introuvable.</summary>
        private async Task<(double X, double Y)?> WaitStableAsync(double seconds, double timeout, CancellationToken ct) {
            var sw = Stopwatch.StartNew();
            stableSince = 0;
            await Task.Delay(300, ct);
            while (sw.Elapsed.TotalSeconds < timeout) {
                ct.ThrowIfCancellationRequested();
                if (StableFor(seconds)) return CurrentPos();
                await Task.Delay(100, ct);
            }
            return CurrentPos();
        }

        /// <summary>Diamètre du donut : moyenne de la dernière seconde, une fois l'image immobile.</summary>
        private async Task<double> MeasureDiameterAsync(CancellationToken ct) {
            ResetSpots();
            var pos = await WaitStableAsync(1.0, 10, ct);
            if (pos == null) throw new InvalidOperationException("Étoile introuvable : elle doit rester visible en entier.");
            long now = Stopwatch.GetTimestamp();
            var last = spots.Where(s => now - s.Ticks <= Stopwatch.Frequency).ToList();
            return last.Count > 0 ? last.Average(s => s.Diameter) : spots.Last().Diameter;
        }

        #region Monture

        private void UpdateMountText() {
            var m = mountCalibration;
            if (m == null || !m.Valid) { MountText = "Monture non calibrée (calibration automatique au premier centrage)."; return; }
            double ra = Math.Sqrt(m.RaX * m.RaX + m.RaY * m.RaY) * 1000, dec = Math.Sqrt(m.DecX * m.DecX + m.DecY * m.DecY) * 1000;
            MountText = string.Format(Fr, "Monture calibrée ({0}) : {1:0.#} px/s en ascension droite, {2:0.#} px/s en déclinaison, axes à {3:0}°.",
                string.IsNullOrEmpty(m.PierSide) ? "côté inconnu" : m.PierSide, ra, dec, m.AxesAngleDeg);
        }

        private async Task PulseAsync(ICollimMount mount, PulseDir dir, int ms, CancellationToken ct) {
            await mount.PulseAsync(dir, Math.Min(15000, ms), ct);
            if (dir == PulseDir.North || dir == PulseDir.South) lastDecPulse = dir;
        }

        /// <summary>
        /// Calibration de la monture (comme un guidage) : impulsion Ouest, mesure du déplacement ; impulsion Nord après rattrapage
        /// du jeu, mesure. Durée doublée tant que l'étoile bouge de moins de 15 px.
        /// </summary>
        private async Task CalibrateMountAsync(CancellationToken ct) {
            var mount = Mount;
            if (mount == null || !mount.Available) throw new InvalidOperationException("Monture non connectée dans NINA : centrage automatique impossible.");
            ShowGuideMessage("Calibration de la monture", "Impulsions de guidage vers l'Ouest puis le Nord : ne touche à rien.");
            var p0 = await WaitStableAsync(1.0, 10, ct) ?? throw new InvalidOperationException("Étoile introuvable.");
            int t = 2000;
            (double X, double Y) p1 = p0;
            for (int i = 0; i < 4; i++) {
                await PulseAsync(mount, PulseDir.West, t, ct);
                ResetSpots();
                p1 = await WaitStableAsync(1.0, 10, ct) ?? throw new InvalidOperationException("Étoile perdue pendant la calibration.");
                if (Dist(p1, p0) >= 15) break;
                p0 = p1;
                t *= 2;
            }
            if (Dist(p1, p0) < 5) throw new InvalidOperationException("L'étoile ne bouge pas avec les impulsions vers l'Ouest (suivi arrêté ? vitesse de guidage nulle ?).");
            double raX = (p1.X - p0.X) / t, raY = (p1.Y - p0.Y) / t;
            // jeu en déclinaison rattrapé, puis mesure
            await PulseAsync(mount, PulseDir.North, Math.Max(1500, t / 2), ct);
            ResetSpots();
            var p2 = await WaitStableAsync(1.0, 10, ct) ?? throw new InvalidOperationException("Étoile perdue pendant la calibration.");
            await PulseAsync(mount, PulseDir.North, t, ct);
            ResetSpots();
            var p3 = await WaitStableAsync(1.0, 10, ct) ?? throw new InvalidOperationException("Étoile perdue pendant la calibration.");
            if (Dist(p3, p2) < 5) throw new InvalidOperationException("L'étoile ne bouge pas avec les impulsions vers le Nord (jeu très grand en déclinaison ?).");
            var cal = new MountCalibration {
                RaX = raX, RaY = raY, DecX = (p3.X - p2.X) / t, DecY = (p3.Y - p2.Y) / t, PierSide = mount.PierSide
            };
            if (!cal.Valid || cal.AxesAngleDeg < 50 || cal.AxesAngleDeg > 130)
                throw new InvalidOperationException(string.Format(Fr, "Calibration de la monture douteuse (axes à {0:0}° au lieu de 90°) : recommence.", cal.AxesAngleDeg));
            mountCalibration = cal;
            PianetaSettings.MountCalibration = cal.Serialize();
            UpdateMountText();
        }

        /// <summary>
        /// Centrage de l'étoile au centre de l'image par la monture : impulsions calculées avec la calibration (inversée après un
        /// retournement au méridien), 90 % du déplacement à chaque tour, jusqu'à 8 tours.
        /// </summary>
        private async Task CenterStarAsync(CancellationToken ct) {
            var mount = Mount;
            if (mount == null || !mount.Available) throw new InvalidOperationException("Monture non connectée dans NINA : centrage automatique impossible.");
            if (mountCalibration == null || !mountCalibration.Valid) await CalibrateMountAsync(ct);
            var cal = mountCalibration.ForPier(mount.PierSide);
            ShowGuideMessage("Centrage de l'étoile", "Par la monture, au centre de l'image : ne touche à rien.");
            var f0 = lastFrame;
            double tol = Math.Max(8, 0.015 * (f0 != null ? Math.Min(f0.Width, f0.Height) * Math.Max(1, f0.Binning) : 1000));
            for (int round = 0; round < 8; round++) {
                ResetSpots();
                var pos = await WaitStableAsync(0.8, 10, ct) ?? throw new InvalidOperationException("Étoile introuvable pour le centrage.");
                var c = FrameCenter();
                target = c;
                targetTol = tol;
                hasTarget = true;
                double ex = c.X - pos.X, ey = c.Y - pos.Y, dist = Math.Sqrt(ex * ex + ey * ey);
                GuideInfo = string.Format(Fr, "À {0:0} px du centre (tolérance {1:0} px), tour {2}.", dist, tol, round + 1);
                if (dist <= tol) return;
                var (raMs, decMs) = cal.Solve(0.9 * ex, 0.9 * ey);
                if (Math.Abs(raMs) >= 20) await PulseAsync(mount, raMs > 0 ? PulseDir.West : PulseDir.East, (int)Math.Round(Math.Abs(raMs)), ct);
                if (Math.Abs(decMs) >= 20) await PulseAsync(mount, decMs > 0 ? PulseDir.North : PulseDir.South, (int)Math.Round(Math.Abs(decMs)), ct);
            }
            throw new InvalidOperationException("Centrage incomplet après 8 tours (jeu de la monture ? calibration à refaire ?).");
        }

        /// <summary>Recentrage automatique dans la collimation guidée, puis nouvelle mesure (ou fin de la calibration des vis).</summary>
        private async void RecenterByMount() {
            autoCentering = true;
            try {
                await CenterStarAsync(guideCts?.Token ?? CancellationToken.None);
                autoCentering = false;
                if (guideState == GuideState.Recenter) RecenterDone();
            } catch (OperationCanceledException) {
                autoCentering = false;
            } catch (Exception ex) {
                autoCentering = false;
                if (guideState != GuideState.Recenter) return;
                target = FrameCenter();
                hasTarget = true;
                GuideTitle = "Recentre l'étoile";
                GuideDetail = "Recentrage automatique impossible (" + ex.Message + ") : recentre avec la raquette.";
            }
        }

        #endregion

        #region Mise au point

        /// <summary>
        /// Défocalisation jusqu'à un donut de « diameter » px, côté intra ou extra, par le moteur : courbe en V construite au fil des
        /// mesures (deux points suffisent loin du foyer), arrivée toujours par les positions croissantes (miroir mobile du SCT).
        /// </summary>
        private async Task DefocusAsync(double diameter, bool intra, CancellationToken ct) {
            var foc = Focuser;
            if (foc == null || !foc.Available) throw new InvalidOperationException("Moteur de mise au point non connecté dans NINA.");
            bool low = intra == PianetaSettings.IntraIsLow;
            string side = intra ? "intra-focal" : "extra-focal";
            UpdateVCurveMinimum();
            ShowGuideMessage(string.Format(Fr, "Défocalisation : donut {0} de {1:0} px", side, diameter), "Par le moteur de mise au point : ne touche à rien.");
            int pos = foc.Position;
            double d = await MeasureDiameterAsync(ct);
            vcurve.Add(pos, d);
            int step = Math.Max(20, focusLargeStep);
            // deux points au moins, assez écartés, pour connaître la pente
            for (int i = 0; i < 8 && (!vcurve.Valid || vcurve.Points.Count < 2); i++) {
                int next = pos + (low ? -step : step);
                await MoveFocuserToAsync(foc, next, ct);
                double d2 = await MeasureDiameterAsync(ct);
                vcurve.Add(next, d2);
                if (Math.Abs(d2 - d) < 8) step *= 2;
                pos = next;
                d = d2;
                UpdateVCurveText();
            }
            if (!vcurve.Valid) throw new InvalidOperationException("Courbe en V impossible : le donut ne change pas avec le moteur (étoile au point ? moteur bloqué ?).");
            for (int i = 0; i < 4; i++) {
                int targetPos = (int)Math.Round(vcurve.PositionFor(diameter, low));
                await MoveFocuserToAsync(foc, targetPos, ct);
                d = await MeasureDiameterAsync(ct);
                vcurve.Add(targetPos, d);
                UpdateVCurveText();
                GuideInfo = string.Format(Fr, "Donut de {0:0} px pour {1:0} px visés (position {2:N0}).", d, diameter, targetPos);
                if (Math.Abs(d - diameter) <= Math.Max(4, 0.08 * diameter)) return;
            }
            throw new InvalidOperationException(string.Format(Fr, "Donut de {0:0} px au lieu de {1:0} px après 4 essais.", d, diameter));
        }

        /// <summary>
        /// Déplacement du moteur, toujours achevé dans le même sens pour que les points de la courbe en V soient comparables :
        /// soit NINA compense le jeu (dépassement ou valeur absolue, dans ses options de mise au point), soit Pianeta arrive par
        /// les positions croissantes en repassant sous la cible d'au moins 1,5 fois le jeu.
        /// </summary>
        private async Task MoveFocuserToAsync(ICollimFocuser foc, int position, CancellationToken ct) {
            int now = foc.Position, overshoot = ApproachOvershoot;
            if (overshoot > 0 && now > position) await foc.MoveToAsync(position - overshoot, ct);
            await foc.MoveToAsync(position, ct);
            ResetSpots();
            UpdateFocuserState();
        }

        private async Task ReturnToFocusAsync(CancellationToken ct) {
            var foc = Focuser;
            if (foc == null || !foc.Available || !vcurve.Valid) throw new InvalidOperationException("Foyer inconnu : il faut d'abord une défocalisation par le moteur.");
            ShowGuideMessage("Retour au foyer", string.Format(Fr, "Position estimée par la courbe en V : {0:N0}.", vcurve.Focus));
            await MoveFocuserToAsync(foc, (int)Math.Round(vcurve.Focus), ct);
        }

        /// <summary>Réglage de compensation du jeu du profil NINA actif : méthode, jeu IN (positions décroissantes) et OUT.</summary>
        private (string Model, int In, int Out, bool Read) NinaBacklash() {
            try {
                var fs = Reflect.GetPath(profile, "ActiveProfile.FocuserSettings");
                if (fs == null) return ("", 0, 0, false);
                string model = Reflect.Get(fs, "BacklashCompensationModel")?.ToString() ?? "";
                int bin = (int)Math.Round(Reflect.Num(Reflect.Get(fs, "BacklashIn"), 0));
                int bout = (int)Math.Round(Reflect.Num(Reflect.Get(fs, "BacklashOut"), 0));
                return (model, bin, bout, true);
            } catch (Exception) {
                return ("", 0, 0, false);
            }
        }

        private bool NinaCompensates {
            get { var b = NinaBacklash(); return b.Read && (b.In > 0 || b.Out > 0); }
        }

        /// <summary>Dépassement sous la cible pour arriver en montant ; 0 : déplacement direct (NINA compense le jeu).</summary>
        private int ApproachOvershoot {
            get {
                int small = Math.Max(20, focusLargeStep);
                if (engine is SimulatorEngine) return small;                 // moteur simulé : sans jeu
                if (PianetaSettings.FocusBacklashByNina && NinaCompensates) return 0;
                return Math.Max(small, (int)Math.Round(1.5 * PianetaSettings.FocusBacklash));
            }
        }

        public bool FocusBacklashByNina {
            get => PianetaSettings.FocusBacklashByNina;
            set { PianetaSettings.FocusBacklashByNina = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(BacklashText)); }
        }

        public string FocusBacklashText {
            get => PianetaSettings.FocusBacklash.ToString("0", Fr);
            set {
                if (TryParseAny(value, out double v)) PianetaSettings.FocusBacklash = Clamp(v, 0, 100000);
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(BacklashText));
            }
        }

        /// <summary>Qui compense le jeu, et dans quel sens finit chaque déplacement.</summary>
        public string BacklashText => (engine is SimulatorEngine ? "Moteur simulé : sans jeu. Moteur réel : " : "") + RealBacklashText;

        private string RealBacklashText {
            get {
                var b = NinaBacklash();
                string nina = !b.Read ? "réglage de NINA non lu"
                    : b.In <= 0 && b.Out <= 0 ? "NINA ne compense pas le jeu"
                    : string.Format(Fr, "NINA : {0}, IN {1:N0} / OUT {2:N0} pas", ModelName(b.Model), b.In, b.Out);
                if (PianetaSettings.FocusBacklashByNina && b.Read && (b.In > 0 || b.Out > 0)) {
                    string end = b.Model.ToUpperInvariant().Contains("OVERSHOOT")
                        ? (b.Out > 0 ? " : chaque déplacement finit en descendant" : " : chaque déplacement finit en montant")
                        : "";
                    return "Jeu du moteur compensé par NINA (" + nina + ")" + end + ".";
                }
                return string.Format(Fr, "Jeu du moteur compensé par Pianeta : arrivée en montant, {0:N0} pas sous la cible ({1}).",
                    Math.Max(Math.Max(20, focusLargeStep), (int)Math.Round(1.5 * PianetaSettings.FocusBacklash)), nina);
            }
        }

        private static string ModelName(string model) {
            var m = (model ?? "").ToUpperInvariant();
            return m.Contains("OVERSHOOT") ? "dépassement" : m.Contains("ABSOLUTE") ? "absolu" : model;
        }

        private void UpdateVCurveText() {
            RaisePropertyChanged(nameof(BacklashText));
            VCurveText = vcurve.Valid
                ? string.Format(Fr, "Courbe en V : foyer estimé à {0:N0}, {1:0.###} px de donut par pas ({2} points).", vcurve.Focus, vcurve.Slope, vcurve.Points.Count)
                : string.Format(Fr, "Courbe en V : {0} point(s).", vcurve.Points.Count);
        }

        #endregion

        #region Assistant

        private void BuildSteps() {
            AssistantSteps.Clear();
            // 1.14.0 : Newton : blocage du primaire et vérification à la place du contrôle au foyer (pas encore calé pour un Newton)
            var names = IsNewton
                ? new[] {
                    "Contrôles", "Centrage de l'étoile", "Donut grossier intra-focal", "Collimation grossière", "Contrôle extra-focal (grossier)",
                    "Donut fin intra-focal", "Collimation fine", "Contrôle extra-focal (fin)", "Blocage du primaire et vérification", "Retour au foyer" }
                : new[] {
                    "Contrôles", "Centrage de l'étoile", "Donut grossier intra-focal", "Collimation grossière", "Contrôle extra-focal (grossier)",
                    "Donut fin intra-focal", "Collimation fine", "Contrôle extra-focal (fin)", "Retour au foyer", "Contrôle au foyer (Barlow)" };
            foreach (var name in names) AssistantSteps.Add(new AssistantStep { Name = name, Text = name });
        }

        private void MarkStep(int i, string mark, string detail = null) {
            if (i < 0 || i >= AssistantSteps.Count) return;
            AssistantSteps[i].Mark = mark;
            AssistantSteps[i].Text = detail == null ? AssistantSteps[i].Name : AssistantSteps[i].Name + " : " + detail;
        }

        private void ShowGuideMessage(string title, string detail) {
            GuideTitle = title;
            GuideDetail = detail;
            GuideInfo = "";
        }

        private void ToggleAssistant() {
            if (assistantRunning || actionRunning) {
                assistantCts?.Cancel();
                userContinue?.TrySetCanceled();
                if (guideRunning) StopGuide("Assistant arrêté.");
                return;
            }
            _ = RunAssistantAsync();
        }

        /// <summary>Attente de l'utilisateur (étape faite à la main), terminée par « Étape suivante ».</summary>
        private async Task WaitUserAsync(string title, string detail, CancellationToken ct) {
            ShowGuideMessage(title, detail + " Puis « Étape suivante ».");
            Say(title);
            userContinue = new TaskCompletionSource<bool>();
            CommandManager.InvalidateRequerySuggested();
            using (ct.Register(() => userContinue.TrySetCanceled())) await userContinue.Task;
            userContinue = null;
        }

        /// <summary>Collimation guidée (jalon 6) jusqu'au seuil, attendue jusqu'à sa fin : vrai si le seuil est atteint.</summary>
        private async Task<bool> RunGuidedLoopAsync(double threshold, CancellationToken ct, bool atFocus = false) {
            thresholdOverride = threshold;
            guideCompletion = new TaskCompletionSource<bool>();
            try {
                ToggleGuide(atFocus ? GuideSource.Focus : GuideSource.Donut);
                using (ct.Register(() => { RunOnUi(() => { if (guideRunning) StopGuide("Assistant arrêté."); }); guideCompletion?.TrySetCanceled(); }))
                    return await guideCompletion.Task;
            } finally {
                thresholdOverride = null;
                guideCompletion = null;
            }
        }

        /// <summary>Contrôle extra-focal : même diamètre de l'autre côté du foyer, mesure seule, comparaison avec la coma intra-focale.</summary>
        private async Task<string> CheckExtraAsync(double diameter, CancellationToken ct) {
            double ix = lastComaX, iy = lastComaY, iw = lastW131, isig = lastSigma;
            await DefocusOrAskAsync(diameter, false, ct);
            await CenterOrAskAsync(ct);
            ShowGuideMessage("Contrôle extra-focal", "Mesure : ne touche à rien.");
            journalContext = "Contrôle extra-focal";
            DonutMeasure m;
            SimulatorSettings sim;
            try { (m, sim) = await AcquireMeasureAsync(); } finally { journalContext = null; }
            if (m == null) return "mesure impossible";
            var (n, lam, pix) = OpticsForMeasure(sim);
            if (!CollimationMath.Coma(m, n, lam, pix, out double ex, out double ey, out double ew, out double esig)) return "coma non calculable";
            if (double.IsNaN(iw)) return string.Format(Fr, "coma {0:0.000} ± {1:0.000} λ", ew, esig);
            double diff = Math.Sqrt((ex - ix) * (ex - ix) + (ey - iy) * (ey - iy)) / lam;   // en λ
            double comb = Math.Sqrt((double.IsNaN(isig) ? 0 : isig * isig) + (double.IsNaN(esig) ? 0 : esig * esig));
            string verdict = diff <= Math.Max(3 * comb, 0.05)
                ? "cohérent avec l'intra-focale"
                : "écart avec l'intra-focale : turbulence, tube pas en température ou astigmatisme ?";
            return string.Format(Fr, "coma {0:0.000} ± {1:0.000} λ (intra {2:0.000} λ), écart {3:0.000} λ : {4}", ew, esig, iw, diff, verdict);
        }

        private async Task DefocusOrAskAsync(double diameter, bool intra, CancellationToken ct) {
            var foc = Focuser;
            if (PianetaSettings.AutoDefocus && foc != null && foc.Available) await DefocusAsync(diameter, intra, ct);
            else await WaitUserAsync(string.Format(Fr, "Défocalise : donut {0} de {1:0} px", intra ? "intra-focal" : "extra-focal", diameter),
                "Avec la mise au point, sans toucher aux vis.", ct);
        }

        private async Task CenterOrAskAsync(CancellationToken ct) {
            var mount = Mount;
            if (PianetaSettings.AutoRecenter && mount != null && mount.Available) await CenterStarAsync(ct);
            else await WaitUserAsync("Centre l'étoile", "Au centre de l'image (réticule), avec la raquette.", ct);
        }

        private async Task RunAssistantAsync() {
            if (!IsRunning) { AssistantText = "Démarre d'abord l'aperçu."; return; }
            AssistantRunning = true;
            assistantCts = new CancellationTokenSource();
            var ct = assistantCts.Token;
            BuildSteps();
            bool newton = IsNewton;
            StartTracking();
            CommandManager.InvalidateRequerySuggested();
            int step = 0;
            string outcome = "terminé";
            try {
                // 1. Contrôles
                MarkStep(step, "▶");
                if (newton)
                    await WaitUserAsync("Avant de commencer",
                        "Newton : secondaire centré et orienté au laser ou au Cheshire ; vis de blocage du primaire desserrées d'un demi-tour (les ressorts tiennent le miroir).", ct);
                var mount = Mount;
                double? alt = mount != null && mount.Available ? mount.AltitudeDeg : null;
                string control = alt.HasValue
                    ? string.Format(Fr, "étoile à {0:0}° de hauteur{1}", alt.Value, alt.Value < 60 ? " (plus de 60° conseillés : turbulence et dispersion)" : "")
                    : "hauteur inconnue (monture non connectée)";
                MarkStep(step, "✓", control + " ; tube en température ?");
                step++;

                // 2. Centrage
                MarkStep(step, "▶");
                await CenterOrAskAsync(ct);
                MarkStep(step, "✓");
                step++;

                // 3-4. Donut grossier, collimation
                double coarse = PianetaSettings.CoarseDonutPx, fine = PianetaSettings.FineDonutPx;
                MarkStep(step, "▶");
                await DefocusOrAskAsync(coarse, true, ct);
                await CenterOrAskAsync(ct);
                MarkStep(step, "✓");
                step++;
                MarkStep(step, "▶");
                bool ok = await RunGuidedLoopAsync(PianetaSettings.CoarseThreshold, ct);
                ct.ThrowIfCancellationRequested();
                if (!ok) throw new InvalidOperationException("Collimation grossière interrompue.");
                MarkStep(step, "✓", string.Format(Fr, "coma {0:0.000} ± {1:0.000} λ", lastW131, lastSigma));
                step++;

                // 5. Contrôle extra grossier
                if (PianetaSettings.ExtraCheck) {
                    MarkStep(step, "▶");
                    MarkStep(step, "✓", await CheckExtraAsync(coarse, ct));
                } else MarkStep(step, "–", "non demandé");
                step++;

                // 6-7. Donut fin, collimation
                MarkStep(step, "▶");
                await DefocusOrAskAsync(fine, true, ct);
                await CenterOrAskAsync(ct);
                MarkStep(step, "✓");
                step++;
                MarkStep(step, "▶");
                ok = await RunGuidedLoopAsync(PianetaSettings.FineThreshold, ct);
                ct.ThrowIfCancellationRequested();
                if (!ok) throw new InvalidOperationException("Collimation fine interrompue.");
                MarkStep(step, "✓", string.Format(Fr, "coma {0:0.000} ± {1:0.000} λ", lastW131, lastSigma));
                double finalW = lastW131, finalS = lastSigma;
                step++;

                // 8. Contrôle extra fin
                if (PianetaSettings.ExtraCheck) {
                    MarkStep(step, "▶");
                    MarkStep(step, "✓", await CheckExtraAsync(fine, ct));
                } else MarkStep(step, "–", "non demandé");
                step++;

                // 1.14.0 : Newton : vis de blocage resserrées, puis mesure (et correction si le blocage a décalé le réglage)
                if (newton) {
                    MarkStep(step, "▶");
                    await WaitUserAsync("Resserre les vis de blocage",
                        "Resserre doucement les trois vis de blocage du primaire, sans forcer. Si une correction est encore demandée ensuite, desserre à peine la vis de blocage voisine de la vis à tourner.", ct);
                    await CenterOrAskAsync(ct);
                    ok = await RunGuidedLoopAsync(PianetaSettings.FineThreshold, ct);
                    ct.ThrowIfCancellationRequested();
                    if (!ok) throw new InvalidOperationException("Vérification après blocage interrompue.");
                    finalW = lastW131; finalS = lastSigma;
                    MarkStep(step, "✓", string.Format(Fr, "coma {0:0.000} ± {1:0.000} λ, vis bloquées", lastW131, lastSigma));
                    step++;
                }

                // 9. Retour au foyer
                MarkStep(step, "▶");
                var foc = Focuser;
                if (vcurve.Valid && foc != null && foc.Available && PianetaSettings.AutoDefocus) {
                    await ReturnToFocusAsync(ct);
                    MarkStep(step, "✓", string.Format(Fr, "position {0:N0}", vcurve.Focus));
                } else MarkStep(step, "–", "à faire à la main");
                step++;

                // 10. Contrôle au foyer (jalon 8) ; pas sur un Newton (1.14.0 : mesure au foyer pas encore calée avec l'araignée)
                string atFocusText = "";
                if (!newton && PianetaSettings.FocusCheck) {
                    MarkStep(step, "▶");
                    atFocusText = await FocusCheckAsync(ct);
                    MarkStep(step, "✓", atFocusText);
                    atFocusText = " ; " + atFocusText;
                } else if (!newton) MarkStep(step, "–", "non demandé");
                AssistantText = string.Format(Fr, "Collimation terminée : coma {0:0.000} ± {1:0.000} λ au donut fin{2}.", finalW, finalS, atFocusText);
                ShowGuideMessage("Assistant terminé", AssistantText);
                Say("Collimation terminée.");
            } catch (OperationCanceledException) {
                outcome = "arrêté";
                MarkStep(step, "✗", "arrêté");
                AssistantText = "Assistant arrêté.";
            } catch (Exception ex) {
                Logger.Error(ex);
                outcome = "interrompu";
                MarkStep(step, "✗", ex.Message);
                AssistantText = "Assistant interrompu : " + ex.Message;
                ShowGuideMessage("Assistant interrompu", ex.Message);
                Say("Assistant interrompu.");
            } finally {
                if (guideRunning) StopGuide(AssistantText);
                if (step > 0) JournalAssistant(AssistantText, outcome);   // jalon 10a (après la collimation guidée en cours)
                AssistantRunning = false;
                StopTracking();
                hasTarget = false;
                OverlayVisible = false;
                userContinue = null;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        #endregion
    }
}
