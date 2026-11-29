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

namespace Pianeta.Ui {

    /// <summary>Une image de la série à dérotation (jalon T4a) : empilement, date, contour.</summary>
    public sealed class DerotationItem : INotifyPropertyChanged {

        private readonly Action<DerotationItem> dateChanged;

        internal DerotationItem(FloatImage image, DateTime? utc, string dateSource, Action<DerotationItem> dateChanged) {
            Image = image;
            Utc = utc;
            this.dateChanged = dateChanged;
            dateText = utc.HasValue ? utc.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";
            this.dateSource = dateSource;
        }

        internal FloatImage Image { get; }
        internal DateTime? Utc { get; private set; }
        internal DiskOutline Outline;
        internal PhysicalEphemeris Eph;
        internal double ShiftX, ShiftY;
        internal double Match = double.NaN;

        public string Name => string.IsNullOrEmpty(Image.SourcePath) ? Image.BaseName : Path.GetFileName(Image.SourcePath);

        private bool include = true;
        /// <summary>Image prise dans la moyenne.</summary>
        public bool Include { get => include; set { if (Set(ref include, value)) dateChanged?.Invoke(this); } }

        private string dateText;
        /// <summary>Heure de l'image (UT), modifiable.</summary>
        public string DateText {
            get => dateText;
            set {
                if (!Set(ref dateText, value ?? "")) return;
                if (PlanetGrid.ParseUtc(dateText, out var d)) { Utc = d; DateSource = "Heure saisie (UT)."; }
                else { Utc = null; DateSource = "Heure illisible : AAAA-MM-JJ HH:MM:SS, en UT."; }
                dateChanged?.Invoke(this);
            }
        }

        private string dateSource;
        public string DateSource { get => dateSource; private set => Set(ref dateSource, value); }

        private string info = "";
        public string Info { get => info; internal set => Set(ref info, value); }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    /// <summary>
    /// Fenêtre Dérotation (jalon T4a) : plusieurs empilements de la même soirée, chacun avec son contour (T3) et son heure,
    /// ramenés à une même heure puis moyennés, comme « De-rotation of images » dans WinJUPOS. Le bruit baisse sans le flou
    /// qu'ajouterait la rotation de la planète entre les vidéos.
    /// </summary>
    public sealed class DerotationViewModel : INotifyPropertyChanged {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly string[] PlanetNames = { "Jupiter", "Saturne", "Mars" };
        private const string FormatJpeg = "JPEG (pour partager)";

        private CancellationTokenSource cts;
        private string lastSavedPath;

        // résultat
        private float[] resultData;
        private int resultW, resultH, resultPlanes;
        private DiskOutline resultFrame;
        private PhysicalEphemeris resultEph;
        private DerotationItem resultRef;
        private int resultCount;
        private DateTime resultUtc;
        private int combined;

        public FoldStates Folds { get; } = new FoldStates(() => PianetaSettings.DerotSections, v => PianetaSettings.DerotSections = v,
                                                          new[] { "DrtImages", "DrtTime", "DrtRun", "DrtSave" });

        public ObservableCollection<DerotationItem> Items { get; } = new ObservableCollection<DerotationItem>();

