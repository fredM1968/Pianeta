using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using Pianeta.Core;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;

namespace Pianeta.Ui {

    /// <summary>
    /// Jalon 4b : aides de l'onglet Acquisition, calculées sur les images affichées (moyennes glissantes contre la turbulence) :
    /// netteté et boutons du moteur de mise au point, aide au réglage de l'ADC, équilibre des canaux et filtre du mode IR.
    /// </summary>
    public sealed partial class PianetaViewModel {

        private const int HistoryLength = 120;            // points des courbes : 60 s à deux points par seconde

        private readonly IFocuserMediator focuserMediator;
        private readonly ITelescopeMediator telescopeMediator;

        private int bayerCache;                           // matrice réelle (mode IR ignoré), en int pour Volatile
        private double saturationCache = 1;
        private volatile double[] irGainsCache;
        private double pixelSizeUm;

        private readonly ConcurrentQueue<(long Ticks, FrameAnalysis A)> analyses = new ConcurrentQueue<(long, FrameAnalysis)>();
        private readonly List<(long Ticks, FrameAnalysis A)> recent = new List<(long, FrameAnalysis)>();

        // --- Zone de mesure ---

        private static readonly (string Label, double Fraction)[] MeasureZones = {
            ("Centre (moitié du champ)", 0.5), ("Centre (quart du champ)", 0.25), ("Image entière", 1.0)
        };

        public IReadOnlyList<string> MeasureChoices { get; } = MeasureZones.Select(z => z.Label).ToArray();

        private double measureFractionCache = 0.5;
        private string selectedMeasure = "Centre (moitié du champ)";
        /// <summary>Zone centrale où se font histogramme, réglage automatique, netteté et ADC : une lumière en bord de champ ne gêne plus.</summary>
        public string SelectedMeasure {
            get => selectedMeasure;
            set {
                if (value == null || !SetField(ref selectedMeasure, value)) return;
                double f = MeasureZones.FirstOrDefault(z => z.Label == value).Fraction;
                if (f <= 0) f = 1;
                Volatile.Write(ref measureFractionCache, f);
                PianetaSettings.MeasureFraction = f;
                RaiseMeasureArea();
            }
        }

        // Cadre de la zone sur la vidéo, dans un repère de 100 × 100 étiré sur l'image
        public bool ShowMeasureArea => Volatile.Read(ref measureFractionCache) < 0.999;
        public double MeasureLeft => 50 - 50 * Volatile.Read(ref measureFractionCache);
        public double MeasureSize => 100 * Volatile.Read(ref measureFractionCache);

        private void RaiseMeasureArea() {
            RaisePropertyChanged(nameof(ShowMeasureArea));
            RaisePropertyChanged(nameof(MeasureLeft));
            RaisePropertyChanged(nameof(MeasureSize));
        }

        private void InitAids() {
            double mf = PianetaSettings.MeasureFraction;
            var zone = MeasureZones.OrderBy(z => Math.Abs(z.Fraction - mf)).First();
            selectedMeasure = zone.Label;
            measureFractionCache = zone.Fraction;
            focusSmallStep = Math.Max(1, (int)PianetaSettings.FocusSmallStep);
            focusLargeStep = Math.Max(1, (int)PianetaSettings.FocusLargeStep);
            barlow = PianetaSettings.Barlow > 0 ? PianetaSettings.Barlow : 1;
            selectedBarlow = BarlowChoices.FirstOrDefault(c => Math.Abs(BarlowFactor(c) - barlow) < 0.01) ?? BarlowChoices[0];
            adcColors = PianetaSettings.AdcColors;
            Volatile.Write(ref saturationCache, adcColors ? 3.0 : 1.0);
            selectedIrFilter = IrFilters.Contains(PianetaSettings.IrFilter) ? PianetaSettings.IrFilter : "IR685 (685 nm)";
            irEqualize = PianetaSettings.IrEqualize;

            FocusMoveCommand = new PianetaCommand(async p => await FocusMoveAsync(p as string), _ => CanFocus);
            FocusBestCommand = new PianetaCommand(async _ => await FocusGoToBestAsync(), _ => CanFocus && focusBestPosition.HasValue);
            FocusResetCommand = new PianetaCommand(_ => ResetFocus());
            AdcResetCommand = new PianetaCommand(_ => { adcHistory.Clear(); adcMin = double.NaN; AdcPoints = Sparkline(adcHistory, 0); });
        }

