using NINA.Core.Utility;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using Pianeta.Core.Recording;
using Pianeta.Core.Poa;
using Pianeta.Core.Svb;
using Pianeta.Core.Toup;
using Pianeta.Core.Zwo;
using NINA.Profile.Interfaces;
using System.IO;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>
    /// Fenêtre Pianeta, jalon 1 : aperçu continu de la caméra de NINA, zone (ROI), binning, gain, pose,
    /// matrice de Bayer, mode IR, affichage, et mesure du débit (FPS) pour choisir la suite (voie rapide du jalon 2).
    /// </summary>
    public sealed partial class PianetaViewModel : INotifyPropertyChanged {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private const string FullSensor = "Plein capteur";
        private const double MaxExposureMs = 2000;

        private static readonly (string Label, int W, int H)[] RoiPresets = {
            ("1920 × 1080", 1920, 1080), ("1280 × 960", 1280, 960), ("1024 × 768", 1024, 768), ("800 × 600", 800, 600),
            ("640 × 480", 640, 480), ("512 × 512", 512, 512), ("320 × 240", 320, 240), ("256 × 256", 256, 256)
        };

        private readonly ICameraMediator mediator;
        private ICamera camera;
        private IPreviewEngine engine;
        private ZwoCamera zwo;
        private SvbCamera svb;           // 0.9.4 : voie rapide SVBony (SV605CC)
        private PoaCamera poa;           // 1.13.0 : voie rapide Player One
        private ToupCamera toup;         // 1.15.0 : voie rapide de la famille ToupTek (Altair, ToupTek, Omegon…)

        /// <summary>Caméra prise en charge par une voie rapide (SDK du fabricant).</summary>
        private bool HasFastCamera => zwo != null || svb != null || poa != null || toup != null;
        private readonly DispatcherTimer timer;
        private BayerPattern sensorPattern = BayerPattern.None;
        private int sensorWidth, sensorHeight;
        private double minExposureMs = 0.01;
        private bool loading;

        // Lus par le fil de rendu
        private volatile Frame lastFrame;
        private volatile bool autoStretchCache;
        private double gammaCache = 1;
        private int patternCache;   // BayerPattern, en int pour Volatile
        private int rendering;
        private long lastRenderTicks;
        private readonly Queue<long> displayTicks = new Queue<long>();
        private WriteableBitmap bitmap;
        private EngineStats lastStats;
        private double displayFps;

        private readonly IProfileService profile;

        public PianetaViewModel(ICameraMediator mediator, IProfileService profile,
                                IFocuserMediator focuserMediator = null, ITelescopeMediator telescopeMediator = null,
                                NinaServices services = null) {
            this.mediator = mediator;
            this.profile = profile;
            this.focuserMediator = focuserMediator;
            this.telescopeMediator = telescopeMediator;
            loading = true;
            exposureMs = PianetaSettings.ExposureMs;
            gain = PianetaSettings.Gain;
            selectedBin = Math.Max(1, (int)PianetaSettings.Binning);
            selectedBayer = BayerChoices.Contains(PianetaSettings.Bayer) ? PianetaSettings.Bayer : "Auto";
            irMode = PianetaSettings.IrMode;
            useVideo = PianetaSettings.UseVideo;
            autoStretch = PianetaSettings.AutoStretch;
            displayGamma = Clamp(PianetaSettings.DisplayGamma, 0.3, 3);
            useFastPath = PianetaSettings.UseFastPath;
            selectedFormat = PianetaSettings.Raw16 ? Format16 : Format8;
            highSpeed = PianetaSettings.HighSpeed;
            usbBandwidth = PianetaSettings.UsbBandwidth;
            objectName = PianetaSettings.ObjectName;
            filterName = PianetaSettings.FilterName;
            observer = PianetaSettings.Observer;
            telescope = PianetaSettings.Telescope;
            selectedNameStyle = PianetaSettings.WinJuposNames ? NameWinJupos : NameStandard;
            selectedLimitMode = LimitModes.Contains(PianetaSettings.LimitMode) ? PianetaSettings.LimitMode : LimitSeconds;
            limitValue = PianetaSettings.LimitValue > 0 ? PianetaSettings.LimitValue : 60;
            repeatCount = (int)Math.Max(1, Math.Min(MaxRepeat, Math.Round(PianetaSettings.RecordRepeat)));
            repeatPause = Math.Max(0, Math.Min(MaxRepeatPause, PianetaSettings.RecordRepeatPause));
            recordFolder = PianetaSettings.RecordFolder;
            selectedFileFormat = PianetaSettings.FileFormat == "AVI" ? FormatAvi : FormatSer;
            cameraGamma = PianetaSettings.CameraGamma;
            selectedAutoMode = PianetaSettings.AutoMode == AutoMoon ? AutoMoon : AutoPlanet;
            autoTarget = Clamp(PianetaSettings.AutoTarget, 30, 95);
            showReticle = PianetaSettings.ShowReticle;
            autoStretchCache = autoStretch;
            gammaCache = displayGamma;
            loading = false;

            StartStopCommand = new PianetaCommand(async _ => await StartStopAsync());
            RefreshCameraCommand = new PianetaCommand(_ => RefreshCamera(), _ => !IsRunning);
            CenterRoiCommand = new PianetaCommand(_ => { PianetaSettings.RoiCenterX = -1; PianetaSettings.RoiCenterY = -1; ApplySettings(); StatusText = "Zone recentrée au milieu du capteur."; });
            SetExposureCommand = new PianetaCommand(p => { if (TryParse(p as string, out double v)) ExposureMs = v; });
            CopyReportCommand = new PianetaCommand(_ => CopyReport());
            RecordCommand = new PianetaCommand(_ => StartSeries(), _ => IsRunning && !IsRecording && !SeriesRunning && autoCts == null);
            AutoCommand = new PianetaCommand(async _ => await AutoAsync(), _ => autoCts != null || (IsRunning && !IsRecording && !SeriesRunning));
            LinearGammaCommand = new PianetaCommand(_ => CameraGamma = cameraGammaDefault);
            PauseCommand = new PianetaCommand(_ => TogglePause(), _ => IsRecording);
            StopRecordCommand = new PianetaCommand(async _ => await StopSeriesAsync(), _ => IsRecording || SeriesRunning);
            ChooseFolderCommand = new PianetaCommand(_ => ChooseFolder(), _ => !IsRecording && !SeriesRunning);
            OpenFolderCommand = new PianetaCommand(_ => OpenFolder());
            // Jalon E1 : fenêtre Empilement
            StackLastCommand = new PianetaCommand(_ => StackLauncher.Open(PianetaSettings.LastVideo),
                                                  _ => !IsRecording && !string.IsNullOrEmpty(PianetaSettings.LastVideo));
            OpenStackCommand = new PianetaCommand(_ => StackLauncher.Open());
            // jalon E3 : la dernière série (récurrence) dans la fenêtre Empilement
            StackSeriesCommand = new PianetaCommand(_ => StackLauncher.OpenSeries(LastSeriesPaths()),
                                                    _ => !IsRecording && !SeriesRunning && LastSeriesPaths().Length > 1);
            InitAids();
            InitCollimation();
            InitGuide();
            InitAssistant();
            InitFocus();
            InitPlanet();
            InitMask();
            InitJournal();
            InitStars(services);

            RefreshCamera();

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, e) => UpdateStats();
            timer.Start();
        }

        #region Caméra

        private string cameraName = "";
        public string CameraName { get => cameraName; private set => SetField(ref cameraName, value); }

        private string cameraDetails = "";
        public string CameraDetails { get => cameraDetails; private set => SetField(ref cameraDetails, value); }

        private bool hasCamera;
        public bool HasCamera { get => hasCamera; private set => SetField(ref hasCamera, value); }

        /// <summary>Retrouve la caméra de l'onglet Caméra et adapte les listes (zones, binning, gain).</summary>
        public void RefreshCamera() {
            if (IsRunning) return;
            camera = NinaCamera.Find(mediator);
            bool connected = false;
            try { connected = camera != null && camera.Connected; } catch (Exception) { }
            HasCamera = connected;
            if (!connected) {
                CameraName = "Aucune caméra connectée";
                CameraDetails = "Connecte la caméra dans l'onglet Caméra de NINA, puis clique sur « Actualiser ».";
                PlaceholderText = "Aucune caméra connectée dans l'onglet Caméra de NINA.";
                CanSetGain = false;
                CanVideo = false;
                zwo = null;
                svb = null;
                poa = null;
                toup = null;
                UpdateFastPath(null);
                return;
            }

            try {
                sensorWidth = camera.CameraXSize;
                sensorHeight = camera.CameraYSize;
            } catch (Exception) { sensorWidth = sensorHeight = 0; }
            sensorPattern = NinaCamera.SensorPattern(camera);
            UpdatePatternCache();

            double pixel = 0;
            try { pixel = camera.PixelSizeX; } catch (Exception) { }
            pixelSizeUm = pixel;
            RaisePropertyChanged(nameof(ScaleText));
            RaisePropertyChanged(nameof(AiryText));
            int bits = 0;
            try { bits = camera.BitDepth; } catch (Exception) { }
            bool canSub = Reflect.Bool(Reflect.Get(camera, "CanSubSample"));
            CanVideo = Reflect.Bool(Reflect.Get(camera, "CanShowLiveView"));
            int maxBin = (int)Math.Max(1, Math.Min(4, Reflect.Num(Reflect.Get(camera, "MaxBinX"), 1)));
            double expMinSeconds = Reflect.Num(Reflect.Get(camera, "ExposureMin"), 0);
            minExposureMs = expMinSeconds > 0 ? Math.Max(0.001, expMinSeconds * 1000) : 0.01;

            CameraName = camera.Name;
            // 1.15.0 : famille ToupTek d'abord. Elle se reconnaît au pilote de NINA lui-même ; les recherches ZWO, SVBony et
            // Player One se font dans le SDK, où « la seule caméra ouverte » pourrait être une caméra de guidage.
            // Caméra de cette famille dont la voie rapide reste fermée (whyToup) : les autres SDK ne sont pas interrogés.
            string whyToup = null;
            toup = null;
            try { toup = ToupCamera.TryFind(camera, out whyToup); } catch (Exception ex) { Logger.Error(ex); whyToup = null; }
            zwo = null;
            svb = null;
            poa = null;
            string why = toup == null ? whyToup : null;
            if (toup == null && whyToup == null) zwo = ZwoCamera.TryFind(camera.Name, out why);
            if (toup == null && whyToup == null && zwo == null) {
                svb = SvbCamera.TryFind(camera.Name, out string whySvb);
                string whyPoa = null;
                if (svb == null) poa = PoaCamera.TryFind(camera.Name, out whyPoa);
                if (svb == null && poa == null) {
                    // 1.13.0 : NINA charge souvent plusieurs SDK au démarrage : raison donnée pour chacun de ceux qui sont chargés
                    var reasons = new List<string>();
                    if (NativeLibraries.FindLoadedModule(Pianeta.Core.Zwo.AsiSdk.DllFile) != null) reasons.Add(why);
                    if (NativeLibraries.FindLoadedModule(SvbSdk.DllFile) != null) reasons.Add(whySvb);
                    if (PoaSdk.LoadedDll() != null) reasons.Add(whyPoa);
                    why = reasons.Count == 0 ? "caméra d'une marque sans voie rapide (voies rapides : ZWO, SVBony, Player One, famille ToupTek)"
                                             : string.Join(" ; ", reasons);
                }
            }
            UpdateFastPath(why);
            CameraDetails = string.Format(Fr, "{0} × {1} px · pixels {2:0.##} µm · {3} bits · {4}\nZone (ROI) : {5} · vidéo du pilote : {6} · binning jusqu'à {7}×{7}",
                sensorWidth, sensorHeight, pixel, bits,
                sensorPattern == BayerPattern.None ? "monochrome" : "couleur " + sensorPattern,
                canSub ? "oui" : "non", CanVideo ? "oui" : "non", maxBin);
            PlaceholderText = "Clique sur « Démarrer l'aperçu ».";

            // Zones disponibles pour ce capteur
            string wanted = PianetaSettings.Roi;
            loading = true;
            var rois = new List<string> { FullSensor };
            if (canSub) {
                foreach (var p in RoiPresets) {
                    if (p.W <= sensorWidth && p.H <= sensorHeight && (p.W < sensorWidth || p.H < sensorHeight)) rois.Add(p.Label);
                }
            }
            SyncList(RoiChoices, rois);
            selectedRoi = rois.Contains(wanted) ? wanted : FullSensor;
            RaisePropertyChanged(nameof(SelectedRoi));

            var bins = new List<int>();
            for (int b = 1; b <= maxBin; b++) bins.Add(b);
            SyncList(BinChoices, bins);
            if (selectedBin > maxBin) selectedBin = 1;
            RaisePropertyChanged(nameof(SelectedBin));

            try {
                CanSetGain = camera.CanSetGain && camera.GainMax > camera.GainMin;
                GainMin = camera.GainMin;
                GainMax = camera.GainMax;
                if (CanSetGain) {
                    double g = gain >= 0 ? gain : camera.Gain;
                    gain = Clamp(Math.Round(g), GainMin, GainMax);
                    RaisePropertyChanged(nameof(Gain));
                }
            } catch (Exception) { CanSetGain = false; }

            exposureMs = Clamp(exposureMs, minExposureMs, MaxExposureMs);
            RaisePropertyChanged(nameof(ExposureMs));
            RaisePropertyChanged(nameof(ExposureText));
            RaisePropertyChanged(nameof(ExposureSlider));
            RaisePropertyChanged(nameof(ExposureSliderMin));
            loading = false;
        }

        private bool canVideo;
        public bool CanVideo { get => canVideo; private set => SetField(ref canVideo, value); }

        private bool useVideo;
        public bool UseVideo {
            get => useVideo;
            set { if (SetField(ref useVideo, value)) { PianetaSettings.UseVideo = value; ApplySettings(); } }
        }

        #endregion

        #region Voie rapide (SDK du fabricant)

        private const string Format8 = "8 bits (RAW8)";
        private const string Format16 = "16 bits (RAW16)";

        private bool fastPathAvailable;
        public bool FastPathAvailable { get => fastPathAvailable; private set => SetField(ref fastPathAvailable, value); }

        private string fastPathText = "";
        public string FastPathText { get => fastPathText; private set => SetField(ref fastPathText, value); }

        private bool useFastPath = true;
        /// <summary>Voie rapide demandée ; changée pendant la capture, elle relance la capture.</summary>
        public bool UseFastPath {
            get => useFastPath;
            set {
                if (!SetField(ref useFastPath, value)) return;
                PianetaSettings.UseFastPath = value;
                if (IsRunning) _ = RestartAsync();
            }
        }

        public IReadOnlyList<string> FormatChoices { get; } = new[] { Format8, Format16 };

        private string selectedFormat = Format8;
        public string SelectedFormat {
            get => selectedFormat;
            set {
                if (value == null || !SetField(ref selectedFormat, value)) return;
                PianetaSettings.Raw16 = value == Format16;
                if (value == Format16 && selectedFileFormat == FormatAvi) {
                    SelectedFileFormat = FormatSer;
                    RecordNotice = "16 bits : le fichier repasse en SER (l'AVI n'accepte que le 8 bits).";
                }
                ApplySettings();
            }
        }

        private bool hasHighSpeed;
        public bool HasHighSpeed { get => hasHighSpeed; private set { if (SetField(ref hasHighSpeed, value)) RaisePropertyChanged(nameof(HighSpeedLabel)); } }

        /// <summary>ZWO : convertisseur 10 bits rapide ; SVBony : vitesse de lecture du capteur (haute ou moyenne).</summary>
        public string HighSpeedLabel => toup != null ? "Vitesse de lecture maximale (sinon celle de NINA)"
                                      : svb != null ? "Vitesse de lecture haute (sinon moyenne)" : "Haute vitesse (convertisseur 10 bits)";

        private bool highSpeed = true;
        public bool HighSpeed {
            get => highSpeed;
            set { if (SetField(ref highSpeed, value)) { PianetaSettings.HighSpeed = value; ApplySettings(); } }
        }

        private bool hasBandwidth;
        public bool HasBandwidth { get => hasBandwidth; private set => SetField(ref hasBandwidth, value); }

        private double bandwidthMin = 40, bandwidthMax = 100;
        public double BandwidthMin { get => bandwidthMin; private set => SetField(ref bandwidthMin, value); }
        public double BandwidthMax { get => bandwidthMax; private set => SetField(ref bandwidthMax, value); }

        private double usbBandwidth = -1;
        /// <summary>Part de la bande passante USB réservée à la caméra, en %.</summary>
        public double UsbBandwidth {
            get => usbBandwidth < 0 ? BandwidthMax : usbBandwidth;
            set {
                double v = Clamp(Math.Round(value), BandwidthMin, BandwidthMax);
                if (!SetField(ref usbBandwidth, v)) return;
                RaisePropertyChanged(nameof(UsbBandwidthText));
                PianetaSettings.UsbBandwidth = v;
                ApplySettings();
            }
        }

        public string UsbBandwidthText => UsbBandwidth.ToString("0", Fr) + " %";

        /// <summary>Met à jour l'état de la voie rapide après la lecture de la caméra.</summary>
        private void UpdateFastPath(string reason) {
            FastPathAvailable = HasFastCamera;
            if (toup != null) {
                // 1.15.0 : ni gamma ni bande passante en % dans ce SDK ; « vitesse » de lecture 0…max (put_Speed), la case
                // « haute vitesse » choisit la vitesse maximale, sinon celle réglée dans NINA (Limite USB de l'onglet Caméra)
                FastPathText = string.Format(Fr, "SDK {0} (famille ToupTek) en mode vidéo (à l'essai) · {1} bits{2}", toup.Brand,
                    toup.NativeBits, string.IsNullOrEmpty(toup.SdkVersion) ? "" : " · SDK " + toup.SdkVersion);
                HasHighSpeed = toup.MaxSpeed > 0;
                RaisePropertyChanged(nameof(HighSpeedLabel));
                HasBandwidth = false;
                HasCameraGamma = false;
                return;
            }
            if (poa != null) {
                // 1.13.0 : ni haute vitesse ni gamma dans le SDK Player One ; bande passante USB en % (POA_USB_BANDWIDTH_LIMIT)
                FastPathText = string.Format(Fr, "SDK Player One en mode vidéo (à l'essai) · caméra n° {0} · {1}{2}", poa.Id,
                    poa.IsUsb3 ? "USB 3" : "USB 2", string.IsNullOrEmpty(poa.SdkVersion) ? "" : " · SDK " + poa.SdkVersion);
                HasHighSpeed = false;
                HasCameraGamma = false;
                HasBandwidth = poa.Caps.TryGetValue(PoaConfig.UsbBandwidthLimit, out var pb) && pb.IsWritable == PoaBool.True &&
                               pb.ValueType == PoaValueType.Int && pb.MaxValue.IntValue > pb.MinValue.IntValue;
                if (HasBandwidth) {
                    BandwidthMin = pb.MinValue.IntValue;
                    BandwidthMax = pb.MaxValue.IntValue;
                    // première utilisation : la valeur actuelle de la caméra
                    if (usbBandwidth < 0) usbBandwidth = poa.ReadInt(PoaConfig.UsbBandwidthLimit) ?? pb.DefaultValue.IntValue;
                    usbBandwidth = Clamp(usbBandwidth, BandwidthMin, BandwidthMax);
                    RaisePropertyChanged(nameof(UsbBandwidth));
                    RaisePropertyChanged(nameof(UsbBandwidthText));
                }
                return;
            }
            if (svb != null) {
                FastPathText = string.Format(Fr, "SDK SVBony en mode vidéo · caméra n° {0} · {1}{2}", svb.Id,
                    string.IsNullOrEmpty(svb.Info.PortType) ? "port inconnu" : svb.Info.PortType,
                    string.IsNullOrEmpty(svb.SdkVersion) ? "" : " · SDK " + svb.SdkVersion);
                HasHighSpeed = svb.Has(SvbControl.FrameSpeedMode);
                RaisePropertyChanged(nameof(HighSpeedLabel));
                HasBandwidth = false;       // pas de réglage de bande passante USB dans le SDK SVBony
                HasCameraGamma = false;     // gamma de la caméra laissé neutre (100) pendant la vidéo
                return;
            }
            if (zwo == null) {
                FastPathText = string.IsNullOrEmpty(reason) ? "indisponible" : "indisponible : " + reason;
                HasHighSpeed = false;
                HasBandwidth = false;
                HasCameraGamma = false;
                return;
            }
            FastPathText = string.Format(Fr, "SDK ZWO en mode vidéo · caméra n° {0} · {1}", zwo.Id,
                zwo.IsUsb3 ? "USB 3" : (zwo.Info.IsUSB3Camera == 1 ? "caméra USB 3 sur un port USB 2 : débit limité" : "USB 2"));
            HasHighSpeed = zwo.Has(AsiControl.HighSpeedMode);
            HasCameraGamma = zwo.Caps.TryGetValue(AsiControl.Gamma, out var gm) && gm.MaxValue > gm.MinValue;
            if (HasCameraGamma) {
                CameraGammaMin = gm.MinValue;
                CameraGammaMax = gm.MaxValue;
                cameraGammaDefault = gm.DefaultValue;
                cameraGamma = Clamp(cameraGamma, CameraGammaMin, CameraGammaMax);
                RaisePropertyChanged(nameof(CameraGamma));
                RaisePropertyChanged(nameof(CameraGammaText));
            }
            HasBandwidth = zwo.Caps.TryGetValue(AsiControl.BandwidthOverload, out var bw);
            if (HasBandwidth) {
                BandwidthMin = bw.MinValue;
                BandwidthMax = bw.MaxValue;
                // première utilisation : la valeur actuelle de la caméra
                if (usbBandwidth < 0) usbBandwidth = zwo.Read(AsiControl.BandwidthOverload) ?? bw.DefaultValue;
                usbBandwidth = Clamp(usbBandwidth, BandwidthMin, BandwidthMax);
                RaisePropertyChanged(nameof(UsbBandwidth));
                RaisePropertyChanged(nameof(UsbBandwidthText));
            }
        }

        private bool hasCameraGamma;
        /// <summary>Gamma réglable par le SDK de la caméra (voie rapide).</summary>
        public bool HasCameraGamma { get => hasCameraGamma; private set => SetField(ref hasCameraGamma, value); }

        private double cameraGammaMin = 1, cameraGammaMax = 100, cameraGammaDefault = 50;
        public double CameraGammaMin { get => cameraGammaMin; private set => SetField(ref cameraGammaMin, value); }
        public double CameraGammaMax { get => cameraGammaMax; private set => SetField(ref cameraGammaMax, value); }

        private double cameraGamma = 50;
        /// <summary>Gamma appliqué par la caméra aux données enregistrées : la valeur par défaut (50) les laisse linéaires.</summary>
        public double CameraGamma {
            get => cameraGamma;
            set {
                double v = Math.Round(Clamp(value, CameraGammaMin, CameraGammaMax));
                if (!SetField(ref cameraGamma, v)) return;
                RaisePropertyChanged(nameof(CameraGammaText));
                PianetaSettings.CameraGamma = v;
                ApplySettings();
            }
        }

        public string CameraGammaText => Math.Abs(cameraGamma - cameraGammaDefault) < 0.5
            ? cameraGamma.ToString("0", Fr) + " (linéaire)"
            : cameraGamma.ToString("0", Fr) + " (non linéaire)";

        public ICommand LinearGammaCommand { get; }

        private async Task RestartAsync() {
            await StopAsync();
            await StartStopAsync();
        }

        #endregion

        #region Zone, binning, gain, pose

        public ObservableCollection<string> RoiChoices { get; } = new ObservableCollection<string>();

        private string selectedRoi = FullSensor;
        public string SelectedRoi {
            get => selectedRoi;
            set {
                if (value == null) { RestoreLater(nameof(SelectedRoi)); return; }
                if (!SetField(ref selectedRoi, value) || loading) return;
                PianetaSettings.Roi = value;
                ApplySettings();
            }
        }

        public ObservableCollection<int> BinChoices { get; } = new ObservableCollection<int>();

        private int selectedBin = 1;
        public int SelectedBin {
            get => selectedBin;
            set {
                if (value < 1 || !SetField(ref selectedBin, value) || loading) return;
                PianetaSettings.Binning = value;
                ApplySettings();
            }
        }

        private bool canSetGain;
        public bool CanSetGain { get => canSetGain; private set => SetField(ref canSetGain, value); }

        private double gainMin, gainMax = 100;
        public double GainMin { get => gainMin; private set => SetField(ref gainMin, value); }
        public double GainMax { get => gainMax; private set => SetField(ref gainMax, value); }

        private double gain = -1;
        public double Gain {
            get => gain < 0 ? GainMin : gain;
            set {
                double v = Clamp(Math.Round(value), GainMin, GainMax);
                if (!SetField(ref gain, v) || loading) return;
                PianetaSettings.Gain = v;
                ApplySettings();
            }
        }

        private double exposureMs = 10;
        public double ExposureMs {
            get => exposureMs;
            set {
                double v = Clamp(value, minExposureMs, MaxExposureMs);
                v = v < 1 ? Math.Round(v, 3) : (v < 100 ? Math.Round(v, 1) : Math.Round(v));
                if (!SetField(ref exposureMs, v)) return;
                RaisePropertyChanged(nameof(ExposureText));
                RaisePropertyChanged(nameof(ExposureSlider));
                if (loading) return;
                PianetaSettings.ExposureMs = v;
                ApplySettings();
            }
        }

        /// <summary>Saisie de la pose en millisecondes (virgule ou point).</summary>
        public string ExposureText {
            get => exposureMs.ToString("0.###", Fr);
            set { if (TryParse(value, out double v)) ExposureMs = v; else RaisePropertyChanged(); }
        }

        /// <summary>Curseur logarithmique de la pose.</summary>
        public double ExposureSlider {
            get => Math.Log10(Math.Max(1e-6, exposureMs));
            set => ExposureMs = Math.Pow(10, value);
        }

        public double ExposureSliderMin => Math.Log10(Math.Max(0.001, minExposureMs));
        public double ExposureSliderMax => Math.Log10(MaxExposureMs);

        public ICommand CenterRoiCommand { get; }
        public ICommand SetExposureCommand { get; }

        /// <summary>Double-clic dans l'image : centre la zone sur ce point (coordonnées de l'image reçue).</summary>
        public void CenterRoiAt(double frameX, double frameY) {
            if (IsRecording) { StatusText = "La zone ne bouge pas pendant un enregistrement."; return; }
            var f = lastFrame;
            if (f == null || sensorWidth <= 0) return;
            int bin = Math.Max(1, f.Binning);
            // Image reçue en plein capteur (zone ignorée par le pilote) : pas de décalage
            bool full = f.Width * bin >= sensorWidth * 0.95 && f.Height * bin >= sensorHeight * 0.95;
            double sx = (full ? 0 : f.SensorX) + frameX * bin;
            double sy = (full ? 0 : f.SensorY) + frameY * bin;
            PianetaSettings.RoiCenterX = Clamp(sx, 0, sensorWidth);
            PianetaSettings.RoiCenterY = Clamp(sy, 0, sensorHeight);
            if (SelectedRoi == FullSensor) {
                StatusText = "Centre de zone mémorisé : choisis une taille de zone pour l'utiliser.";
            } else {
                StatusText = string.Format(Fr, "Zone centrée sur ({0:0} ; {1:0}) du capteur.", sx, sy);
                ApplySettings();
            }
        }

        /// <summary>Zone demandée, en pixels non binnés : largeur multiple de 8 × binning, origine paire (la matrice de Bayer reste en phase).</summary>
        private RoiRect ComputeRoi() {
            if (camera == null || SelectedRoi == FullSensor || sensorWidth <= 0 || sensorHeight <= 0) return null;
            var preset = RoiPresets.FirstOrDefault(p => p.Label == SelectedRoi);
            if (preset.Label == null) return null;
            int bin = Math.Max(1, SelectedBin);
            int stepW = 8 * bin, stepH = 2 * bin, stepXY = 2 * bin;
            int w = Math.Min(preset.W, sensorWidth) / stepW * stepW;
            int h = Math.Min(preset.H, sensorHeight) / stepH * stepH;
            if (w <= 0 || h <= 0) return null;
            double cx = PianetaSettings.RoiCenterX >= 0 ? PianetaSettings.RoiCenterX : sensorWidth / 2.0;
            double cy = PianetaSettings.RoiCenterY >= 0 ? PianetaSettings.RoiCenterY : sensorHeight / 2.0;
            int x = (int)Clamp(cx - w / 2.0, 0, sensorWidth - w) / stepXY * stepXY;
            int y = (int)Clamp(cy - h / 2.0, 0, sensorHeight - h) / stepXY * stepXY;
            return new RoiRect { X = x, Y = y, Width = w, Height = h };
        }

        private CaptureSettings BuildSettings() => new CaptureSettings {
            ExposureMs = exposureMs,
            Gain = CanSetGain ? (int)Math.Round(Gain) : -1,
            Binning = Math.Max(1, SelectedBin),
            Roi = ComputeRoi(),
            UseVideo = UseVideo,
            Raw16 = SelectedFormat == Format16,
            HighSpeed = HighSpeed,
            UsbBandwidth = HasBandwidth && usbBandwidth >= 0 ? (int)Math.Round(usbBandwidth) : -1,
            Gamma = HasCameraGamma ? (int)Math.Round(cameraGamma) : -1
        };

        private void ApplySettings() {
            if (engine != null && engine.IsRunning) engine.Update(BuildSettings());
        }

        #endregion

        #region Couleur et affichage

        public IReadOnlyList<string> BayerChoices { get; } = new[] { "Auto", "Mono", "RGGB", "BGGR", "GRBG", "GBRG" };

        private string selectedBayer = "Auto";
        public string SelectedBayer {
            get => selectedBayer;
            set { if (value != null && SetField(ref selectedBayer, value)) { PianetaSettings.Bayer = value; UpdatePatternCache(); } }
        }

        private bool irMode;
        /// <summary>Filtre passe-IR devant une caméra couleur : image traitée en monochrome, pleine résolution.</summary>
        public bool IrMode {
            get => irMode;
            set {
                if (!SetField(ref irMode, value)) return;
                PianetaSettings.IrMode = value;
                UpdatePatternCache();
                if (!value) irGainsCache = null;
                // nom de filtre de l'enregistrement : le filtre IR choisi, si la case était vide
                if (value && string.IsNullOrWhiteSpace(FilterName)) FilterName = ShortIrName(selectedIrFilter);
                RaisePropertyChanged(nameof(WavelengthNm));
                RaisePropertyChanged(nameof(AiryText));
            }
        }

        private void UpdatePatternCache() {
            // matrice réelle du capteur (pour les mesures par couleur, même en mode IR)
            BayerPattern bayer;
            if (useSimulator || selectedBayer == "Mono") bayer = BayerPattern.None;   // le simulateur fait des images monochromes
            else if (selectedBayer == "Auto") bayer = sensorPattern;
            else bayer = Enum.TryParse(selectedBayer, out BayerPattern parsed) ? parsed : BayerPattern.None;
            Volatile.Write(ref bayerCache, (int)bayer);
            // affichage et enregistrement : monochrome en mode IR
            Volatile.Write(ref patternCache, (int)(irMode ? BayerPattern.None : bayer));
            OnSimOpticsChanged();
        }

        private bool autoStretch = true;
        public bool AutoStretch {
            get => autoStretch;
            set { if (SetField(ref autoStretch, value)) { autoStretchCache = value; PianetaSettings.AutoStretch = value; } }
        }

        private double displayGamma = 1;
        /// <summary>Gamma d'affichage uniquement : les données ne sont pas modifiées.</summary>
        public double DisplayGamma {
            get => displayGamma;
            set {
                double v = Math.Round(Clamp(value, 0.3, 3), 2);
                if (!SetField(ref displayGamma, v)) return;
                Volatile.Write(ref gammaCache, v);
                PianetaSettings.DisplayGamma = v;
                RaisePropertyChanged(nameof(DisplayGammaText));
            }
        }

        public string DisplayGammaText => displayGamma.ToString("0.00", Fr);

        private bool showReticle;
        /// <summary>Réticule au centre de l'image (centrage de la planète, de l'étoile).</summary>
        public bool ShowReticle {
            get => showReticle;
            set { if (SetField(ref showReticle, value)) PianetaSettings.ShowReticle = value; }
        }

        private ImageSource image;
        public ImageSource Image { get => image; private set => SetField(ref image, value); }

        private bool showPlaceholder = true;
        public bool ShowPlaceholder { get => showPlaceholder; private set => SetField(ref showPlaceholder, value); }

        private string placeholderText = "";
        public string PlaceholderText { get => placeholderText; private set => SetField(ref placeholderText, value); }

        private string frameInfoText = "";
        public string FrameInfoText { get => frameInfoText; private set => SetField(ref frameInfoText, value); }

        private string statsText = "FPS caméra —";
        public string StatsText { get => statsText; private set => SetField(ref statsText, value); }

        private string statusText = "";
        public string StatusText { get => statusText; set => SetField(ref statusText, value); }

        /// <summary>Taille de la dernière image reçue (conversion des clics).</summary>
        public int LastFrameWidth => lastFrame?.Width ?? 0;
        public int LastFrameHeight => lastFrame?.Height ?? 0;

        #endregion

        #region Démarrage, arrêt, images

        private bool isRunning;
        public bool IsRunning {
            get => isRunning;
            private set { if (SetField(ref isRunning, value)) { RaisePropertyChanged(nameof(StartStopText)); CommandManager.InvalidateRequerySuggested(); } }
        }

        public string StartStopText => isRunning ? "Arrêter l'aperçu" : "Démarrer l'aperçu";

        public ICommand StartStopCommand { get; }
        public ICommand RefreshCameraCommand { get; }

        private async Task StartStopAsync() {
            if (IsRunning) {
                await StopRecordingAsync();
                await StopAsync();
                return;
            }
            RefreshCamera();
            if (useSimulator) {
                StartEngine(new SimulatorEngine(BuildSimSettings()),
                    "Simulateur d'étoile défocalisée en cours : la caméra n'est pas utilisée (onglet Collimation pour le régler).");
                return;
            }
            if (!HasCamera) { StatusText = "Connecte d'abord la caméra dans l'onglet Caméra de NINA."; return; }
            if (NinaCamera.NinaIsExposing(mediator)) {
                StatusText = "NINA utilise la caméra (séquence, mise au point, astrométrie…). Attends la fin ou arrête-la, puis relance l'aperçu.";
                return;
            }
            bool fast = UseFastPath && HasFastCamera;
            Func<bool> busy = () => NinaCamera.NinaIsExposing(mediator);
            var e = !fast ? new PreviewEngine(camera)
                  : toup != null ? new ToupVideoEngine(toup, busy)
                  : zwo != null ? new ZwoVideoEngine(zwo, busy)
                  : svb != null ? new SvbVideoEngine(svb, busy)
                  : (IPreviewEngine)new PoaVideoEngine(poa, busy);
            StartEngine(e, fast ? string.Format("Vidéo en cours (voie rapide {0}). Ne lance pas de séquence NINA pendant la vidéo.",
                                                toup != null ? toup.Brand : zwo != null ? "ZWO" : svb != null ? "SVBony" : "Player One")
                                : "Aperçu en cours (voie NINA). Ne lance pas de séquence NINA pendant l'aperçu.");
        }

        /// <summary>Voie rapide d'un fabricant (vidéo du SDK), par opposition à la voie NINA et au simulateur.</summary>
        private static bool IsFastEngine(IPreviewEngine e) => e is ZwoVideoEngine || e is SvbVideoEngine || e is PoaVideoEngine || e is ToupVideoEngine;

        private void StartEngine(IPreviewEngine e, string status) {
            engine = e;
            e.FrameReady += OnFrame;
            // messages et fin ignorés s'ils viennent d'une capture déjà remplacée (changement de voie)
            e.Info += msg => Dispatch(() => { if (engine == e) StatusText = msg; });
            e.Ended += reason => Dispatch(() => {
                if (engine != e) return;
                if (IsRecording) _ = StopRecordingAsync();
                IsRunning = false;
                StatusText = reason ?? "Aperçu arrêté. La caméra est rendue à NINA.";
            });
            lock (displayTicks) displayTicks.Clear();
            latestStats = null;
            IsRunning = true;
            StatusText = status;
            PlaceholderText = "En attente de la première image…";
            e.Start(BuildSettings());
        }

        public async Task StopAsync() {
            var e = engine;
            if (e == null) return;
            await e.StopAsync();
            IsRunning = false;
        }

        /// <summary>Fermeture de la fenêtre ou de NINA : arrêt immédiat et caméra rendue.</summary>
        public void Shutdown() {
            timer.Stop();
            ShutdownStars();
            guideTimer?.Stop();
            guideActive = false;
            sound.Dispose();
            // fermeture : fin d'enregistrement synchrone (sans renommage), sinon le fichier SER resterait incomplet
            var rec = recorder;
            if (rec != null) {
                recorder = null;
                if (engine != null) engine.Recorder = null;
                try {
                    rec.StopAsync().Wait(TimeSpan.FromSeconds(15));
                    WriteReport(Path.ChangeExtension(rec.File.Path, ".txt"), rec.File.Path, rec.GetStats(), 0, rec.WriteError);
                } catch (Exception ex) { Logger.Error(ex); }
            }
            try { engine?.StopNow(); } catch (Exception) { }
        }

        /// <summary>Image reçue (fil de capture) : rendue en tâche de fond, 30 images par seconde au plus à l'écran.</summary>
        private void OnFrame(Frame frame) {
            lastFrame = frame;
            if (collecting) CollectForMeasure(frame);
            long now = Stopwatch.GetTimestamp();
            if (now - Interlocked.Read(ref lastRenderTicks) < Stopwatch.Frequency / 30) return;
            if (Interlocked.CompareExchange(ref rendering, 1, 0) != 0) return;
            Interlocked.Exchange(ref lastRenderTicks, now);
            var pattern = (BayerPattern)Volatile.Read(ref patternCache);
            var bayer = (BayerPattern)Volatile.Read(ref bayerCache);
            bool stretch = autoStretchCache;
            bool strong = maskStretchCache;
            double gamma = Volatile.Read(ref gammaCache);
            double saturation = Volatile.Read(ref saturationCache);
            double zone = Volatile.Read(ref measureFractionCache);
            var gains = pattern == BayerPattern.None ? irGainsCache : null;
            Task.Run(() => {
                RenderedFrame r = null;
                FrameStats st = null;
                try {
                    // 1.14.0 : blanc de l'étirement automatique lissé d'une image à l'autre (une étoile au point presque dans un
                    // seul pixel faisait clignoter le fond) ; une seule image est rendue à la fois (drapeau « rendering »)
                    r = FrameRenderer.Render(frame, pattern, stretch, gamma, saturation, gains != null ? bayer : BayerPattern.None, gains, strong, stretchMemory);
                    st = FrameStats.Compute(frame, zone);
                    if (st != null) latestStats = st;
                    var an = FrameAnalysis.Compute(frame, bayer, zone);
                    if (an != null) analyses.Enqueue((Stopwatch.GetTimestamp(), an));
                    LocateForGuide(frame);
                    TrackPlanetFrame(frame);
                } catch (Exception ex) { Logger.Error(ex); }
                var d = Application.Current?.Dispatcher;
                if (r == null || d == null) { Interlocked.Exchange(ref rendering, 0); return; }
                d.BeginInvoke(new Action(() => {
                    try { Show(r, pattern); ShowHistogram(st); } catch (Exception ex) { Logger.Error(ex); } finally { Interlocked.Exchange(ref rendering, 0); }
                }));
            });
        }

        private readonly StretchMemory stretchMemory = new StretchMemory();

        private void Show(RenderedFrame r, BayerPattern pattern) {
            var format = r.Color ? PixelFormats.Bgr24 : PixelFormats.Gray8;
            if (bitmap == null || bitmap.PixelWidth != r.Width || bitmap.PixelHeight != r.Height || bitmap.Format != format) {
                bitmap = new WriteableBitmap(r.Width, r.Height, 96, 96, format, null);
                Image = bitmap;
            }
            bitmap.WritePixels(new Int32Rect(0, 0, r.Width, r.Height), r.Pixels, r.Stride, 0);
            ShowPlaceholder = false;
            double pct = r.FullScale > 0 ? 100.0 * r.MaxValue / r.FullScale : 0;
            FrameInfoText = string.Format(Fr, "{0} × {1} · {2} · max {3:N0} ADU ({4:0} %)", r.Width, r.Height,
                pattern == BayerPattern.None ? "mono" : "couleur " + pattern, r.MaxValue, pct);
            long now = Stopwatch.GetTimestamp();
            lock (displayTicks) {
                displayTicks.Enqueue(now);
                while (displayTicks.Count > 2 && (now - displayTicks.Peek()) / (double)Stopwatch.Frequency > 2.0) displayTicks.Dequeue();
            }
        }

        private void UpdateStats() {
            try { TickStars(); } catch (Exception ex) { Logger.Error(ex); }
            UpdateRecordStats();
            try { UpdateAids(); } catch (Exception ex) { Logger.Error(ex); }
            var e = engine;
            if (e == null || !IsRunning) {
                if (!IsRunning) StatsText = "FPS caméra —";
                return;
            }
            var s = e.GetStats();
            lastStats = s;
            lock (displayTicks) {
                displayFps = 0;
                if (displayTicks.Count >= 2) {
                    double sec = (displayTicks.Last() - displayTicks.Peek()) / (double)Stopwatch.Frequency;
                    if (sec > 0) displayFps = (displayTicks.Count - 1) / sec;
                }
            }
            StatsText = string.Format(Fr, "FPS caméra {0:0.0} · écran {1:0} i/s · lecture {2:0.0} ms · copie {3:0.0} ms · {4:N0} images{5} · {6}",
                s.CameraFps, displayFps, s.AcquireMs, s.ConvertMs, s.Frames,
                s.Dropped >= 0 ? string.Format(Fr, " · perdues {0:N0}", s.Dropped) : "", s.Mode);
        }

        #endregion

        #region Enregistrement (jalon 3)

        private const string NameStandard = "Objet_date_heureUT";
        private const string NameWinJupos = "WinJUPOS (milieu de la vidéo)";
        private const string LimitNone = "Illimitée";
        private const string LimitSeconds = "Secondes";
        private const string LimitFrames = "Images";

        private FrameRecorder recorder;
        private CaptureSettings recordSettings;
        private string recordMode = "";
        private long droppedAtStart;
        private BayerPattern recordPattern;
        private int recordWidth, recordHeight, recordDepth;
        private double recordTemperature = double.NaN;
        private string recordScope = "";
        private string recordLimit = "";
        private string recordObject = "";

        public ICommand RecordCommand { get; }
        public ICommand PauseCommand { get; }
        public ICommand StopRecordCommand { get; }
        public ICommand ChooseFolderCommand { get; }
        public ICommand OpenFolderCommand { get; }
        /// <summary>Jalon E1 : ouvre la fenêtre Empilement avec la dernière vidéo enregistrée.</summary>
        public ICommand StackLastCommand { get; }
        public ICommand OpenStackCommand { get; }
        /// <summary>Jalon E3 : ouvre la fenêtre Empilement avec les vidéos de la dernière série.</summary>
        public ICommand StackSeriesCommand { get; }

        private static string[] LastSeriesPaths() =>
            (PianetaSettings.LastSeries ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);

        public IReadOnlyList<string> ObjectChoices { get; } = new[] { "Lune", "Mercure", "Vénus", "Mars", "Jupiter", "Saturne", "Uranus", "Neptune", "Étoile" };

        private string objectName = "";
        public string ObjectName {
            get => objectName;
            set {
                string old = objectName;
                if (!SetField(ref objectName, (value ?? "").Trim())) return;
                PianetaSettings.ObjectName = objectName;
                RaisePropertyChanged(nameof(AutoMaxExposureText));
                RaisePropertyChanged(nameof(AutoMaxExposureLabel));
                RaisePropertyChanged(nameof(SelectedObjectChoice));
                OnObjectChanged(old, objectName);   // jalon 9 : profils par objet
            }
        }

        private string filterName = "";
        public string FilterName { get => filterName; set { if (SetField(ref filterName, value ?? "")) PianetaSettings.FilterName = filterName; } }

        private string observer = "";
        public string Observer { get => observer; set { if (SetField(ref observer, value ?? "")) PianetaSettings.Observer = observer; } }

        private string telescope = "";
        /// <summary>Nom du télescope pour l'en-tête SER ; vide : celui du profil NINA.</summary>
        public string Telescope { get => telescope; set { if (SetField(ref telescope, value ?? "")) PianetaSettings.Telescope = telescope; } }

        private const string FormatSer = "SER";
        private const string FormatAvi = "AVI (8 bits)";

        public IReadOnlyList<string> FileFormats { get; } = new[] { FormatSer, FormatAvi };

        private string selectedFileFormat = FormatSer;
        public string SelectedFileFormat {
            get => selectedFileFormat;
            set {
                if (value == null || !SetField(ref selectedFileFormat, value)) return;
                PianetaSettings.FileFormat = value == FormatAvi ? "AVI" : "SER";
                RaisePropertyChanged(nameof(FileFormatHint));
                if (value == FormatAvi) {
                    if (!HasFastCamera || !UseFastPath) {
                        RecordNotice = "AVI : 8 bits seulement, donc voie rapide en 8 bits (RAW8). Avec la voie NINA, enregistrer en SER.";
                    } else if (selectedFormat != Format8) {
                        SelectedFormat = Format8;
                        RecordNotice = "AVI : passage en 8 bits (RAW8), la vidéo redémarre un instant.";
                    } else {
                        RecordNotice = "";
                    }
                } else {
                    RecordNotice = "";
                }
            }
        }

        public string FileFormatHint => selectedFileFormat == FormatAvi
            ? "AVI : 8 bits seulement (voie rapide, RAW8), sans date par image ni matrice de Bayer dans le fichier (à indiquer au dématriçage). Au-delà de 1 Go : AVI 2.0 (OpenDML). Le SER reste conseillé."
            : "SER : 8 ou 16 bits, date de chaque image, matrice de Bayer dans l'en-tête. Conseillé.";

        public IReadOnlyList<string> NameStyles { get; } = new[] { NameStandard, NameWinJupos };

        private string selectedNameStyle = NameStandard;
        public string SelectedNameStyle {
            get => selectedNameStyle;
            set { if (value != null && SetField(ref selectedNameStyle, value)) PianetaSettings.WinJuposNames = value == NameWinJupos; }
        }

        public IReadOnlyList<string> LimitModes { get; } = new[] { LimitNone, LimitSeconds, LimitFrames };

        private string selectedLimitMode = LimitSeconds;
        public string SelectedLimitMode {
            get => selectedLimitMode;
            set {
                if (value == null || !SetField(ref selectedLimitMode, value)) return;
                PianetaSettings.LimitMode = value;
                RaisePropertyChanged(nameof(HasLimit));
                RaisePropertyChanged(nameof(RepeatHint));
            }
        }

        public bool HasLimit => selectedLimitMode != LimitNone;

        private double limitValue = 60;
        public string LimitValueText {
            get => limitValue.ToString("0.##", Fr);
            set {
                if (TryParse(value, out double v)) { limitValue = v; PianetaSettings.LimitValue = v; }
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(RepeatHint));
            }
        }

        // ---- 1.7.2 : récurrence (plusieurs vidéos à la suite) ----

        private const int MaxRepeat = 999;
        private int repeatCount = 1;
        /// <summary>Nombre de vidéos enregistrées à la suite par le bouton Enregistrer (1 au départ).</summary>
        public string RepeatText {
            get => repeatCount.ToString(Fr);
            set {
                if (TryParse(value, out double v)) {
                    repeatCount = (int)Math.Max(1, Math.Min(MaxRepeat, Math.Round(v)));
                    PianetaSettings.RecordRepeat = repeatCount;
                }
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(RepeatHint));
            }
        }

        private const double MaxRepeatPause = 3600;
        private double repeatPause;
        /// <summary>Pause entre deux vidéos de la série (secondes).</summary>
        public string RepeatPauseText {
            get => repeatPause.ToString("0.#", Fr);
            set {
                if (TryParse(value, out double v)) {
                    repeatPause = Math.Max(0, Math.Min(MaxRepeatPause, v));
                    PianetaSettings.RecordRepeatPause = repeatPause;
                }
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(RepeatHint));
            }
        }

        public string RepeatHint {
            get {
                if (repeatCount <= 1) return "";
                if (!HasLimit) return "Récurrence : il faut une durée limitée (secondes ou images) ; en durée illimitée, une seule vidéo est enregistrée.";
                string each = selectedLimitMode == LimitFrames ? string.Format(Fr, "{0:N0} images", Math.Round(limitValue)) : string.Format(Fr, "{0:0.#} s", limitValue);
                string gap = repeatPause > 0 ? string.Format(Fr, ", avec {0:0.#} s de pause entre deux (le filtre peut y être changé)", repeatPause) : " à la suite";
                return string.Format(Fr, "{0} vidéos de {1}{2}, chacune avec son nom et son compte rendu ; ■ arrête la série (la vidéo en cours est gardée).",
                                     repeatCount, each, gap);
            }
        }

        private int seriesIndex, seriesTotal;
        private double seriesPause;
        private readonly List<string> seriesPaths = new List<string>();
        private CancellationTokenSource seriesWait;
        private bool seriesRunning;
        /// <summary>Série de vidéos en cours (entre deux vidéos aussi).</summary>
        public bool SeriesRunning {
            get => seriesRunning;
            private set {
                if (!SetField(ref seriesRunning, value)) return;
                RaisePropertyChanged(nameof(NotRecording));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void StartSeries() {
            seriesTotal = HasLimit ? repeatCount : 1;
            seriesIndex = 1;
            seriesPause = repeatPause;
            seriesPaths.Clear();
            SeriesRunning = seriesTotal > 1;
            StartRecording();
            if (!IsRecording) EndSeries();
        }

        private void EndSeries() {
            SeriesRunning = false;
            seriesIndex = seriesTotal = 0;
            try { seriesWait?.Cancel(); } catch (ObjectDisposedException) { }
        }

        /// <summary>Pause entre deux vidéos, décomptée dans la ligne d'enregistrement ; faux si la série a été arrêtée.</summary>
        private async Task<bool> SeriesPauseAsync() {
            var cts = new CancellationTokenSource();
            seriesWait = cts;
            try {
                var end = DateTime.UtcNow.AddSeconds(seriesPause);
                while (true) {
                    if (!SeriesRunning || !IsRunning || engine == null) return false;
                    double left = (end - DateTime.UtcNow).TotalSeconds;
                    if (left <= 0) return true;
                    RecordText = string.Format(Fr, "PAUSE avant la vidéo {0}/{1} : {2:0} s", seriesIndex + 1, seriesTotal, Math.Ceiling(left));
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(0.5, left)), cts.Token);
                }
            } catch (OperationCanceledException) {
                return false;
            } finally {
                if (ReferenceEquals(seriesWait, cts)) seriesWait = null;
                cts.Dispose();
                RecordText = "";
            }
        }

        /// <summary>Bouton ■ : arrête la vidéo en cours (gardée) et les suivantes.</summary>
        private async Task StopSeriesAsync() {
            if (recorder == null) {
                // entre deux vidéos : la suivante ne démarrera pas
                if (SeriesRunning) {
                    StatusText = string.Format(Fr, "Série arrêtée après la vidéo {0} / {1}.", seriesIndex, seriesTotal);
                    EndSeries();
                }
                return;
            }
            await StopRecordingAsync();
        }

        private string recordFolder = "";
        /// <summary>Dossier des vidéos ; par défaut, sous-dossier Pianeta du dossier des images de NINA.</summary>
        public string RecordFolder {
            get {
                if (!string.IsNullOrWhiteSpace(recordFolder)) return recordFolder;
                string nina = Reflect.GetPath(profile, "ActiveProfile.ImageFileSettings.FilePath") as string;
                string root = string.IsNullOrWhiteSpace(nina) ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : nina;
                return Path.Combine(root, "Pianeta");
            }
            set { if (SetField(ref recordFolder, value ?? "")) PianetaSettings.RecordFolder = recordFolder; }
        }

        private bool isRecording;
        public bool IsRecording {
            get => isRecording;
            private set {
                if (!SetField(ref isRecording, value)) return;
                RaisePropertyChanged(nameof(NotRecording));
                RaisePropertyChanged(nameof(FilterEditable));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>Réglages qui changent la taille ou le format des images : bloqués pendant un enregistrement.</summary>
        public bool NotRecording => !isRecording && !seriesRunning;

        /// <summary>1.7.2 : le filtre se change aussi pendant la pause d'une série (changement de filtre à la main).</summary>
        public bool FilterEditable => !isRecording;

        private bool isPaused;
        public bool IsPaused { get => isPaused; private set { if (SetField(ref isPaused, value)) RaisePropertyChanged(nameof(PauseText)); } }

        public string PauseText => isPaused ? "Reprendre" : "Pause";

        private string recordText = "";
        public string RecordText { get => recordText; private set => SetField(ref recordText, value); }

        private string recordNotice = "";
        /// <summary>Message sous les boutons d'enregistrement : changement de format imposé, enregistrement refusé.</summary>
        public string RecordNotice {
            get => recordNotice;
            private set { if (SetField(ref recordNotice, value ?? "")) RaisePropertyChanged(nameof(HasRecordNotice)); }
        }

        public bool HasRecordNotice => !string.IsNullOrEmpty(recordNotice);

        private void ChooseFolder() {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier des vidéos Pianeta" };
            try { if (Directory.Exists(RecordFolder)) dlg.InitialDirectory = RecordFolder; } catch (Exception) { }
            if (dlg.ShowDialog() == true) RecordFolder = dlg.FolderName;
        }

        private void OpenFolder() {
            try {
                Directory.CreateDirectory(RecordFolder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + RecordFolder + "\"") { UseShellExecute = true });
            } catch (Exception ex) {
                StatusText = $"Ouverture du dossier impossible : {ex.Message}";
            }
        }

        /// <summary>
        /// Démarre l'enregistrement. Jalon 8 : « Enregistrer 10 s (SER) » de l'onglet Collimation force le format SER, la durée
        /// et le nom d'objet, sans toucher aux réglages de l'onglet Acquisition.
        /// </summary>
        private void StartRecording(bool forceSer = false, double? limitSeconds = null, string objectOverride = null) {
            var e = engine;
            if (!IsRunning || e == null || IsRecording) return;
            var st = e.GetStats();
            if (st.Width <= 0 || st.Height <= 0) { StatusText = "Attends la première image avant d'enregistrer."; return; }

            bool fast = IsFastEngine(e);
            recordDepth = fast ? (SelectedFormat == Format16 ? 16 : 8) : 16;
            recordWidth = st.Width;
            recordHeight = st.Height;
            recordPattern = (BayerPattern)Volatile.Read(ref patternCache);
            var color = recordPattern switch {
                BayerPattern.RGGB => SerColor.BayerRGGB,
                BayerPattern.BGGR => SerColor.BayerBGGR,
                BayerPattern.GRBG => SerColor.BayerGRBG,
                BayerPattern.GBRG => SerColor.BayerGBRG,
                _ => SerColor.Mono
            };
            string scope = !string.IsNullOrWhiteSpace(Telescope) ? Telescope : Reflect.GetPath(profile, "ActiveProfile.TelescopeSettings.Name") as string;

            if (!forceSer) SaveProfile(ObjectName);   // jalon 9 : le profil de l'objet garde les réglages de la vidéo
            bool avi = !forceSer && selectedFileFormat == FormatAvi;
            string obj = string.IsNullOrWhiteSpace(objectOverride) ? ObjectName : objectOverride;
            string limitMode = limitSeconds.HasValue ? LimitSeconds : selectedLimitMode;
            double limit = limitSeconds ?? limitValue;
            if (avi && recordDepth != 8) {
                RecordNotice = e is SimulatorEngine ? "AVI : 8 bits seulement ; enregistre le simulateur en SER."
                    : fast
                    ? "AVI : 8 bits seulement. Choisis « 8 bits (RAW8) » dans la voie de capture, ou le fichier SER."
                    : "AVI : 8 bits seulement, donc voie rapide en 8 bits (RAW8). Avec la voie NINA, enregistrer en SER.";
                StatusText = RecordNotice;
                return;
            }

            try {
                string folder = RecordFolder;
                Directory.CreateDirectory(folder);
                string ext = avi ? ".avi" : ".ser";
                string path = RecordingNames.Unique(folder, RecordingNames.Standard(obj, FilterName, DateTime.UtcNow), ext);
                IVideoFile file = avi
                    ? new AviFile(path, recordWidth, recordHeight)
                    : new SerFile(path, recordWidth, recordHeight, recordDepth, color, Observer, CameraName, scope);
                var rec = new FrameRecorder(file, (long)(Math.Max(64, PianetaSettings.BufferMb) * 1024 * 1024));
                if (limitMode == LimitSeconds) rec.LimitSeconds = limit;
                else if (limitMode == LimitFrames) rec.LimitFrames = (long)Math.Round(limit);
                recordSettings = BuildSettings();
                recordMode = st.Mode;
                recordScope = scope ?? "";
                recordLimit = limitMode == LimitSeconds ? string.Format(CultureInfo.InvariantCulture, "{0:0.#} Seconds", limit)
                            : limitMode == LimitFrames ? string.Format(CultureInfo.InvariantCulture, "{0:0} Frames", limit) : "off";
                recordObject = obj;
                recordTemperature = double.NaN;
                try { recordTemperature = Reflect.Num(Reflect.Get(camera, "Temperature"), double.NaN); } catch (Exception) { }
                droppedAtStart = Math.Max(0, st.Dropped);
                recorder = rec;
                rec.Start();
                e.Recorder = rec;
                IsRecording = true;
                IsPaused = false;
                RecordNotice = "";
                StatusText = seriesRunning
                    ? string.Format(Fr, "Enregistrement {0} / {1} : {2}", seriesIndex, seriesTotal, Path.GetFileName(path))
                    : $"Enregistrement : {Path.GetFileName(path)}";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Enregistrement impossible : {ex.Message}";
                RecordNotice = StatusText;
            }
        }

        private void TogglePause() {
            var rec = recorder;
            if (rec == null) return;
            rec.Paused = !rec.Paused;
            IsPaused = rec.Paused;
        }

        /// <summary>
        /// Fin d'enregistrement : vide le tampon, complète le fichier SER, renomme (WinJUPOS) et écrit le compte rendu .txt.
        /// 1.7.2 : <paramref name="next"/> (fin de durée atteinte) : la vidéo suivante de la série démarre ; sinon (■, arrêt de
        /// l'aperçu, erreur), la série s'arrête là.
        /// </summary>
        public async Task StopRecordingAsync(bool next = false) {
            var rec = recorder;
            if (rec == null) return;
            recorder = null;
            bool inSeries = SeriesRunning;
            var e = engine;
            if (e != null && ReferenceEquals(e.Recorder, rec)) e.Recorder = null;
            long droppedNow = Math.Max(0, e?.GetStats().Dropped ?? 0);
            IsRecording = false;
            IsPaused = false;
            StatusText = "Écriture des dernières images sur le disque…";
            try {
                await rec.StopAsync();
                var s = rec.GetStats();
                string path = rec.File.Path;
                if (s.Written == 0) {
                    try { File.Delete(path); } catch (Exception) { }
                    StatusText = "Aucune image enregistrée.";
                    RecordText = "";
                    EndSeries();
                    return;
                }
                if (selectedNameStyle == NameWinJupos && s.FirstUtc.Ticks > 0) {
                    var mid = s.FirstUtc + TimeSpan.FromTicks((s.LastUtc - s.FirstUtc).Ticks / 2);
                    string target = RecordingNames.Unique(Path.GetDirectoryName(path), RecordingNames.WinJupos(mid, Observer, FilterName, recordObject), Path.GetExtension(path));
                    File.Move(path, target);
                    path = target;
                }
                var (fpsAvg, seconds) = WriteReport(Path.ChangeExtension(path, ".txt"), path, s, droppedNow - droppedAtStart, rec.WriteError);
                JournalVideo(path, s, fpsAvg, seconds, droppedNow - droppedAtStart, recordSettings);   // jalon 10a
                PianetaSettings.LastVideo = path;   // jalon E1 : « Empiler la dernière vidéo »
                if (inSeries) {   // jalon E3 : « Empiler la dernière série »
                    seriesPaths.Add(path);
                    PianetaSettings.LastSeries = string.Join("|", seriesPaths);
                }
                string size = FormatBytes(s.Bytes);
                StatusText = rec.WriteError != null
                    ? $"Enregistrement interrompu ({rec.WriteError.Message}) : {Path.GetFileName(path)}, {s.Written:N0} images."
                    : string.Format(Fr, "Enregistré : {0} · {1:N0} images · {2} · {3:0.0} s", Path.GetFileName(path), s.Written, size, s.ActiveSeconds);
                RecordText = "";
                // 1.7.2 : série (■ a pu l'arrêter pendant l'écriture : SeriesRunning est alors faux)
                if (SeriesRunning) {
                    if (next && rec.WriteError == null && seriesIndex < seriesTotal && IsRunning && engine != null) {
                        string saved = StatusText;
                        if (seriesPause > 0) {
                            StatusText = string.Format(Fr, "{0} Pause de {1:0.#} s avant la vidéo {2} / {3}.", saved, seriesPause, seriesIndex + 1, seriesTotal);
                            bool go = await SeriesPauseAsync();
                            if (!go) {
                                // ■ pendant la pause : EndSeries est déjà fait et l'état le dit ; sinon, aperçu arrêté
                                if (SeriesRunning) {
                                    StatusText = string.Format(Fr, "{0} Série arrêtée pendant la pause, après la vidéo {1} / {2}.", saved, seriesIndex, seriesTotal);
                                    EndSeries();
                                }
                                return;
                            }
                        }
                        seriesIndex++;
                        StartRecording();
                        if (!IsRecording) {
                            string why = StatusText;
                            StatusText = string.Format(Fr, "{0} Série interrompue avant la vidéo {1} / {2} : {3}", saved, seriesIndex, seriesTotal, why);
                            EndSeries();
                        }
                    } else {
                        StatusText += seriesIndex >= seriesTotal && next
                            ? string.Format(Fr, " Série de {0} vidéos terminée.", seriesTotal)
                            : string.Format(Fr, " Série arrêtée après la vidéo {0} / {1}.", seriesIndex, seriesTotal);
                        EndSeries();
                    }
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Fin d'enregistrement : {ex.Message}";
                EndSeries();
            }
        }

        private void UpdateRecordStats() {
            var rec = recorder;
            if (rec == null) return;
            var s = rec.GetStats();
            var t = TimeSpan.FromSeconds(s.Seconds);
            string tag = (s.Paused ? "❚❚ PAUSE" : "● REC") + (seriesRunning ? string.Format(Fr, " {0}/{1}", seriesIndex, seriesTotal) : "");
            RecordText = string.Format(Fr, "{0} {1:00}:{2:00} · {3:N0} images · {4} · {5:0} Mo/s · tampon {6:0} % · perdues à l'écriture {7:N0}",
                tag, (int)t.TotalMinutes, t.Seconds, s.Written, FormatBytes(s.Bytes), s.WriteMBps, s.BufferFill * 100, s.DroppedBuffer);
            if (rec.WriteError != null) { StatusText = $"Erreur d'écriture : {rec.WriteError.Message}"; _ = StopRecordingAsync(); }
            else if (s.LimitReached) _ = StopRecordingAsync(next: true);
        }

        private static string FormatBytes(long b) =>
            b >= 1L << 30 ? string.Format(Fr, "{0:0.00} Go", b / (double)(1L << 30)) : string.Format(Fr, "{0:0} Mo", b / (double)(1L << 20));

        /// <summary>
        /// Compte rendu .txt à côté de la vidéo. La première partie reprend le format du journal de FireCapture
        /// (clé=valeur), lu par le navigateur d'AutoStakkert (colonnes caméra, filtre, pose, gain, durée, température) ;
        /// la seconde est le résumé Pianeta en français.
        /// </summary>
        private (double Fps, double Seconds) WriteReport(string txtPath, string serPath, RecorderStats s, long cameraDropped, Exception writeError) {
            double span = (s.LastUtc - s.FirstUtc).TotalSeconds;
            double active = s.ActiveSeconds > 0 ? s.ActiveSeconds : span;
            double fps = active > 0 ? (s.Intervals > 0 ? s.Intervals : s.Written - 1) / active : 0;
            try {
                var c = recordSettings ?? new CaptureSettings();
                var inv = CultureInfo.InvariantCulture;
                bool isAvi = string.Equals(Path.GetExtension(serPath), ".avi", StringComparison.OrdinalIgnoreCase);
                var mid = s.FirstUtc + TimeSpan.FromTicks((s.LastUtc - s.FirstUtc).Ticks / 2);
                int bin = Math.Max(1, c.Binning);
                string shutter = c.ExposureMs >= 10 ? c.ExposureMs.ToString("0.00", inv) : c.ExposureMs.ToString("0.000", inv);
                string gainText = c.Gain < 0 ? "auto"
                    : GainMax > 0 ? string.Format(inv, "{0:0} ({1:0}%)", c.Gain, 100.0 * c.Gain / GainMax) : c.Gain.ToString("0", inv);

                var sb = new StringBuilder();
                // --- format FireCapture ---
                sb.AppendLine(Path.GetFileNameWithoutExtension(serPath));
                sb.AppendLine("------------------------------------");
                sb.AppendLine(PianetaVersion.Text + "  Settings (FireCapture log format)");
                sb.AppendLine("------------------------------------");
                sb.AppendLine($"Observer={Observer}");
                sb.AppendLine($"Camera={CameraName}");
                sb.AppendLine($"Filter={FilterName}");
                sb.AppendLine($"Profile={recordObject}");
                sb.AppendLine($"Telescope={recordScope}");
                sb.AppendLine($"Binning={bin}x{bin}");
                sb.AppendLine($"Bit depth={recordDepth}bit");
                sb.AppendLine("Debayer=no");
                sb.AppendLine($"ROI={recordWidth}x{recordHeight}");
                sb.AppendLine($"ROI(Offset)={(c.Roi == null ? 0 : c.Roi.X / bin)}x{(c.Roi == null ? 0 : c.Roi.Y / bin)}");
                sb.AppendLine(string.Format(inv, "FPS (avg.)={0:0}", fps));
                sb.AppendLine($"Shutter={shutter}ms");
                sb.AppendLine($"Gain={gainText}");
                if (HasHighSpeed) sb.AppendLine($"HighSpeed={(c.HighSpeed ? "on" : "off")}");
                if (c.UsbBandwidth >= 0) sb.AppendLine(string.Format(inv, "USBTraffic={0:0}", c.UsbBandwidth));
                if (c.Gamma >= 0) sb.AppendLine(string.Format(inv, "Gamma={0}", c.Gamma));
                sb.AppendLine($"Limit={recordLimit}");
                if (!double.IsNaN(recordTemperature) && recordTemperature > -100 && recordTemperature < 100)
                    sb.AppendLine(string.Format(inv, "Sensor temperature={0:0.0}°C", recordTemperature));
                sb.AppendLine($"Date={s.FirstUtc.ToString("yyMMdd", inv)}");
                sb.AppendLine($"Start(UT)={s.FirstUtc.ToString("HHmmss.fff", inv)}");
                sb.AppendLine($"Mid(UT)={mid.ToString("HHmmss.fff", inv)}");
                sb.AppendLine($"End(UT)={s.LastUtc.ToString("HHmmss.fff", inv)}");
                sb.AppendLine(string.Format(inv, "Duration={0:0.000}s", active));
                sb.AppendLine("Date_format=yyMMdd");
                sb.AppendLine($"Frames captured={s.Written}");
                sb.AppendLine($"File type={(isAvi ? "AVI" : "SER")}");
                sb.AppendLine();

                // --- résumé Pianeta ---
                sb.AppendLine("------------------------------------");
                sb.AppendLine(PianetaVersion.Text + " · compte rendu d'enregistrement");
                sb.AppendLine("------------------------------------");
                sb.AppendLine($"Fichier : {Path.GetFileName(serPath)}");
                sb.AppendLine($"Objet : {recordObject} · filtre : {(string.IsNullOrWhiteSpace(FilterName) ? "—" : FilterName)} · observateur : {(string.IsNullOrWhiteSpace(Observer) ? "—" : Observer)}");
                sb.AppendLine($"Début (UT) : {s.FirstUtc:yyyy-MM-dd HH:mm:ss.fff} · fin : {s.LastUtc:HH:mm:ss.fff} · milieu : {mid:HH:mm:ss.fff}");
                // durée = temps couvert par les images, pauses exclues (le chronomètre interne inclut l'attente de l'arrêt)
                string pauses = s.Pauses > 0
                    ? string.Format(Fr, " (hors pauses : {0} pause{1}, {2:0.0} s)", s.Pauses, s.Pauses > 1 ? "s" : "", Math.Max(0, span - active))
                    : "";
                sb.AppendLine(string.Format(Fr, "Images : {0:N0} · cadence moyenne : {1:0.0} i/s · durée : {2:0.0} s{3}",
                    s.Written, fps, active, pauses));
                sb.AppendLine($"Images perdues : caméra {cameraDropped:N0} · écriture (tampon plein) {s.DroppedBuffer:N0}");
                sb.AppendLine($"Caméra : {CameraName} · {recordMode}");
                sb.AppendLine(string.Format(Fr, "Image : {0} × {1} · {2} bits · {3}", recordWidth, recordHeight, recordDepth,
                    recordPattern == BayerPattern.None ? "monochrome" : "Bayer " + recordPattern));
                sb.AppendLine($"Zone (capteur) : {(c.Roi == null ? FullSensor : c.Roi.ToString())} · binning {c.Binning}×{c.Binning}");
                sb.AppendLine(string.Format(Fr, "Gain : {0} · pose : {1} ms · USB : {2} · haute vitesse : {3}",
                    c.Gain >= 0 ? c.Gain.ToString(Fr) : "caméra", c.ExposureMs.ToString("0.###", Fr),
                    c.UsbBandwidth >= 0 ? c.UsbBandwidth + " %" : "—", HasHighSpeed ? (c.HighSpeed ? "oui" : "non") : "—"));
                if (!double.IsNaN(recordTemperature) && recordTemperature > -100 && recordTemperature < 100)
                    sb.AppendLine(string.Format(Fr, "Température du capteur : {0:0.0} °C", recordTemperature));
                if (c.Gamma >= 0 && Math.Abs(c.Gamma - cameraGammaDefault) >= 0.5)
                    sb.AppendLine(string.Format(Fr, "Gamma de la caméra : {0} (données non linéaires)", c.Gamma));
                if (isAvi && recordPattern != BayerPattern.None)
                    sb.AppendLine($"AVI : la matrice {recordPattern} n'est pas enregistrée dans le fichier ; l'indiquer au dématriçage (AutoStakkert, PIPP, Siril).");
                if (writeError != null) sb.AppendLine($"Erreur d'écriture : {writeError.Message}");
                // le séparateur de milliers français (espace fine insécable) n'existe pas en ANSI : « 1?277 »
                File.WriteAllText(txtPath, sb.ToString().Replace('\u202F', ' ').Replace('\u00A0', ' '), ReportEncoding());
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : compte rendu non écrit ({ex.Message})");
            }
            return (fps, active);
        }

        /// <summary>
        /// Encodage du .txt : Windows-1252 (ANSI), comme FireCapture. AutoStakkert lit le fichier en ANSI :
        /// en UTF-8, « 30.8°C » s'affichait « 30.8Â°C ». Le Bloc-notes reconnaît aussi l'ANSI (accents corrects).
        /// </summary>
        private static Encoding ReportEncoding() {
            try {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(1252);
            } catch (Exception) {
                return new UTF8Encoding(false);
            }
        }

        #endregion

        #region Histogramme et réglage automatique (jalon 4)

        private volatile FrameStats latestStats;
        private long lastHistTicks;

        private PointCollection histogramPoints;
        /// <summary>Histogramme (échelle logarithmique) dans un repère de 256 × 64.</summary>
        public PointCollection HistogramPoints { get => histogramPoints; private set => SetField(ref histogramPoints, value); }

        private double histPeakX = -10;
        public double HistPeakX { get => histPeakX; private set => SetField(ref histPeakX, value); }

        public double HistTargetX => autoTarget * 2.56;

        private string histogramText = "Histogramme : en attente d'image.";
        public string HistogramText { get => histogramText; private set => SetField(ref histogramText, value); }

        private bool histSaturated;
        public bool HistSaturated { get => histSaturated; private set => SetField(ref histSaturated, value); }

        /// <summary>Mise à jour de l'histogramme, dix fois par seconde au plus.</summary>
        private void ShowHistogram(FrameStats st) {
            if (st == null || st.Bins == null || st.Bins.Length == 0) return;
            long now = Stopwatch.GetTimestamp();
            if (now - lastHistTicks < Stopwatch.Frequency / 10) return;
            lastHistTicks = now;

            int nb = st.Bins.Length;
            double maxLog = 0;
            foreach (int c in st.Bins) maxLog = Math.Max(maxLog, Math.Log10(1.0 + c));
            if (maxLog <= 0) maxLog = 1;
            double wBin = 256.0 / nb;
            var pts = new PointCollection(nb * 2 + 2) { new System.Windows.Point(0, 64) };
            for (int i = 0; i < nb; i++) {
                double y = 64 - 62 * Math.Log10(1.0 + st.Bins[i]) / maxLog;
                pts.Add(new System.Windows.Point(i * wBin, y));
                pts.Add(new System.Windows.Point((i + 1) * wBin, y));
            }
            pts.Add(new System.Windows.Point(256, 64));
            pts.Freeze();
            HistogramPoints = pts;
            HistPeakX = st.PeakFraction * 256;
            HistSaturated = st.Saturated > 0;
            HistogramText = string.Format(Fr, "Pic {0:0} % · max {1:0} % · saturés {2}",
                st.PeakFraction * 100, st.MaxFraction * 100,
                st.Saturated > 0 ? string.Format(Fr, "{0:N0} px ({1:0.###} %)", st.Saturated, st.SaturatedFraction * 100) : "aucun");
        }

        private const string AutoPlanet = "Planète";
        private const string AutoMoon = "Lune";

        public IReadOnlyList<string> AutoModes { get; } = new[] { AutoPlanet, AutoMoon };

        private string selectedAutoMode = AutoPlanet;
        public string SelectedAutoMode {
            get => selectedAutoMode;
            set {
                if (value == null || !SetField(ref selectedAutoMode, value)) return;
                PianetaSettings.AutoMode = value;
                RaisePropertyChanged(nameof(AutoHint));
            }
        }

        public string AutoHint => selectedAutoMode == AutoMoon
            ? "Lune : gain au plus bas, pose ajustée jusqu'à la cible ; le gain ne monte que si la pose max ne suffit pas."
            : "Planète : pose portée à la pose max de l'objet (figer la turbulence), puis gain ajusté jusqu'à la cible, sans saturer.";

        private double autoTarget = 70;
        /// <summary>Niveau visé pour le pic de l'histogramme, en % de la pleine échelle.</summary>
        public double AutoTarget {
            get => autoTarget;
            set {
                double v = Math.Round(Clamp(value, 30, 95));
                if (!SetField(ref autoTarget, v)) return;
                PianetaSettings.AutoTarget = v;
                RaisePropertyChanged(nameof(AutoTargetText));
                RaisePropertyChanged(nameof(HistTargetX));
            }
        }

        public string AutoTargetText => autoTarget.ToString("0", Fr) + " %";

        public string AutoMaxExposureLabel => "Pose max · " + (string.IsNullOrWhiteSpace(ObjectName) ? "objet" : ObjectName.Trim());

        /// <summary>Pose maximale de l'objet choisi (ms), retenue pour chaque objet.</summary>
        public string AutoMaxExposureText {
            get => PianetaSettings.GetMaxExposure(ObjectName).ToString("0.###", Fr);
            set {
                if (TryParse(value, out double v)) PianetaSettings.SetMaxExposure(ObjectName, Clamp(v, Math.Max(0.001, minExposureMs), MaxExposureMs));
                RaisePropertyChanged();
            }
        }

        public ICommand AutoCommand { get; }

        private CancellationTokenSource autoCts;
        public string AutoButtonText => autoCts != null ? "Arrêter" : "Auto";

        private async Task AutoAsync() {
            if (autoCts != null) { autoCts.Cancel(); return; }
            if (!IsRunning || IsRecording) return;
            var cts = new CancellationTokenSource();
            autoCts = cts;
            RaisePropertyChanged(nameof(AutoButtonText));
            CommandManager.InvalidateRequerySuggested();
            try {
                StatusText = "Réglage automatique en cours…";
                StatusText = await RunAutoAsync(cts.Token);
            } catch (OperationCanceledException) {
                StatusText = "Réglage automatique interrompu.";
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = $"Réglage automatique : {ex.Message}";
            } finally {
                autoCts = null;
                cts.Dispose();
                RaisePropertyChanged(nameof(AutoButtonText));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Réglage automatique : mesure le pic de l'histogramme, corrige, recommence (15 fois au plus).
        /// Pour monter le signal : d'abord la pose jusqu'à la pose max, puis le gain. Pour le baisser : d'abord le gain, puis la pose.
        /// Le gain est supposé en dixièmes de dB (ZWO et la plupart des caméras planétaires) ; sinon, les mesures successives corrigent.
        /// Chaque mesure n'utilise que des images prises après la mise en place du réglage (la caméra l'applique avec quelques
        /// images de retard en vidéo), et chaque résultat est confronté à la correction faite : un pic qui ne suit pas est remesuré.
        /// </summary>
        private async Task<string> RunAutoAsync(CancellationToken ct) {
            bool moon = selectedAutoMode == AutoMoon;
            double target = autoTarget / 100.0;
            double cap = Clamp(PianetaSettings.GetMaxExposure(ObjectName), minExposureMs, MaxExposureMs);

            // Point de départ
            if (moon) {
                if (CanSetGain) Gain = GainMin;
                if (exposureMs > cap) ExposureMs = cap;
            } else {
                ExposureMs = cap;
            }

            FrameStats st = null;
            double prevP = -1, applied = 1;
            bool prevSaturated = true, unstable = false;
            const int maxTries = 15;
            for (int iter = 1; iter <= maxTries; iter++) {
                var m = await MeasureAsync(ct, -1);
                if (m == null) return "Réglage automatique : pas d'image reçue.";

                // Cohérence : après une correction connue, le pic doit suivre (hors saturation)
                double expected = prevP * applied;
                if (prevP > 0.02 && !prevSaturated && Math.Abs(applied - 1) > 0.1 && m.Stats.Peak < 0.97 * m.Stats.FullScale &&
                    (m.Stats.PeakFraction > expected * 1.8 || m.Stats.PeakFraction < expected / 1.8)) {
                    Logger.Info(string.Format(CultureInfo.InvariantCulture, "Pianeta : auto, pic {0:P0} au lieu de {1:P0} attendus : nouvelle mesure",
                        m.Stats.PeakFraction, expected));
                    var again = await MeasureAsync(ct, m.LastIndex);
                    if (again != null) m = again;
                }
                st = m.Stats;
                unstable |= !m.Stable;
                double p = st.PeakFraction;
                bool saturated = st.Peak >= 0.97 * st.FullScale;
                Logger.Info(string.Format(CultureInfo.InvariantCulture,
                    "Pianeta : auto, essai {0} : pose {1} ms, gain {2}, pic {3:P1}{4}, {5} images mesurées{6}",
                    iter, exposureMs, CanSetGain ? Gain : -1, p, saturated ? " (saturé)" : "", m.Samples, m.Stable ? "" : ", instables"));
                StatusText = string.Format(Fr, "Réglage automatique, essai {0} : pose {1} ms · gain {2} · pic {3:0} %{4}",
                    iter, ExposureText, CanSetGain ? Gain.ToString("0", Fr) : "—", p * 100, saturated ? " (saturé)" : "");

                if (!saturated && Math.Abs(p - target) <= 0.06 * target)
                    return AutoDone(st, unstable ? " · mesures instables (éclairage qui scintille ?)" : "");

                double k = saturated ? 0.5 : target / Math.Max(p, 0.003);
                k = Clamp(k, 0.05, 20);
                double rest;
                if (k >= 1) {
                    rest = ScaleExposure(k, cap);
                    if (rest > 1.03) rest = ScaleGain(rest);
                } else {
                    rest = ScaleGain(k);
                    if (rest < 0.97) rest = ScaleExposure(rest, cap);
                }
                applied = k / rest;
                prevP = p;
                prevSaturated = saturated;

                // Rien n'a pu bouger : butée atteinte
                if (Math.Abs(applied - 1) < 0.01) {
                    return k > 1
                        ? AutoDone(st, string.Format(Fr, " · trop sombre : pose max ({0} ms){1}", cap.ToString("0.###", Fr), CanSetGain ? " et gain max atteints" : " atteinte"))
                        : AutoDone(st, " · trop lumineux : gain et pose au minimum");
                }
            }
            return AutoDone(st, unstable ? " · pas à la cible : mesures instables (éclairage qui scintille ?)" : " · pas tout à fait à la cible");
        }

        private string AutoDone(FrameStats st, string note) => string.Format(Fr, "Réglage automatique : pose {0} ms · gain {1} · pic {2:0} %{3}",
            ExposureText, CanSetGain ? Gain.ToString("0", Fr) : "—", (st?.PeakFraction ?? 0) * 100, note);

        /// <summary>Multiplie la pose par k (bornée à [pose min, pose max]) ; renvoie le facteur qui reste à obtenir.</summary>
        private double ScaleExposure(double k, double cap) {
            double old = exposureMs;
            if (old <= 0) return k;
            ExposureMs = Clamp(old * k, minExposureMs, Math.Max(minExposureMs, cap));
            return k / (exposureMs / old);
        }

        /// <summary>Multiplie le signal par k avec le gain (dixièmes de dB) ; renvoie le facteur qui reste à obtenir.</summary>
        private double ScaleGain(double k) {
            if (!CanSetGain) return k;
            double old = Gain;
            Gain = Clamp(Math.Round(old + 200 * Math.Log10(k)), GainMin, GainMax);
            return k / Math.Pow(10, (Gain - old) / 200.0);
        }

        private sealed class AutoMeasure {
            public FrameStats Stats;     // médiane des 3 dernières images
            public bool Stable;          // 3 dernières images concordantes
            public int Samples;
            public long LastIndex;
        }

        /// <summary>
        /// Mesure au réglage actuel : images prises après le changement (6 images de stabilisation en vidéo ZWO, 2 sinon),
        /// jusqu'à 3 images concordantes (écart de pic de 12 % au plus), 9 au plus ; renvoie la médiane des 3 dernières.
        /// </summary>
        private async Task<AutoMeasure> MeasureAsync(CancellationToken ct, long afterIndex) {
            double exp = exposureMs;
            int g = CanSetGain ? (int)Math.Round(Gain) : -1;
            int settle = IsFastEngine(engine) ? 6 : 2;
            var samples = new List<FrameStats>();
            long lastIndex = afterIndex;
            var clock = Stopwatch.StartNew();
            double timeoutMs = Math.Max(3000, exp * 60 + 2000);
            while (clock.Elapsed.TotalMilliseconds < timeoutMs) {
                await Task.Delay(25, ct);
                if (!IsRunning) return null;
                var st = latestStats;
                if (st == null || st.Index <= lastIndex) continue;
                if (st.SettledFrames < settle || Math.Abs(st.ExposureMs - exp) > 1e-9 || (g >= 0 && st.Gain != g)) continue;
                lastIndex = st.Index;
                samples.Add(st);
                if (samples.Count >= 3 && Concordant(samples)) break;
                if (samples.Count >= 9) break;
            }
            if (samples.Count == 0) return null;
            var last = samples.Skip(Math.Max(0, samples.Count - 3)).OrderBy(x => x.Peak).ToList();
            return new AutoMeasure { Stats = last[last.Count / 2], Stable = samples.Count >= 3 && Concordant(samples), Samples = samples.Count, LastIndex = lastIndex };
        }

        /// <summary>Les 3 dernières mesures concordent : écart de pic de 12 % au plus (2 % de la pleine échelle pour les images sombres).</summary>
        private static bool Concordant(List<FrameStats> samples) {
            if (samples.Count < 3) return false;
            double lo = double.MaxValue, hi = 0;
            for (int i = samples.Count - 3; i < samples.Count; i++) {
                lo = Math.Min(lo, samples[i].PeakFraction);
                hi = Math.Max(hi, samples[i].PeakFraction);
            }
            return hi - lo <= Math.Max(0.02, 0.12 * hi);
        }

        #endregion

        #region Mesures du jalon 1

        public ICommand CopyReportCommand { get; }

        /// <summary>Copie un compte rendu des réglages et du débit, à joindre à un rapport de problème de cadence.</summary>
        private void CopyReport() {
            var s = lastStats ?? new EngineStats();
            var roi = ComputeRoi();
            var sb = new StringBuilder();
            sb.AppendLine($"{PianetaVersion.Text} ({PianetaVersion.Milestone}) · {DateTime.Now.ToString("dd/MM/yyyy HH:mm", Fr)}");
            sb.AppendLine($"Caméra : {CameraName}");
            sb.AppendLine(CameraDetails.Replace("\n", " · "));
            sb.AppendLine($"Mode : {(string.IsNullOrEmpty(s.Mode) ? "aperçu arrêté" : s.Mode)}");
            sb.AppendLine($"Voie rapide : {FastPathText}");
            if (zwo != null) sb.AppendLine($"Réglages du SDK : {zwo.ControlsSummary}");
            if (svb != null) sb.AppendLine($"Réglages du SDK SVBony {svb.SdkVersion} : {svb.ControlsSummary}");
            if (poa != null) sb.AppendLine($"Réglages du SDK Player One {poa.SdkVersion} ({poa.DllFile}) : {poa.ControlsSummary}");
            if (toup != null) sb.AppendLine($"Caméra de la famille ToupTek : {toup.Describe()}");
            if (HasFastCamera) {
                sb.AppendLine(string.Format(Fr, "Format {0} · haute vitesse {1} · bande passante USB {2}",
                    SelectedFormat, HasHighSpeed ? (HighSpeed ? "oui" : "non") : "—", HasBandwidth ? UsbBandwidthText : "—"));
            }
            sb.AppendLine($"Zone demandée : {(roi == null ? FullSensor : roi.ToString())} · binning {SelectedBin}×{SelectedBin}");
            sb.AppendLine($"Image reçue : {s.Width} × {s.Height}");
            sb.AppendLine(string.Format(Fr, "Pose {0} ms · gain {1}", ExposureText, CanSetGain ? Gain.ToString("0", Fr) : "non réglable"));
            sb.AppendLine(string.Format(Fr, "FPS caméra {0:0.0} · écran {1:0} i/s · lecture {2:0.0} ms · copie {3:0.0} ms · {4:N0} images · perdues {5}",
                s.CameraFps, displayFps, s.AcquireMs, s.ConvertMs, s.Frames, s.Dropped >= 0 ? s.Dropped.ToString("N0", Fr) : "—"));
            try {
                Clipboard.SetText(sb.ToString());
                StatusText = "Mesures copiées dans le presse-papiers : colle-les dans ton rapport de problème.";
            } catch (Exception ex) {
                StatusText = $"Copie impossible : {ex.Message}";
            }
        }

        #endregion

        #region Outils

        private static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);

        private static bool TryParse(string text, out double value) {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0;
        }

        /// <summary>Remplace le contenu d'une liste affichée seulement s'il change (un vidage efface la sélection affichée).</summary>
        private static void SyncList<T>(ObservableCollection<T> target, IList<T> items) {
            if (target.SequenceEqual(items)) return;
            target.Clear();
            foreach (var i in items) target.Add(i);
        }

        /// <summary>Après un vidage de liste, la liste déroulante renvoie « rien » : on réaffiche la valeur gardée.</summary>
        private void RestoreLater(string property) {
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => RaisePropertyChanged(property)));
        }

        /// <summary>Appelé à l'ouverture de la fenêtre : réaffiche les choix enregistrés.</summary>
        public void ResyncSelections() {
            RaisePropertyChanged(nameof(SelectedRoi));
            RaisePropertyChanged(nameof(SelectedBin));
        }

        private static void Dispatch(Action a) {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) a();
            else d.BeginInvoke(a);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void RaisePropertyChanged([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string name = null) {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            RaisePropertyChanged(name);
            return true;
        }

        #endregion
    }

    /// <summary>Commande simple (comme SimpleCommand de FitsAnalyse).</summary>
    public sealed class PianetaCommand : ICommand {
        private readonly Action<object> execute;
        private readonly Func<object, bool> canExecute;

        public PianetaCommand(Action<object> execute, Func<object, bool> canExecute = null) {
            this.execute = execute;
            this.canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => canExecute?.Invoke(parameter) ?? true;

        public void Execute(object parameter) => execute(parameter);
    }
}