        public DerotationViewModel() {
            northDown = PianetaSettings.PlanetNorthDown;
            mirror = PianetaSettings.PlanetMirror;
            limbDarkening = PianetaSettings.DerotLimbDarkening;
            fineRegister = PianetaSettings.DerotRegister;
            sharpSatellites = PianetaSettings.DerotSharpSatellites;
            selectedFormat = FormatChoices.Contains(PianetaSettings.DerotFormat) ? PianetaSettings.DerotFormat : FormatChoices[0];

            AddCommand = new PianetaCommand(async _ => await AddAsync(), _ => !IsBusy);
            RemoveCommand = new PianetaCommand(p => Remove(p as DerotationItem ?? SelectedItem), p => !IsBusy && (p is DerotationItem || SelectedItem != null));
            ClearCommand = new PianetaCommand(_ => { Items.Clear(); SelectedItem = null; InvalidateResult(); UpdateTimes(); }, _ => !IsBusy && Items.Count > 0);
            RefitCommand = new PianetaCommand(async _ => await FitAllAsync(true), _ => !IsBusy && Items.Count > 0);
            MidTimeCommand = new PianetaCommand(_ => { autoTarget = true; UpdateTimes(); }, _ => Items.Count > 0);
            RunCommand = new PianetaCommand(async _ => await RunAsync(), _ => !IsBusy && Usable().Count > 0);
            CancelCommand = new PianetaCommand(_ => cts?.Cancel(), _ => IsBusy);
            SaveCommand = new PianetaCommand(async _ => await SaveAsync(), _ => !IsBusy && resultData != null);
            OpenFolderCommand = new PianetaCommand(_ => OpenFolder(), _ => !string.IsNullOrEmpty(lastSavedPath));
            ProcessCommand = new PianetaCommand(_ => SendToProcessing(), _ => !IsBusy && resultData != null);
            StatusText = "Ajoute les empilements d'une même soirée (TIFF, PNG ou FITS) : chacun reçoit son contour et son heure, puis « Dérotation ».";
        }

        // ---------------- Commandes ----------------

        public ICommand AddCommand { get; }
        public ICommand RemoveCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand RefitCommand { get; }
        public ICommand MidTimeCommand { get; }
        public ICommand RunCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand ProcessCommand { get; }

        // ---------------- Images ----------------

        private DerotationItem selectedItem;
        public DerotationItem SelectedItem {
            get => selectedItem;
            set {
                if (!Set(ref selectedItem, value)) return;
                if (value != null) { showResult = false; Raise(nameof(ShowResult)); Raise(nameof(ShowSelected)); }
                Render();
            }
        }

        public bool HasItems => Items.Count > 0;

        private async Task AddAsync() {
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Empilements à dérotation (même planète, même soirée)",
                Filter = "Images (*.tif;*.tiff;*.png;*.fit;*.fits;*.fts)|*.tif;*.tiff;*.png;*.fit;*.fits;*.fts|Tous les fichiers (*.*)|*.*",
                Multiselect = true
            };
            try {
                string dir = PianetaSettings.DerotFolder;
                if (string.IsNullOrEmpty(dir)) dir = PianetaSettings.ProcessFolder;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            } catch (Exception) { }
            if (dlg.ShowDialog() != true || dlg.FileNames.Length == 0) return;
            await AddFilesAsync(dlg.FileNames);
        }

        /// <summary>Ajoute des empilements (boîte de dialogue, ou série de la fenêtre Empilement : jalon E3).</summary>
        internal async Task AddFilesAsync(IReadOnlyList<string> files) {
            if (files == null || files.Count == 0) return;
            if (IsBusy) { StatusText = "Un calcul est en cours : réessaie quand il sera fini."; return; }
            PianetaSettings.DerotFolder = Path.GetDirectoryName(files[0]);
            IsBusy = true;
            DerotationItem first = null;
            try {
                foreach (string f in files) {
                    if (Items.Any(i => string.Equals(i.Image.SourcePath, f, StringComparison.OrdinalIgnoreCase))) continue;
                    StatusText = "Lecture de " + Path.GetFileName(f) + "…";
                    FloatImage img;
                    try {
                        img = await Task.Run(() => ImageFile.Load(f));
                    } catch (Exception ex) {
                        Logger.Error(ex);
                        StatusText = $"{Path.GetFileName(f)} : lecture impossible ({ex.Message}).";
                        continue;
                    }
                    if (Items.Count == 0) {
                        var guess = PlanetGrid.PlanetFromName(Path.GetFileName(f));
                        if (guess.HasValue) { selectedPlanet = PlanetNames[(int)guess.Value]; Raise(nameof(SelectedPlanet)); }
                    }
                    // heure : celle du fichier (DATE-OBS d'un empilement de Pianeta en FITS), sinon celle du nom
                    DateTime? utc = null;
                    string source;
                    if (img.Meta != null && img.Meta.DateObs.Year >= 1900) {
                        utc = DateTime.SpecifyKind(img.Meta.DateObs, DateTimeKind.Utc);
                        source = "Heure lue dans le fichier.";
                    } else if (PlanetGrid.DateFromName(Path.GetFileName(f), out var d)) {
                        utc = d;
                        source = "Heure lue dans le nom du fichier.";
                    } else {
                        source = "Heure inconnue : saisis-la en UT (AAAA-MM-JJ HH:MM:SS).";
                    }
                    var item = new DerotationItem(img, utc, source, ItemChanged);
                    Items.Add(item);
                    first = first ?? item;
                }
            } finally {
                IsBusy = false;
            }
            Raise(nameof(HasItems));
            UpdateTimes();
            if (first != null) SelectedItem = first;
            await FitAllAsync(false);
        }

