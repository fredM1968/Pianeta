using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Pianeta.Ui {

    /// <summary>Fenêtre Empilement (jalon E1) : image à gauche (zoom, déplacement), courbe de qualité dessous, réglages à droite.</summary>
    public partial class StackWindow : Window {

        private readonly StackViewModel viewModel;

        public StackWindow(StackViewModel viewModel) {
            InitializeComponent();
            WindowTheme.Apply(this);
            sharp = new SharpPreview(ImageHost, ViewImage, ShowMagnification);
            this.viewModel = viewModel;
            DataContext = viewModel;
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            viewModel.GraphChanged += DrawGraph;
            viewModel.BrowseRequested += OpenBrowser;
            Closed += (s, e) => {
                sharp.Detach();
                viewModel.GraphChanged -= DrawGraph;
                viewModel.BrowseRequested -= OpenBrowser;
                browser?.Close();
                viewModel.Dispose();
            };
        }

        // --- 1.8.2 : liste des vidéos, posée sur la colonne des réglages pour laisser l'aperçu visible ---

        private VideoBrowserWindow browser;

        private void OpenBrowser() {
            if (browser != null) {
                if (browser.WindowState == WindowState.Minimized) browser.WindowState = WindowState.Normal;
                browser.Activate();
                return;
            }
            browser = new VideoBrowserWindow(new VideoBrowserViewModel(viewModel)) { Owner = this };
            Rect r = WindowState == WindowState.Maximized ? SystemParameters.WorkArea : new Rect(Left, Top, ActualWidth, ActualHeight);
            browser.Height = Math.Max(browser.MinHeight, Math.Min(r.Height - 80, 760));
            browser.Width = Math.Max(browser.MinWidth, Math.Min(browser.Width, r.Width * 0.45));
            browser.Left = r.Right - browser.Width - 16;
            browser.Top = r.Top + 48;
            browser.Closed += (s, e) => browser = null;
            browser.Show();
        }

        internal StackViewModel ViewModel => viewModel;

        // --- Courbe de qualité ---

        private static readonly Brush FrameBrush = Frozen(Color.FromRgb(0x9A, 0xA6, 0xAA));
        private static readonly Brush SortedBrush = Frozen(Color.FromRgb(0x7C, 0xD6, 0x7C));
        private static readonly Brush KeepBrush = Frozen(Color.FromRgb(0xFF, 0xB3, 0x47));
        private static readonly Brush CursorBrush = Frozen(Color.FromRgb(0x8F, 0xCB, 0xF0));
        private static readonly Brush GridBrush = Frozen(Color.FromArgb(0x40, 0xB8, 0xC4, 0xC8));
        private static readonly Brush TextBrush = Frozen(Color.FromRgb(0x8A, 0x9A, 0x9E));

        private static Brush Frozen(Color c) {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void Graph_SizeChanged(object sender, SizeChangedEventArgs e) => DrawGraph();

        private void DrawGraph() {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(DrawGraph)); return; }
            var canvas = GraphCanvas;
            canvas.Children.Clear();
            var q = viewModel.QualityCurve;
            var sorted = viewModel.SortedCurve;
            double w = GraphHost.ActualWidth, h = GraphHost.ActualHeight;
            GraphEmpty.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (q.Length == 0 || w < 20 || h < 20) return;

            // Échelle verticale : de la moins bonne image (un peu en dessous) à la meilleure
            double min = 1;
            foreach (double v in q) if (!double.IsNaN(v) && v < min) min = v;
            min = Math.Max(0, min - 0.05 * (1 - min) - 0.02);
            double left = 34, top = 4, bottom = 4;
            double pw = Math.Max(10, w - left - 4), ph = Math.Max(10, h - top - bottom);
            double X(double i, int count) => left + (count <= 1 ? 0 : i / (count - 1) * pw);
            double Y(double v) => top + (1 - (v - min) / Math.Max(1e-9, 1 - min)) * ph;

            // repères horizontaux
            for (int k = 0; k <= 4; k++) {
                double v = min + (1 - min) * k / 4.0;
                double y = Y(v);
                canvas.Children.Add(new Line { X1 = left, X2 = left + pw, Y1 = y, Y2 = y, Stroke = GridBrush, StrokeThickness = 1 });
                var label = new TextBlock { Text = $"{100 * v:0}%", FontSize = 10, Foreground = TextBrush };
                Canvas.SetLeft(label, 0);
                Canvas.SetTop(label, Math.Max(0, Math.Min(h - 14, y - 7)));
                canvas.Children.Add(label);
            }

            int n = q.Length;
            // qualité dans l'ordre de la vidéo (les images écartées font un trou)
            var line = new Polyline { Stroke = FrameBrush, StrokeThickness = 1, Opacity = 0.9 };
            var step = Math.Max(1, n / 2000);
            for (int i = 0; i < n; i += step) {
                if (double.IsNaN(q[i])) {
                    if (line.Points.Count > 1) canvas.Children.Add(line);
                    line = new Polyline { Stroke = FrameBrush, StrokeThickness = 1, Opacity = 0.9 };
                    continue;
                }
                line.Points.Add(new Point(X(i, n), Y(q[i])));
            }
            if (line.Points.Count > 1) canvas.Children.Add(line);

            // qualité triée, à la même échelle horizontale (nombre d'images de la vidéo)
            var sl = new Polyline { Stroke = SortedBrush, StrokeThickness = 2 };
            int ss = Math.Max(1, sorted.Length / 2000);
            for (int i = 0; i < sorted.Length; i += ss) sl.Points.Add(new Point(X(i, n), Y(sorted[i])));
            if (sorted.Length > 0) sl.Points.Add(new Point(X(sorted.Length - 1, n), Y(sorted[sorted.Length - 1])));
            canvas.Children.Add(sl);

            // limite des images gardées
            int keep = viewModel.GraphKeepCount;
            if (keep > 0) {
                double x = X(Math.Max(0, keep - 1), n);
                canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = top, Y2 = top + ph, Stroke = KeepBrush, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 } });
            }

            // image affichée
            double cx = X(viewModel.FrameIndex, n);
            canvas.Children.Add(new Line { X1 = cx, X2 = cx, Y1 = top, Y2 = top + ph, Stroke = CursorBrush, StrokeThickness = 1, Opacity = 0.8 });
        }

        private void Graph_MouseDown(object sender, MouseButtonEventArgs e) => PickFromGraph(e.GetPosition(GraphHost));

        private void Graph_MouseMove(object sender, MouseEventArgs e) {
            if (e.LeftButton == MouseButtonState.Pressed) PickFromGraph(e.GetPosition(GraphHost));
        }

        private void PickFromGraph(Point p) {
            if (viewModel.QualityCurve.Length == 0) return;
            double left = 34, pw = Math.Max(10, GraphHost.ActualWidth - left - 4);
            viewModel.PickFrame((p.X - left) / pw);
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
