using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Processing;
using Pianeta.Core.Recording;
using Pianeta.Core.Stacking;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>
    /// Fenêtre Empilement (jalon E1) : ouvrir une vidéo SER ou AVI, mesurer la qualité de chaque image, aligner,
    /// empiler les meilleures, retoucher rapidement pour juger le résultat, enregistrer en 16 bits.
    /// </summary>
    public sealed class StackViewModel : INotifyPropertyChanged, IDisposable {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private const string ColorAuto = "Automatique";
        private const string ColorMono = "Monochrome";
        private const string ColorIr = "Monochrome (IR, matrice égalisée)";

        private VideoSource source;
        private StackAnalysis analysis;
        private StackResult result;
        private float[] retouched;
        private CancellationTokenSource cts;
        private readonly DispatcherTimer retouchTimer;
        private readonly object frameGate = new object();
        private FrameReader frameReader;
        private int frameRequest;
        private int retouchVersion;
        private string lastSavedPath;

        public FoldStates Folds { get; } = new FoldStates(() => PianetaSettings.StackSections, v => PianetaSettings.StackSections = v,
                                                          new[] { "StkVideo", "StkSeries", "StkColor", "StkAnalyse", "StkStack", "StkRetouch", "StkSave" });

        public StackViewModel() {
            selectedColor = ColorChoices.Contains(PianetaSettings.StackColor) ? PianetaSettings.StackColor : ColorAuto;
            noiseSigma = Clamp(PianetaSettings.StackNoiseSigma, 1, 6);
            keepPercent = Clamp(PianetaSettings.StackKeepPercent, 1, 100);
            normalize = PianetaSettings.StackNormalize;
            derotate = PianetaSettings.StackDerotate;
            localAlign = PianetaSettings.StackLocalAlign;
            localBox = Math.Round(Clamp(PianetaSettings.StackLocalBox, 32, 128) / 8) * 8;
            selectedFormat = FormatChoices.Contains(PianetaSettings.StackFormat) ? PianetaSettings.StackFormat : FormatChoices[0];
            saveRetouched = PianetaSettings.StackSaveRetouched;
            retouchOn = PianetaSettings.RetouchOn;
            balance = PianetaSettings.RetouchBalance;
            strength = Clamp(PianetaSettings.RetouchStrength, 0, 300);
            scale = Clamp(PianetaSettings.RetouchScale, 0.5, 4);

            retouchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            retouchTimer.Tick += async (s, e) => { retouchTimer.Stop(); await RefreshRetouchAsync(); };

            // 1.8.2 : liste des vidéos de la fenêtre (StackWindow), sinon la boîte de dialogue de Windows
            OpenCommand = new PianetaCommand(_ => { if (BrowseRequested != null) BrowseRequested(); else Browse(); }, _ => Idle);
            OpenLastCommand = new PianetaCommand(_ => Load(PianetaSettings.LastVideo), _ => Idle && HasLastVideo);
            AnalyzeCommand = new PianetaCommand(async _ => await AnalyzeAsync(), _ => Idle && source != null);
            StackCommand = new PianetaCommand(async _ => await StackAsync(), _ => Idle && source != null);
            CancelCommand = new PianetaCommand(_ => { batchCancel = true; cts?.Cancel(); }, _ => IsBusy || batchRunning);
            SaveCommand = new PianetaCommand(async _ => await SaveAsync(), _ => Idle && result != null);
            OpenFolderCommand = new PianetaCommand(_ => OpenFolder(), _ => !string.IsNullOrEmpty(lastSavedPath) || source != null);
            ProcessCommand = new PianetaCommand(_ => SendToProcessing(), _ => Idle && result != null);
            // jalon E3 : série de vidéos
            SeriesAddCommand = new PianetaCommand(_ => BrowseSeries(), _ => Idle);
            SeriesLastCommand = new PianetaCommand(_ => SetSeries(LastSeries(), false), _ => Idle && LastSeries().Count > 0);
            SeriesClearCommand = new PianetaCommand(_ => ClearSeries(), _ => Idle && Series.Count > 0);
            SeriesRemoveCommand = new PianetaCommand(p => RemoveSeries(p as SeriesItem), _ => Idle);
            SeriesRunCommand = new PianetaCommand(async _ => await RunSeriesAsync(), _ => Idle && Series.Count > 0);
            SeriesDerotCommand = new PianetaCommand(_ => SeriesDerotation(), _ => Idle && SeriesOutputs().Count >= 2);
            StatusText = "Ouvre une vidéo SER ou AVI (bouton « Ouvrir une vidéo » ou « Dernière vidéo », celle que Pianeta vient d'enregistrer).";
        }

        // ---------------- Commandes ----------------

        public ICommand OpenCommand { get; }
        public ICommand OpenLastCommand { get; }
        public ICommand AnalyzeCommand { get; }
        public ICommand StackCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand OpenFolderCommand { get; }
        /// <summary>Jalon T1 : envoie l'empilement brut à la fenêtre Traitement.</summary>
        public ICommand ProcessCommand { get; }
        public ICommand SeriesAddCommand { get; }
        public ICommand SeriesLastCommand { get; }
        public ICommand SeriesClearCommand { get; }
        public ICommand SeriesRemoveCommand { get; }
        public ICommand SeriesRunCommand { get; }
        public ICommand SeriesDerotCommand { get; }

        /// <summary>Ni calcul ni série en cours.</summary>
        private bool Idle => !IsBusy && !batchRunning;
        internal bool IsIdle => Idle;

        /// <summary>1.8.2 : « Ouvrir une vidéo… » demande la liste des vidéos à la fenêtre.</summary>
        public event Action BrowseRequested;

        /// <summary>Chemin de la vidéo affichée, ou null.</summary>
        internal string VideoPath => source?.Path;

        private static bool HasLastVideo {
            get {
                try { string p = PianetaSettings.LastVideo; return !string.IsNullOrEmpty(p) && File.Exists(p); } catch (Exception) { return false; }
            }
        }

        public string LastVideoText {
            get {
                string p = PianetaSettings.LastVideo;
                return string.IsNullOrEmpty(p) ? "Aucune vidéo enregistrée par Pianeta pour l'instant." : "Dernière vidéo enregistrée par Pianeta : " + Path.GetFileName(p);
            }
        }

        // ---------------- Vidéo ----------------

        private string videoName = "Aucune vidéo";
        public string VideoName { get => videoName; private set => Set(ref videoName, value); }

        private string videoInfo = "";
        public string VideoInfo { get => videoInfo; private set => Set(ref videoInfo, value); }

        public bool HasVideo => source != null;

        private void Browse() {
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Vidéo à empiler",
                Filter = "Vidéos planétaires (*.ser;*.avi)|*.ser;*.avi|SER (*.ser)|*.ser|AVI (*.avi)|*.avi",
                CheckFileExists = true
            };
            try {
                string dir = source != null ? Path.GetDirectoryName(source.Path)
                    : !string.IsNullOrEmpty(PianetaSettings.LastVideo) ? Path.GetDirectoryName(PianetaSettings.LastVideo)
                    : PianetaSettings.RecordFolder;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            } catch (Exception) { }
            if (dlg.ShowDialog() == true) Load(dlg.FileName);
        }

        /// <summary>Ouvre une vidéo (fenêtre Empilement, bouton « Empiler la dernière vidéo » de l'onglet Acquisition).</summary>
        public void Load(string path) {
            if (string.IsNullOrWhiteSpace(path)) return;
            if (IsBusy) { StatusText = "Un calcul est en cours : annule-le avant d'ouvrir une autre vidéo."; return; }
            VideoSource s;
            try {
                s = VideoSource.Open(path);
            } catch (Exception ex) {
                StatusText = $"Ouverture impossible : {ex.Message}";
                return;
            }
            CloseSource();
            source = s;
            analysis = null;
            result = null;
            retouched = null;
            VideoName = Path.GetFileName(path);
            VideoInfo = Describe(s);
            var guess = PlanetGrid.PlanetFromName(VideoName);
            if (guess.HasValue) { derotPlanet = DerotPlanetNames[(int)guess.Value]; Raise(nameof(DerotPlanet)); }
            UpdateDerotInfo();
            AnalysisText = "";
            SavedText = "";
            lastSavedPath = null;
            frameIndex = 0;
            Raise(nameof(FrameIndex));
            Raise(nameof(FrameMax));
            Raise(nameof(HasVideo));
            Raise(nameof(HasStack));
            Raise(nameof(LocalInfo));
            Raise(nameof(ColorEditable));
            UpdateColorHint();
            UpdateKeep();
            UpdateCurves();
            ShowStack = false;
            RenderFrame();
            StatusText = $"{VideoName} : {s.FrameCount:N0} images. Clique sur « Analyser et empiler ».";
            CommandManager.InvalidateRequerySuggested();
        }

        private static string Describe(VideoSource s) {
            string layout = s.Layout switch {
                VideoLayout.Rgb => "couleur RVB",
                VideoLayout.Bgr => "couleur (déjà dématricée)",
                VideoLayout.Bayer => "brute Bayer " + s.Bayer,
                _ => "monochrome (ou Bayer non indiqué)"
            };
            var lines = new List<string> {
                string.Format(Fr, "{0} · {1} × {2} · {3} · {4} bits · {5:N0} images", s.Format, s.Width, s.Height, layout, s.BitDepth, s.FrameCount)
            };
            var parts = new List<string>();
            if (s.TimesUtc != null && s.FrameCount > 1) {
                double span = (s.TimesUtc[s.FrameCount - 1] - s.TimesUtc[0]).TotalSeconds;
                parts.Add(string.Format(Fr, "durée {0:0.0} s", span));
            }
            if (!double.IsNaN(s.Fps)) parts.Add(string.Format(Fr, "{0:0.#} i/s", s.Fps));
            if (s.StartUtc > DateTime.MinValue) parts.Add("début " + s.StartUtc.ToString("dd/MM/yyyy HH:mm:ss", Fr) + " UT");
            if (parts.Count > 0) lines.Add(Capitalize(string.Join(" · ", parts)));
            var who = new List<string>();
            if (!string.IsNullOrWhiteSpace(s.Camera)) who.Add("Caméra : " + s.Camera);
            if (!string.IsNullOrWhiteSpace(s.Telescope)) who.Add("télescope : " + s.Telescope);
            if (!string.IsNullOrWhiteSpace(s.Observer)) who.Add("observateur : " + s.Observer);
            if (who.Count > 0) lines.Add(Capitalize(string.Join(" · ", who)));
            if (!string.IsNullOrEmpty(s.CaptureSettings)) lines.Add("Réglages FireCapture : " + s.CaptureSettings);   // 1.7.1
            if (!string.IsNullOrEmpty(s.Notice)) lines.Add(s.Notice);
            return string.Join(Environment.NewLine, lines);
        }

        private static string Capitalize(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], Fr) + s.Substring(1);

        // ---------------- Couleur ----------------

        public IReadOnlyList<string> ColorChoices { get; } = new[] { ColorAuto, ColorMono, ColorIr, "RGGB", "BGGR", "GRBG", "GBRG" };

        private string selectedColor;
        public string SelectedColor {
            get => selectedColor;
            set {
                if (!Set(ref selectedColor, value ?? ColorAuto)) return;
                PianetaSettings.StackColor = selectedColor;
                UpdateColorHint();
                UpdateStaleText();
                if (!ShowStack) RenderFrame();
            }
        }

        public bool ColorEditable => source != null && source.Planes == 1;

        private string colorHint = "";
        public string ColorHint { get => colorHint; private set => Set(ref colorHint, value); }

        private StackColor ColorOption => selectedColor switch {
            ColorMono => StackColor.Mono,
            ColorIr => StackColor.MonoEqualized,
            "RGGB" => StackColor.RGGB,
            "BGGR" => StackColor.BGGR,
            "GRBG" => StackColor.GRBG,
            "GBRG" => StackColor.GBRG,
            _ => StackColor.Auto
        };

        private void UpdateColorHint() {
            var s = source;
            if (s == null) { ColorHint = ""; return; }
            if (s.Planes == 3) { ColorHint = "Vidéo déjà en couleur : le réglage ne s'applique pas."; return; }
            StackEngine.Resolve(s, ColorOption, out var p, out bool eq);
            string found = s.Bayer != BayerPattern.None
                ? $"Le fichier indique la matrice {s.Bayer}."
                : (s.Format == "AVI" ? "L'AVI n'indique pas la matrice : choisis-la si la caméra est en couleur (RGGB pour l'ASI224MC et la SV605CC)."
                                     : "Le fichier est déclaré monochrome.");
            string used = eq ? "Empilement en monochrome, cases de la matrice égalisées (filtre IR sur caméra couleur)."
                : p != BayerPattern.None ? $"Empilement en couleur, matrice {p}." : "Empilement en monochrome.";
            ColorHint = found + " " + used;
        }

        // ---------------- Analyse ----------------

        private double noiseSigma;
        public double NoiseSigma {
            get => noiseSigma;
            set {
                if (!Set(ref noiseSigma, Math.Round(Clamp(value, 1, 6) * 2) / 2)) return;
                PianetaSettings.StackNoiseSigma = noiseSigma;
                Raise(nameof(NoiseText));
                UpdateStaleText();
            }
        }

        public string NoiseText => string.Format(Fr, "{0:0.0} px", noiseSigma);

        private string analysisText = "";
        public string AnalysisText { get => analysisText; private set => Set(ref analysisText, value); }

        private StackOptions CurrentOptions() => new StackOptions { Color = ColorOption, NoiseSigma = noiseSigma };

        private bool AnalysisCurrent => analysis != null && ReferenceEquals(analysis.Source, source) && analysis.Options.SameAs(CurrentOptions());

        private void UpdateStaleText() {
            if (analysis == null) return;
            AnalysisText = Summarize(analysis) + (AnalysisCurrent ? "" : Environment.NewLine + "Réglage changé : l'analyse sera refaite au prochain empilement.");
        }

        private async Task<bool> AnalyzeAsync() {
            var s = source;
            if (s == null || IsBusy) return false;
            var opt = CurrentOptions();
            var token = BeginBusy();
            var progress = new Progress<StackProgress>(p => { ProgressValue = 100 * p.Fraction; StatusText = p.Phase; });
            var watch = Stopwatch.StartNew();
            try {
                var a = await Task.Run(() => StackEngine.Analyze(s, opt, progress, token), token);
                if (!ReferenceEquals(s, source)) return false;
                analysis = a;
                result = null;
                retouched = null;
                Raise(nameof(HasStack));
            Raise(nameof(LocalInfo));
                AnalysisText = Summarize(a);
                UpdateDerotInfo();   // jalon T4b : le rayon du disque est connu
                UpdateKeep();
                UpdateCurves();
                StatusText = string.Format(Fr, "Analyse terminée en {0:0.0} s : {1:N0} images utilisables sur {2:N0}.", watch.Elapsed.TotalSeconds, a.Order.Length, s.FrameCount);
                return true;
            } catch (OperationCanceledException) {
                StatusText = "Analyse annulée.";
                return false;
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Analyse impossible : {Message(ex)}";
                return false;
            } finally {
                EndBusy();
            }
        }

        private string Summarize(StackAnalysis a) {
            var f = a.Frames;
            double best = f[a.Best].Quality;
            var q = a.Order.Select(i => f[i].Quality / best).ToArray();
            double median = q[q.Length / 2], worst = q[q.Length - 1];
            var b = f[a.Best];
            string mode = a.Surface
                ? "surface (l'objet déborde de l'image) : alignement sur le centre"
                : string.Format(Fr, "planète de {0} × {1} px", b.BoxX1 - b.BoxX0 + 1, b.BoxY1 - b.BoxY0 + 1);
            string color = a.Source.Planes == 3 ? "vidéo en couleur"
                : a.Equalize ? "monochrome IR (matrice égalisée)"
                : a.Pattern != BayerPattern.None ? "Bayer " + a.Pattern : "monochrome";
            var sb = new List<string> {
                string.Format(Fr, "Qualité : meilleure image n° {0} ; médiane à {1:0} % de la meilleure, moins bonne à {2:0} %.", a.Best + 1, 100 * median, 100 * worst),
                string.Format(Fr, "Alignement : {0} · dérive jusqu'à {1:0.#} px · corrélation médiane {2:0.000}.", mode, a.Drift, a.MedianNcc),
                a.Rejected > 0
                    ? string.Format(Fr, "{0:N0} image{1} écartée{1} (alignement impossible ou image vide).", a.Rejected, a.Rejected > 1 ? "s" : "")
                    : "Aucune image écartée.",
                "Couleur : " + color + "."
            };
            if (a.Source.Planes == 1 && a.Pattern != BayerPattern.None)
                sb.Add(a.Surface ? "Dématriçage : contours nets (Malvar), pour les bords francs de la Lune ou d'un paysage."
                                 : "Dématriçage : doux (bilinéaire), le moins bruité sur un disque planétaire.");
            return string.Join(Environment.NewLine, sb);
        }

        // ---------------- Empilement ----------------

        private double keepPercent;
        public double KeepPercent {
            get => keepPercent;
            set {
                if (!Set(ref keepPercent, Math.Round(Clamp(value, 1, 100)))) return;
                PianetaSettings.StackKeepPercent = keepPercent;
                UpdateKeep();
                GraphChanged?.Invoke();
            }
        }

        private int KeepCount {
            get {
                var s = source;
                if (s == null) return 0;
                int k = (int)Math.Round(keepPercent / 100.0 * s.FrameCount);
                int max = analysis != null && ReferenceEquals(analysis.Source, s) ? analysis.Order.Length : s.FrameCount;
                return Math.Max(1, Math.Min(max, k));
            }
        }

        private string keepText = "";
        public string KeepText { get => keepText; private set => Set(ref keepText, value); }

        private void UpdateKeep() {
            var s = source;
            if (s == null) { KeepText = ""; return; }
            string text = string.Format(Fr, "{0:N0} images gardées sur {1:N0}", KeepCount, s.FrameCount);
            if (result != null && result.Count != KeepCount) text += " · clique sur « Analyser et empiler » pour appliquer";
            KeepText = text;
        }

        private bool normalize;
        public bool Normalize { get => normalize; set { if (Set(ref normalize, value)) PianetaSettings.StackNormalize = value; } }

        // ---------------- Dérotation de la vidéo (jalon T4b) ----------------

        private static readonly string[] DerotPlanetNames = { "Jupiter", "Saturne", "Mars" };
        public IReadOnlyList<string> DerotPlanetChoices => DerotPlanetNames;

        private bool derotate;
        /// <summary>Chaque image est ramenée à l'heure du milieu de l'empilement : une longue vidéo s'empile sans le flou de la rotation.</summary>
        public bool Derotate {
            get => derotate;
            set {
                if (!Set(ref derotate, value)) return;
                PianetaSettings.StackDerotate = value;
                UpdateDerotInfo();
                if (result != null && !IsBusy) StatusText = "Clique sur « Analyser et empiler » pour appliquer ce réglage.";
            }
        }

        private string derotPlanet = DerotPlanetNames[0];
        public string DerotPlanet {
            get => derotPlanet;
            set {
                if (!Set(ref derotPlanet, value ?? DerotPlanetNames[0])) return;
                UpdateDerotInfo();
                if (result != null && derotate && !IsBusy) StatusText = "Clique sur « Analyser et empiler » pour appliquer ce réglage.";
            }
        }

        private Planet CurrentDerotPlanet => (Planet)Math.Max(0, Array.IndexOf(DerotPlanetNames, derotPlanet));

        private string derotInfo = "";
        public string DerotInfo { get => derotInfo; private set => Set(ref derotInfo, value); }

        /// <summary>
        /// Rotation de la planète pendant la vidéo, et ce qu'elle déplace au centre du disque. 1.7.1 : comparé au pouvoir
        /// séparateur du tube (Dawes, 116″ / D en mm ; Ø de la rubrique Planète du Traitement) : en deçà, le flou de rotation
        /// se perd dans celui de la turbulence (vérifié sur la vidéo 2001_4 du 06/02/2026 : 0,9° en 1 min 32, aucun gain).
        /// </summary>
        private void UpdateDerotInfo() {
            var s = source;
            if (s == null) { DerotInfo = ""; return; }
            if (s.TimesUtc == null || s.FrameCount < 2) { DerotInfo = "Cette vidéo ne donne pas l'heure de chaque image : dérotation impossible."; return; }
            var t0 = s.TimesUtc[0];
            double sec = (s.TimesUtc[s.FrameCount - 1] - t0).TotalSeconds;
            var planet = CurrentDerotPlanet;
            // vitesses de rotation des systèmes de la grille : Jupiter II, Saturne III, Mars (degrés par jour)
            double rate = planet == Planet.Jupiter ? 870.270 : planet == Planet.Saturn ? 810.794 : 350.892;
            double rot = rate * sec / 86400;
            var e = PlanetEphemeris.Compute(planet, t0.AddSeconds(sec / 2));
            double halfArc = e.EquatorialDiameter / 2;
            double shiftArc = rot * Math.PI / 180 * halfArc;
            double aperture = PianetaSettings.ApertureMm > 10 ? PianetaSettings.ApertureMm : 203;
            double dawes = 116.0 / aperture;
            string text = string.Format(Fr, "Vidéo de {0} : {1} tourne de {2:0.0}° pendant l'enregistrement, soit {3:0.00}″ au centre du disque",
                                        Duration(sec), derotPlanet, rot, shiftArc);
            // en pixels : rayon du contour de la dérotation s'il y en a une, sinon boîte de la meilleure image (le petit côté
            // ramené à l'équateur : un satellite allonge l'autre)
            double r = 0;
            var res = result;
            if (res != null && res.Derotated && res.DerotOutline != null && ReferenceEquals(res.Analysis?.Source, s)) {
                r = res.DerotOutline.A;
            } else {
                var a = analysis;
                if (a != null && ReferenceEquals(a.Source, s) && a.Best >= 0 && a.Best < a.Frames.Length) {
                    var f = a.Frames[a.Best];
                    double bw = f.BoxX1 - f.BoxX0 + 1, bh = f.BoxY1 - f.BoxY0 + 1;
                    if (bw < s.Width - 1 || bh < s.Height - 1)   // boîte trouvée (sinon : image entière)
                        r = 0.5 * Math.Min(bw, bh / Math.Max(0.5, e.AxisRatio));
                }
            }
            if (r > 5) text += string.Format(Fr, " (environ {0:0.#} px)", r * rot * Math.PI / 180);
            text += string.Format(Fr, " ; pouvoir séparateur du {0:0} mm : {1:0.00}″", aperture, dawes);
            if (shiftArc >= dawes) {
                text += " : dérotation conseillée.";
            } else {
                double useful = dawes / halfArc * 180 / Math.PI / rate * 86400;
                text += string.Format(Fr, " : dérotation peu utile (elle le devient au-delà de {0} de vidéo).", Duration(useful));
            }
            DerotInfo = text;
        }

        private static string Duration(double sec) {
            int m = (int)(sec / 60);
            double s = sec - 60 * m;
            return m > 0 ? string.Format(Fr, "{0} min {1:00} s", m, Math.Floor(s)) : string.Format(Fr, "{0:0.0} s", s);
        }

        // ---------------- Alignement local (jalon E2 ; par défaut depuis la 1.11.5) ----------------

        private bool localAlign;
        /// <summary>Chaque image est recalée zone par zone : la turbulence déforme l'image, elle ne fait pas que la déplacer.</summary>
        public bool UseLocalAlign {
            get => localAlign;
            set {
                if (!Set(ref localAlign, value)) return;
                PianetaSettings.StackLocalAlign = value;
                if (result != null && !IsBusy) StatusText = "Clique sur « Analyser et empiler » pour appliquer ce réglage.";
            }
        }

        private double localBox = 48;
        /// <summary>Côté des zones (px, multiple de 8) ; deux zones voisines se recouvrent de moitié.</summary>
        public double LocalBox {
            get => localBox;
            set {
                if (!Set(ref localBox, Math.Round(Clamp(value, 32, 128) / 8) * 8)) return;
                PianetaSettings.StackLocalBox = localBox;
                if (result != null && localAlign && !IsBusy) StatusText = "Clique sur « Analyser et empiler » pour appliquer ce réglage.";
            }
        }

        /// <summary>Bilan de l'alignement local du dernier empilement.</summary>
        public string LocalInfo {
            get {
                var r = result;
                if (r == null) return "";
                if (r.LocalAligned) return LocalSummary(r);
                return r.LocalNote ?? "";
            }
        }

        private static string LocalSummary(StackResult r) =>
            string.Format(Fr, "Alignement local : {0} zones de {1} px, décalage local de {2:0.0} px en moyenne, {3:0} % des mesures retenues.",
                          r.LocalPoints, r.LocalBox, r.LocalRms, 100 * r.LocalValid);

        public bool HasStack => result != null;

        private async Task StackAsync() {
            if (source == null || IsBusy) return;
            double analysisSeconds = double.NaN;
            if (!AnalysisCurrent) {
                var aw = Stopwatch.StartNew();
                if (!await AnalyzeAsync()) return;
                analysisSeconds = aw.Elapsed.TotalSeconds;
            }
            var a = analysis;
            int keep = KeepCount;
            UpdateDerotInfo();
            var derot = derotate ? new StackDerotation { Planet = CurrentDerotPlanet, NorthDown = PianetaSettings.PlanetNorthDown, Mirror = PianetaSettings.PlanetMirror } : null;
            var local = localAlign ? new StackLocal { Box = (int)localBox } : null;
            var token = BeginBusy();
            var progress = new Progress<StackProgress>(p => { ProgressValue = 100 * p.Fraction; StatusText = p.Phase; });
            var watch = Stopwatch.StartNew();
            try {
                var r = await Task.Run(() => StackEngine.Stack(a, keep, progress, token, derot, local), token);
                if (!ReferenceEquals(a, analysis)) return;
                result = r;
                retouched = null;
                if (r.Derotated) UpdateDerotInfo();   // 1.7.1 : rayon exact, celui du contour de la dérotation
                Raise(nameof(HasStack));
            Raise(nameof(LocalInfo));
                UpdateKeep();
                ShowStack = true;
                // 1.1.1 : le temps de l'analyse n'est plus écrasé par celui de l'empilement
                StatusText = double.IsNaN(analysisSeconds)
                    ? string.Format(Fr, "Empilement de {0:N0} images ({1:0} %) en {2:0.0} s (analyse déjà faite).", r.Count, r.KeepPercent, watch.Elapsed.TotalSeconds)
                    : string.Format(Fr, "Analyse en {0:0.0} s, puis empilement de {1:N0} images ({2:0} %) en {3:0.0} s.", analysisSeconds, r.Count, r.KeepPercent, watch.Elapsed.TotalSeconds);
                // jalon T4b
                if (r.Derotated)
                    StatusText += string.Format(Fr, " Dérotation de {0:+0.00;−0.00;0}° à {1:+0.00;−0.00;0}° vers {2:HH:mm:ss} UT (contour {3:0.0} px, axe {4:+0.0;−0.0;0}°).",
                                                r.DerotFrom, r.DerotTo, r.MidUtc, r.DerotOutline.A, r.DerotOutline.Theta);
                else if (!string.IsNullOrEmpty(r.DerotNote)) StatusText += " " + r.DerotNote;
                // jalon E2
                if (r.LocalAligned) StatusText += " " + LocalSummary(r);
                else if (!string.IsNullOrEmpty(r.LocalNote)) StatusText += " " + r.LocalNote;
            } catch (OperationCanceledException) {
                StatusText = "Empilement annulé.";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Empilement impossible : {Message(ex)}";
            } finally {
                EndBusy();
            }
            if (result != null) await RefreshRetouchAsync();
        }

        // ---------------- Affichage ----------------

        private bool showStack;
        public bool ShowStack {
            get => showStack;
            set {
                if (value && result == null) value = false;
                if (!Set(ref showStack, value)) return;
                Raise(nameof(ShowFrames));
                if (showStack) RenderStack(); else RenderFrame();
            }
        }

        public bool ShowFrames { get => !showStack; set => ShowStack = !value; }

        private ImageSource image;
        public ImageSource Image { get => image; private set => Set(ref image, value); }

        private string imageCaption = "";
        public string ImageCaption { get => imageCaption; private set => Set(ref imageCaption, value); }

        public int FrameMax => Math.Max(0, (source?.FrameCount ?? 1) - 1);

        private int frameIndex;
        public int FrameIndex {
            get => frameIndex;
            set {
                int v = Math.Max(0, Math.Min(FrameMax, value));
                if (!Set(ref frameIndex, v)) return;
                GraphChanged?.Invoke();
                if (showStack) ShowStack = false; else RenderFrame();
            }
        }

        /// <summary>Image de la vidéo, dématricée comme pour l'empilement, étirée de son noir à son blanc.</summary>
        private async void RenderFrame() {
            var s = source;
            if (s == null) { Image = null; ImageCaption = ""; return; }
            int index = frameIndex;
            int request = ++frameRequest;
            StackEngine.Resolve(s, ColorOption, out var pattern, out _);
            byte[] bgr = null;
            try {
                bgr = await Task.Run(() => {
                    lock (frameGate) {
                        if (!ReferenceEquals(s, source) || request != frameRequest) return null;
                        if (frameReader == null) frameReader = s.CreateReader();
                        var raw = frameReader.Read(index);
                        int n = s.Width * s.Height;
                        float[] img = raw;
                        int planes = s.Planes;
                        if (planes == 1 && pattern != BayerPattern.None) {
                            img = new float[n * 3];
                            ImageMath.Demosaic(raw, s.Width, s.Height, pattern, img);
                            planes = 3;
                        }
                        StackEngine.Levels(img, n, planes, out float black, out float white);
                        return Retouch.ToBgr24(img, s.Width, s.Height, planes, black, white);
                    }
                });
            } catch (Exception ex) {
                if (ReferenceEquals(s, source)) StatusText = $"Lecture de l'image {index + 1} impossible : {ex.Message}";
                return;
            }
            if (bgr == null || request != frameRequest || !ReferenceEquals(s, source) || showStack) return;
            Image = Bitmap(bgr, s.Width, s.Height);
            ImageCaption = FrameCaption(index);
        }

        private string FrameCaption(int index) {
            var s = source;
            string text = string.Format(Fr, "Image {0:N0} / {1:N0}", index + 1, s.FrameCount);
            var a = analysis;
            if (a != null && ReferenceEquals(a.Source, s)) {
                var f = a.Frames[index];
                double best = a.Frames[a.Best].Quality;
                int rank = Array.IndexOf(a.Order, index);
                text += f.Usable && rank >= 0
                    ? string.Format(Fr, " · qualité {0:0} % · rang {1:N0}{2}", 100 * f.Quality / best, rank + 1, rank < KeepCount ? " · gardée" : "")
                    : " · écartée";
            }
            return text;
        }

        private void RenderStack() {
            var r = result;
            if (r == null) return;
            var data = retouched ?? r.Data;
            StackEngine.Levels(data, r.Width * r.Height, r.Planes, out float black, out float white);
            if (retouched == null) { black = r.Black; white = r.White; }
            Image = Bitmap(Retouch.ToBgr24(data, r.Width, r.Height, r.Planes, black, white), r.Width, r.Height);
            ImageCaption = string.Format(Fr, "Empilement : {0:N0} images ({1:0} %){2}{3}{4}", r.Count, r.KeepPercent, r.Derotated ? " · déroté" : "",
                                         r.LocalAligned ? " · alignement local" : "", retouched != null ? " · retouché" : " · brut");
        }

        private static BitmapSource Bitmap(byte[] bgr, int w, int h) {
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, bgr, w * 3);
            b.Freeze();
            return b;
        }

        // ---------------- Courbe de qualité ----------------

        /// <summary>Redessiner la courbe (nouvelle analyse, part gardée, image courante).</summary>
        public event Action GraphChanged;

        /// <summary>Qualité de chaque image dans l'ordre de la vidéo, rapportée à la meilleure (NaN : écartée).</summary>
        public double[] QualityCurve { get; private set; } = Array.Empty<double>();

        /// <summary>Qualité des images utilisables, triée de la meilleure à la moins bonne.</summary>
        public double[] SortedCurve { get; private set; } = Array.Empty<double>();

        public int GraphKeepCount => KeepCount;

        private void UpdateCurves() {
            var a = analysis;
            if (a == null || !ReferenceEquals(a.Source, source)) {
                QualityCurve = Array.Empty<double>();
                SortedCurve = Array.Empty<double>();
            } else {
                double best = a.Frames[a.Best].Quality;
                QualityCurve = a.Frames.Select(f => f.Usable ? f.Quality / best : double.NaN).ToArray();
                SortedCurve = a.Order.Select(i => a.Frames[i].Quality / best).ToArray();
            }
            GraphChanged?.Invoke();
        }

        /// <summary>Clic sur la courbe : montre l'image correspondante.</summary>
        public void PickFrame(double fraction) {
            if (source == null) return;
            FrameIndex = (int)Math.Round(Clamp(fraction, 0, 1) * FrameMax);
            if (showStack) ShowStack = false;
        }

        // ---------------- Retouche ----------------

        private bool retouchOn;
        public bool RetouchOn { get => retouchOn; set { if (Set(ref retouchOn, value)) { PianetaSettings.RetouchOn = value; ScheduleRetouch(); } } }

        private bool balance;
        public bool Balance { get => balance; set { if (Set(ref balance, value)) { PianetaSettings.RetouchBalance = value; ScheduleRetouch(); } } }

        private double strength;
        public double Strength {
            get => strength;
            set {
                if (!Set(ref strength, Math.Round(Clamp(value, 0, 300) / 5) * 5)) return;
                PianetaSettings.RetouchStrength = strength;
                Raise(nameof(StrengthText));
                ScheduleRetouch();
            }
        }

        public string StrengthText => string.Format(Fr, "{0:0} %", strength);

        private double scale;
        public double Scale {
            get => scale;
            set {
                if (!Set(ref scale, Math.Round(Clamp(value, 0.5, 4) * 4) / 4)) return;
                PianetaSettings.RetouchScale = scale;
                Raise(nameof(ScaleText));
                ScheduleRetouch();
            }
        }

        public string ScaleText => string.Format(Fr, "{0:0.00} px", scale);

        private RetouchSettings CurrentRetouch() => new RetouchSettings { Balance = balance, Strength = strength / 100.0, Scale = scale };

        private void ScheduleRetouch() {
            if (result == null) return;
            retouchTimer.Stop();
            retouchTimer.Start();
        }

        private async Task RefreshRetouchAsync() {
            var r = result;
            if (r == null) return;
            int version = ++retouchVersion;
            float[] data = null;
            if (retouchOn) {
                var settings = CurrentRetouch();
                try {
                    data = await Task.Run(() => Retouch.Apply(r, settings));
                } catch (Exception ex) {
                    Logger.Error(ex);
                    StatusText = $"Retouche impossible : {Message(ex)}";
                    return;
                }
            }
            if (version != retouchVersion || !ReferenceEquals(r, result)) return;
            retouched = data;
            if (showStack) RenderStack();
        }

        // ---------------- Enregistrement ----------------

        public IReadOnlyList<string> FormatChoices { get; } = new[] { "TIFF 16 bits", "PNG 16 bits", "FITS 16 bits" };

        private string selectedFormat;
        public string SelectedFormat { get => selectedFormat; set { if (Set(ref selectedFormat, value ?? FormatChoices[0])) PianetaSettings.StackFormat = selectedFormat; } }

        private bool saveRetouched;
        public bool SaveRetouched { get => saveRetouched; set { if (Set(ref saveRetouched, value)) PianetaSettings.StackSaveRetouched = value; } }

        private string savedText = "";
        public string SavedText { get => savedText; private set => Set(ref savedText, value); }

        private StackFileFormat FileFormat => selectedFormat.StartsWith("PNG", StringComparison.Ordinal) ? StackFileFormat.Png
            : selectedFormat.StartsWith("FITS", StringComparison.Ordinal) ? StackFileFormat.Fits : StackFileFormat.Tiff;

        private async Task SaveAsync() => await SaveCoreAsync();

        /// <summary>Enregistre l'empilement à côté de la vidéo ; rend le chemin de l'image brute, ou null.</summary>
        private async Task<string> SaveCoreAsync() {
            var r = result;
            if (r == null || IsBusy) return null;
            var fmt = FileFormat;
            bool norm = normalize, alsoRetouched = saveRetouched;
            var settings = CurrentRetouch();
            var ready = retouched;
            string video = r.Analysis.Source.Path;
            BeginBusy();
            StatusText = "Enregistrement…";
            try {
                var paths = await Task.Run(() => {
                    string folder = Path.GetDirectoryName(video);
                    string baseName = string.Format(CultureInfo.InvariantCulture, "{0}_pianeta_P{1:0}{2}{3}", Path.GetFileNameWithoutExtension(video), r.KeepPercent,
                                                    r.Derotated ? "_derot" : "", r.LocalAligned ? "_local" : "");
                    string ext = StackExport.Extension(fmt);
                    string p1 = RecordingNames.Unique(folder, baseName, ext);
                    StackExport.Save(r, r.Data, p1, fmt, norm);
                    string p2 = null;
                    if (alsoRetouched) {
                        var data = ready ?? Retouch.Apply(r, settings);
                        p2 = RecordingNames.Unique(folder, baseName + "_retouche", ext);
                        StackExport.Save(r, data, p2, fmt, norm);
                    }
                    return (p1, p2);
                });
                lastSavedPath = paths.p1;
                SavedText = "Enregistré : " + Path.GetFileName(paths.p1) + (paths.p2 != null ? Environment.NewLine + "et " + Path.GetFileName(paths.p2) : "");
                StatusText = "Empilement enregistré dans le dossier de la vidéo.";
                return paths.p1;
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Enregistrement impossible : {Message(ex)}";
                return null;
            } finally {
                EndBusy();
            }
        }

        /// <summary>L'empilement brut (sans la retouche d'aperçu), blanc à 90 %, part dans la fenêtre Traitement.</summary>
        private void SendToProcessing() {
            var r = result;
            if (r == null) return;
            float k = (float)(0.9 / Math.Max(1e-6, r.White));
            var data = new float[r.Data.Length];
            for (int i = 0; i < data.Length; i++) data[i] = Math.Max(0, r.Data[i] * k);
            var src = r.Analysis.Source;
            var img = new FloatImage {
                Width = r.Width, Height = r.Height, Planes = r.Planes, Data = data,
                SourcePath = src.Path,
                BaseName = string.Format(CultureInfo.InvariantCulture, "{0}_pianeta_P{1:0}{2}{3}", Path.GetFileNameWithoutExtension(src.Path), r.KeepPercent,
                                         r.Derotated ? "_derot" : "", r.LocalAligned ? "_local" : ""),
                Description = string.Format(Fr, "Empilement de {0:N0} images ({1:0} %) · {2} × {3} · {4}", r.Count, r.KeepPercent, r.Width, r.Height,
                                            r.Planes == 3 ? "couleur" : "monochrome"),
                Meta = new FitsMeta {
                    DateObs = r.MidUtc, Combined = r.Count, Instrument = src.Camera, Telescope = src.Telescope, Observer = src.Observer,
                    Source = Path.GetFileName(src.Path)
                }
            };
            ProcessLauncher.Open(img);
        }

        private void OpenFolder() {
            try {
                if (!string.IsNullOrEmpty(lastSavedPath) && File.Exists(lastSavedPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + lastSavedPath + "\"") { UseShellExecute = true });
                else if (source != null)
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Path.GetDirectoryName(source.Path) + "\"") { UseShellExecute = true });
            } catch (Exception ex) {
                StatusText = $"Ouverture du dossier impossible : {ex.Message}";
            }
        }

        // ---------------- Jalon E3 : série de vidéos ----------------

        /// <summary>Vidéos de la série, dans l'ordre de leur nom (donc de l'heure, pour les noms FireCapture, WinJUPOS et Pianeta).</summary>
        public ObservableCollection<SeriesItem> Series { get; } = new ObservableCollection<SeriesItem>();

        private bool batchRunning;
        private bool batchCancel;
        /// <summary>Série en cours : les réglages restent modifiables entre deux vidéos, mais pas les boutons.</summary>
        public bool BatchRunning {
            get => batchRunning;
            private set {
                if (!Set(ref batchRunning, value)) return;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private string seriesText = "";
        public string SeriesText { get => seriesText; private set => Set(ref seriesText, value); }

        /// <summary>Vidéos de la dernière série enregistrée par Pianeta (récurrence de l'onglet Acquisition) qui existent encore.</summary>
        private static List<string> LastSeries() {
            try {
                return (PianetaSettings.LastSeries ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(File.Exists).ToList();
            } catch (Exception) {
                return new List<string>();
            }
        }

        public string LastSeriesText {
            get {
                int n = LastSeries().Count;
                return n == 0 ? "Aucune série enregistrée par Pianeta (Récurrence de l'onglet Acquisition)."
                              : string.Format(Fr, "Dernière série enregistrée par Pianeta : {0} vidéo{1}.", n, n > 1 ? "s" : "");
            }
        }

        private void BrowseSeries() {
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Vidéos à empiler à la suite",
                Filter = "Vidéos planétaires (*.ser;*.avi)|*.ser;*.avi|SER (*.ser)|*.ser|AVI (*.avi)|*.avi",
                CheckFileExists = true,
                Multiselect = true
            };
            try {
                string dir = Series.Count > 0 ? Path.GetDirectoryName(Series[Series.Count - 1].Path)
                    : source != null ? Path.GetDirectoryName(source.Path)
                    : !string.IsNullOrEmpty(PianetaSettings.LastVideo) ? Path.GetDirectoryName(PianetaSettings.LastVideo)
                    : PianetaSettings.RecordFolder;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            } catch (Exception) { }
            if (dlg.ShowDialog() == true) SetSeries(dlg.FileNames, true);
        }

        /// <summary>Remplit la série (ou la complète si <paramref name="append"/>) ; ouvert aussi depuis l'onglet Acquisition.</summary>
        public void SetSeries(IEnumerable<string> paths, bool append) {
            if (paths == null || batchRunning) return;
            var list = append ? Series.Select(i => i.Path).ToList() : new List<string>();
            foreach (string p in paths)
                if (!string.IsNullOrWhiteSpace(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
            list.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            Series.Clear();
            foreach (string p in list) Series.Add(new SeriesItem(p));
            Folds.Open("StkSeries");
            SeriesText = Series.Count == 0 ? "" : string.Format(Fr, "{0} vidéo{1} : clique sur « Empiler la série ».", Series.Count, Series.Count > 1 ? "s" : "");
            Raise(nameof(LastSeriesText));
            CommandManager.InvalidateRequerySuggested();
        }

        private void ClearSeries() {
            Series.Clear();
            SeriesText = "";
            CommandManager.InvalidateRequerySuggested();
        }

        private void RemoveSeries(SeriesItem item) {
            if (item == null || batchRunning) return;
            Series.Remove(item);
            CommandManager.InvalidateRequerySuggested();
        }

        private List<string> SeriesOutputs() => Series.Where(i => i.Output != null && File.Exists(i.Output)).Select(i => i.Output).ToList();

        /// <summary>
        /// Empile chaque vidéo de la série avec les réglages de la fenêtre (couleur, lissage, part gardée, dérotation) et
        /// l'enregistre à côté d'elle (format, normalisation, version retouchée de la rubrique Enregistrer). Une vidéo qui
        /// échoue n'arrête pas les suivantes ; Annuler arrête la série.
        /// </summary>
        private async Task RunSeriesAsync() {
            if (!Idle || Series.Count == 0) return;
            BatchRunning = true;
            batchCancel = false;
            var watch = Stopwatch.StartNew();
            int done = 0, failed = 0, n = Series.Count;
            foreach (var it in Series) { it.Output = null; it.State = SeriesState.Waiting; it.Status = "en attente"; }
            try {
                for (int k = 0; k < n; k++) {
                    var it = Series[k];
                    if (batchCancel) { it.State = SeriesState.Skipped; it.Status = "non faite (série annulée)"; continue; }
                    SeriesText = string.Format(Fr, "Vidéo {0} / {1} : {2}", k + 1, n, it.Name);
                    it.State = SeriesState.Running;
                    it.Status = "ouverture…";
                    var step = Stopwatch.StartNew();
                    if (!File.Exists(it.Path)) { it.State = SeriesState.Failed; it.Status = "fichier introuvable"; failed++; continue; }
                    Load(it.Path);
                    var s = source;
                    if (s == null || !string.Equals(s.Path, it.Path, StringComparison.OrdinalIgnoreCase)) {
                        it.State = SeriesState.Failed; it.Status = StatusText; failed++; continue;
                    }
                    it.Status = "analyse et empilement…";
                    await StackAsync();
                    var r = result;
                    if (r == null || !ReferenceEquals(r.Analysis.Source, s)) {
                        it.State = batchCancel ? SeriesState.Skipped : SeriesState.Failed;
                        it.Status = batchCancel ? "annulée" : StatusText;
                        if (!batchCancel) failed++;
                        continue;
                    }
                    if (batchCancel) { it.State = SeriesState.Skipped; it.Status = "annulée (empilée, non enregistrée)"; continue; }
                    it.Status = "enregistrement…";
                    string saved = await SaveCoreAsync();
                    if (saved == null) { it.State = SeriesState.Failed; it.Status = StatusText; failed++; continue; }
                    it.Output = saved;
                    it.State = SeriesState.Done;
                    string extra = r.Derotated ? string.Format(Fr, " · dérotée ±{0:0.00}°", Math.Max(Math.Abs(r.DerotFrom), Math.Abs(r.DerotTo)))
                                 : r.Analysis.Surface ? " · surface" : "";
                    if (r.LocalAligned) extra += " · alignement local";
                    it.Status = string.Format(Fr, "{0:N0} images ({1:0} %){2} · {3:0} s → {4}", r.Count, r.KeepPercent, extra, step.Elapsed.TotalSeconds, Path.GetFileName(saved));
                    done++;
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Série interrompue : {Message(ex)}";
            } finally {
                BatchRunning = false;
            }
            var t = watch.Elapsed;
            string summary = string.Format(Fr, "Série : {0} vidéo{1} empilée{1} sur {2}{3}, en {4} min {5:00} s.", done, done > 1 ? "s" : "", n,
                                           failed > 0 ? string.Format(Fr, " ({0} en échec)", failed) : "", (int)t.TotalMinutes, t.Seconds);
            if (batchCancel) summary += " Série annulée.";
            if (done >= 2 && !Series.Any(i => i.Status.Contains("surface"))) summary += " « Dérotation de la série » ramène ces empilements à une même heure.";
            SeriesText = summary;
            StatusText = summary;
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>Les empilements de la série partent dans la fenêtre Dérotation (jalon T4a).</summary>
        private void SeriesDerotation() {
            var files = SeriesOutputs();
            if (files.Count < 2) return;
            DerotationLauncher.Open(files);
        }

        // ---------------- Calcul en cours ----------------

        private bool isBusy;
        public bool IsBusy {
            get => isBusy;
            private set {
                if (!Set(ref isBusy, value)) return;
                Raise(nameof(NotBusy));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool NotBusy => !isBusy;

        private double progressValue;
        public double ProgressValue { get => progressValue; private set => Set(ref progressValue, value); }

        private string statusText = "";
        public string StatusText { get => statusText; set => Set(ref statusText, value); }

        private CancellationToken BeginBusy() {
            cts?.Dispose();
            cts = new CancellationTokenSource();
            ProgressValue = 0;
            IsBusy = true;
            return cts.Token;
        }

        private void EndBusy() {
            IsBusy = false;
            ProgressValue = 0;
        }

        // ---------------- Fin ----------------

        private void CloseSource() {
            lock (frameGate) {
                frameReader = null;
                source?.Dispose();
                source = null;
            }
        }

        public void Dispose() {
            batchCancel = true;
            try { cts?.Cancel(); } catch (Exception) { }
            retouchTimer.Stop();
            CloseSource();
        }

        /// <summary>Message lisible : les calculs parallèles emballent l'erreur d'origine dans une AggregateException.</summary>
        private static string Message(Exception ex) {
            if (ex is AggregateException ag) {
                var inner = ag.Flatten().InnerExceptions;
                if (inner.Count > 0) return inner[0].Message;
            }
            return ex.Message;
        }

        private static double Clamp(double v, double lo, double hi) => double.IsNaN(v) ? lo : Math.Max(lo, Math.Min(hi, v));

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public enum SeriesState { Waiting, Running, Done, Failed, Skipped }

    /// <summary>Jalon E3 : une vidéo de la série, avec son état et l'image enregistrée.</summary>
    public sealed class SeriesItem : INotifyPropertyChanged {

        public SeriesItem(string path) {
            Path = path;
            Name = System.IO.Path.GetFileName(path);
            status = "en attente";
        }

        public string Path { get; }
        public string Name { get; }

        /// <summary>Image brute enregistrée (null tant qu'elle ne l'est pas).</summary>
        public string Output { get; set; }

        private string status;
        public string Status { get => status; set { if (status == value) return; status = value; Raise(nameof(Status)); } }

        private SeriesState state = SeriesState.Waiting;
        public SeriesState State {
            get => state;
            set { if (state == value) return; state = value; Raise(nameof(State)); Raise(nameof(Mark)); }
        }

        /// <summary>Repère devant le nom : en attente, en cours, faite, en échec, non faite.</summary>
        public string Mark => state switch {
            SeriesState.Running => "▶",
            SeriesState.Done => "✓",
            SeriesState.Failed => "✗",
            SeriesState.Skipped => "–",
            _ => "·"
        };

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