        private void Remove(DerotationItem item) {
            if (item == null) return;
            Items.Remove(item);
            if (SelectedItem == item) SelectedItem = Items.FirstOrDefault();
            Raise(nameof(HasItems));
            InvalidateResult();
            UpdateTimes();
        }

        private void ItemChanged(DerotationItem item) {
            item.Eph = item.Utc.HasValue ? PlanetEphemeris.Compute(CurrentPlanet, item.Utc.Value) : null;
            if (item.Utc.HasValue && item.Outline == null && !IsBusy) _ = FitAllAsync(false);
            item.Info = FormatInfo(item);
            InvalidateResult();
            UpdateTimes();
            if (item == SelectedItem) Render();
        }

        /// <summary>Contour de chaque image (T3) : bord réel, axe des bandes pour Jupiter.</summary>
        private async Task FitAllAsync(bool all) {
            if (IsBusy) return;
            IsBusy = true;
            var planet = CurrentPlanet;
            try {
                foreach (var item in Items.ToList()) {
                    item.Eph = item.Utc.HasValue ? PlanetEphemeris.Compute(planet, item.Utc.Value) : null;
                    if (item.Eph == null) { item.Info = "Heure inconnue : saisis-la pour ajuster le contour."; continue; }
                    if (item.Outline != null && !all) { item.Info = FormatInfo(item); continue; }
                    item.Info = "Contour en cours…";
                    StatusText = "Contour de " + item.Name + "…";
                    var img = item.Image;
                    var e = item.Eph;
                    var o = await Task.Run(() => LimbFit.Fit(Luminance(img), img.Width, img.Height, e.AxisRatio,
                                                             axisFromBelts: planet == Planet.Jupiter, edgeModel: planet != Planet.Saturn));
                    if (o != null) {
                        o.Theta = AxisAngle(o.Theta);
                        if (!double.IsNaN(o.BeltsTheta)) o.BeltsTheta = AxisAngle(o.BeltsTheta);
                        if (!double.IsNaN(o.LimbTheta)) o.LimbTheta = AxisAngle(o.LimbTheta);
                    }
                    item.Outline = o;
                    item.ShiftX = item.ShiftY = 0;
                    item.Match = double.NaN;
                    item.Info = FormatInfo(item);
                    if (item == SelectedItem) Render();
                }
                StatusText = Usable().Count > 0
                    ? "Contours ajustés : vérifie-les sur chaque image (grille), puis « Dérotation »."
                    : "Aucune image prête : il faut une heure et un contour pour chaque image.";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Ajustement des contours impossible : {ex.Message}";
            } finally {
                IsBusy = false;
            }
            InvalidateResult();
            UpdateTimes();
        }