        /// <summary>Appelé deux fois par seconde : reprend les analyses des dernières images.</summary>
        private void UpdateAids() {
            long now = Stopwatch.GetTimestamp();
            while (analyses.TryDequeue(out var item)) recent.Add(item);
            recent.RemoveAll(x => now - x.Ticks > Stopwatch.Frequency * 3 / 2);
            UpdateFocuserState();
            UpdateFocusAid(now);
            UpdateAdcAid(now);
            UpdateIrBalance(now);
            // focale du profil et binning peuvent changer
            RaisePropertyChanged(nameof(ScaleText));
            RaisePropertyChanged(nameof(AiryText));
        }

        private List<FrameAnalysis> Recent(long now, double seconds, Func<FrameAnalysis, bool> keep) =>
            recent.Where(x => now - x.Ticks <= Stopwatch.Frequency * seconds && x.A != null && keep(x.A)).Select(x => x.A).ToList();

        /// <summary>Courbe dans un repère de 240 × 48 : le plus petit en bas, le plus grand en haut (ou l'inverse).</summary>
        private static PointCollection Sparkline(IList<double> values, double floor) {
            var pts = new PointCollection(values.Count);
            if (values.Count > 0) {
                double lo = Math.Min(floor, values.Min()), hi = values.Max();
                if (hi - lo < 1e-9) hi = lo + 1;
                for (int i = 0; i < values.Count; i++) {
                    pts.Add(new System.Windows.Point(i * 240.0 / (HistoryLength - 1), 46 - 44 * (values[i] - lo) / (hi - lo)));
                }
            }
            pts.Freeze();
            return pts;
        }

        #region Mise au point

        private readonly List<double> focusHistory = new List<double>();
        private double focusBest = double.NaN;
        private int? focusBestPosition;

        private string focusText = "Netteté : aperçu arrêté.";
        public string FocusText { get => focusText; private set => SetField(ref focusText, value); }

        private double focusRatio;
        /// <summary>Netteté actuelle rapportée à la meilleure (0 à 1), pour la jauge.</summary>
        public double FocusRatio { get => focusRatio; private set => SetField(ref focusRatio, value); }

        private PointCollection focusPoints;
        public PointCollection FocusPoints { get => focusPoints; private set => SetField(ref focusPoints, value); }

        private void UpdateFocusAid(long now) {
            var v = Recent(now, 0.5, a => a.Valid);
            if (v.Count == 0) {
                FocusText = IsRunning ? "Netteté : aucun objet ne se détache du fond." : "Netteté : aperçu arrêté.";
                return;
            }
            double s = v.Average(a => a.Sharpness);
            focusHistory.Add(s);
            if (focusHistory.Count > HistoryLength) focusHistory.RemoveAt(0);
            // meilleure valeur : seulement moteur à l'arrêt (images floues pendant un déplacement)
            if (!focuserMoving && !focusBusy && (double.IsNaN(focusBest) || s > focusBest)) {
                focusBest = s;
                focusBestPosition = focuserConnected ? focuserPosition : (int?)null;
                CommandManager.InvalidateRequerySuggested();
            }
            double best = double.IsNaN(focusBest) ? s : focusBest;
            FocusRatio = best > 0 ? Clamp(s / best, 0, 1) : 0;
            FocusText = string.Format(Fr, "Netteté {0:0.0} · meilleure {1:0.0}{2} · {3:0} %", s, best,
                focusBestPosition.HasValue ? string.Format(Fr, " (position {0:N0})", focusBestPosition.Value) : "", FocusRatio * 100);
            FocusPoints = Sparkline(focusHistory, focusHistory.Min());
        }

        private void ResetFocus() {
            focusHistory.Clear();
            focusBest = double.NaN;
            focusBestPosition = null;
            FocusPoints = Sparkline(focusHistory, 0);
            FocusRatio = 0;
            CommandManager.InvalidateRequerySuggested();
        }

        // --- Moteur de mise au point (celui de l'onglet Équipement de NINA) ---

        private bool focuserConnected, focuserMoving, focusBusy;
        private int focuserPosition;

        private string focuserText = "Moteur de mise au point : non connecté dans NINA.";
        public string FocuserText { get => focuserText; private set => SetField(ref focuserText, value); }

        public bool FocuserConnected { get => focuserConnected; private set => SetField(ref focuserConnected, value); }

        private bool CanFocus => focuserConnected && !focuserMoving && !focusBusy && !IsRecording;

        public ICommand FocusMoveCommand { get; private set; }
        public ICommand FocusBestCommand { get; private set; }
        public ICommand FocusResetCommand { get; private set; }

