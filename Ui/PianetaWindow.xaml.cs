using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Pianeta.Ui {

    /// <summary>Fenêtre Pianeta : vidéo à gauche (zoom, déplacement, double-clic pour centrer la zone), onglets à droite.</summary>
    public partial class PianetaWindow : Window {

        private readonly PianetaViewModel viewModel;
        private bool closingAfterStop;
        private bool stopping;

        public PianetaWindow(PianetaViewModel viewModel) {
            InitializeComponent();
            WindowTheme.Apply(this);
            this.viewModel = viewModel;
            DataContext = viewModel;
            // le réticule suit le zoom et le déplacement de l'image
            Reticle.RenderTransform = VideoImage.RenderTransform;
            MeasureFrame.RenderTransform = VideoImage.RenderTransform;
            GuideOverlay.RenderTransform = VideoImage.RenderTransform;

            // Taille limitée à la zone utile de l'écran (mini-PC en bureau à distance)
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);

            // À l'ouverture, la zone et le binning enregistrés restaient parfois non affichés : on les réapplique une fois la fenêtre prête
            Loaded += (s, e) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(ResyncCombos));

            // Fermeture : on arrête d'abord l'aperçu pour rendre la caméra à NINA dans son état d'origine
            Closing += async (s, e) => {
                if (closingAfterStop || !viewModel.IsRunning) { viewModel.Shutdown(); return; }
                var app = Application.Current;
                if (app == null || app.Dispatcher.HasShutdownStarted || (Owner != null && !Owner.IsLoaded)) { viewModel.Shutdown(); return; }
                e.Cancel = true;
                if (stopping) return;           // deuxième clic sur la croix pendant l'arrêt
                stopping = true;
                try { await viewModel.StopAsync(); } catch (Exception) { }
                closingAfterStop = true;
                // 0.10.2 : Close() repoussé hors de l'événement Closing. Quand l'arrêt finissait tout de suite (simulateur), la suite
                // s'exécutait encore dans Closing et WPF refusait Close() (« while a Window is closing », arrêt du débogueur)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => {
                    try { Close(); } catch (InvalidOperationException) { viewModel.Shutdown(); }
                }));
            };
        }

        private void ResyncCombos() {
            viewModel.ResyncSelections();
            if (RoiCombo.SelectedItem == null && viewModel.SelectedRoi != null && RoiCombo.Items.Contains(viewModel.SelectedRoi))
                RoiCombo.SelectedItem = viewModel.SelectedRoi;
            if (BinCombo.SelectedItem == null && BinCombo.Items.Contains(viewModel.SelectedBin))
                BinCombo.SelectedItem = viewModel.SelectedBin;
        }

        /// <summary>Entrée dans une zone de saisie : valide la valeur tout de suite.</summary>
        private void CommitOnEnter(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter && sender is TextBox box) {
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                Keyboard.ClearFocus();
            }
        }

        /// <summary>Entrée dans la note du journal : l'ajoute (jalon 10a).</summary>
        private void AddNoteOnEnter(object sender, KeyEventArgs e) {
            if (e.Key != Key.Enter || !(sender is TextBox box)) return;
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (viewModel.AddNoteCommand?.CanExecute(null) == true) viewModel.AddNoteCommand.Execute(null);
            e.Handled = true;
        }

        // --- Zoom et déplacement dans l'image (repris de l'aperçu d'Internal Guider) ---

        private const double MaxZoom = 8;
        private bool pressed;
        private bool dragging;
        private Point pressPoint;
        private double pressShiftX;
        private double pressShiftY;

        private double Zoom => ZoomScale.ScaleX;

        private void ClampZoom() {
            double w = ImageHost.ActualWidth;
            double h = ImageHost.ActualHeight;
            double s = Zoom;
            ZoomShift.X = s <= 1.0001 ? 0 : Math.Min(0, Math.Max(w * (1 - s), ZoomShift.X));
            ZoomShift.Y = s <= 1.0001 ? 0 : Math.Min(0, Math.Max(h * (1 - s), ZoomShift.Y));
            // À fort zoom, on voit les pixels (sinon l'interpolation les floute)
            RenderOptions.SetBitmapScalingMode(VideoImage, s >= 3 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);
            ZoomHint.Text = s <= 1.0001
                ? "Molette : zoom · glisser : déplacer · clic milieu : ajuster · double-clic : centrer la zone"
                : $"×{s:0.0} · molette : zoom · glisser : déplacer · clic milieu : ajuster";
        }

        private void ResetZoom() {
            ZoomScale.ScaleX = ZoomScale.ScaleY = 1;
            ZoomShift.X = ZoomShift.Y = 0;
            ClampZoom();
        }

        private void ImageHost_SizeChanged(object sender, SizeChangedEventArgs e) => ClampZoom();

        private void ImageHost_MouseWheel(object sender, MouseWheelEventArgs e) {
            var p = e.GetPosition(ImageHost);
            double s1 = Zoom;
            double s2 = Math.Max(1, Math.Min(MaxZoom, s1 * (e.Delta > 0 ? 1.25 : 1 / 1.25)));
            if (Math.Abs(s2 - s1) < 1e-9) return;
            double lx = (p.X - ZoomShift.X) / s1;
            double ly = (p.Y - ZoomShift.Y) / s1;
            ZoomScale.ScaleX = ZoomScale.ScaleY = s2;
            ZoomShift.X = p.X - lx * s2;
            ZoomShift.Y = p.Y - ly * s2;
            ClampZoom();
            e.Handled = true;
        }

        private void ImageHost_LeftDown(object sender, MouseButtonEventArgs e) {
            if (e.ClickCount == 2) {
                CenterRoiFromClick(e);
                pressed = false;
                return;
            }
            pressed = true;
            dragging = false;
            pressPoint = e.GetPosition(ImageHost);
            pressShiftX = ZoomShift.X;
            pressShiftY = ZoomShift.Y;
            ImageHost.CaptureMouse();
        }

        private void ImageHost_MouseMove(object sender, MouseEventArgs e) {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(ImageHost);
            if (!dragging && (Math.Abs(p.X - pressPoint.X) > 4 || Math.Abs(p.Y - pressPoint.Y) > 4)) dragging = true;
            if (dragging && Zoom > 1.0001) {
                ZoomShift.X = pressShiftX + (p.X - pressPoint.X);
                ZoomShift.Y = pressShiftY + (p.Y - pressPoint.Y);
                ClampZoom();
            }
        }

        private void ImageHost_LeftUp(object sender, MouseButtonEventArgs e) {
            pressed = false;
            dragging = false;
            ImageHost.ReleaseMouseCapture();
        }

        private void ImageHost_MouseDown(object sender, MouseButtonEventArgs e) {
            if (e.ChangedButton == MouseButton.Middle) ResetZoom();
        }

        /// <summary>Convertit le double-clic en coordonnées de l'image reçue (affichée en « Uniform », centrée), puis centre la zone.</summary>
        private void CenterRoiFromClick(MouseButtonEventArgs e) {
            int fw = viewModel.LastFrameWidth, fh = viewModel.LastFrameHeight;
            if (fw <= 0 || fh <= 0) return;
            var p = e.GetPosition(VideoImage);   // tient compte du zoom
            double scale = Math.Min(VideoImage.ActualWidth / fw, VideoImage.ActualHeight / fh);
            if (scale <= 0) return;
            double offsetX = (VideoImage.ActualWidth - fw * scale) / 2;
            double offsetY = (VideoImage.ActualHeight - fh * scale) / 2;
            double x = (p.X - offsetX) / scale, y = (p.Y - offsetY) / scale;
            if (x < 0 || y < 0 || x > fw || y > fh) return;
            viewModel.CenterRoiAt(x, y);
        }
    }
}