        private string FormatInfo(DerotationItem item) {
            if (!item.Utc.HasValue) return "Heure inconnue : saisis-la pour ajuster le contour.";
            var o = item.Outline;
            var e = item.Eph;
            if (o == null) return e == null ? "" : "Contour introuvable : le disque doit être entier, sur un fond noir.";
            string cm = e == null ? "" : string.Format(Fr, " · MC {0}{1:0.0}°", e.Planet == Planet.Jupiter ? "II " : "", e.GridCm);
            string s = string.Format(Fr, "Contour : rayon {0:0.0} px{1} · axe {2:+0.0;−0.0;0}°{3}{4}",
                                     o.A, o.EdgeModel ? "" : " (mi-hauteur)", o.Theta, o.AxisFromBelts ? " (bandes)" : "", cm);
            if (!double.IsNaN(item.Match))
                s += string.Format(Fr, "\nRecalage {0:+0.0;−0.0;0} ; {1:+0.0;−0.0;0} px · corrélation des détails {2:0.000}", item.ShiftX, item.ShiftY, item.Match);
            return s;
        }

        private List<DerotationItem> Usable() =>
            Items.Where(i => i.Include && i.Utc.HasValue && i.Outline != null && i.Eph != null).ToList();

        // ---------------- Planète et heure ----------------

        public IReadOnlyList<string> PlanetChoices => PlanetNames;

        private string selectedPlanet = PlanetNames[0];
        public string SelectedPlanet {
            get => selectedPlanet;
            set {
                if (!Set(ref selectedPlanet, value ?? PlanetNames[0])) return;
                foreach (var i in Items) i.Outline = null;
                InvalidateResult();
                _ = FitAllAsync(true);
            }
        }

        private Planet CurrentPlanet => (Planet)Math.Max(0, Array.IndexOf(PlanetNames, selectedPlanet));

        private bool autoTarget = true;
        private DateTime? targetUtc;
        private string targetText = "";
        /// <summary>Heure à laquelle les images sont ramenées (UT) ; par défaut, le milieu de la série.</summary>
        public string TargetText {
            get => targetText;
            set {
                if (!Set(ref targetText, value ?? "")) return;
                autoTarget = false;
                targetUtc = PlanetGrid.ParseUtc(targetText, out var d) ? d : (DateTime?)null;
                InvalidateResult();
                UpdateTimeInfo();
            }
        }

        private string timeInfo = "";
        public string TimeInfo { get => timeInfo; private set => Set(ref timeInfo, value); }

