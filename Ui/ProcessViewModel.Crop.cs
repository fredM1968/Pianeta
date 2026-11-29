using Pianeta.Core;
using Pianeta.Core.Processing;
using Pianeta.Core.Stacking;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;

namespace Pianeta.Ui {

    /// <summary>
    /// 1.11.4 : recadrage de l'image enregistrée (demande de Fred). Un cadre de la taille voulue, centré sur l'objet à
    /// l'ouverture, se déplace en le glissant sur l'image ; seule l'image enregistrée est recadrée (le traitement porte
    /// toujours sur l'image entière). La taille est gardée d'une image à l'autre.
    /// </summary>
    public sealed partial class ProcessViewModel {

        private const int MinCrop = 16;

        private bool cropEnabled;
        private int cropW, cropH;
        private double cropCx = double.NaN, cropCy = double.NaN;

        public ICommand CropCenterCommand { get; private set; }
        public ICommand CropFitCommand { get; private set; }
        public ICommand CropSquareCommand { get; private set; }

        /// <summary>Le cadre a bougé ou changé de taille : la fenêtre le redessine.</summary>
        internal event EventHandler CropChanged;

        private void InitCrop() {
            cropEnabled = PianetaSettings.ProcessCrop;
            cropW = (int)Math.Round(PianetaSettings.ProcessCropWidth);
            cropH = (int)Math.Round(PianetaSettings.ProcessCropHeight);
            CropCenterCommand = new PianetaCommand(_ => { CenterCropOnObject(); CropUpdated(); }, _ => image != null);
            CropFitCommand = new PianetaCommand(_ => { FitCropToObject(); CropUpdated(); }, _ => image != null);
            CropSquareCommand = new PianetaCommand(_ => {
                int side = Math.Max(cropW, cropH);
                SetCropSize(side, side);
            }, _ => image != null);
        }

        /// <summary>Recadrer l'image enregistrée.</summary>
        public bool CropEnabled {
            get => cropEnabled;
            set {
                if (!Set(ref cropEnabled, value)) return;
                PianetaSettings.ProcessCrop = value;
                if (value && image != null && (cropW < MinCrop || cropH < MinCrop)) FitCropToObject();
                CropUpdated();
            }
        }

        /// <summary>Largeur voulue (px), saisie.</summary>
        public string CropWidthText {
            get => cropW > 0 ? cropW.ToString(CultureInfo.InvariantCulture) : "";
            set { if (TryPixels(value, out int v)) SetCropSize(v, cropH); else Raise(); }
        }

        /// <summary>Hauteur voulue (px), saisie.</summary>
        public string CropHeightText {
            get => cropH > 0 ? cropH.ToString(CultureInfo.InvariantCulture) : "";
            set { if (TryPixels(value, out int v)) SetCropSize(cropW, v); else Raise(); }
        }

        private string cropInfo = "";
        public string CropInfo { get => cropInfo; private set => Set(ref cropInfo, value); }

        /// <summary>Rectangle gardé (pixels de l'image), ou null : pas de recadrage, ou pas d'image.</summary>
        internal Int32Rect? CropRect {
            get {
                var img = image;
                if (!cropEnabled || img == null || cropW < MinCrop || cropH < MinCrop) return null;
                int w = Math.Min(cropW, img.Width), h = Math.Min(cropH, img.Height);
                double cx = double.IsNaN(cropCx) ? img.Width / 2.0 : cropCx, cy = double.IsNaN(cropCy) ? img.Height / 2.0 : cropCy;
                int x0 = (int)Math.Round(cx - w / 2.0), y0 = (int)Math.Round(cy - h / 2.0);
                x0 = Math.Max(0, Math.Min(img.Width - w, x0));
                y0 = Math.Max(0, Math.Min(img.Height - h, y0));
                return new Int32Rect(x0, y0, w, h);
            }
        }

        /// <summary>Centre du cadre (pixels de l'image), pour le glisser depuis la fenêtre.</summary>
        internal Point CropCenter {
            get {
                var r = CropRect;
                return r.HasValue ? new Point(r.Value.X + r.Value.Width / 2.0, r.Value.Y + r.Value.Height / 2.0) : new Point(double.NaN, double.NaN);
            }
        }

        /// <summary>Déplace le cadre (glissé sur l'image) : nouveau centre en pixels de l'image, borné à l'image.</summary>
        internal void MoveCropTo(double cx, double cy) {
            var img = image;
            if (img == null) return;
            double hw = Math.Min(cropW, img.Width) / 2.0, hh = Math.Min(cropH, img.Height) / 2.0;
            cropCx = Math.Max(hw, Math.Min(img.Width - hw, cx));
            cropCy = Math.Max(hh, Math.Min(img.Height - hh, cy));
            CropUpdated();
        }

        private void SetCropSize(int w, int h) {
            var img = image;
            if (img != null) {
                w = Math.Min(w, img.Width);
                h = Math.Min(h, img.Height);
            }
            cropW = Math.Max(MinCrop, w);
            cropH = Math.Max(MinCrop, h);
            PianetaSettings.ProcessCropWidth = cropW;
            PianetaSettings.ProcessCropHeight = cropH;
            if (img != null && !double.IsNaN(cropCx)) MoveCropTo(cropCx, cropCy);
            else CropUpdated();
        }