        private int focusSmallStep = 10, focusLargeStep = 100;
        public string FocusSmallStepText {
            get => focusSmallStep.ToString(Fr);
            set { if (TryParse(value, out double v)) { focusSmallStep = Math.Max(1, (int)Math.Round(v)); PianetaSettings.FocusSmallStep = focusSmallStep; } RaisePropertyChanged(); }
        }
        public string FocusLargeStepText {
            get => focusLargeStep.ToString(Fr);
            set { if (TryParse(value, out double v)) { focusLargeStep = Math.Max(1, (int)Math.Round(v)); PianetaSettings.FocusLargeStep = focusLargeStep; } RaisePropertyChanged(); }
        }

        private void UpdateFocuserState() {
            bool connected = false, moving = false;
            int position = 0;
            string name = "";
            if (focuserMediator != null) {
                try {
                    var info = Reflect.Call(focuserMediator, "GetInfo");
                    connected = Reflect.Bool(Reflect.Get(info, "Connected"));
                    position = (int)Math.Round(Reflect.Num(Reflect.Get(info, "Position"), 0));
                    moving = Reflect.Bool(Reflect.Get(info, "IsMoving"));
                    name = Reflect.Get(info, "Name") as string ?? "";
                } catch (Exception) {
                    connected = false;
                }
            }
            bool changed = connected != focuserConnected || moving != focuserMoving;
            FocuserConnected = connected;
            focuserMoving = moving;
            focuserPosition = position;
            FocuserText = connected
                ? string.Format(Fr, "Moteur{0} : position {1:N0}{2}", string.IsNullOrWhiteSpace(name) ? "" : " " + name.Trim(), position,
                    moving || focusBusy ? " · en mouvement" : "")
                : "Moteur de mise au point : non connecté dans NINA (onglet Équipement).";
            if (changed) CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>« -2 » : grand pas vers l'intérieur, « -1 » : petit pas, « +1 », « +2 ».</summary>
        private async Task FocusMoveAsync(string code) {
            int steps;
            switch (code) {
                case "-2": steps = -focusLargeStep; break;
                case "-1": steps = -focusSmallStep; break;
                case "+1": steps = focusSmallStep; break;
                case "+2": steps = focusLargeStep; break;
                default: return;
            }
            await MoveFocuserAsync(() => MoveRelativeAsync(steps), string.Format(Fr, "Mise au point : {0:+#;-#} pas", steps));
        }

        /// <summary>Retour à la meilleure position, en arrivant toujours par le même côté (positions croissantes) : avec le miroir
        /// mobile d'un Schmidt-Cassegrain, le sens d'arrivée change l'image ; on repasse donc sous la cible si on est au-dessus.</summary>
        private async Task FocusGoToBestAsync() {
            if (!focusBestPosition.HasValue) return;
            int target = focusBestPosition.Value;
            await MoveFocuserAsync(async () => {
                int overshoot = ApproachOvershoot;   // 0 si NINA compense le jeu (jalon 7)
                if (overshoot > 0 && focuserPosition > target) await MoveAbsoluteAsync(target - overshoot);
                await MoveAbsoluteAsync(target);
            }, string.Format(Fr, "Mise au point : retour à la meilleure position ({0:N0})", target));
        }

        private async Task MoveFocuserAsync(Func<Task> move, string label) {
            if (!CanFocus) return;
            focusBusy = true;
            CommandManager.InvalidateRequerySuggested();
            StatusText = label + "…";
            try {
                await move();
                UpdateFocuserState();
                StatusText = string.Format(Fr, "{0} · position {1:N0}", label, focuserPosition);
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Mise au point impossible : {ex.Message}";
            } finally {
                focusBusy = false;
                UpdateFocuserState();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private async Task MoveRelativeAsync(int steps) {
            try {
                await Reflect.CallAsync(focuserMediator, "MoveFocuserRelative", steps, CancellationToken.None);
            } catch (MissingMethodException) {
                await MoveAbsoluteAsync(focuserPosition + steps);
            }
        }

        private Task MoveAbsoluteAsync(int position) => Reflect.CallAsync(focuserMediator, "MoveFocuser", position, CancellationToken.None);

        #endregion

        #region Aide ADC

        private readonly List<double> adcHistory = new List<double>();
        private double adcMin = double.NaN;

        private bool adcAvailable;
        public bool AdcAvailable { get => adcAvailable; private set => SetField(ref adcAvailable, value); }

        private string adcText = "Écart rouge-bleu : aperçu arrêté.";
        public string AdcText { get => adcText; private set => SetField(ref adcText, value); }

        private string adcTrendText = "";
        public string AdcTrendText { get => adcTrendText; private set => SetField(ref adcTrendText, value); }

        private string adcExpectedText = "";
        public string AdcExpectedText { get => adcExpectedText; private set => SetField(ref adcExpectedText, value); }

        private PointCollection adcPoints;
        public PointCollection AdcPoints { get => adcPoints; private set => SetField(ref adcPoints, value); }

        // Flèche du rouge vers le bleu dans un repère de 100 × 100 centré en (50 ; 50)
        private double adcArrowX = 50, adcArrowY = 50;
        public double AdcArrowX { get => adcArrowX; private set => SetField(ref adcArrowX, value); }
        public double AdcArrowY { get => adcArrowY; private set => SetField(ref adcArrowY, value); }

        public ICommand AdcResetCommand { get; private set; }

        private bool adcColors;
        /// <summary>Aperçu à couleurs renforcées : les franges rouge et bleue de la dispersion ressortent (méthode de Martin Lewis).</summary>
        public bool AdcColors {
            get => adcColors;
            set {
                if (!SetField(ref adcColors, value)) return;
                PianetaSettings.AdcColors = value;
                Volatile.Write(ref saturationCache, value ? 3.0 : 1.0);
            }
        }

        public IReadOnlyList<string> BarlowChoices { get; } = new[] { "Sans Barlow", "Powermate ×2,5", "TeleVue ×3", "Powermate ×5" };

        private static double BarlowFactor(string choice) {
            var m = Regex.Match(choice ?? "", @"×\s*([0-9]+(?:[.,][0-9]+)?)");
            return m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f > 0 ? f : 1;
        }

        private double barlow = 1;
        private string selectedBarlow = "Sans Barlow";
        public string SelectedBarlow {
            get => selectedBarlow;
            set {
                if (value == null || !SetField(ref selectedBarlow, value)) return;
                double old = barlow;
                barlow = BarlowFactor(value);
                PianetaSettings.Barlow = barlow;
                RaisePropertyChanged(nameof(ScaleText));
                RaisePropertyChanged(nameof(AiryText));
                OnBarlowChanged(old, barlow);
            }
        }

        private double FocalLengthMm => Reflect.Num(Reflect.GetPath(profile, "ActiveProfile.TelescopeSettings.FocalLength"), 0);
        private double FocalRatio => Reflect.Num(Reflect.GetPath(profile, "ActiveProfile.TelescopeSettings.FocalRatio"), 0);

        /// <summary>Échelle en secondes d'arc par pixel du capteur (non binné), Barlow comprise ; 0 si inconnue.</summary>
        private double ArcsecPerPixel() {
            double focal = FocalLengthMm;
            return focal > 0 && pixelSizeUm > 0 ? 206.265 * pixelSizeUm / (focal * barlow) : 0;
        }

        public string ScaleText {
            get {
                double s = ArcsecPerPixel();
                return s > 0
                    ? string.Format(Fr, "Échelle : {0:0.000}″/pixel (focale {1:N0} mm{2}, pixels de {3:0.##} µm ; focale du profil NINA)",
                        s, FocalLengthMm, barlow > 1.001 ? " × " + barlow.ToString("0.##", Fr) : "", pixelSizeUm)
                    : "Échelle inconnue : focale du télescope absente du profil NINA, ou taille des pixels inconnue.";
            }
        }

        private void UpdateAdcAid(long now) {
            UpdateExpectedDispersion();
            var bayer = (BayerPattern)Volatile.Read(ref bayerCache);
            if (bayer == BayerPattern.None || IrMode) {
                AdcAvailable = false;
                AdcText = IrMode ? "Aide ADC : désactive le mode IR (il faut les couleurs)." : "Aide ADC : caméra couleur nécessaire.";
                AdcTrendText = "";
                return;
            }
            AdcAvailable = true;
            var v = Recent(now, 1.0, a => a.Valid && a.Color);
            if (v.Count == 0) {
                AdcText = IsRunning ? "Écart rouge-bleu : aucun objet ne se détache du fond." : "Écart rouge-bleu : aperçu arrêté.";
                AdcTrendText = "";
                return;
            }
            // L'écart rouge-bleu n'a de sens que pour un objet isolé sur fond sombre (planète, étoile) : sur une scène qui
            // remplit la zone, il mesure les couleurs de la scène et non la dispersion
            if (v.Count(a => a.Isolated) * 2 < v.Count) {
                AdcText = "Écart rouge-bleu : objet non isolé (il touche le bord de la zone de mesure). Viser une planète ou une étoile sur fond sombre.";
                AdcTrendText = "";
                AdcArrowX = AdcArrowY = 50;
                return;
            }
            v = v.Where(a => a.Isolated).ToList();
            double dx = v.Average(a => a.DxRB), dy = v.Average(a => a.DyRB);
            double d = Math.Sqrt(dx * dx + dy * dy);
            int bin = Math.Max(1, lastFrame?.Binning ?? 1);
            double scale = ArcsecPerPixel() * bin;

            adcHistory.Add(d);
            if (adcHistory.Count > HistoryLength) adcHistory.RemoveAt(0);
            if (double.IsNaN(adcMin) || d < adcMin) adcMin = d;
            AdcPoints = Sparkline(adcHistory, 0);

            AdcText = string.Format(Fr, "Écart rouge-bleu {0:0.00} px{1} · minimum {2:0.00} px",
                d, scale > 0 ? string.Format(Fr, " ({0:0.00}″)", d * scale) : "", adcMin);

            // Tendance sur les 3 dernières secondes
            string trend = "";
            if (adcHistory.Count >= 7) {
                double before = adcHistory.Skip(adcHistory.Count - 7).Take(3).Average();
                double after = adcHistory.Skip(adcHistory.Count - 3).Average();
                double tol = Math.Max(0.05, 0.1 * before);
                trend = after < before - tol ? "en baisse" : (after > before + tol ? "en hausse" : "stable");
            }
            bool atMin = d <= Math.Max(adcMin * 1.15, adcMin + 0.05);
            AdcTrendText = (trend.Length > 0 ? "Écart " + trend : "") + (atMin ? (trend.Length > 0 ? " · " : "") + "au minimum mesuré" : "");

            // Flèche du centroïde rouge vers le centroïde bleu (12 unités par pixel, 45 au plus)
            double k = 12, len = d * k;
            double f = len > 45 ? 45 / len : 1;
            AdcArrowX = 50 - dx * k * f;
            AdcArrowY = 50 - dy * k * f;
        }

        private void UpdateExpectedDispersion() {
            if (telescopeMediator == null) { AdcExpectedText = ""; return; }
            try {
                var info = Reflect.Call(telescopeMediator, "GetInfo");
                bool connected = Reflect.Bool(Reflect.Get(info, "Connected"));
                double alt = Reflect.Num(Reflect.Get(info, "Altitude"), double.NaN);
                if (!connected || double.IsNaN(alt)) {
                    AdcExpectedText = "Dispersion attendue : monture non connectée dans NINA (hauteur de l'objet inconnue).";
                } else if (alt < 5) {
                    AdcExpectedText = string.Format(Fr, "Objet à {0:0}° de hauteur : trop bas pour estimer la dispersion.", alt);
                } else {
                    double disp = Atmosphere.Dispersion(alt, 0.45, 0.65);
                    double scale = ArcsecPerPixel() * Math.Max(1, lastFrame?.Binning ?? 1);
                    AdcExpectedText = string.Format(Fr, "Dispersion atmosphérique attendue à {0:0}° de hauteur : {1:0.0}″ entre 450 et 650 nm{2}.",
                        alt, disp, scale > 0 ? string.Format(Fr, ", soit {0:0.0} px", disp / scale) : "");
                }
            } catch (Exception) {
                AdcExpectedText = "";
            }
        }

        #endregion

        #region Mode IR

        public IReadOnlyList<string> IrFilters { get; } = new[] {
            "IR610 (610 nm)", "IR642 (642 nm)", "IR685 (685 nm)", "IR742 (742 nm)", "IR807 (807 nm)", "IR850 (850 nm)", "CH4 (889 nm)"
        };

        private string selectedIrFilter = "IR685 (685 nm)";
        /// <summary>Filtre IR utilisé : sa longueur d'onde sert aux calculs (disque d'Airy, puis collimation).</summary>
        public string SelectedIrFilter {
            get => selectedIrFilter;
            set {
                string old = selectedIrFilter;
                if (value == null || !SetField(ref selectedIrFilter, value)) return;
                PianetaSettings.IrFilter = value;
                RaisePropertyChanged(nameof(AiryText));
                OnSimOpticsChanged();
                // le nom de filtre de l'enregistrement suit, s'il était vide ou reprenait l'ancien filtre IR
                if (irMode && (string.IsNullOrWhiteSpace(FilterName) || FilterName == ShortIrName(old))) FilterName = ShortIrName(value);
            }
        }

        private static string ShortIrName(string filter) => (filter ?? "").Split(' ')[0];

        /// <summary>Longueur d'onde de travail en nm : celle du filtre IR en mode IR, 550 nm sinon.</summary>
        public double WavelengthNm {
            get {
                if (!irMode) return 550;
                var m = Regex.Match(selectedIrFilter ?? "", @"\((\d+)\s*nm\)");
                return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 685;
            }
        }

        /// <summary>Rayon du disque d'Airy (premier anneau sombre) : 1,22 λ / D.</summary>
        public string AiryText {
            get {
                double focal = FocalLengthMm, ratio = FocalRatio;
                // le profil NINA laisse « NaN » quand la valeur n'est pas renseignée
                if (!(focal > 0) || !(ratio > 0))
                    return "Disque d'Airy : renseigner la focale et le rapport F/D du télescope dans le profil NINA pour connaître son diamètre.";
                double d = focal / ratio;
                double arcsec = 1.22 * WavelengthNm * 1e-9 / (d * 1e-3) * 206264.8;
                double scale = ArcsecPerPixel() * Math.Max(1, lastFrame?.Binning ?? 1);
                return string.Format(Fr, "Disque d'Airy à {0:0} nm, rayon du premier anneau sombre : {1:0.00}″{2} (télescope de {3:0} mm)",
                    WavelengthNm, arcsec, scale > 0 ? string.Format(Fr, " = {0:0.0} px", arcsec / scale) : "", d);
            }
        }

        private bool irEqualize;
        /// <summary>Égalise les couleurs de la matrice à l'affichage (mode IR) ; les données enregistrées ne changent pas.</summary>
        public bool IrEqualize {
            get => irEqualize;
            set {
                if (!SetField(ref irEqualize, value)) return;
                PianetaSettings.IrEqualize = value;
                if (!value) irGainsCache = null;
            }
        }

        private string irBalanceText = "";
        public string IrBalanceText { get => irBalanceText; private set => SetField(ref irBalanceText, value); }

        private string irBalanceWarning = "";
        public string IrBalanceWarning { get => irBalanceWarning; private set => SetField(ref irBalanceWarning, value); }

        private void UpdateIrBalance(long now) {
            var bayer = (BayerPattern)Volatile.Read(ref bayerCache);
            if (bayer == BayerPattern.None) {
                IrBalanceText = "Équilibre des canaux : caméra monochrome.";
                IrBalanceWarning = "";
                irGainsCache = null;
                return;
            }
            var v = Recent(now, 1.0, a => a.Valid && a.Color);
            if (v.Count == 0) {
                IrBalanceText = IsRunning ? "Équilibre des canaux : aucun objet ne se détache du fond." : "Équilibre des canaux : aperçu arrêté.";
                IrBalanceWarning = "";
                return;
            }
            double r = v.Average(a => a.MeanR), g = v.Average(a => a.MeanG), b = v.Average(a => a.MeanB);
            double mx = Math.Max(r, Math.Max(g, b));
            if (mx <= 0 || r <= 0 || g <= 0 || b <= 0) {
                IrBalanceText = "Équilibre des canaux : une couleur ne se détache pas du fond (objet trop faible pour elle).";
                IrBalanceWarning = "";
                irGainsCache = null;
                return;
            }
            double spread = 1 - Math.Min(r, Math.Min(g, b)) / mx;
            IrBalanceText = string.Format(Fr, "Canaux sur l'objet : R {0:0.00} · V {1:0.00} · B {2:0.00} (écart {3:0} %)", r / mx, g / mx, b / mx, spread * 100);
            IrBalanceWarning = irMode && spread > 0.10
                ? "Écart de plus de 10 % : en monochrome, la grille de la matrice restera visible sur la vidéo. Préférer un filtre plus long (742 nm ou plus), ou désactiver le mode IR pour enregistrer en Bayer et passer en monochrome après l'empilement."
                : "";
            irGainsCache = irEqualize
                ? new[] { Math.Min(4, mx / r), Math.Min(4, mx / g), Math.Min(4, mx / b), v.Average(a => a.BgR), v.Average(a => a.BgG), v.Average(a => a.BgB) }
                : null;
        }

        #endregion
    }
}
