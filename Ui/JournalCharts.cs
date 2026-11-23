using Pianeta.Core.Journal;
using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pianeta.Ui {

    /// <summary>Graphiques du journal dans la fenêtre (fond sombre) et images empilées enregistrées avec leurs repères (jalon 10a).</summary>
    internal static class JournalCharts {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly Typeface Face = new Typeface("Segoe UI");

        private static Brush B(byte r, byte g, byte b, byte a = 255) { var br = new SolidColorBrush(Color.FromArgb(a, r, g, b)); br.Freeze(); return br; }
        private static Pen P(Brush b, double t, DashStyle d = null) { var p = new Pen(b, t); if (d != null) p.DashStyle = d; p.Freeze(); return p; }

        private static readonly Brush Plot = B(0x1E, 0x26, 0x29);
        private static readonly Brush Grid = B(0x33, 0x40, 0x44);
        private static readonly Brush TextB = B(0x8A, 0x9A, 0x9E);
        private static readonly Brush ThresholdB = B(0x8A, 0x9A, 0x9E, 0xAA);
        private static readonly Brush VideoB = B(0xCE, 0x93, 0xD8);

        public static Brush KindBrush(string kind) {
            switch (kind) {
                case JournalKind.Donut: return DonutB;
                case JournalKind.Focus: return FocusB;
                case JournalKind.Mask: return MaskB;
                case JournalKind.Video: return VideoB;
                case JournalKind.Guide: case JournalKind.Assistant: return GuideB;
                default: return TextB;
            }
        }
        private static readonly Brush DonutB = B(0x66, 0xBB, 0x6A);
        private static readonly Brush FocusB = B(0x4F, 0xC3, 0xF7);
        private static readonly Brush MaskB = B(0xFF, 0xC8, 0x57);
        private static readonly Brush GuideB = B(0xE8, 0xE8, 0xE8);

        private static FormattedText Text(string s, double size, Brush b) =>
            new FormattedText(s, Fr, FlowDirection.LeftToRight, Face, size, b, 1.25);

        /// <summary>Graphique de coma en image vectorielle (w × h) ; « selected » : identifiant du point à entourer.</summary>
        public static ImageSource Render(ChartModel c, double w, double h, string selected = null) {
            const double L = 38, R = 8, T = 8, Bm = 22;
            double pw = w - L - R, ph = h - T - Bm;
            double X(double x) => L + x * pw;
            double Y(double y) => T + (1 - y) * ph;
            var g = new DrawingGroup();
            using (var dc = g.Open()) {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(Plot, null, new Rect(L, T, pw, ph));
                if (c.Empty) {
                    var t = Text("Aucune mesure", 12, TextB);
                    dc.DrawText(t, new Point(L + (pw - t.Width) / 2, T + (ph - t.Height) / 2));
                } else {
                    var gridPen = P(Grid, 1);
                    foreach (double yv in c.YTicks()) {
                        double y = Y(c.Fy(yv));
                        dc.DrawLine(gridPen, new Point(L, y), new Point(L + pw, y));
                        var t = Text(yv.ToString("0.00", Fr), 10, TextB);
                        dc.DrawText(t, new Point(L - 4 - t.Width, y - t.Height / 2));
                    }
                    foreach (var tk in c.XTicks) {
                        double x = X(tk.X);
                        dc.DrawLine(gridPen, new Point(x, T + ph), new Point(x, T + ph + 3));
                        var t = Text(tk.Label, 10, TextB);
                        dc.DrawText(t, new Point(Math.Max(0, Math.Min(w - t.Width, x - t.Width / 2)), T + ph + 4));
                    }
                    var dash = P(ThresholdB, 1, new DashStyle(new double[] { 4, 3 }, 0));
                    foreach (var th in c.Thresholds) {
                        double y = Y(c.Fy(th.Y));
                        dc.DrawLine(dash, new Point(L, y), new Point(L + pw, y));
                        var t = Text(th.Y.ToString("0.00", Fr) + " λ", 9, TextB);
                        dc.DrawText(t, new Point(L + pw - t.Width - 2, y - t.Height));
                    }
                    var videoPen = P(VideoB, 2);
                    foreach (double v in c.Videos) dc.DrawLine(videoPen, new Point(X(v), T + ph - 8), new Point(X(v), T + ph));
                    var linkPen = P(TextB, 1.2);
                    foreach (var k in c.Links) dc.DrawLine(linkPen, new Point(X(k.X), Y(c.Fy(k.A))), new Point(X(k.X), Y(c.Fy(k.B))));
                    dc.PushClip(new RectangleGeometry(new Rect(L - 6, T - 6, pw + 12, ph + 12)));
                    foreach (var p in c.Points) {
                        var br = KindBrush(p.Kind);
                        double x = X(p.X), y = Y(c.Fy(p.W131));
                        if (p.Sigma > 0) dc.DrawLine(P(br, 1), new Point(x, Y(c.Fy(p.W131 - p.Sigma))), new Point(x, Y(c.Fy(p.W131 + p.Sigma))));
                        bool hollow = p.Hollow || !p.Reliable;
                        dc.DrawEllipse(hollow ? Plot : br, P(br, 1.4), new Point(x, y), 3.5, 3.5);
                        if (selected != null && p.Id == selected) dc.DrawEllipse(null, P(Brushes.White, 1.2), new Point(x, y), 7, 7);
                    }
                    dc.Pop();
                }
            }
            g.Freeze();
            var img = new DrawingImage(g);
            img.Freeze();
            return img;
        }

        /// <summary>
        /// Image empilée avec ses repères, en PNG de « outPx » de côté. « overlay » dessine dans le repère de l'empilement
        /// (pixels) ; « stroke » : épaisseur d'un trait d'un pixel de sortie, dans ce repère.
        /// </summary>
        public static byte[] StackPng(ImageSource image, int size, Action<DrawingContext, double> overlay, int outPx = 256) {
            if (image == null || size <= 0) return null;
            try {
                double k = outPx / (double)size;
                var dv = new DrawingVisual();
                RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                using (var dc = dv.RenderOpen()) {
                    dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, outPx, outPx));
                    dc.PushTransform(new ScaleTransform(k, k));
                    dc.PushClip(new RectangleGeometry(new Rect(0, 0, size, size)));
                    dc.DrawImage(image, new Rect(0, 0, size, size));
                    overlay?.Invoke(dc, 1.0 / k);
                    dc.Pop();
                    dc.Pop();
                }
                var rtb = new RenderTargetBitmap(outPx, outPx, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var ms = new MemoryStream()) {
                    enc.Save(ms);
                    return ms.ToArray();
                }
            } catch (Exception) {
                return null;
            }
        }

        public static Pen Stroke(Color c, double width) { var p = new Pen(new SolidColorBrush(c), width); p.Freeze(); return p; }

        /// <summary>Image du journal relue depuis le disque (fichier non verrouillé).</summary>
        public static ImageSource Load(string path) {
            try {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            } catch (Exception) {
                return null;
            }
        }
    }
}
