using NINA.Core.Utility;
using NINA.Core.Utility.WindowService;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.PlateSolving.Interfaces;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.ViewModel;
using Pianeta.Core;
using Pianeta.Ui;
using System;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pianeta.Dockables {

    /// <summary>
    /// Panneau « Pianeta » de l'onglet Acquisition de NINA : tuile « Ouvrir Pianeta » (1.12.0 : elle ouvre la petite fenêtre de
    /// lancement, d'où l'on choisit Acquisition / Collimation, Empilement, Dérotation ou Traitement), ouverture au démarrage,
    /// état de la caméra (une seule fenêtre Acquisition / Collimation à la fois ; ramenée au premier plan si elle est déjà ouverte).
    /// </summary>
    [Export(typeof(IDockableVM))]
    public class PianetaDockableVM : DockableVM {

        private static PianetaWindow window;
        private static PianetaViewModel windowVm;

        private readonly ICameraMediator cameraMediator;
        private readonly IFocuserMediator focuserMediator;
        private readonly ITelescopeMediator telescopeMediator;
        private readonly IProfileService profile;
        private readonly NinaServices services;
        private readonly DispatcherTimer timer;

        [ImportingConstructor]
        public PianetaDockableVM(IProfileService profileService, ICameraMediator cameraMediator,
                                 IFocuserMediator focuserMediator, ITelescopeMediator telescopeMediator,
                                 IImagingMediator imagingMediator, IFilterWheelMediator filterWheelMediator, IGuiderMediator guiderMediator,
                                 IDomeMediator domeMediator, IDomeFollower domeFollower, IPlateSolverFactory plateSolverFactory,
                                 IWindowServiceFactory windowServiceFactory) : base(profileService) {
            Title = "Pianeta";
            this.cameraMediator = cameraMediator;
            this.focuserMediator = focuserMediator;
            this.telescopeMediator = telescopeMediator;
            profile = profileService;
            // 0.10.5 (jalon 10c) : de quoi exécuter l'instruction « Centrer » de NINA (pointer et centrer une étoile de collimation)
            services = new NinaServices {
                Profile = profileService, Telescope = telescopeMediator, Imaging = imagingMediator, FilterWheel = filterWheelMediator,
                Guider = guiderMediator, Dome = domeMediator, DomeFollower = domeFollower, PlateSolver = plateSolverFactory,
                Windows = windowServiceFactory
            };

            // Icône : une planète et son anneau
            var g = Geometry.Parse("M3.5,8 A4.5,4.5 0 1 1 12.5,8 A4.5,4.5 0 1 1 3.5,8 Z M0.5,10.2 C0,9 15.5,4.6 15.5,5.8 C16,7 0.5,11.4 0.5,10.2 Z");
            g.Freeze();
            ImageGeometry = new GeometryGroup { Children = { g } };
            ImageGeometry.Freeze();

            // 1.12.0 : la tuile passe son bouton, pour que la fenêtre de lancement s'ouvre juste dessous
            OpenCommand = new PianetaCommand(p => LauncherWindow.ShowNear(p as FrameworkElement, Open));

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) => RefreshStatus();
            timer.Start();
            RefreshStatus();

            // 1.0.1 : « Lancer au démarrage » : la fenêtre s'ouvre quand NINA a fini de démarrer
            if (PianetaSettings.OpenOnStartup) {
                Application.Current?.Dispatcher.BeginInvoke(new Action(Open), DispatcherPriority.ApplicationIdle);
            }
        }

        /// <summary>Tuile « Ouvrir Pianeta » : fenêtre de lancement (les fenêtres Empilement, Traitement et Dérotation s'ouvrent
        /// de là depuis la 1.12.0, et non plus par trois tuiles du panneau).</summary>
        public ICommand OpenCommand { get; }

        /// <summary>Ouvrir la fenêtre Acquisition / Collimation au démarrage de NINA (case du panneau, gardée dans le profil).</summary>
        public bool OpenOnStartup {
            get => PianetaSettings.OpenOnStartup;
            set {
                if (PianetaSettings.OpenOnStartup == value) return;
                PianetaSettings.OpenOnStartup = value;
                RaisePropertyChanged();
            }
        }

        private string cameraStatus = "";
        public string CameraStatus {
            get => cameraStatus;
            private set { if (cameraStatus == value) return; cameraStatus = value; RaisePropertyChanged(); }
        }

        private void RefreshStatus() {
            var (connected, name) = NinaCamera.Describe(cameraMediator);
            CameraStatus = connected ? $"Caméra : {name}" : "Aucune caméra connectée dans l'onglet Caméra";
        }

        /// <summary>Fenêtre Acquisition / Collimation (PianetaWindow).</summary>
        private void Open() {
            try {
                if (window != null) {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                    return;
                }
                windowVm = new PianetaViewModel(cameraMediator, profile, focuserMediator, telescopeMediator, services);
                window = new PianetaWindow(windowVm);
                // au démarrage de NINA, la fenêtre principale n'est peut-être pas encore affichée : pas de propriétaire alors
                var main = Application.Current?.MainWindow;
                if (main != null && main != window && main.IsLoaded) window.Owner = main;
                window.Closed += (s, e) => { window = null; windowVm = null; };
                window.Show();
            } catch (Exception ex) {
                Logger.Error(ex);
                NINA.Core.Utility.Notification.Notification.ShowError($"Pianeta : ouverture impossible ({ex.Message}).");
            }
        }

        /// <summary>Fermeture de NINA : arrête l'aperçu et rend la caméra.</summary>
        internal static void CloseWindow() {
            try {
                void close() { windowVm?.Shutdown(); window?.Close(); }
                var d = Application.Current?.Dispatcher;
                if (d == null || d.CheckAccess()) close();
                else d.Invoke(new Action(close));
            } catch (Exception) { }
        }
    }
}