        private void UpdateTimes() {
            var times = Items.Where(i => i.Include && i.Utc.HasValue).Select(i => i.Utc.Value).ToList();
            if (autoTarget) {
                targetUtc = times.Count > 0 ? new DateTime((long)times.Average(t => (double)t.Ticks), DateTimeKind.Utc) : (DateTime?)null;
                if (targetUtc.HasValue) targetUtc = new DateTime(targetUtc.Value.Ticks - targetUtc.Value.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
                targetText = targetUtc.HasValue ? targetUtc.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";
                Raise(nameof(TargetText));
            }
            UpdateTimeInfo();
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateTimeInfo() {
            var times = Items.Where(i => i.Include && i.Utc.HasValue).Select(i => i.Utc.Value).OrderBy(t => t).ToList();
            if (times.Count == 0) { TimeInfo = ""; return; }
            if (!targetUtc.HasValue) { TimeInfo = "Heure illisible : AAAA-MM-JJ HH:MM:SS, en UT."; return; }
            var e0 = PlanetEphemeris.Compute(CurrentPlanet, targetUtc.Value);
            double r1 = Derotation.SignedAngle(PlanetEphemeris.Compute(CurrentPlanet, times[0]).GridCm - e0.GridCm);
            double r2 = Derotation.SignedAngle(PlanetEphemeris.Compute(CurrentPlanet, times[times.Count - 1]).GridCm - e0.GridCm);
            string sys = CurrentPlanet == Planet.Jupiter ? "II" : "III";
            TimeInfo = string.Format(Fr, "Série de {0:HH:mm:ss} à {1:HH:mm:ss} ({2:0.0} min). Ramenées à {3:HH:mm:ss} UT (méridien central {4} {5:0.0}°), les images tournent de {6:+0.0;−0.0;0}° à {7:+0.0;−0.0;0}°.",
                                     times[0], times[times.Count - 1], (times[times.Count - 1] - times[0]).TotalMinutes, targetUtc.Value, sys, e0.GridCm, r1, r2)
                     + (Math.Max(Math.Abs(r1), Math.Abs(r2)) > 25 ? " Au-delà d'une vingtaine de degrés, les bords du disque sont moins bien couverts." : "");
        }

        // ---------------- Options ----------------

        private bool northDown;
        public bool NorthDown {
            get => northDown;
            set { if (Set(ref northDown, value)) { PianetaSettings.PlanetNorthDown = value; InvalidateResult(); Render(); } }
        }

        private bool mirror;
        public bool Mirror {
            get => mirror;
            set { if (Set(ref mirror, value)) { PianetaSettings.PlanetMirror = value; InvalidateResult(); Render(); } }
        }

        private bool limbDarkening;
        /// <summary>Compense l'assombrissement du bord : un détail amené du bord vers le centre retrouve sa luminosité.</summary>
        public bool LimbDarkening { get => limbDarkening; set { if (Set(ref limbDarkening, value)) { PianetaSettings.DerotLimbDarkening = value; InvalidateResult(); } } }

        private bool fineRegister;
        /// <summary>Recalage fin de chaque image sur la référence après dérotation (corrélation des détails).</summary>
        public bool FineRegister { get => fineRegister; set { if (Set(ref fineRegister, value)) { PianetaSettings.DerotRegister = value; InvalidateResult(); } } }

        private bool sharpSatellites;
        /// <summary>1.5.1 : loin du disque, seule l'image de référence compte ; les satellites ne laissent plus de traînée.</summary>
        public bool SharpSatellites {
            get => sharpSatellites;
            set { if (Set(ref sharpSatellites, value)) { PianetaSettings.DerotSharpSatellites = value; InvalidateResult(); } }
        }

        private bool showGrid = true;
        public bool ShowGrid { get => showGrid; set { if (Set(ref showGrid, value)) Render(); } }

        // ---------------- Dérotation ----------------

        private string resultText = "";
        public string ResultText { get => resultText; private set => Set(ref resultText, value); }

        private DerotationOptions Options() => new DerotationOptions {
            NorthDown = northDown, Mirror = mirror, LimbProfile = limbDarkening, SharpSatellites = sharpSatellites
        };

        private async Task RunAsync() {
            var list = Usable();
            if (list.Count == 0 || !targetUtc.HasValue) return;
            var target = targetUtc.Value;
            var planet = CurrentPlanet;
            var eph0 = PlanetEphemeris.Compute(planet, target);
            // référence : l'image la plus proche de l'heure choisie (la moins déformée)
            var reference = list.OrderBy(i => Math.Abs((i.Utc.Value - target).TotalSeconds)).First();
            int refIndex = list.IndexOf(reference);
            var opt = Options();
            var frame = reference.Outline;
            int w = reference.Image.Width, h = reference.Image.Height;
            int planes = list.Any(i => i.Image.Planes == 3) ? 3 : 1;
            bool register = fineRegister && list.Count > 1;
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            IsBusy = true;
            StatusText = register ? "Recalage fin, puis dérotation…" : "Dérotation…";
            var sw = Stopwatch.StartNew();
            try {
                var inputs = list.Select(i => new DerotationInput {
                    Image = i.Image, Outline = i.Outline, Eph = PlanetEphemeris.Compute(planet, i.Utc.Value), IsReference = i == reference
                }).ToList();
                var r = await Task.Run(() => {
                    double refMean = Derotation.DiskMean(reference.Image, reference.Outline, inputs[refIndex].Eph, opt);
                    foreach (var d in inputs) {
                        double m = Derotation.DiskMean(d.Image, d.Outline, d.Eph, opt);
                        d.Gain = m > 0 && refMean > 0 ? refMean / m : 1;
                    }
                    if (register) Derotation.Register(inputs, refIndex, frame, w, h, eph0, opt, ct);
                    var data = Derotation.Run(inputs, frame, w, h, eph0, opt, planes, ct);
                    double nOut = Derotation.FineNoise(data, w, h, planes, frame, eph0, opt);
                    double nRef = Derotation.FineNoise(reference.Image.Data, w, h, reference.Image.Planes, reference.Outline, inputs[refIndex].Eph, opt);
                    return (data, nOut / nRef);
                }, ct);
                for (int i = 0; i < list.Count; i++) {
                    list[i].ShiftX = inputs[i].ShiftX;
                    list[i].ShiftY = inputs[i].ShiftY;
                    list[i].Match = register ? inputs[i].Match : double.NaN;
                    list[i].Info = FormatInfo(list[i]);
                }
                resultData = r.data;
                resultW = w;
                resultH = h;
                resultPlanes = planes;
                resultFrame = frame;
                resultEph = eph0;
                resultRef = reference;
                resultCount = list.Count;
                resultUtc = target;
                combined = list.Sum(i => Math.Max(0, i.Image.Meta?.Combined ?? 0));
                lastSavedPath = null;
                SavedText = "";
                ResultText = string.Format(Fr, "{0} images ramenées à {1:HH:mm:ss} UT, dans le cadre de {2}.{3}",
                                           list.Count, target, reference.Name,
                                           double.IsNaN(r.Item2) ? "" : string.Format(Fr, " Bruit fin : ×{0:0.00} par rapport à cette seule image.", r.Item2));
                StatusText = string.Format(Fr, "Dérotation faite en {0:0.0} s.", sw.Elapsed.TotalSeconds);
                showResult = true;
                Raise(nameof(ShowResult));
                Raise(nameof(ShowSelected));
                Raise(nameof(HasResult));
                Render();
            } catch (OperationCanceledException) {
                StatusText = "Dérotation interrompue.";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Dérotation impossible : {ex.Message}";
            } finally {
                IsBusy = false;
                cts?.Dispose();
                cts = null;
            }
        }

        private void InvalidateResult() {
            if (resultData == null) return;
            resultData = null;
            ResultText = "";
            Raise(nameof(HasResult));
            if (showResult) { showResult = false; Raise(nameof(ShowResult)); Raise(nameof(ShowSelected)); Render(); }
            CommandManager.InvalidateRequerySuggested();
        }

        public bool HasResult => resultData != null;

        // ---------------- Affichage ----------------

        private bool showResult;
        public bool ShowResult {
            get => showResult;
            set { if (value && resultData == null) value = false; if (Set(ref showResult, value)) { Raise(nameof(ShowSelected)); Render(); } }
        }

        public bool ShowSelected {
            get => !showResult;
            set { ShowResult = !value; }
        }

        private ImageSource image;
        public ImageSource Image { get => image; private set => Set(ref image, value); }

        private string caption = "";
        public string Caption { get => caption; private set => Set(ref caption, value); }

        private void Render() {
            float[] data;
            int w, h, p;
            DiskOutline o;
            PhysicalEphemeris e;
            if (showResult && resultData != null) {
                data = resultData; w = resultW; h = resultH; p = resultPlanes;
                o = resultFrame; e = resultEph;
                Caption = string.Format(Fr, "Dérotation · {0} images · {1:HH:mm:ss} UT", resultCount, resultUtc);
            } else if (selectedItem != null) {
                var img = selectedItem.Image;
                data = img.Data; w = img.Width; h = img.Height; p = img.Planes;
                e = selectedItem.Eph;
                o = selectedItem.Outline?.Clone();
                if (o != null) { o.Cx += selectedItem.ShiftX; o.Cy += selectedItem.ShiftY; }
                Caption = selectedItem.Name + (selectedItem.Utc.HasValue ? string.Format(Fr, " · {0:HH:mm:ss} UT", selectedItem.Utc.Value) : "");
            } else {
                Image = null;
                Caption = "";
                return;
            }
            StackEngine.Levels(data, w * h, p, out float black, out float white);
            var bgr = Retouch.ToBgr24(data, w, h, p, black, white);
            if (showGrid && o != null && e != null) {
                PlanetGrid.Draw(bgr, w, h, PlanetGrid.Build(o, e, northDown, mirror));
                Caption += string.Format(Fr, " · grille, méridien central {0}{1:0.0}°", e.Planet == Planet.Jupiter ? "II " : "", e.GridCm);
            }
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, bgr, w * 3);
            b.Freeze();
            Image = b;
        }

        // ---------------- Enregistrement, Traitement ----------------

        public IReadOnlyList<string> FormatChoices { get; } = new[] { "TIFF 16 bits", "PNG 16 bits", "FITS 16 bits", FormatJpeg };

        private string selectedFormat;
        public string SelectedFormat { get => selectedFormat; set { if (Set(ref selectedFormat, value ?? FormatChoices[0])) PianetaSettings.DerotFormat = selectedFormat; } }

        private string savedText = "";
        public string SavedText { get => savedText; private set => Set(ref savedText, value); }

        private StackFileFormat FileFormat => selectedFormat == FormatJpeg ? StackFileFormat.Jpeg
            : selectedFormat.StartsWith("PNG", StringComparison.Ordinal) ? StackFileFormat.Png
            : selectedFormat.StartsWith("FITS", StringComparison.Ordinal) ? StackFileFormat.Fits : StackFileFormat.Tiff;

        /// <summary>Nom à la WinJUPOS, relu par Pianeta (heure et planète) : « 2026-02-24-2103_1-Jup_pianeta_derot2 ».</summary>
        private string ResultBaseName => PlanetGrid.WinJuposName(resultUtc, resultEph.Planet) + "_pianeta_derot" + resultCount.ToString(CultureInfo.InvariantCulture);

        private FitsMeta ResultMeta() {
            var m = resultRef?.Image.Meta ?? new FitsMeta();
            return new FitsMeta {
                DateObs = resultUtc, Combined = combined, Instrument = m.Instrument, Telescope = m.Telescope, Observer = m.Observer,
                Source = string.Format(CultureInfo.InvariantCulture, "Pianeta derotation de {0} images", resultCount)
            };
        }

        private async Task SaveAsync() {
            var data = resultData;
            if (data == null) return;
            var fmt = FileFormat;
            int w = resultW, h = resultH, p = resultPlanes;
            string folder = resultRef != null && !string.IsNullOrEmpty(resultRef.Image.SourcePath) ? Path.GetDirectoryName(resultRef.Image.SourcePath) : PianetaSettings.DerotFolder;
            string baseName = ResultBaseName;
            var meta = ResultMeta();
            IsBusy = true;
            try {
                string path = await Task.Run(() => {
                    string dir = folder;
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                    string pth = RecordingNames.Unique(dir, baseName, StackExport.Extension(fmt));
                    StackExport.Save01(data, w, h, p, pth, fmt, meta);
                    return pth;
                });
                lastSavedPath = path;
                SavedText = "Enregistrée : " + Path.GetFileName(path);
                StatusText = "Dérotation enregistrée dans " + Path.GetDirectoryName(path) + ".";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Enregistrement impossible : {ex.Message}";
            } finally {
                IsBusy = false;
            }
        }

        private void SendToProcessing() {
            if (resultData == null) return;
            var img = new FloatImage {
                Width = resultW, Height = resultH, Planes = resultPlanes, Data = (float[])resultData.Clone(),
                SourcePath = "",
                BaseName = ResultBaseName,
                Description = string.Format(Fr, "Dérotation de {0} images · {1} × {2} · {3}", resultCount, resultW, resultH, resultPlanes == 3 ? "couleur" : "monochrome"),
                Meta = ResultMeta()
            };
            ProcessLauncher.Open(img);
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

        private bool isBusy;
        public bool IsBusy { get => isBusy; private set { if (Set(ref isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

        private string statusText = "";
        public string StatusText { get => statusText; set => Set(ref statusText, value); }

        public void Dispose() => cts?.Cancel();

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

        /// <summary>Angle d'un axe ramené dans ]−90° ; 90°] (extrémité du haut).</summary>
        private static double AxisAngle(double a) {
            a = ((a % 180) + 180) % 180;
            return a > 90 ? a - 180 : a;
        }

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
