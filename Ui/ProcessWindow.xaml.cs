using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>Fenêtre Traitement (jalon T1) : image à gauche (avant / après, zoom), réglages à droite.</summary>
    public partial class ProcessWindow : Window {

        private readonly ProcessViewModel viewModel;
        private bool peeking;

        public ProcessWindow(ProcessViewModel viewModel) {
            InitializeComponent();
            WindowTheme.Apply(this);
            sharp = new SharpPreview(ImageHost, ViewImage, ShowMagnification);
            this.viewModel = viewModel;
            DataContext = viewModel;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            // 1.11.4 : cadre du recadrage
            viewModel.CropChanged += OnCropChanged;
            viewModel.PropertyChanged += OnViewModelChanged;
            ViewImage.SizeChanged += (s, e) => UpdateCropLayer();
            Closed += (s, e) => {
                viewModel.CropChanged -= OnCropChanged;
                viewModel.PropertyChanged -= OnViewModelChanged;
                sharp.Detach();
                viewModel.Dispose();
            };
        }

        // --- 1.11.4 : recadrage (cadre dessiné par-dessus l'image, glissé à la souris) ---

        private bool cropDragging;
        private Point cropPressCenter;

        private void OnCropChanged(object sender, EventArgs e) => UpdateCropLayer();

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(ProcessViewModel.Image) || e.PropertyName == nameof(ProcessViewModel.HasImage))
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(UpdateCropLayer));
        }

        /// <summary>Rectangle de l'image affichée, dans le repère de la zone d'image, et pixels de l'écran (DIP) par pixel d'image.</summary>
        private bool ImageRect(out Rect r, out double kx, out double ky) {
            r = Rect.Empty;
            kx = ky = 0;
            var src = ViewImage.Source as BitmapSource;
            if (src == null || ViewImage.ActualWidth < 1 || ViewImage.ActualHeight < 1 || src.PixelWidth < 1) return false;
            try {
                r = ViewImage.TransformToAncestor(ImageHost).TransformBounds(new Rect(0, 0, ViewImage.ActualWidth, ViewImage.ActualHeight));
            } catch (InvalidOperationException) {
                return false;
            }
            kx = r.Width / src.PixelWidth;
            ky = r.Height / src.PixelHeight;
            return true;
        }

        /// <summary>Cadre du recadrage dans le repère de la zone d'image (DIP), ou faux.</summary>
        private bool CropOnScreen(out Rect c, out double kx, out double ky) {
            c = Rect.Empty;
            var crop = viewModel.CropRect;
            if (!crop.HasValue || !ImageRect(out var r, out kx, out ky)) { kx = ky = 0; return false; }
            var q = crop.Value;
            c = new Rect(r.X + q.X * kx, r.Y + q.Y * ky, q.Width * kx, q.Height * ky);
            return true;
        }

        private void UpdateCropLayer() {
            if (!CropOnScreen(out var c, out _, out _)) {
                CropLayer.Visibility = Visibility.Collapsed;
                return;
            }
            var host = new Rect(0, 0, ImageHost.ActualWidth, ImageHost.ActualHeight);
            CropShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(host), new RectangleGeometry(c));
            Canvas.SetLeft(CropFrame, c.X);
            Canvas.SetTop(CropFrame, c.Y);
            CropFrame.Width = Math.Max(1, c.Width);
            CropFrame.Height = Math.Max(1, c.Height);
            CropLayer.Visibility = Visibility.Visible;
        }

        /// <summary>Entrée dans une case de taille : la valeur est prise tout de suite.</summary>
        private void CropBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Enter || !(sender is TextBox box)) return;
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            box.SelectAll();
            e.Handled = true;
        }

        internal ProcessViewModel ViewModel => viewModel;

        // --- Clic droit maintenu : l'image de comparaison (1.2.1) ou, sans elle, l'originale ---

        private void ImageHost_RightDown(object sender, MouseButtonEventArgs e) {
            if (!viewModel.ShowProcessed) return;
            peeking = true;
            if (viewModel.HasCompare) viewModel.ShowCompare = true;
            else viewModel.ShowOriginal = true;
            ImageHost.CaptureMouse();
            e.Handled = true;
        }

        private void ImageHost_RightUp(object sender, MouseButtonEventArgs e) {
            if (!peeking) return;
            peeking = false;
            viewModel.ShowProcessed = true;
            ImageHost.ReleaseMouseCapture();
            e.Handled = true;
        }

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
            if (viewModel != null) UpdateCropLayer();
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
            // 1.11.4 : un appui dans le cadre du recadrage le déplace, ailleurs l'image se déplace comme avant
            cropDragging = CropOnScreen(out var c, out _, out _) && c.Contains(pressPoint);
            if (cropDragging) cropPressCenter = viewModel.CropCenter;
            pressShiftX = ZoomShift.X;
            pressShiftY = ZoomShift.Y;
            ImageHost.CaptureMouse();
        }

        private void ImageHost_MouseMove(object sender, MouseEventArgs e) {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed) {
                // 1.11.4 : curseur « déplacer » au-dessus du cadre
                bool over = CropOnScreen(out var c, out _, out _) && c.Contains(e.GetPosition(ImageHost));
                ImageHost.Cursor = over ? Cursors.SizeAll : null;
                return;
            }
            var p = e.GetPosition(ImageHost);
            if (cropDragging) {
                if (ImageRect(out _, out double kx, out double ky) && kx > 0 && ky > 0)
                    viewModel.MoveCropTo(cropPressCenter.X + (p.X - pressPoint.X) / kx, cropPressCenter.Y + (p.Y - pressPoint.Y) / ky);
                return;
            }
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
            cropDragging = false;
            ImageHost.ReleaseMouseCapture();
        }

        private void ImageHost_MouseDown(object sender, MouseButtonEventArgs e) {
            if (e.ChangedButton == MouseButton.Middle) ResetZoom();
        }
    }
}