        private static bool TryPixels(string text, out int v) {
            v = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim().Replace(" ", "").Replace(" ", "").Replace(" ", "");
            if (t.EndsWith("px", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 2);
            return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= MinCrop && v <= 100000;
        }

        /// <summary>Nouvelle image : taille gardée (bornée à l'image), cadre centré sur l'objet ; taille ajustée à l'objet la première fois.</summary>
        private void CropForNewImage(FloatImage img) {
            cropCx = cropCy = double.NaN;
            if (cropW < MinCrop || cropH < MinCrop) FitCropToObject();
            else CenterCropOnObject();
            CropUpdated();
        }

        /// <summary>Centre et étendue de l'objet : pixels au-dessus de 15 % du niveau, centre pondéré, bornes à 0,2 et 99,8 %.</summary>
        private bool ObjectBox(out double cx, out double cy, out int bw, out int bh) {
            cx = cy = double.NaN;
            bw = bh = 0;
            var img = image;
            if (img == null) return false;
            int w = img.Width, h = img.Height, n = w * h;
            var lum = Luminance(img);
            float bg = ImageMath.Percentile(lum, n, 5), top = ImageMath.Percentile(lum, n, 99.5);
            if (!(top > bg)) return false;
            float thr = bg + 0.15f * (top - bg);
            var xs = new int[w];
            var ys = new int[h];
            double sw = 0, sx = 0, sy = 0;
            long count = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) {
                    float v = lum[y * w + x] - thr;
                    if (v <= 0) continue;
                    sw += v;
                    sx += v * x;
                    sy += v * y;
                    xs[x]++;
                    ys[y]++;
                    count++;
                }
            if (count < 20 || sw <= 0) return false;
            cx = sx / sw + 0.5;
            cy = sy / sw + 0.5;
            Bounds(xs, count, out int x0, out int x1);
            Bounds(ys, count, out int y0, out int y1);
            bw = x1 - x0 + 1;
            bh = y1 - y0 + 1;
            return true;
        }

        private static void Bounds(int[] hist, long count, out int lo, out int hi) {
            long cut = Math.Max(1, (long)(count * 0.002)), acc = 0;
            lo = 0;
            for (int i = 0; i < hist.Length; i++) { acc += hist[i]; if (acc >= cut) { lo = i; break; } }
            acc = 0;
            hi = hist.Length - 1;
            for (int i = hist.Length - 1; i >= 0; i--) { acc += hist[i]; if (acc >= cut) { hi = i; break; } }
        }

        private void CenterCropOnObject() {
            var img = image;
            if (img == null) return;
            if (ObjectBox(out double cx, out double cy, out _, out _)) { cropCx = cx; cropCy = cy; }
            else { cropCx = img.Width / 2.0; cropCy = img.Height / 2.0; }
        }

        /// <summary>Cadre ajusté à l'objet, avec une marge (12 % de chaque côté, 20 px au moins), centré sur lui.</summary>
        private void FitCropToObject() {
            var img = image;
            if (img == null) return;
            if (ObjectBox(out double cx, out double cy, out int bw, out int bh)) {
                int w = bw + 2 * Math.Max(20, (int)Math.Round(0.12 * bw));
                int h = bh + 2 * Math.Max(20, (int)Math.Round(0.12 * bh));
                cropW = Math.Min(img.Width, (w + 1) / 2 * 2);
                cropH = Math.Min(img.Height, (h + 1) / 2 * 2);
                cropCx = cx;
                cropCy = cy;
            } else {
                cropW = img.Width;
                cropH = img.Height;
                cropCx = img.Width / 2.0;
                cropCy = img.Height / 2.0;
            }
            PianetaSettings.ProcessCropWidth = cropW;
            PianetaSettings.ProcessCropHeight = cropH;
        }

        private void CropUpdated() {
            Raise(nameof(CropWidthText));
            Raise(nameof(CropHeightText));
            var r = CropRect;
            var img = image;
            CropInfo = !cropEnabled ? ""
                : img == null ? "Le cadre apparaîtra sur l'image ouverte."
                : r.HasValue ? string.Format(Fr, "Image enregistrée : {0} × {1} px sur {2} × {3}, coin haut gauche en ({4} ; {5}).",
                                             r.Value.Width, r.Value.Height, img.Width, img.Height, r.Value.X, r.Value.Y)
                : "";
            CropChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Partie <paramref name="r"/> d'une image entrelacée de <paramref name="planes"/> plans.</summary>
        private static float[] Cut(float[] data, int width, int planes, Int32Rect r) {
            var o = new float[r.Width * r.Height * planes];
            int row = r.Width * planes;
            for (int y = 0; y < r.Height; y++)
                Array.Copy(data, ((r.Y + y) * width + r.X) * planes, o, y * row, row);
            return o;
        }
    }
}
