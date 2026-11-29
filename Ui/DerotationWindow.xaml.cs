using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Pianeta.Ui {

    /// <summary>Fenêtre Dérotation (jalon T4a) : image choisie ou résultat à gauche (zoom), série et réglages à droite.</summary>
    public partial class DerotationWindow : Window {

        private readonly DerotationViewModel viewModel;

        public DerotationWindow(DerotationViewModel viewModel) {
            InitializeComponent();
            WindowTheme.Apply(this);
            sharp = new SharpPreview(ImageHost, ViewImage, ShowMagnification);
            this.viewModel = viewModel;
            DataContext = viewModel;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            Closed += (s, e) => { sharp.Detach(); viewModel.Dispose(); };
        }

        internal DerotationViewModel ViewModel => viewModel;

        // --- Zoom et déplacement dans l'image (repris de la fenêtre Pianeta) ---

        private const double MaxZoom = 8;
        private bool pressed;
        private bool dragging;
        private Point pressPoint;
        private double pressShiftX;
        private double pressShiftY;

        private double Zoom => ZoomScale.ScaleX;
        private readonly SharpPreview sharp;

        private void ClampZoom() {
            double w = ImageHost.ActualWidth;
            double h = ImageHost.ActualHeight;
            double s = Zoom;
            ZoomShift.X = s <= 1.0001 ? 0 : Math.Min(0, Math.Max(w * (1 - s), ZoomShift.X));
            ZoomShift.Y = s <= 1.0001 ? 0 : Math.Min(0, Math.Max(h * (1 - s), ZoomShift.Y));
            sharp?.Update();
        }

        /// <summary>1.10.0 : grandissement réel (pixels de l'écran par pixel de l'image) dans l'aide du zoom.</summary>
        private void ShowMagnification(double m) => ZoomHint.Text = SharpPreview.Hint(m, Zoom > 1.0001);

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
    }
}
