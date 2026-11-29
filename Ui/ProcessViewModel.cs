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
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>Une couche d'ondelettes : renforcement (%) et seuil de bruit (écarts-types).</summary>
    public sealed class WaveletLayer : INotifyPropertyChanged {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly Action changed;

        public WaveletLayer(int index, double gainPercent, double denoise, Action changed) {
            Index = index;
            gain = gainPercent;
            this.denoise = denoise;
            this.changed = changed;
        }

        public int Index { get; }
        public string Label => $"{Index + 1} · {1 << Index} px";

        private double gain;
        /// <summary>Renforcement ajouté à la couche, en % (0 = inchangée).</summary>
        public double Gain {
            get => gain;
            set {
                double v = Math.Round(Math.Max(0, Math.Min(600, value)) / 5) * 5;
                if (Math.Abs(v - gain) < 1e-9) return;
                gain = v;
                Raise(); Raise(nameof(GainText));
                changed();
            }
        }
        public string GainText => string.Format(Fr, "+{0:0} %", gain);

        private double denoise;
        /// <summary>Seuil de bruit, en écarts-types du bruit de la couche.</summary>
        public double Denoise {
            get => denoise;
            set {
                double v = Math.Round(Math.Max(0, Math.Min(5, value)) * 4) / 4;
                if (Math.Abs(v - denoise) < 1e-9) return;
                denoise = v;
                Raise(); Raise(nameof(DenoiseText));
                changed();
            }
        }
        public string DenoiseText => denoise <= 0 ? "aucun" : string.Format(Fr, "{0:0.##} σ", denoise);

        /// <summary>Valeurs fixées par programme, sans relancer le calcul à chaque couche.</summary>
        internal void SetQuietly(double gainPercent, double den) {
            gain = gainPercent; denoise = den;
            Raise(nameof(Gain)); Raise(nameof(GainText)); Raise(nameof(Denoise)); Raise(nameof(DenoiseText));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// Fenêtre Traitement (jalon T1) : ondelettes (renforcement et bruit par couche), bruit coloré, couleurs recalées
    /// et équilibrées, saturation, niveaux ; avant / après ; enregistrement 16 bits ou JPEG. Jalon T2 : déconvolution.
    /// Jalon T3 : éphémérides physiques, contour du disque ajusté et grille planétographique (comme WinJUPOS).
    /// </summary>
    public sealed partial class ProcessViewModel : INotifyPropertyChanged, IDisposable {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private const string FormatJpeg = "JPEG (pour partager)";

        private FloatImage image;
        private FloatImage compare;
        private ProcessSettings settings;
        private float[] core;
        private float[] result;
        private bool coreDirty = true;
        // jalon T5 : image finie (finitions) et forme du bord mesurée sur l'image traitée, gardée tant qu'elles n'ont pas changé
        private float[] finished;
        private bool finishDirty = true;
        private float[] edgeCore;
        private string edgeKey;
        private bool edgeOk;
        private double edgeSigma, edgeK;
        // 1.7.1 : satellites naturels : image sans renforcement (refaite avec le traitement) et poids « hors de la planète »
        // (une fois par image ; null pour la Lune)
        private float[] softCore;
        private float[] moonsMask;
        private FloatImage moonsFor;
        private bool autoLevelsPending;
        private bool processing;
        private bool pending;
        private bool loading;
        private int version;
        private string lastSavedPath;
        private readonly DispatcherTimer timer;
        private readonly DispatcherTimer saveTimer;
        private readonly DispatcherTimer busyTimer;
        private readonly ProcessCache cache = new ProcessCache();   // jalon T2 : la déconvolution n'est refaite que si ses réglages changent

        public FoldStates Folds { get; } = new FoldStates(() => PianetaSettings.ProcessSections, v => PianetaSettings.ProcessSections = v,
                                                          new[] { "PrcImage", "PrcPlanet", "PrcColor", "PrcDeconv", "PrcWave", "PrcNoise", "PrcFinish", "PrcLevels", "PrcCrop", "PrcSave" });

        public ObservableCollection<WaveletLayer> Layers { get; } = new ObservableCollection<WaveletLayer>();

        public ProcessViewModel() {
            settings = ProcessSettings.Parse(PianetaSettings.ProcessSettings);
            for (int i = 0; i < Wavelets.Layers; i++) Layers.Add(new WaveletLayer(i, settings.Gains[i] * 100, settings.Denoise[i], CoreChanged));
            selectedFormat = FormatChoices.Contains(PianetaSettings.ProcessFormat) ? PianetaSettings.ProcessFormat : FormatChoices[0];
            autoOnOpen = PianetaSettings.ProcessAutoOnOpen;

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += async (s, e) => { timer.Stop(); await ProcessAsync(); };
            // 1.11.4 : « Traitement en cours… » si le calcul dure plus de 0,3 s
            busyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            busyTimer.Tick += (s, e) => { busyTimer.Stop(); IsProcessing = true; };
            InitCrop();
            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); PianetaSettings.ProcessSettings = Current().Serialize(); };

            OpenCommand = new PianetaCommand(_ => Browse());
            AutoAlignCommand = new PianetaCommand(async _ => await AutoColorAsync(true, false), _ => IsColor);
            ResetAlignCommand = new PianetaCommand(_ => { settings.ShiftRx = settings.ShiftRy = settings.ShiftBx = settings.ShiftBy = 0; UpdateAlignText(); CoreChanged(); }, _ => IsColor);
            AutoBalanceCommand = new PianetaCommand(async _ => await AutoColorAsync(false, true), _ => IsColor);
            AutoLevelsCommand = new PianetaCommand(_ => { autoLevelsPending = true; Schedule(); }, _ => image != null);
            DefaultsCommand = new PianetaCommand(_ => Defaults());
            DeconvWaveletsCommand = new PianetaCommand(_ => SetLayers(ProcessSettings.DeconvGains, ProcessSettings.DeconvDenoise));
            CompareCommand = new PianetaCommand(_ => BrowseCompare(), _ => image != null);
            ClearCompareCommand = new PianetaCommand(_ => { compare = null; CompareName = ""; Raise(nameof(HasCompare)); if (view == ViewCompare) ShowProcessed = true; }, _ => compare != null);
            ZeroCommand = new PianetaCommand(_ => SetLayers(new double[Wavelets.Layers], new double[Wavelets.Layers]));
            SaveCommand = new PianetaCommand(async _ => await SaveAsync(), _ => result != null && !IsBusy);
            OpenFolderCommand = new PianetaCommand(_ => OpenFolder(), _ => !string.IsNullOrEmpty(lastSavedPath));
            FitCommand = new PianetaCommand(async _ => await FitAsync(), _ => image != null && eph != null && !fitting);
            UseFdCommand = new PianetaCommand(_ => UseMeasuredFd(), _ => !double.IsNaN(measuredFd));
            OtherDateCommand = new PianetaCommand(_ => SetObsDate(usingNameDate ? fileDate : nameDate, !usingNameDate), _ => DatesDiffer);
            northDown = PianetaSettings.PlanetNorthDown;
            mirror = PianetaSettings.PlanetMirror;
            aperture = Math.Round(Math.Max(30, Math.Min(1000, PianetaSettings.ApertureMm)));
            apertureText = aperture.ToString("0", CultureInfo.InvariantCulture);
            StatusText = "Ouvre une image (TIFF, PNG, FITS…) ou envoie un empilement depuis la fenêtre Empilement.";
        }

        // ---------------- Commandes ----------------

        public ICommand OpenCommand { get; }
        public ICommand AutoAlignCommand { get; }
        public ICommand ResetAlignCommand { get; }
        public ICommand AutoBalanceCommand { get; }
        public ICommand AutoLevelsCommand { get; }
        public ICommand DefaultsCommand { get; }
        /// <summary>Jalon T2 : ondelettes plus légères, après une déconvolution.</summary>
        public ICommand DeconvWaveletsCommand { get; }
        /// <summary>1.2.1 : image de comparaison (résultat d'AstroSurface, de RegiStax…), montrée au clic droit.</summary>
        public ICommand CompareCommand { get; }
        public ICommand ClearCompareCommand { get; }
        public ICommand ZeroCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand OpenFolderCommand { get; }
        /// <summary>Jalon T3 : contour du disque ajusté sur l'image originale.</summary>
        public ICommand FitCommand { get; }
        /// <summary>Jalon T3 : F/D mesuré sur le disque, reporté dans la déconvolution.</summary>
        public ICommand UseFdCommand { get; }
        /// <summary>1.4.1 : passer de la date du fichier à celle du nom (ou l'inverse) quand elles ne concordent pas.</summary>
        public ICommand OtherDateCommand { get; }

        // ---------------- Image ----------------

        private string imageName = "Aucune image";
        public string ImageName { get => imageName; private set => Set(ref imageName, value); }

        private string imageInfo = "";
        public string ImageInfo { get => imageInfo; private set => Set(ref imageInfo, value); }

        public bool HasImage => image != null;
        public bool IsColor => image != null && image.Planes == 3;

        private bool autoOnOpen;
        public bool AutoOnOpen { get => autoOnOpen; set { if (Set(ref autoOnOpen, value)) PianetaSettings.ProcessAutoOnOpen = value; } }

        private void Browse() {
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Image à traiter",
                Filter = "Images (*.tif;*.tiff;*.png;*.fit;*.fits;*.fts;*.jpg;*.jpeg;*.bmp)|*.tif;*.tiff;*.png;*.fit;*.fits;*.fts;*.jpg;*.jpeg;*.bmp|Tous les fichiers (*.*)|*.*",
                CheckFileExists = true
            };
            try {
                string dir = PianetaSettings.ProcessFolder;
                if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(PianetaSettings.LastVideo)) dir = Path.GetDirectoryName(PianetaSettings.LastVideo);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            } catch (Exception) { }
            if (dlg.ShowDialog() != true) return;
            try {
                var img = ImageFile.Load(dlg.FileName);
                PianetaSettings.ProcessFolder = Path.GetDirectoryName(dlg.FileName);
                Load(img);
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Ouverture impossible : {ex.Message}";
            }
        }

        /// <summary>Nouvelle image (fichier ou empilement) : les réglages d'ondelettes sont gardés, les couleurs et niveaux refaits.</summary>
        internal async void Load(FloatImage img) {
            if (img == null) return;
            image = img;
            core = null;
            result = null;
            coreDirty = true;
            finished = null;
            finishDirty = true;
            edgeCore = null;
            edgeOk = false;
            softCore = null;
            moonsMask = null;
            moonsFor = null;
            lastSavedPath = null;
            SavedText = "";
            compare = null;
            CompareName = "";
            Raise(nameof(HasCompare));
            settings.ShiftRx = settings.ShiftRy = settings.ShiftBx = settings.ShiftBy = 0;
            settings.GainR = settings.GainB = 1;
            settings.Black = 0;
            settings.White = 1;
            ImageName = string.IsNullOrEmpty(img.SourcePath) ? img.BaseName : Path.GetFileName(img.SourcePath);
            ImageInfo = img.Description;
            CropForNewImage(img);
            InitPlanet(img);
            Raise(nameof(HasImage));
            Raise(nameof(IsColor));
            RaiseColors();
            RaiseLevels();
            UpdateAlignText();
            ShowProcessed = true;
            CommandManager.InvalidateRequerySuggested();
            if (showGrid && eph != null) _ = FitAsync();
            if (autoOnOpen) {
                autoLevelsPending = true;
                if (img.Planes == 3) { await AutoColorAsync(true, true); return; }
            }
            Schedule();
        }

        // ---------------- Couleurs ----------------

        private string alignText = "";
        public string AlignText { get => alignText; private set => Set(ref alignText, value); }

        private void UpdateAlignText() {
            AlignText = string.Format(Fr, "Rouge : {0:+0.00;−0.00;0} ; {1:+0.00;−0.00;0} px · bleu : {2:+0.00;−0.00;0} ; {3:+0.00;−0.00;0} px",
                settings.ShiftRx, settings.ShiftRy, settings.ShiftBx, settings.ShiftBy);
        }

        private async Task AutoColorAsync(bool align, bool balance) {
            var img = image;
            if (img == null || img.Planes != 3) return;
            StatusText = align ? "Recalage du rouge et du bleu sur le vert…" : "Équilibre des couleurs…";
            try {
                var r = await Task.Run(() => {
                    double rx = 0, ry = 0, bx = 0, by = 0, gr = 1, gb = 1;
                    if (align) ProcessEngine.AutoAlign(img, out rx, out ry, out bx, out by);
                    if (balance) ProcessEngine.AutoBalance(img, out gr, out gb);
                    return (rx, ry, bx, by, gr, gb);
                });
                if (!ReferenceEquals(img, image)) return;
                if (align) { settings.ShiftRx = r.rx; settings.ShiftRy = r.ry; settings.ShiftBx = r.bx; settings.ShiftBy = r.by; UpdateAlignText(); }
                if (balance) { settings.GainR = r.gr; settings.GainB = r.gb; RaiseColors(); }
                StatusText = align && balance ? "Rouge et bleu recalés sur le vert, couleurs équilibrées."
                    : align ? "Rouge et bleu recalés sur le vert." : "Couleurs équilibrées sur l'objet.";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Réglage automatique impossible : {ex.Message}";
            }
            CoreChanged();
        }

        public double GainR { get => settings.GainR; set => SetSetting(Math.Round(Clamp(value, 0.25, 3) * 100) / 100, v => settings.GainR = v, settings.GainR, nameof(GainRText)); }
        public string GainRText => string.Format(Fr, "× {0:0.00}", settings.GainR);

        public double GainB { get => settings.GainB; set => SetSetting(Math.Round(Clamp(value, 0.25, 3) * 100) / 100, v => settings.GainB = v, settings.GainB, nameof(GainBText)); }
        public string GainBText => string.Format(Fr, "× {0:0.00}", settings.GainB);

        /// <summary>Saturation, en % (100 = inchangée).</summary>
        public double Saturation { get => settings.Saturation * 100; set => SetSetting(Math.Round(Clamp(value, 0, 250) / 5) * 5 / 100, v => settings.Saturation = v, settings.Saturation, nameof(SaturationText)); }
        public string SaturationText => string.Format(Fr, "{0:0} %", settings.Saturation * 100);

        private void RaiseColors() {
            Raise(nameof(GainR)); Raise(nameof(GainRText)); Raise(nameof(GainB)); Raise(nameof(GainBText));
            Raise(nameof(Saturation)); Raise(nameof(SaturationText));
        }

        // ---------------- Ondelettes et bruit ----------------

        public bool LuminanceOnly {
            get => settings.LuminanceOnly;
            set { if (settings.LuminanceOnly == value) return; settings.LuminanceOnly = value; Raise(); CoreChanged(); }
        }

        /// <summary>Flou du bruit coloré (px).</summary>
        public double ChromaBlur { get => settings.ChromaBlur; set => SetSetting(Math.Round(Clamp(value, 0, 5) * 4) / 4, v => settings.ChromaBlur = v, settings.ChromaBlur, nameof(ChromaText)); }
        public string ChromaText => settings.ChromaBlur < 0.3 ? "aucun" : string.Format(Fr, "{0:0.##} px", settings.ChromaBlur);

        private string noiseText = "";
        public string NoiseText { get => noiseText; private set => Set(ref noiseText, value); }

        /// <summary>Valeurs de départ : ondelettes, bruit, luminance seule, bruit coloré et saturation (1.2.1).</summary>
        private void Defaults() {
            settings.LuminanceOnly = true;
            settings.ChromaBlur = ProcessSettings.DefaultChromaBlur;
            settings.Saturation = ProcessSettings.DefaultSaturation;
            Raise(nameof(LuminanceOnly)); Raise(nameof(ChromaBlur)); Raise(nameof(ChromaText));
            Raise(nameof(Saturation)); Raise(nameof(SaturationText));
            SetLayers(ProcessSettings.DefaultGains, ProcessSettings.DefaultDenoise);
        }

        private void SetLayers(double[] gains, double[] denoise) {
            for (int i = 0; i < Layers.Count; i++) Layers[i].SetQuietly(gains[i] * 100, denoise[i]);
            CoreChanged();
        }

        // ---------------- Déconvolution (jalon T2) ----------------

        public bool Deconv {
            get => settings.Deconv;
            set { if (settings.Deconv == value) return; settings.Deconv = value; Raise(); RaiseDeconv(); CoreChanged(); }
        }

        /// <summary>Flou de la turbulence (largeur à mi-hauteur, px).</summary>
        public double DeconvFwhm { get => settings.DeconvFwhm; set => SetDeconv(Math.Round(Clamp(value, 0, 15) * 2) / 2, v => settings.DeconvFwhm = v, settings.DeconvFwhm); }
        public double DeconvIterations { get => settings.DeconvIterations; set => SetDeconv(Math.Round(Clamp(value, 0, 100) / 5) * 5, v => settings.DeconvIterations = (int)v, settings.DeconvIterations); }
        public double DeconvFocalRatio { get => settings.DeconvFocalRatio; set => SetDeconv(Math.Round(Clamp(value, 3, 60)), v => settings.DeconvFocalRatio = v, settings.DeconvFocalRatio); }
        public double DeconvPixelUm { get => settings.DeconvPixelUm; set => SetDeconv(Math.Round(Clamp(value, 1, 12) * 20) / 20, v => settings.DeconvPixelUm = v, settings.DeconvPixelUm); }
        public double DeconvObstruction { get => settings.DeconvObstruction; set => SetDeconv(Math.Round(Clamp(value, 0, 0.6) * 100) / 100, v => settings.DeconvObstruction = v, settings.DeconvObstruction); }
        public double DeconvPreDenoise { get => settings.DeconvPreDenoise; set => SetDeconv(Math.Round(Clamp(value, 0, 5) * 4) / 4, v => settings.DeconvPreDenoise = v, settings.DeconvPreDenoise); }

        public string DeconvFwhmText => settings.DeconvFwhm <= 0 ? "aucun" : string.Format(Fr, "{0:0.0} px", settings.DeconvFwhm);
        public string DeconvIterationsText => settings.DeconvIterations.ToString(Fr);
        public string DeconvFocalRatioText => string.Format(Fr, "F/{0:0}", settings.DeconvFocalRatio);
        public string DeconvPixelText => string.Format(Fr, "{0:0.00} µm", settings.DeconvPixelUm);
        public string DeconvObstructionText => string.Format(Fr, "{0:0} %", settings.DeconvObstruction * 100);
        public string DeconvPreDenoiseText => settings.DeconvPreDenoise <= 0 ? "aucun" : string.Format(Fr, "{0:0.##} σ", settings.DeconvPreDenoise);

        // 1.9.0 : filtre de Wiener
        public bool Wiener {
            get => settings.Wiener;
            set { if (settings.Wiener == value) return; settings.Wiener = value; Raise(); RaiseDeconv(); CoreChanged(); }
        }
        public double WienerFwhm { get => settings.WienerFwhm; set => SetWiener(Math.Round(Clamp(value, 0, 8) * 4) / 4, v => settings.WienerFwhm = v, settings.WienerFwhm); }
        public double WienerForce { get => settings.WienerForce; set => SetWiener(Math.Round(Clamp(value, 0.5, 3) * 10) / 10, v => settings.WienerForce = v, settings.WienerForce); }
        public string WienerFwhmText => settings.WienerFwhm <= 0 ? "optique" : string.Format(Fr, "{0:0.00} px", settings.WienerFwhm);
        public string WienerForceText => string.Format(Fr, "{0:0.0}", settings.WienerForce);

        private void SetWiener(double v, Action<double> apply, double old) {
            if (Math.Abs(v - old) < 1e-9) return;
            apply(v);
            RaiseDeconv();
            if (settings.Wiener) CoreChanged();
            else { saveTimer.Stop(); saveTimer.Start(); }
        }

        /// <summary>Taille de la tache de diffraction à cet échantillonnage (rappel pour régler le flou de turbulence).</summary>
        public string DeconvOpticsText {
            get {
                double ring = 1.22 * 0.55 * settings.DeconvFocalRatio / Math.Max(0.1, settings.DeconvPixelUm);
                return string.Format(Fr, "Premier anneau de diffraction : {0:0.0} px (à 0,55 µm). La turbulence élargit la tache bien au-delà : c'est le flou de turbulence qui compte le plus.", ring);
            }
        }

        private void RaiseDeconv() {
            foreach (var p in new[] { nameof(DeconvFwhm), nameof(DeconvIterations), nameof(DeconvFocalRatio), nameof(DeconvPixelUm),
                                      nameof(DeconvObstruction), nameof(DeconvPreDenoise), nameof(DeconvFwhmText), nameof(DeconvIterationsText),
                                      nameof(DeconvFocalRatioText), nameof(DeconvPixelText), nameof(DeconvObstructionText),
                                      nameof(DeconvPreDenoiseText), nameof(DeconvOpticsText),
                                      nameof(WienerFwhm), nameof(WienerForce), nameof(WienerFwhmText), nameof(WienerForceText) })
                Raise(p);
        }

        private void SetDeconv(double v, Action<double> apply, double old) {
            if (Math.Abs(v - old) < 1e-9) return;
            apply(v);
            RaiseDeconv();
            UpdateFitText();   // jalon T3 : la focale mesurée dépend de la taille des pixels
            if (settings.Deconv || settings.Wiener) CoreChanged();   // l'optique sert aussi à Wiener (1.9.0)
            else { saveTimer.Stop(); saveTimer.Start(); }
        }

        // ---------------- Niveaux ----------------

        public double Black { get => settings.Black; set => SetLevel(Math.Round(Clamp(value, 0, 0.5) * 1000) / 1000, v => settings.Black = v, settings.Black); }
        public double White { get => settings.White; set => SetLevel(Math.Round(Clamp(value, 0.05, 2) * 1000) / 1000, v => settings.White = v, settings.White); }
        public double Gamma { get => settings.Gamma; set => SetLevel(Math.Round(Clamp(value, 0.3, 3) * 100) / 100, v => settings.Gamma = v, settings.Gamma); }
        public string BlackText => string.Format(Fr, "{0:0.0} %", settings.Black * 100);
        public string WhiteText => string.Format(Fr, "{0:0.0} %", settings.White * 100);
        public string GammaText => string.Format(Fr, "{0:0.00}", settings.Gamma);

        private void RaiseLevels() {
            Raise(nameof(Black)); Raise(nameof(White)); Raise(nameof(Gamma));
            Raise(nameof(BlackText)); Raise(nameof(WhiteText)); Raise(nameof(GammaText));
        }

        private void SetLevel(double v, Action<double> apply, double old) {
            if (Math.Abs(v - old) < 1e-9) return;
            apply(v);
            RaiseLevels();
            if (!loading) { Schedule(); saveTimer.Stop(); saveTimer.Start(); }
        }

        private void SetSetting(double v, Action<double> apply, double old, string textProperty, [CallerMemberName] string name = null) {
            if (Math.Abs(v - old) < 1e-9) return;
            apply(v);
            Raise(name);
            Raise(textProperty);
            CoreChanged();
        }

        // ---------------- Calcul ----------------

        private void CoreChanged() {
            coreDirty = true;
            Schedule();
            saveTimer.Stop();
            saveTimer.Start();
        }

        private void Schedule() {
            if (image == null) return;
            timer.Stop();
            timer.Start();
        }

        private ProcessSettings Current() {
            var s = settings.Clone();
            for (int i = 0; i < Layers.Count; i++) { s.Gains[i] = Layers[i].Gain / 100.0; s.Denoise[i] = Layers[i].Denoise; }
            return s;
        }

        private async Task ProcessAsync() {
            var img = image;
            if (img == null) return;
            if (processing) { pending = true; return; }
            processing = true;
            int v = ++version;
            var s = Current();
            bool redoCore = coreDirty || core == null;
            coreDirty = false;
            bool autoLevels = autoLevelsPending;
            autoLevelsPending = false;
            bool redoFinish = redoCore || finishDirty || finished == null;
            finishDirty = false;
            var oldCore = core;
            var oldFinished = finished;
            // jalon T5 : contour (T3) et forme du bord déjà mesurée, lus ici, sur le fil de la fenêtre
            var geo = FinishOutline();
            bool edgeAllowed = eph != null && eph.Planet != Planet.Saturn;
            string geoKey = geo == null ? "" : string.Format(CultureInfo.InvariantCulture, "{0:R}|{1:R}|{2:R}|{3:R}|{4:R}", geo.Cx, geo.Cy, geo.A, geo.Q, geo.Theta);
            var cEdgeCore = edgeCore;
            string cEdgeKey = edgeKey;
            bool cEdgeOk = edgeOk;
            double cEdgeSigma = edgeSigma, cEdgeK = edgeK;
            var cSoft = softCore;
            var cMask = moonsMask;
            bool maskKnown = ReferenceEquals(moonsFor, img);
            // 1.11.4 : ce qui est en cours, affiché sur l'image si le calcul dure
            ProcessingText = !redoCore ? "Traitement en cours : finitions et niveaux…"
                           : s.Deconv || s.Wiener ? "Traitement en cours : déconvolution, ondelettes, bruit…"
                           : "Traitement en cours : ondelettes, bruit…";
            if (!isProcessing && !busyTimer.IsEnabled) busyTimer.Start();
            var watch = Stopwatch.StartNew();
            try {
                var r = await Task.Run(() => {
                    double noise = double.NaN;
                    var c = redoCore ? ProcessEngine.ApplyCore(img, s, out noise, cache) : oldCore;
                    var f = oldFinished;
                    var ecore = cEdgeCore;
                    string ekey = cEdgeKey;
                    bool eok = cEdgeOk;
                    double esig = cEdgeSigma, ek = cEdgeK;
                    if (redoCore || redoFinish || f == null) {
                        int pix = img.Width * img.Height;
                        if (s.FinishLimb > 0.001 && geo != null && edgeAllowed && !(ReferenceEquals(ecore, c) && ekey == geoKey)) {
                            eok = LimbFit.EdgeShape(LumOf(c, pix, img.Planes), img.Width, img.Height, geo, out esig, out ek);
                            ecore = c;
                            ekey = geoKey;
                        }
                        // 1.7.1 : satellites naturels
                        if (s.FinishMoons > 0.001) {
                            if (!maskKnown) { cMask = Finishing.OutsideWeight(Luminance(img), img.Width, img.Height); maskKnown = true; }
                            if (cMask != null && (redoCore || cSoft == null)) cSoft = ProcessEngine.ApplySoft(img, s, cache);
                        }
                        f = Finishing.Apply(c, img.Width, img.Height, img.Planes, s, geo, eok && edgeAllowed, esig, ek, cSoft, cMask);
                    }
                    double black = s.Black, white = s.White;
                    if (autoLevels) ProcessEngine.AutoLevels(f, img.Width * img.Height, img.Planes, out black, out white);
                    s.Black = black; s.White = white;
                    var lv = ProcessEngine.Levels(f, s);
                    if (redoCore && s.FinishMoons <= 0.001) cSoft = null;   // à refaire si les satellites reviennent
                    return (core: c, fin: f, levels: lv, noise, black, white, ecore, ekey, eok, esig, ek, soft: cSoft, mask: cMask, maskKnown);
                });
                if (!ReferenceEquals(img, image)) return;
                core = r.core;
                finished = r.fin;
                edgeCore = r.ecore;
                edgeKey = r.ekey;
                edgeOk = r.eok;
                edgeSigma = r.esig;
                edgeK = r.ek;
                softCore = r.soft;
                moonsMask = r.mask;
                moonsFor = r.maskKnown ? img : moonsFor;
                UpdateFinishText();
                result = r.levels;
                if (!double.IsNaN(r.noise)) NoiseText = string.Format(Fr, "Bruit mesuré : {0:0.0000} (soit {1:0.00} % de la pleine échelle).", r.noise, r.noise * 100);
                if (autoLevels) {
                    loading = true;
                    settings.Black = r.black;
                    settings.White = r.white;
                    RaiseLevels();
                    loading = false;
                }
                if (showProcessed) Render();
                StatusText = string.Format(Fr, "Traitement en {0:0.00} s.", watch.Elapsed.TotalSeconds);
                CommandManager.InvalidateRequerySuggested();
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Traitement impossible : {ex.Message}";
            } finally {
                processing = false;
            }
            if (pending || coreDirty || finishDirty) {
                pending = false;
                Schedule();
            } else {
                busyTimer.Stop();
                IsProcessing = false;
            }
        }

        private bool isProcessing;
        /// <summary>1.11.4 : un calcul dure (plus de 0,3 s) : « Traitement en cours… » sur l'image.</summary>
        public bool IsProcessing { get => isProcessing; private set => Set(ref isProcessing, value); }

        private string processingText = "Traitement en cours…";
        public string ProcessingText { get => processingText; private set => Set(ref processingText, value); }

        // ---------------- Affichage ----------------

        private const int ViewOriginal = 0, ViewProcessed = 1, ViewCompare = 2;
        private int view = ViewProcessed;
        private bool showProcessed => view == ViewProcessed;

        private void SetView(int v) {
            if (v == ViewCompare && compare == null) v = ViewProcessed;
            if (view == v) return;
            view = v;
            Raise(nameof(ShowOriginal)); Raise(nameof(ShowProcessed)); Raise(nameof(ShowCompare));
            Render();
        }

        public bool ShowProcessed { get => view == ViewProcessed; set { if (value) SetView(ViewProcessed); } }
        public bool ShowOriginal { get => view == ViewOriginal; set { if (value) SetView(ViewOriginal); } }
        public bool ShowCompare { get => view == ViewCompare; set { if (value) SetView(ViewCompare); } }

        public bool HasCompare => compare != null;

        private string compareName = "";
        public string CompareName { get => compareName; private set => Set(ref compareName, value); }

        private void BrowseCompare() {
            var img = image;
            if (img == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Image à comparer (même objet, déjà traitée ailleurs)",
                Filter = "Images (*.tif;*.tiff;*.png;*.fit;*.fits;*.fts;*.jpg;*.jpeg;*.bmp)|*.tif;*.tiff;*.png;*.fit;*.fits;*.fts;*.jpg;*.jpeg;*.bmp|Tous les fichiers (*.*)|*.*",
                CheckFileExists = true
            };
            try {
                string dir = !string.IsNullOrEmpty(img.SourcePath) ? Path.GetDirectoryName(img.SourcePath) : PianetaSettings.ProcessFolder;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            } catch (Exception) { }
            if (dlg.ShowDialog() != true) return;
            try {
                var other = ImageFile.Load(dlg.FileName);
                compare = Superpose(other, img);
                CompareName = "Comparaison : " + Path.GetFileName(dlg.FileName) + " · clic droit maintenu pour la voir";
                Raise(nameof(HasCompare));
                StatusText = "Image de comparaison posée sur l'image traitée (centres de l'objet confondus).";
                CommandManager.InvalidateRequerySuggested();
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Image de comparaison illisible : {ex.Message}";
            }
        }

        /// <summary>
        /// Image de comparaison ramenée à la taille de l'image traitée, l'objet au même endroit (centroïdes confondus,
        /// au pixel près) : une sortie d'AutoStakkert (1032 × 784, objet centré) se superpose ainsi à un empilement de Pianeta.
        /// </summary>
        private static FloatImage Superpose(FloatImage other, FloatImage reference) {
            int w = reference.Width, h = reference.Height, planes = other.Planes;
            var (ox, oy) = Centroid(other);
            var (rx, ry) = Centroid(reference);
            int dx = (int)Math.Round(ox - rx), dy = (int)Math.Round(oy - ry);
            var data = new float[w * h * planes];
            for (int y = 0; y < h; y++) {
                int sy = y + dy;
                if (sy < 0 || sy >= other.Height) continue;
                for (int x = 0; x < w; x++) {
                    int sx = x + dx;
                    if (sx < 0 || sx >= other.Width) continue;
                    Array.Copy(other.Data, (sy * other.Width + sx) * planes, data, (y * w + x) * planes, planes);
                }
            }
            return new FloatImage { Width = w, Height = h, Planes = planes, Data = data, SourcePath = other.SourcePath, BaseName = other.BaseName };
        }

        private static (double X, double Y) Centroid(FloatImage img) {
            int n = img.Width * img.Height, p = img.Planes;
            var lum = new float[n];
            for (int i = 0; i < n; i++) {
                float s = 0;
                for (int c = 0; c < p; c++) s += img.Data[i * p + c];
                lum[i] = s / p;
            }
            float thr = 0.25f * ImageMath.Percentile(lum, n, 99.9);
            double sw = 0, sx = 0, sy = 0;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++) {
                    float v = lum[y * img.Width + x];
                    if (v <= thr) continue;
                    sw += v; sx += v * x; sy += v * y;
                }
            return sw > 0 ? (sx / sw, sy / sw) : (img.Width / 2.0, img.Height / 2.0);
        }

        private ImageSource bitmap;
        public ImageSource Image { get => bitmap; private set => Set(ref bitmap, value); }

        private string caption = "";
        public string Caption { get => caption; private set => Set(ref caption, value); }

        private void Render() {
            var img = image;
            if (img == null) { Image = null; Caption = ""; return; }
            byte[] bgr;
            if (view == ViewCompare && compare != null) {
                bgr = Retouch.ToBgr24(compare.Data, img.Width, img.Height, compare.Planes, 0, 1);
                Caption = "Comparaison : " + compare.BaseName;
            } else if (showProcessed && result != null) {
                bgr = Retouch.ToBgr24(result, img.Width, img.Height, img.Planes, 0, 1);
                Caption = "Traitée";
            } else {
                StackEngine.Levels(img.Data, img.Width * img.Height, img.Planes, out float black, out float white);
                bgr = Retouch.ToBgr24(img.Data, img.Width, img.Height, img.Planes, black, white);
                Caption = "Originale (étirée pour l'écran)";
            }
            // jalon T3 : contour, parallèles et méridiens
            var shown = showGrid ? Shown() : null;
            if (shown != null) {
                PlanetGrid.Draw(bgr, img.Width, img.Height, PlanetGrid.Build(shown, eph, northDown, mirror));
                Caption += string.Format(Fr, " · grille, méridien central {0}{1:0.0}°", eph.Planet == Planet.Jupiter ? "II " : "", eph.GridCm);
            }
            var b = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgr24, null, bgr, img.Width * 3);
            b.Freeze();
            Image = b;
        }

        // ---------------- Planète : éphémérides, contour du disque et grille (jalon T3) ----------------

        private static readonly string[] PlanetNames = { "Jupiter", "Saturne", "Mars" };
        private PhysicalEphemeris eph;
        /// <summary>Contour ajusté ; son axe est ramené dans ]−90° ; 90°] : l'extrémité du haut porte le nord (sauf « Nord en bas »).</summary>
        private DiskOutline fitted;
        private bool fitting;
        private DateTime? obsUtc;
        private double measuredFd = double.NaN;

        public IReadOnlyList<string> PlanetChoices => PlanetNames;

        private string selectedPlanet = PlanetNames[0];
        public string SelectedPlanet {
            get => selectedPlanet;
            set {
                if (!Set(ref selectedPlanet, value ?? PlanetNames[0])) return;
                bool refit = fitted != null;
                fitted = null;
                Raise(nameof(HasOutline));
                OutlineChanged();
                UpdateEphemeris();
                if (refit && image != null && eph != null) _ = FitAsync();
            }
        }

        private Planet CurrentPlanet => (Planet)Math.Max(0, Array.IndexOf(PlanetNames, selectedPlanet));

        private string dateText = "";
        /// <summary>Date de l'observation (UT), modifiable : « 2026-02-24 21:21:11 », « 24/02/2026 21:21 », « 2026-02-24-2121.1 »…</summary>
        public string DateText {
            get => dateText;
            set {
                value = value ?? "";
                if (!Set(ref dateText, value)) return;
                if (TryParseUtc(value, out var d)) { obsUtc = d; DateSource = "Date saisie (UT)."; }
                else {
                    obsUtc = null;
                    DateSource = value.Trim().Length == 0 ? "Date inconnue : saisis-la en UT (AAAA-MM-JJ HH:MM:SS)." : "Date illisible : AAAA-MM-JJ HH:MM:SS, en UT.";
                }
                UpdateEphemeris();
            }
        }

        private string dateSource = "";
        public string DateSource { get => dateSource; private set => Set(ref dateSource, value); }

        private string ephemerisText = "";
        public string EphemerisText { get => ephemerisText; private set => Set(ref ephemerisText, value); }

        private string fitText = "";
        public string FitText { get => fitText; private set => Set(ref fitText, value); }

        public bool HasOutline => fitted != null;

        private bool showGrid;
        /// <summary>Contour et grille dessinés sur l'image (affichage seulement : l'image enregistrée n'en porte pas).</summary>
        public bool ShowGrid {
            get => showGrid;
            set {
                if (!Set(ref showGrid, value)) return;
                if (value && fitted == null && image != null && eph != null && !fitting) _ = FitAsync();
                else Render();
            }
        }

        private bool northDown;
        public bool NorthDown {
            get => northDown;
            set { if (!Set(ref northDown, value)) return; PianetaSettings.PlanetNorthDown = value; UpdateFitText(); if (showGrid) Render(); }
        }

        private bool mirror;
        public bool Mirror {
            get => mirror;
            set { if (!Set(ref mirror, value)) return; PianetaSettings.PlanetMirror = value; UpdateFitText(); if (showGrid) Render(); }
        }

        private double aperture;
        private string apertureText = "";
        /// <summary>
        /// Diamètre du télescope (mm), pour passer de la focale mesurée au F/D. 1.4.1 : lu à chaque frappe (la 1.4.0 ne le
        /// lisait qu'en quittant la case, ce que ni Entrée ni un clic sur l'image ne font) ; le texte n'est pas réécrit.
        /// </summary>
        public string ApertureText {
            get => apertureText;
            set {
                if (!Set(ref apertureText, value ?? "")) return;
                if (double.TryParse(apertureText.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                    && v >= 30 && v <= 1000) {
                    aperture = Math.Round(v);
                    PianetaSettings.ApertureMm = aperture;
                    UpdateFitText();
                }
            }
        }

        private double radiusOffset, angleOffset;
        /// <summary>Retouche du rayon ajusté (px), comme les touches du contour de WinJUPOS.</summary>
        public double RadiusOffset {
            get => radiusOffset;
            set {
                double v = Math.Round(Clamp(value, -15, 15) * 4) / 4;
                if (Math.Abs(v - radiusOffset) < 1e-9) return;
                radiusOffset = v;
                RaiseOffsets(); UpdateFitText(); OutlineChanged();
                if (showGrid) Render();
            }
        }

        /// <summary>Retouche de l'inclinaison de l'axe (degrés, + : sens horaire).</summary>
        public double AngleOffset {
            get => angleOffset;
            set {
                double v = Math.Round(Clamp(value, -10, 10) * 10) / 10;
                if (Math.Abs(v - angleOffset) < 1e-9) return;
                angleOffset = v;
                RaiseOffsets(); UpdateFitText(); OutlineChanged();
                if (showGrid) Render();
            }
        }

        public string RadiusOffsetText => string.Format(Fr, "{0:+0.00;−0.00;0} px", radiusOffset);
        public string AngleOffsetText => string.Format(Fr, "{0:+0.0;−0.0;0}°", angleOffset);

        private void RaiseOffsets() {
            Raise(nameof(RadiusOffset)); Raise(nameof(AngleOffset)); Raise(nameof(RadiusOffsetText)); Raise(nameof(AngleOffsetText));
        }

        /// <summary>Nouvelle image : planète devinée d'après le nom, date lue dans le fichier (FITS, empilement de Pianeta) ou dans le nom.</summary>
        private void InitPlanet(FloatImage img) {
            fitted = null;
            radiusOffset = angleOffset = 0;
            RaiseOffsets();
            Raise(nameof(HasOutline));
            string name = !string.IsNullOrEmpty(img.SourcePath) ? Path.GetFileName(img.SourcePath) : img.BaseName;
            var guess = PlanetGrid.PlanetFromName(name) ?? PlanetGrid.PlanetFromName(img.BaseName);
            if (guess.HasValue) { selectedPlanet = PlanetNames[(int)guess.Value]; Raise(nameof(SelectedPlanet)); }
            fileDate = img.Meta != null && img.Meta.DateObs.Year >= 1900 ? DateTime.SpecifyKind(img.Meta.DateObs, DateTimeKind.Utc) : (DateTime?)null;
            nameDate = PlanetGrid.DateFromName(name, out var d) || PlanetGrid.DateFromName(img.BaseName, out d) ? d : (DateTime?)null;
            Raise(nameof(HasDateChoice));
            SetObsDate(fileDate ?? nameDate, !fileDate.HasValue && nameDate.HasValue);
        }

        // ---- date du fichier et date du nom (1.4.1) ----

        private DateTime? fileDate, nameDate;
        private bool usingNameDate;

        /// <summary>Les deux dates sont connues et diffèrent de plus d'une minute (cas de mauvaise.ser, réécrit par SER Player).</summary>
        private bool DatesDiffer => fileDate.HasValue && nameDate.HasValue && Math.Abs((fileDate.Value - nameDate.Value).TotalSeconds) > 60;

        public bool HasDateChoice => DatesDiffer;

        public string OtherDateLabel => !DatesDiffer ? "" : usingNameDate
            ? string.Format(Fr, "Prendre la date du fichier ({0:HH:mm:ss})", fileDate.Value)
            : string.Format(Fr, "Prendre la date du nom ({0:HH:mm:ss})", nameDate.Value);

        private void SetObsDate(DateTime? utc, bool fromName) {
            usingNameDate = fromName;
            obsUtc = utc;
            dateText = utc.HasValue ? utc.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";
            Raise(nameof(DateText));
            if (!utc.HasValue) DateSource = "Date inconnue : saisis-la en UT (AAAA-MM-JJ HH:MM:SS).";
            else if (DatesDiffer)
                DateSource = string.Format(Fr, "Attention : la date du fichier ({0:HH:mm:ss}) et celle du nom ({1:HH:mm:ss}) diffèrent de {2:0.0} min. Date {3} retenue.",
                                           fileDate.Value, nameDate.Value, Math.Abs((fileDate.Value - nameDate.Value).TotalMinutes), fromName ? "du nom" : "du fichier");
            else DateSource = fromName ? "Date lue dans le nom du fichier."
                                       : "Date lue dans le fichier (milieu de l'enregistrement pour un empilement de Pianeta).";
            Raise(nameof(OtherDateLabel));
            UpdateEphemeris();
        }

        private static bool TryParseUtc(string text, out DateTime utc) => PlanetGrid.ParseUtc(text, out utc);

        private void UpdateEphemeris() {
            eph = obsUtc.HasValue ? PlanetEphemeris.Compute(CurrentPlanet, obsUtc.Value) : null;
            EphemerisText = eph == null ? "" : FormatEphemeris(eph);
            UpdateFitText();
            UpdateFinishText();
            CommandManager.InvalidateRequerySuggested();
            if (showGrid) Render();
        }

        private static string FormatEphemeris(PhysicalEphemeris e) {
            string name = PlanetNames[(int)e.Planet];
            // 1.8.1 : méridien central du disque éclairé, comme WinJUPOS ; la grille suit le centre géométrique
            string cm = e.Planet == Planet.Jupiter
                ? string.Format(Fr, "Méridien central : I {0:0.0}° · II {1:0.0}° · III {2:0.0}°", e.Lit(e.Cm1), e.Lit(e.Cm2), e.Lit(e.Cm3))
                : e.Planet == Planet.Saturn ? string.Format(Fr, "Méridien central (III) : {0:0.0}° · anneaux ouverts de {1:0.0}°", e.Lit(e.Cm3), Math.Abs(e.De))
                : string.Format(Fr, "Méridien central : {0:0.0}°", e.Lit(e.Cm3));
            cm += string.Format(Fr, "\nDisque éclairé, comme WinJUPOS ; grille sur le centre géométrique ({0} {1:0.0}°, correction de phase {2:+0.00;−0.00;0}°)",
                                e.Planet == Planet.Jupiter ? "II" : "MC", e.GridCm, e.PhaseCm);
            return string.Format(Fr, "{0}, {1:yyyy-MM-dd HH:mm:ss} UT\n", name, e.Utc)
                 + string.Format(Fr, "Diamètre {0:0.00}″ × {1:0.00}″ · distance {2:0.000} ua ({3:0.0} min-lumière)\n", e.EquatorialDiameter, e.PolarDiameter, e.DistanceAu, e.LightTimeMinutes)
                 + string.Format(Fr, "Phase {0:0.0}° · De {1:+0.00;−0.00;0}° · Ds {2:+0.00;−0.00;0}° · P {3:0.00}°\n", e.Phase, e.De, e.Ds, e.P)
                 + cm;
        }

        /// <summary>Contour affiché : ajusté, plus les retouches de rayon et d'angle ; rapport des axes du jour.</summary>
        private DiskOutline Shown() {
            var o = fitted;
            if (o == null || eph == null) return null;
            var s = o.Clone();
            s.A = Math.Max(5, o.A + radiusOffset);
            s.Q = eph.AxisRatio;
            s.Theta = o.Theta + angleOffset;
            return s;
        }

        /// <summary>Angle d'un axe ramené dans ]−90° ; 90°].</summary>
        private static double AxisAngle(double a) {
            a = ((a % 180) + 180) % 180;
            return a > 90 ? a - 180 : a;
        }

        private async Task FitAsync(bool showGridAfter = true) {
            var img = image;
            var e = eph;
            if (img == null || e == null) return;
            fitting = true;
            CommandManager.InvalidateRequerySuggested();
            StatusText = "Ajustement du contour du disque…";
            try {
                var o = await Task.Run(() => LimbFit.Fit(Luminance(img), img.Width, img.Height, e.AxisRatio,
                                                         axisFromBelts: e.Planet == Planet.Jupiter, edgeModel: e.Planet != Planet.Saturn));
                if (!ReferenceEquals(img, image)) return;
                if (o == null) {
                    fitted = null;
                    StatusText = "Contour introuvable : le disque doit être entier dans l'image, sur un fond de ciel noir.";
                } else {
                    o.Theta = AxisAngle(o.Theta);
                    if (!double.IsNaN(o.BeltsTheta)) o.BeltsTheta = AxisAngle(o.BeltsTheta);
                    if (!double.IsNaN(o.LimbTheta)) o.LimbTheta = AxisAngle(o.LimbTheta);
                    fitted = o;
                    radiusOffset = angleOffset = 0;
                    RaiseOffsets();
                    if (showGridAfter && !showGrid) { showGrid = true; Raise(nameof(ShowGrid)); }
                    StatusText = string.Format(Fr, "Contour ajusté : {0} points sur {1} gardés, écart moyen {2:0.0} px ; {3}.", o.Kept, o.Points, o.Rms,
                                               o.EdgeModel ? "bord réel trouvé par le modèle du profil" : "rayon à mi-hauteur (modèle du bord non ajusté)");
                }
                Raise(nameof(HasOutline));
                UpdateFitText();
                OutlineChanged();
                Render();
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Ajustement du contour impossible : {ex.Message}";
            } finally {
                fitting = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private static float[] Luminance(FloatImage img) {
            int n = img.Width * img.Height, p = img.Planes;
            var lum = new float[n];
            for (int i = 0; i < n; i++) {
                float s = 0;
                for (int c = 0; c < p; c++) s += img.Data[i * p + c];
                lum[i] = s / p;
            }
            return lum;
        }

        private void UpdateFitText() {
            var o = Shown();
            var e = eph;
            double old = measuredFd;
            measuredFd = double.NaN;
            if (o == null) {
                FitText = fitted == null && image != null && e != null ? "« Ajuster le contour » pose l'ellipse du disque, puis la grille." : "";
            } else {
                // axe attendu nord céleste en haut : le pôle nord est à l'angle P, compté du nord vers l'est (à gauche)
                double expected = AxisAngle(mirror ? e.P : -e.P);
                string axis;
                if (o.AxisFromBelts)
                    axis = string.Format(Fr, "Axe des pôles : {0:+0.0;−0.0;0}° de la verticale (+ : sens horaire), pris sur les bandes ; contour seul : {1:+0.0;−0.0;0}°",
                                         o.Theta, o.LimbTheta);
                else {
                    axis = string.Format(Fr, "Axe des pôles : {0:+0.0;−0.0;0}° de la verticale (+ : sens horaire), pris sur le contour", o.Theta);
                    if (!double.IsNaN(o.BeltsTheta) && o.BeltsCoherence > 0.05 && e.Planet != Planet.Mars)
                        axis += string.Format(Fr, " ; bandes : {0:+0.0;−0.0;0}°{1}", o.BeltsTheta,
                                              o.BeltsCoherence < LimbFit.MinBeltsCoherence ? " (peu nettes)" : "");
                }
                string radius = o.EdgeModel
                    ? string.Format(Fr, "rayon équatorial {0:0.0} px (bord réel ; {1:0.0} px à mi-hauteur)", o.A, o.A50)
                    : string.Format(Fr, "rayon équatorial {0:0.0} px (à mi-hauteur : modèle du bord non ajusté)", o.A);
                double scale = e.EquatorialDiameter / (2 * o.A);                     // secondes d'arc par pixel
                double focal = settings.DeconvPixelUm * 1e-3 * 206264.806 / scale;  // mm
                measuredFd = focal / aperture;
                FitText = string.Format(Fr, "Centre {0:0.0} ; {1:0.0} px · {2} · écart {3:0.0} px ({4} points sur {5})\n",
                                        o.Cx, o.Cy, radius, o.Rms, o.Kept, o.Points)
                        + string.Format(Fr, "{0} ; nord céleste en haut, il serait à {1:+0.0;−0.0;0}°\n", axis, expected)
                        + string.Format(Fr, "Échantillonnage {0:0.0000}″/px → focale {1:0} mm, F/D {2:0.0} (pixels de {3:0.00} µm, Ø {4:0} mm)",
                                        scale, focal, measuredFd, settings.DeconvPixelUm, aperture);
            }
            if (double.IsNaN(old) != double.IsNaN(measuredFd)) CommandManager.InvalidateRequerySuggested();
        }

        private void UseMeasuredFd() {
            if (double.IsNaN(measuredFd)) return;
            DeconvFocalRatio = Math.Round(measuredFd);
            StatusText = string.Format(Fr, "F/D de la déconvolution réglé sur F/{0:0} (mesuré : {1:0.0}).", settings.DeconvFocalRatio, measuredFd);
        }

        // ---------------- Finitions (jalon T5) ----------------

        /// <summary>Bord du disque : part de l'assombrissement vers le bord retirée (%). Il faut le contour (rubrique Planète).</summary>
        public double FinishLimb {
            get => settings.FinishLimb * 100;
            set => SetFinish(Math.Round(Clamp(value, 0, 100) / 5) * 5 / 100, v => settings.FinishLimb = v, settings.FinishLimb, nameof(FinishLimbText));
        }
        public string FinishLimbText => settings.FinishLimb < 0.001 ? "aucun" : string.Format(Fr, "{0:0} %", settings.FinishLimb * 100);

        /// <summary>Contraste local (comme LocalHistogramEqualization) : force (%).</summary>
        public double FinishLocal {
            get => settings.FinishLocal * 100;
            set => SetFinish(Math.Round(Clamp(value, 0, 100) / 5) * 5 / 100, v => settings.FinishLocal = v, settings.FinishLocal, nameof(FinishLocalText));
        }
        public string FinishLocalText => settings.FinishLocal < 0.001 ? "aucun" : string.Format(Fr, "{0:0} %", settings.FinishLocal * 100);

        public double FinishLocalRadius {
            get => settings.FinishLocalRadius;
            set => SetFinish(Math.Round(Clamp(value, 16, 256) / 8) * 8, v => settings.FinishLocalRadius = v, settings.FinishLocalRadius, nameof(FinishLocalRadiusText));
        }
        public string FinishLocalRadiusText => string.Format(Fr, "{0:0} px", settings.FinishLocalRadius);

        public double FinishLocalLimit {
            get => settings.FinishLocalLimit;
            set => SetFinish(Math.Round(Clamp(value, 1, 4) * 10) / 10, v => settings.FinishLocalLimit = v, settings.FinishLocalLimit, nameof(FinishLocalLimitText));
        }
        public string FinishLocalLimitText => string.Format(Fr, "{0:0.0}", settings.FinishLocalLimit);

        /// <summary>Compression des grandes échelles (comme HDRMultiscaleTransform) : force (%).</summary>
        public double FinishHdr {
            get => settings.FinishHdr * 100;
            set => SetFinish(Math.Round(Clamp(value, 0, 100) / 5) * 5 / 100, v => settings.FinishHdr = v, settings.FinishHdr, nameof(FinishHdrText));
        }
        public string FinishHdrText => settings.FinishHdr < 0.001 ? "aucune" : string.Format(Fr, "{0:0} %", settings.FinishHdr * 100);

        /// <summary>Échelle de la compression : couches d'ondelettes (3 à 7, soit 8 à 128 px).</summary>
        public double FinishHdrScale {
            get => settings.FinishHdrLayers;
            set => SetFinish(Math.Round(Clamp(value, 3, 7)), v => settings.FinishHdrLayers = (int)v, settings.FinishHdrLayers, nameof(FinishHdrScaleText));
        }
        public string FinishHdrScaleText => string.Format(Fr, "{0} px", 1 << settings.FinishHdrLayers);

        /// <summary>1.7.1 : satellites et fond du ciel : part du renforcement retirée hors de la planète (%).</summary>
        public double FinishMoons {
            get => settings.FinishMoons * 100;
            set => SetFinish(Math.Round(Clamp(value, 0, 100) / 5) * 5 / 100, v => settings.FinishMoons = v, settings.FinishMoons, nameof(FinishMoonsText));
        }
        public string FinishMoonsText => settings.FinishMoons < 0.001 ? "aucun" : string.Format(Fr, "{0:0} %", settings.FinishMoons * 100);

        private string finishText = "";
        public string FinishText { get => finishText; private set => Set(ref finishText, value); }

        private void SetFinish(double v, Action<double> apply, double old, string textProperty, [CallerMemberName] string name = null) {
            if (Math.Abs(v - old) < 1e-9) return;
            apply(v);
            Raise(name);
            Raise(textProperty);
            // le bord du disque a besoin du contour : il est ajusté tout seul, sans afficher la grille
            if (name == nameof(FinishLimb) && v > 0 && fitted == null && eph != null && eph.Planet != Planet.Saturn && image != null && !fitting)
                _ = FitAsync(false);
            FinishChanged();
        }

        private void FinishChanged() {
            finishDirty = true;
            UpdateFinishText();
            Schedule();
            saveTimer.Stop();
            saveTimer.Start();
        }

        /// <summary>Le contour a changé : les finitions qui s'en servent sont refaites.</summary>
        private void OutlineChanged() {
            if (Finishing.Active(settings)) FinishChanged();
        }

        /// <summary>Contour pour les finitions : celui de la rubrique Planète, avec ses retouches ; null sans contour.</summary>
        private DiskOutline FinishOutline() => fitted != null && eph != null ? Shown() : null;

        private void UpdateFinishText() {
            string t;
            if (settings.FinishLimb < 0.001) t = "";
            else if (eph == null) t = "Bord du disque : il faut la date et la planète (rubrique Planète).";
            else if (eph.Planet == Planet.Saturn) t = "Bord du disque : pas pour Saturne, les anneaux faussent le profil du bord.";
            else if (fitted == null) t = fitting ? "Bord du disque : ajustement du contour…" : "Bord du disque : il faut d'abord « Ajuster le contour » (rubrique Planète).";
            else if (!edgeOk) t = "Bord du disque : profil du bord pas encore mesuré sur l'image traitée.";
            else t = string.Format(Fr, "Bord mesuré sur l'image traitée : flou {0:0.0} px, assombrissement k = {1:0.00}.", edgeSigma, edgeK);
            // 1.7.1
            if (settings.FinishMoons > 0.001 && image != null && ReferenceEquals(moonsFor, image) && moonsMask == null)
                t = (t.Length > 0 ? t + " " : "") + "Satellites : pas de planète entière dans l'image (Lune, paysage) : sans effet.";
            FinishText = t;
        }

        private static float[] LumOf(float[] data, int pixels, int planes) {
            if (planes == 1) return data;
            var lum = new float[pixels];
            for (int i = 0; i < pixels; i++) {
                float s = 0;
                for (int c = 0; c < planes; c++) s += data[i * planes + c];
                lum[i] = s / planes;
            }
            return lum;
        }

        // ---------------- Enregistrement ----------------

        public IReadOnlyList<string> FormatChoices { get; } = new[] { "TIFF 16 bits", "PNG 16 bits", "FITS 16 bits", FormatJpeg };

        private string selectedFormat;
        public string SelectedFormat { get => selectedFormat; set { if (Set(ref selectedFormat, value ?? FormatChoices[0])) PianetaSettings.ProcessFormat = selectedFormat; } }

        private string savedText = "";
        public string SavedText { get => savedText; private set => Set(ref savedText, value); }

        private StackFileFormat FileFormat => selectedFormat == FormatJpeg ? StackFileFormat.Jpeg
            : selectedFormat.StartsWith("PNG", StringComparison.Ordinal) ? StackFileFormat.Png
            : selectedFormat.StartsWith("FITS", StringComparison.Ordinal) ? StackFileFormat.Fits : StackFileFormat.Tiff;

        private bool isBusy;
        public bool IsBusy { get => isBusy; private set { if (Set(ref isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

        private async Task SaveAsync() {
            var img = image;
            var data = result;
            if (img == null || data == null) return;
            var fmt = FileFormat;
            var crop = CropRect;   // 1.11.4 : recadrage, s'il est demandé
            IsBusy = true;
            try {
                string path = await Task.Run(() => {
                    string folder = !string.IsNullOrEmpty(img.SourcePath) ? Path.GetDirectoryName(img.SourcePath) : PianetaSettings.ProcessFolder;
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    string p = RecordingNames.Unique(folder, img.BaseName + "_traite", StackExport.Extension(fmt));
                    if (crop.HasValue) {
                        var c = crop.Value;
                        StackExport.Save01(Cut(data, img.Width, img.Planes, c), c.Width, c.Height, img.Planes, p, fmt, img.Meta);
                    } else {
                        StackExport.Save01(data, img.Width, img.Height, img.Planes, p, fmt, img.Meta);
                    }
                    return p;
                });
                lastSavedPath = path;
                SavedText = "Enregistrée : " + Path.GetFileName(path)
                          + (crop.HasValue ? string.Format(Fr, " (recadrée : {0} × {1} px)", crop.Value.Width, crop.Value.Height) : "");
                StatusText = "Image traitée enregistrée dans " + Path.GetDirectoryName(path) + ".";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Enregistrement impossible : {ex.Message}";
            } finally {
                IsBusy = false;
            }
        }

        private void OpenFolder() {
            try {
                if (!string.IsNullOrEmpty(lastSavedPath) && File.Exists(lastSavedPath))
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + lastSavedPath + "\"") { UseShellExecute = true });
            } catch (Exception ex) {
                StatusText = $"Ouverture du dossier impossible : {ex.Message}";
            }
        }

        // ---------------- Divers ----------------

        private string statusText = "";
        public string StatusText { get => statusText; set => Set(ref statusText, value); }

        public void Dispose() {
            timer.Stop();
            busyTimer.Stop();
            if (saveTimer.IsEnabled) { saveTimer.Stop(); PianetaSettings.ProcessSettings = Current().Serialize(); }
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
}
