using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>
    /// Jalon 9a : profils par objet (choisir l'objet applique son profil ; le quitter ou lancer un enregistrement y range les
    /// réglages du moment) et suivi de planète (planète maintenue au centre de la zone par petites impulsions à la monture,
    /// avec la calibration de la monture de la collimation). Le simulateur propose une scène « Jupiter » qui dérive.
    /// </summary>
    public sealed partial class PianetaViewModel {

        #region Profils par objet

        public ICommand SaveProfileCommand { get; private set; }
        public ICommand DefaultProfileCommand { get; private set; }

        private string profileText = "";
        public string ProfileText { get => profileText; private set => SetField(ref profileText, value); }

        /// <summary>Objet choisi dans la liste (le profil s'applique tout de suite) ; un nom tapé s'applique en quittant le champ.</summary>
        public string SelectedObjectChoice {
            get => ObjectChoices.Contains(objectName) ? objectName : null;
            set { if (!string.IsNullOrEmpty(value) && value != objectName) ObjectName = value; }
        }

        /// <summary>Réglages du moment, sous forme de profil.</summary>
        private ObjectProfile CurrentProfile() => new ObjectProfile {
            Roi = selectedRoi,
            Binning = Math.Max(1, selectedBin),
            Raw16 = selectedFormat == Format16,
            ExposureMs = exposureMs,
            Gain = CanSetGain ? Gain : double.NaN,
            AutoMode = selectedAutoMode,
            AutoTarget = autoTarget,
            LimitMode = selectedLimitMode,
            LimitValue = limitValue,
            FileFormat = selectedFileFormat == FormatAvi ? "AVI" : "SER",
            FilterName = filterName,
            IrMode = irMode,
            Barlow = barlow,
            Track = trackPlanet
        };

        private static ObjectProfile ProfileFor(string obj) =>
            ObjectProfile.Parse(PianetaSettings.GetProfile(obj)) ?? ObjectProfile.Default(PianetaSettings.ObjectKey(obj));

        private void SaveProfile(string obj) {
            if (string.IsNullOrWhiteSpace(obj)) return;
            PianetaSettings.SetProfile(obj, ProfileToSave(obj).Serialize());
        }

        /// <summary>
        /// Profil à ranger : les réglages du moment, sauf ceux que Pianeta ne connaît pas sans caméra (zones, binning, gain),
        /// repris du profil existant (0.9.1 : sans caméra, la zone était enregistrée en « Plein capteur »).
        /// </summary>
        private ObjectProfile ProfileToSave(string obj) {
            var p = CurrentProfile();
            var old = ProfileFor(obj);
            if (RoiChoices.Count == 0) p.Roi = old?.Roi;
            if (BinChoices.Count == 0) p.Binning = old?.Binning ?? 1;
            if (double.IsNaN(p.Gain) && old != null) p.Gain = old.Gain;
            return p;
        }

        /// <summary>Objet changé : les réglages du moment vont au profil de l'ancien objet, celui du nouveau s'applique.</summary>
        private void OnObjectChanged(string oldName, string newName) {
            if (loading || IsRecording) return;
            SaveProfile(oldName);
            var p = ProfileFor(newName);
            if (p == null) {
                ProfileText = string.Format(Fr, "Pas encore de profil pour « {0} » : les réglages actuels lui seront retenus.", newName);
                return;
            }
            ApplyProfile(p, newName, PianetaSettings.GetProfile(newName).Length == 0);
        }

        private void ApplyProfile(ObjectProfile p, string obj, bool isDefault) {
            if (p == null || IsRecording) return;
            loading = true;
            try {
                if (!string.IsNullOrEmpty(p.Roi) && RoiChoices.Contains(p.Roi)) SelectedRoi = p.Roi;
                if (BinChoices.Contains(p.Binning)) SelectedBin = p.Binning;
                SelectedFormat = p.Raw16 ? Format16 : Format8;                 // avant le format de fichier (AVI : 8 bits)
                if (p.FileFormat == "AVI" || p.FileFormat == "SER") SelectedFileFormat = p.FileFormat == "AVI" ? FormatAvi : FormatSer;
                if (!double.IsNaN(p.ExposureMs)) ExposureMs = p.ExposureMs;
                if (!double.IsNaN(p.Gain) && CanSetGain) Gain = p.Gain;
                if (p.AutoMode == AutoPlanet || p.AutoMode == AutoMoon) SelectedAutoMode = p.AutoMode;
                if (!double.IsNaN(p.AutoTarget)) AutoTarget = p.AutoTarget;
                if (p.LimitMode != null && LimitModes.Contains(p.LimitMode)) SelectedLimitMode = p.LimitMode;
                if (!double.IsNaN(p.LimitValue) && p.LimitValue > 0) {
                    limitValue = p.LimitValue;
                    PianetaSettings.LimitValue = limitValue;
                    RaisePropertyChanged(nameof(LimitValueText));
                    RaisePropertyChanged(nameof(RepeatHint));
                }
                if (p.FilterName != null) FilterName = p.FilterName;
                if (p.IrMode.HasValue) IrMode = p.IrMode.Value;
                if (!double.IsNaN(p.Barlow)) {
                    string label = BarlowChoices.FirstOrDefault(c => Math.Abs(BarlowFactor(c) - p.Barlow) < 0.01);
                    if (label != null) SelectedBarlow = label;
                }
                TrackPlanet = p.Track;
            } finally {
                loading = false;
            }
            // réglages que « loading » n'a pas enregistrés
            PianetaSettings.Roi = selectedRoi;
            PianetaSettings.Binning = selectedBin;
            PianetaSettings.ExposureMs = exposureMs;
            if (CanSetGain) PianetaSettings.Gain = Gain;
            ApplySettings();
            ProfileText = string.Format(Fr, "Profil « {0} »{1} appliqué : {2}.", obj, isDefault ? " (valeurs de départ)" : "", p.Describe());
        }

        #endregion

        #region Simulateur : scène planète

        private const string SceneStar = "Étoile (collimation)";
        private const string SceneJupiter = "Jupiter (suivi de planète)";
        private const string SceneMask = "Étoile + masque tri-Bahtinov";

        public IReadOnlyList<string> SimScenes { get; } = new[] { SceneStar, SceneMask, SceneJupiter };

        public string SelectedSimScene {
            get => simSettings.Scene == SimScene.Jupiter ? SceneJupiter : simSettings.Scene == SimScene.TriBahtinov ? SceneMask : SceneStar;
            set {
                if (value == null) return;
                bool toMask = value == SceneMask && simSettings.Scene != SimScene.TriBahtinov;
                SetSim(s => s.Scene = value == SceneJupiter ? SimScene.Jupiter : value == SceneMask ? SimScene.TriBahtinov : SimScene.Star, nameof(SelectedSimScene));
                RaisePropertyChanged(nameof(IsPlanetScene));
                RaisePropertyChanged(nameof(IsMaskScene));
                MaskStretch = value == SceneMask;      // aigrettes visibles dans l'aperçu
                // 0.10.4 : le masque s'utilise au foyer ; en passant à cette scène, l'étoile y est mise (le diamètre du donut de la
                // scène Étoile, 60 px = 5 λ, la laissait hors de portée de la mesure). On peut le changer ensuite.
                if (toMask && simSettings.DonutDiameterPx > 0) SimDiameterText = "0";
            }
        }

        public bool IsPlanetScene => simSettings.Scene == SimScene.Jupiter;
        public bool IsMaskScene => simSettings.Scene == SimScene.TriBahtinov;

        /// <summary>Orientation du masque simulé (angle de position de l'axe d'un secteur, degrés).</summary>
        public string SimMaskRotText {
            get => SimNumber(simSettings.MaskRotDeg);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.MaskRotDeg = ((v % 360) + 360) % 360, nameof(SimMaskRotText)); else RaisePropertyChanged(); }
        }

        public string SimPlanetText {
            get => SimNumber(simSettings.PlanetArcsec);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.PlanetArcsec = Clamp(v, 3, 2000), nameof(SimPlanetText)); else RaisePropertyChanged(); }
        }

        public string SimDriftText {
            get => SimNumber(simSettings.DriftArcsecPerMin);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.DriftArcsecPerMin = Clamp(v, 0, 300), nameof(SimDriftText)); else RaisePropertyChanged(); }
        }

        public string SimPeText {
            get => SimNumber(simSettings.PeriodicArcsec);
            set { if (TryParseAny(value, out double v)) SetSim(s => s.PeriodicArcsec = Clamp(v, 0, 300), nameof(SimPeText)); else RaisePropertyChanged(); }
        }

        #endregion

        #region Suivi de planète

        public ICommand TrackCalibrateCommand { get; private set; }

        private bool trackPlanet;
        /// <summary>Suivi en marche : la planète est ramenée au centre de la zone dès qu'elle s'en écarte de plus de la tolérance.</summary>
        public bool TrackPlanet {
            get => trackPlanet;
            set {
                if (!SetField(ref trackPlanet, value)) return;
                PianetaSettings.TrackPlanet = value;
                while (planetPos.TryDequeue(out _)) { }
                trackErrors.Clear();
                TrackPoints = new PointCollection();
                TrackStats = "";
                trackScaleMax = 40;
                trackCorrections = 0;
                TrackText = value ? "Suivi demandé : il démarre avec l'aperçu." : "Suivi arrêté.";
            }
        }

        public string TrackDeadbandText {
            get => PianetaSettings.TrackDeadband.ToString("0.#", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.TrackDeadband = Clamp(v, 1, 200); RaisePropertyChanged(); RaisePropertyChanged(nameof(TrackDeadbandY)); }
        }

        public string TrackAggressivenessText {
            get => PianetaSettings.TrackAggressiveness.ToString("0", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.TrackAggressiveness = Clamp(v, 10, 100); RaisePropertyChanged(); }
        }

        private string trackText = "";
        public string TrackText { get => trackText; private set => SetField(ref trackText, value); }

        private string trackStats = "";
        public string TrackStats { get => trackStats; private set => SetField(ref trackStats, value); }

        private PointCollection trackPoints = new PointCollection();
        /// <summary>Écart au centre sur les 2 dernières minutes (240 × 48 ; 4 px par seconde).</summary>
        public PointCollection TrackPoints { get => trackPoints; private set => SetField(ref trackPoints, value); }

        private double trackScaleMax = 40;
        public double TrackDeadbandY => 46 - 44 * Math.Min(1, PianetaSettings.TrackDeadband / trackScaleMax);

        private readonly ConcurrentQueue<(long Ticks, PlanetLocator.Result R)> planetPos = new ConcurrentQueue<(long, PlanetLocator.Result)>();
        private readonly List<(DateTime Time, double Error)> trackErrors = new List<(DateTime, double)>();
        private DispatcherTimer trackTimer;
        private bool trackBusy;
        private long trackSince;            // positions antérieures écartées (impulsion en cours)
        private int trackCorrections;

        private void InitPlanet() {
            SaveProfileCommand = new PianetaCommand(_ => {
                SaveProfile(objectName);
                ProfileText = string.Format(Fr, "Profil « {0} » enregistré : {1}.", objectName, ProfileToSave(objectName).Describe());
            }, _ => !string.IsNullOrWhiteSpace(objectName));
            DefaultProfileCommand = new PianetaCommand(_ => {
                var p = ObjectProfile.Default(PianetaSettings.ObjectKey(objectName));
                if (p == null) { ProfileText = string.Format(Fr, "Pas de valeurs de départ pour « {0} ».", objectName); return; }
                PianetaSettings.SetProfile(objectName, "");
                ApplyProfile(p, objectName, true);
            }, _ => !string.IsNullOrWhiteSpace(objectName) && !IsRecording);
            TrackCalibrateCommand = new PianetaCommand(async _ => await RunActionAsync(ct => CalibrateMountAsync(ct), "Monture calibrée : le suivi peut corriger."),
                _ => CanAct);
            trackPlanet = PianetaSettings.TrackPlanet;
            trackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            trackTimer.Tick += async (s, e) => await TrackTickAsync();
            trackTimer.Start();
        }

        /// <summary>Image reçue (fil de rendu, 30 par seconde au plus) : position de la planète, si le suivi est en marche.</summary>
        private void TrackPlanetFrame(Frame frame) {
            if (!trackPlanet) return;
            var r = PlanetLocator.Find(frame);
            if (!r.Ok) return;
            planetPos.Enqueue((Stopwatch.GetTimestamp(), r));
            while (planetPos.Count > 300 && planetPos.TryDequeue(out _)) { }
        }

        /// <summary>Chaque seconde : position moyenne de la planète sur la dernière seconde, correction si elle sort de la tolérance.</summary>
        private async Task TrackTickAsync() {
            if (!trackPlanet || trackBusy) return;
            if (!IsRunning) { TrackText = "Suivi en attente de l'aperçu."; return; }
            if (actionRunning || assistantRunning || guideRunning) { TrackText = "Suivi suspendu pendant la collimation."; return; }
            trackBusy = true;
            try {
                long now = Stopwatch.GetTimestamp(), from = Math.Max(trackSince, now - Stopwatch.Frequency);
                var pts = planetPos.Where(p => p.Ticks >= from).Select(p => p.R).ToList();
                if (pts.Count < 3) { TrackText = "Planète introuvable dans l'image (trop faible, hors champ ?)."; return; }
                double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y), cov = pts.Average(p => p.Coverage);
                var c = FrameCenter();
                double ex = c.X - mx, ey = c.Y - my, dist = Math.Sqrt(ex * ex + ey * ey);
                double scale = ArcsecPerSensorPx((engine as SimulatorEngine)?.Settings);
                AddTrackError(dist);
                string where = string.Format(Fr, "écart {0:0.0} px{1}", dist, scale > 0 ? string.Format(Fr, " ({0:0.0}″)", dist * scale) : "");
                if (cov > 0.6) { TrackText = "Objet plus grand que la zone : suivi sans effet (Lune ?)."; return; }
                if (dist <= PianetaSettings.TrackDeadband) {
                    TrackText = string.Format(Fr, "Planète centrée : {0} (tolérance {1:0} px).", where, PianetaSettings.TrackDeadband);
                    return;
                }
                var mount = Mount;
                if (mount == null || !mount.Available) { TrackText = "Monture non connectée dans NINA : " + where + ", pas de correction."; return; }
                if (mountCalibration == null || !mountCalibration.Valid) { TrackText = "Monture non calibrée (« Calibrer la monture ») : " + where + ", pas de correction."; return; }
                var cal = mountCalibration.ForPier(mount.PierSide);
                double k = PianetaSettings.TrackAggressiveness / 100;
                var (raMs, decMs) = cal.Solve(k * ex, k * ey);
                int ra = (int)Math.Round(Math.Max(-2000, Math.Min(2000, raMs))), dec = (int)Math.Round(Math.Max(-2000, Math.Min(2000, decMs)));
                if (Math.Abs(ra) >= 10) await PulseAsync(mount, ra > 0 ? PulseDir.West : PulseDir.East, Math.Abs(ra), CancellationToken.None);
                if (Math.Abs(dec) >= 10) await PulseAsync(mount, dec > 0 ? PulseDir.North : PulseDir.South, Math.Abs(dec), CancellationToken.None);
                await Task.Delay(300);
                trackSince = Stopwatch.GetTimestamp();     // positions pendant l'impulsion écartées
                trackCorrections++;
                TrackText = string.Format(Fr, "Correction : {0} ; AD {1} ms {2}, Déc {3} ms {4}.", where,
                    Math.Abs(ra), ra >= 0 ? "Ouest" : "Est", Math.Abs(dec), dec >= 0 ? "Nord" : "Sud");
            } catch (Exception err) {
                Logger.Error(err);
                TrackText = "Suivi : " + err.Message;
            } finally {
                trackBusy = false;
            }
        }

        private void AddTrackError(double dist) {
            var now = DateTime.UtcNow;
            trackErrors.Add((now, dist));
            trackErrors.RemoveAll(e => (now - e.Time).TotalSeconds > 120);
            trackScaleMax = Math.Max(4 * PianetaSettings.TrackDeadband, trackErrors.Max(e => e.Error) * 1.1);
            var pts = new PointCollection();
            foreach (var e in trackErrors)
                pts.Add(new Point(240 - 2 * (now - e.Time).TotalSeconds, 46 - 44 * Math.Min(1, e.Error / trackScaleMax)));
            pts.Freeze();
            TrackPoints = pts;
            RaisePropertyChanged(nameof(TrackDeadbandY));
            var last = trackErrors.Where(e => (now - e.Time).TotalSeconds <= 60).Select(e => e.Error).ToList();
            TrackStats = string.Format(Fr, "Dernière minute : écart moyen {0:0.0} px, maximal {1:0.0} px ; {2} correction{3} depuis le début du suivi. Échelle du graphique : {4:0} px.",
                last.Average(), last.Max(), trackCorrections, trackCorrections > 1 ? "s" : "", trackScaleMax);
        }

        #endregion
    }
}
