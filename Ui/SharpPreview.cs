using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>
    /// 1.10.0 : aperçu fidèle aux grandissements intermédiaires. WPF agrandit l'image par interpolation bilinéaire, qui
    /// adoucit les détails fins (atténués de 20 à 40 % près de la limite des pixels), et la réduit sans filtre, ce qui crée du
    /// crénelage : l'aperçu ne montrait pas l'image telle qu'elle est. En dessous de ×3 (pixels de l'écran par pixel de
    /// l'image), la partie visible est donc recalculée à la résolution de l'écran par un noyau de Lanczos à trois lobes
    /// (élargi pour une réduction) et posée par-dessus l'image, pixel pour pixel. À ×1 exactement, puis à partir de ×3 :
    /// plus proche voisin, on voit les pixels. Le grandissement tient compte de la mise à l'échelle de Windows (125 %, 150 %).
    /// </summary>
    internal sealed class SharpPreview {

        /// <summary>Grandissement à partir duquel les pixels sont montrés tels quels (plus proche voisin).</summary>
        public const double PixelView = 3;
        /// <summary>Changements d'image plus rapprochés que ce délai (ms) : calcul différé jusqu'au calme.</summary>
        private const int ThrottleMs = 120;
        private const int Lobes = 3;

        private readonly Grid host;
        private readonly Image view;
        private readonly Image overlay;
        private readonly TranslateTransform place = new TranslateTransform();
        private readonly Action<double> magnificationChanged;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly EventHandler sourceChanged;
        private long lastSource = long.MinValue / 2;
        private bool scheduled;

        private BitmapSource cached;
        private byte[] pixels;      // Bgr24
        private int pw, ph;
        private WriteableBitmap target;
        private double lastMagnification = double.NaN;

        /// <param name="host">Grille qui contient l'image (et reçoit la souris).</param>
        /// <param name="view">Image affichée en Stretch="Uniform", zoomée par sa RenderTransform.</param>
        /// <param name="magnificationChanged">Appelé avec le grandissement réel (pixels de l'écran par pixel de l'image).</param>
        public SharpPreview(Grid host, Image view, Action<double> magnificationChanged = null) {
            this.host = host;
            this.view = view;
            this.magnificationChanged = magnificationChanged;
            overlay = new Image {
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                SnapsToDevicePixels = true,
                RenderTransform = place
            };
            RenderOptions.SetBitmapScalingMode(overlay, BitmapScalingMode.NearestNeighbor);
            int i = host.Children.IndexOf(view);
            host.Children.Insert(i < 0 ? 0 : i + 1, overlay);
            timer = new DispatcherTimer(DispatcherPriority.Background, view.Dispatcher) { Interval = TimeSpan.FromMilliseconds(ThrottleMs) };
            timer.Tick += (s, e) => { timer.Stop(); Render(); };
            sourceChanged = (s, e) => SourceChanged();
            DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image)).AddValueChanged(view, sourceChanged);
            view.SizeChanged += (s, e) => Update();
            view.IsVisibleChanged += (s, e) => Update();
        }

        /// <summary>À appeler à la fermeture de la fenêtre (le suivi de la source garde sinon l'image en mémoire).</summary>
        public void Detach() {
            timer.Stop();
            DependencyPropertyDescriptor.FromProperty(Image.SourceProperty, typeof(Image)).RemoveValueChanged(view, sourceChanged);
        }

        /// <summary>Grandissement réel du dernier affichage (pixels de l'écran par pixel de l'image), NaN sans image.</summary>
        public double Magnification { get; private set; } = double.NaN;

        /// <summary>Zoom, déplacement ou taille changés : nouveau calcul, tout de suite si la mise en page est à jour.</summary>
        public void Update() {
            if (view.IsArrangeValid && host.IsArrangeValid) Render();
            else Schedule();
        }

        private void SourceChanged() {
            // image remplacée en continu (curseur des images de la vidéo) : l'image de WPF suit, le calcul attend 120 ms
            // de calme ; sinon tout de suite
            long now = clock.ElapsedMilliseconds, since = now - lastSource;
            lastSource = now;
            if (since < ThrottleMs) {
                Hide();
                timer.Stop();
                timer.Start();
            } else Update();
        }

        private void Schedule() {
            if (scheduled) return;
            scheduled = true;
            // priorité « Loaded » : après la mise en page et le rendu de WPF
            view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { scheduled = false; Render(); }));
        }

        private void Hide() {
            if (overlay.Visibility != Visibility.Collapsed) overlay.Visibility = Visibility.Collapsed;
        }

        private void Render() {
            var src = view.Source as BitmapSource;
            if (src == null || !view.IsVisible || view.ActualWidth < 1 || view.ActualHeight < 1 || src.PixelWidth < 1 || src.PixelHeight < 1) {
                Hide();
                Report(double.NaN);
                return;
            }
            Rect r;
            try {
                r = view.TransformToAncestor(host).TransformBounds(new Rect(0, 0, view.ActualWidth, view.ActualHeight));
            } catch (InvalidOperationException) {
                Hide();
                return;
            }
            var dpi = VisualTreeHelper.GetDpi(view);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            double mx = r.Width * sx / src.PixelWidth, my = r.Height * sy / src.PixelHeight;
            Report(mx);

            bool pixelView = mx >= PixelView - 1e-6;
            bool exact = Math.Abs(mx - 1) < 0.01 && Math.Abs(my - 1) < 0.01;
            RenderOptions.SetBitmapScalingMode(view, pixelView || exact ? BitmapScalingMode.NearestNeighbor
                                                     : (mx < 1 ? BitmapScalingMode.HighQuality : BitmapScalingMode.Linear));
            if (pixelView || exact || !Load(src)) {
                Hide();
                return;
            }

            // partie visible, en pixels de l'écran
            double x0 = r.X * sx, y0 = r.Y * sy;
            int hw = (int)Math.Ceiling(host.ActualWidth * sx), hh = (int)Math.Ceiling(host.ActualHeight * sy);
            int ox = Math.Max(0, (int)Math.Floor(x0)), oy = Math.Max(0, (int)Math.Floor(y0));
            int ex = Math.Min(hw, (int)Math.Ceiling(r.Right * sx)), ey = Math.Min(hh, (int)Math.Ceiling(r.Bottom * sy));
            int ow = ex - ox, oh = ey - oy;
            if (ow <= 0 || oh <= 0 || (long)ow * oh > 40_000_000) {
                Hide();
                return;
            }

            var bgr = Resample(ox, oy, ow, oh, x0, y0, mx, my);
            double dx = 96 * sx, dy = 96 * sy;
            if (target == null || target.PixelWidth != ow || target.PixelHeight != oh
                || Math.Abs(target.DpiX - dx) > 1e-6 || Math.Abs(target.DpiY - dy) > 1e-6)
                target = new WriteableBitmap(ow, oh, dx, dy, PixelFormats.Bgr24, null);
            target.WritePixels(new Int32Rect(0, 0, ow, oh), bgr, ow * 3, 0);
            if (!ReferenceEquals(overlay.Source, target)) overlay.Source = target;
            // placé par une transformation : la marge referait la mise en page de la grille à chaque déplacement
            place.X = ox / sx;
            place.Y = oy / sy;
            if (overlay.Visibility != Visibility.Visible) overlay.Visibility = Visibility.Visible;
        }

        private void Report(double m) {
            Magnification = m;
            if (magnificationChanged == null) return;
            bool same = double.IsNaN(m) ? double.IsNaN(lastMagnification) : Math.Abs(m - lastMagnification) < 1e-4;
            if (same) return;
            lastMagnification = m;
            magnificationChanged(m);
        }

        /// <summary>Pixels de la source en BGR 8 bits (copiés une fois par image).</summary>
        private bool Load(BitmapSource src) {
            if (ReferenceEquals(src, cached) && pixels != null) return true;
            try {
                BitmapSource s = src;
                if (s.Format != PixelFormats.Bgr24) s = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
                pw = s.PixelWidth;
                ph = s.PixelHeight;
                var p = new byte[pw * ph * 3];
                s.CopyPixels(p, pw * 3, 0);
                pixels = p;
                cached = src;
                return true;
            } catch (Exception) {
                pixels = null;
                cached = null;
                return false;
            }
        }

        /// <summary>
        /// Rééchantillonnage séparable : lignes de la source utiles, puis colonnes. <paramref name="x0"/>, <paramref name="y0"/> :
        /// coin de l'image en pixels de l'écran ; <paramref name="mx"/>, <paramref name="my"/> : grandissements.
        /// </summary>
        private byte[] Resample(int ox, int oy, int ow, int oh, double x0, double y0, double mx, double my) {
            Weights(ox, ow, x0, mx, pw, out int[] cx, out float[] wx, out int tx);
            Weights(oy, oh, y0, my, ph, out int[] cy, out float[] wy, out int ty);
            int r0 = int.MaxValue, r1 = -1;
            foreach (int v in cy) { if (v < r0) r0 = v; if (v > r1) r1 = v; }
            int rows = r1 - r0 + 1;
            var src = pixels;
            int stride = pw * 3, row3 = ow * 3;

            // 1. dans le sens des lignes, pour chaque ligne utile de la source
            var tmp = new float[rows * row3];
            Parallel.For(0, rows, k => {
                int s = (r0 + k) * stride, o = k * row3;
                for (int u = 0; u < ow; u++) {
                    float b = 0, g = 0, rr = 0;
                    int t0 = u * tx;
                    for (int t = 0; t < tx; t++) {
                        float w = wx[t0 + t];
                        int p = s + cx[t0 + t] * 3;
                        b += w * src[p];
                        g += w * src[p + 1];
                        rr += w * src[p + 2];
                    }
                    tmp[o + u * 3] = b;
                    tmp[o + u * 3 + 1] = g;
                    tmp[o + u * 3 + 2] = rr;
                }
            });

            // 2. dans le sens des colonnes
            var outp = new byte[oh * row3];
            Parallel.For(0, oh, () => new float[row3], (v, state, acc) => {
                Array.Clear(acc, 0, row3);
                int t0 = v * ty, o = v * row3;
                for (int t = 0; t < ty; t++) {
                    float w = wy[t0 + t];
                    int b = (cy[t0 + t] - r0) * row3;
                    for (int i = 0; i < row3; i++) acc[i] += w * tmp[b + i];
                }
                for (int i = 0; i < row3; i++) {
                    float a = acc[i] + 0.5f;
                    outp[o + i] = a <= 0 ? (byte)0 : (a >= 255 ? (byte)255 : (byte)a);
                }
                return acc;
            }, acc => { });
            return outp;
        }

        /// <summary>
        /// Indices et poids du noyau pour <paramref name="n"/> pixels de l'écran à partir de <paramref name="origin"/> ;
        /// l'image commence à <paramref name="start"/> (pixels de l'écran) ; bords de la source prolongés.
        /// </summary>
        private static void Weights(int origin, int n, double start, double mag, int size, out int[] idx, out float[] w, out int taps) {
            double scale = Math.Max(1, 1 / mag);          // réduction : noyau élargi, il moyenne les pixels qu'il couvre
            double support = Lobes * scale;
            taps = (int)Math.Ceiling(2 * support) + 1;
            idx = new int[n * taps];
            w = new float[n * taps];
            var k = new double[taps];
            for (int j = 0; j < n; j++) {
                double c = (origin + j + 0.5 - start) / mag - 0.5;    // centre, en pixels de la source
                int first = (int)Math.Floor(c - support) + 1;
                double sum = 0;
                for (int t = 0; t < taps; t++) {
                    k[t] = Lanczos((first + t - c) / scale);
                    sum += k[t];
                }
                if (Math.Abs(sum) < 1e-12) sum = 1;
                for (int t = 0; t < taps; t++) {
                    int s = first + t;
                    idx[j * taps + t] = s < 0 ? 0 : (s >= size ? size - 1 : s);
                    w[j * taps + t] = (float)(k[t] / sum);
                }
            }
        }

        /// <summary>Aide du zoom : grandissement réel ; « pixels » au-delà de ×3.</summary>
        public static string Hint(double m, bool zoomed) {
            const string keys = "molette : zoom · glisser : déplacer · clic milieu : ajuster";
            if (double.IsNaN(m)) return "Molette : zoom · glisser : déplacer · clic milieu : ajuster";
            string f = m < 1 ? m.ToString("0.00") : m.ToString("0.0");
            string px = m >= PixelView - 1e-6 ? " (pixels)" : "";
            return zoomed ? $"×{f}{px} · {keys}" : $"Ajusté, ×{f}{px} · {keys}";
        }

        private static double Lanczos(double t) {
            t = Math.Abs(t);
            if (t < 1e-9) return 1;
            if (t >= Lobes) return 0;
            double a = Math.PI * t;
            return Lobes * Math.Sin(a) * Math.Sin(a / Lobes) / (a * a);
        }
    }
}
