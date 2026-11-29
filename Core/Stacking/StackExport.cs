using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pianeta.Core.Processing;

namespace Pianeta.Core.Stacking {

    /// <summary>Formats d'enregistrement ; JPEG (8 bits, pour partager) seulement pour une image traitée (jalon T1).</summary>
    internal enum StackFileFormat { Tiff, Png, Fits, Jpeg }

    /// <summary>Enregistrement de l'empilement en 16 bits : TIFF et PNG (WinJUPOS, AstroSurface, RegiStax…), FITS (Siril, PixInsight).</summary>
    internal static class StackExport {

        public static string Extension(StackFileFormat f) =>
            f == StackFileFormat.Png ? ".png" : f == StackFileFormat.Fits ? ".fits" : f == StackFileFormat.Jpeg ? ".jpg" : ".tif";

        /// <summary>
        /// Écrit <paramref name="data"/> (unités de la vidéo). Normalisé : le blanc de l'image (99,99 % des pixels) passe à 90 %
        /// de la pleine échelle, ce qui garde de la marge pour le traitement ; sinon la pleine échelle de la vidéo devient 65535.
        /// </summary>
        public static void Save(StackResult s, float[] data, string path, StackFileFormat format, bool normalize) {
            int w = s.Width, h = s.Height, planes = s.Planes, n = w * h;
            float white = s.White;
            if (normalize && !ReferenceEquals(data, s.Data)) StackEngine.Levels(data, n, planes, out _, out white);
            double scale = normalize ? 0.9 * 65535 / Math.Max(1e-6, white) : 65535 / Math.Max(1, s.FullScale);
            var px = new ushort[n * planes];
            for (int i = 0; i < px.Length; i++) {
                double v = data[i] * scale;
                px[i] = v <= 0 ? (ushort)0 : (v >= 65535 ? (ushort)65535 : (ushort)(v + 0.5));
            }
            var src = s.Analysis?.Source;
            var meta = new FitsMeta {
                DateObs = s.MidUtc, Combined = s.Count,
                Instrument = src?.Camera ?? "", Telescope = src?.Telescope ?? "", Observer = src?.Observer ?? "",
                Source = src != null ? Path.GetFileName(src.Path) : ""
            };
            Write16(px, w, h, planes, path, format, meta);
        }

        /// <summary>Jalon T1 : image traitée (valeurs de 0 à 1) en 16 bits, ou en JPEG 8 bits pour la partager.</summary>
        public static void Save01(float[] data, int w, int h, int planes, string path, StackFileFormat format, FitsMeta meta) {
            if (format == StackFileFormat.Jpeg) {
                int n = w * h;
                var bgr = new byte[n * 3];
                for (int i = 0; i < n; i++) {
                    for (int c = 0; c < 3; c++) {
                        float v = planes == 3 ? data[i * 3 + c] : data[i];
                        bgr[i * 3 + 2 - c] = v <= 0 ? (byte)0 : (v >= 1 ? (byte)255 : (byte)(v * 255 + 0.5f));
                    }
                }
                var bmp8 = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, bgr, w * 3);
                bmp8.Freeze();
                var jpg = new JpegBitmapEncoder { QualityLevel = 92 };
                jpg.Frames.Add(BitmapFrame.Create(bmp8));
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) jpg.Save(fs);
                return;
            }
            var px = new ushort[data.Length];
            for (int i = 0; i < px.Length; i++) {
                double v = data[i] * 65535.0;
                px[i] = v <= 0 ? (ushort)0 : (v >= 65535 ? (ushort)65535 : (ushort)(v + 0.5));
            }
            Write16(px, w, h, planes, path, format, meta ?? new FitsMeta());
        }

        private static void Write16(ushort[] px, int w, int h, int planes, string path, StackFileFormat format, FitsMeta meta) {
            if (format == StackFileFormat.Fits) { WriteFits(px, w, h, planes, path, meta); return; }
            var bmp = BitmapSource.Create(w, h, 96, 96, planes == 3 ? PixelFormats.Rgb48 : PixelFormats.Gray16, null, px, w * planes * 2);
            bmp.Freeze();
            BitmapEncoder enc = format == StackFileFormat.Png
                ? new PngBitmapEncoder()
                : new TiffBitmapEncoder { Compression = TiffCompressOption.None };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) enc.Save(fs);
        }

        /// <summary>FITS 16 bits (BZERO 32768), lignes de haut en bas (ROWORDER), plans R, V, B à la suite.</summary>
        private static void WriteFits(ushort[] px, int w, int h, int planes, string path, FitsMeta meta) {
            var inv = CultureInfo.InvariantCulture;
            var cards = new StringBuilder();
            void Card(string key, string value, string comment = null) {
                string c = $"{key,-8}= {value,20}";
                if (!string.IsNullOrEmpty(comment)) c += " / " + comment;
                cards.Append(Ascii(c).PadRight(80).Substring(0, 80));
            }
            string Str(string v) {
                string t = Ascii(v ?? "").Replace("'", "''");
                if (t.Length > 66) t = t.Substring(0, 66);
                return "'" + t.PadRight(8) + "'";
            }
            void Text(string key, string value, string comment = null) {
                string c = $"{key,-8}= {Str(value),-20}";
                if (!string.IsNullOrEmpty(comment)) c += " / " + comment;
                cards.Append(Ascii(c).PadRight(80).Substring(0, 80));
            }

            Card("SIMPLE", "T", "conforme FITS");
            Card("BITPIX", "16");
            Card("NAXIS", planes == 3 ? "3" : "2");
            Card("NAXIS1", w.ToString(inv));
            Card("NAXIS2", h.ToString(inv));
            if (planes == 3) Card("NAXIS3", "3");
            Card("BZERO", "32768");
            Card("BSCALE", "1");
            Text("ROWORDER", "TOP-DOWN", "premiere ligne = haut de l'image");
            if (meta.DateObs > DateTime.MinValue) Text("DATE-OBS", meta.DateObs.ToString("yyyy-MM-ddTHH:mm:ss.fff", inv), "UTC, milieu des images empilees");
            if (!string.IsNullOrWhiteSpace(meta.Instrument)) Text("INSTRUME", meta.Instrument);
            if (!string.IsNullOrWhiteSpace(meta.Telescope)) Text("TELESCOP", meta.Telescope);
            if (!string.IsNullOrWhiteSpace(meta.Observer)) Text("OBSERVER", meta.Observer);
            if (!string.IsNullOrWhiteSpace(meta.Source)) Text("SOURCE", meta.Source, "fichier d'origine");
            if (meta.Combined > 0) Card("NCOMBINE", meta.Combined.ToString(inv), "images empilees");
            Text("SWCREATE", PianetaVersion.Text);
            if (planes == 3) Text("CTYPE3", "RGB");
            cards.Append("END".PadRight(80));
            while (cards.Length % 2880 != 0) cards.Append(' ');

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) {
                var head = Encoding.ASCII.GetBytes(cards.ToString());
                fs.Write(head, 0, head.Length);
                var row = new byte[w * 2];
                long written = 0;
                for (int c = 0; c < planes; c++) {
                    for (int y = 0; y < h; y++) {
                        for (int x = 0; x < w; x++) {
                            int v = px[(y * w + x) * planes + c] - 32768;
                            row[2 * x] = (byte)((v >> 8) & 0xFF);
                            row[2 * x + 1] = (byte)(v & 0xFF);
                        }
                        fs.Write(row, 0, row.Length);
                        written += row.Length;
                    }
                }
                int pad = (int)((2880 - written % 2880) % 2880);
                if (pad > 0) fs.Write(new byte[pad], 0, pad);
            }
        }

        /// <summary>Texte ASCII imprimable (le FITS n'accepte pas les accents).</summary>
        private static string Ascii(string s) {
            var d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (char ch in d) {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
                sb.Append(ch >= 32 && ch < 127 ? ch : '?');
            }
            return sb.ToString();
        }
    }
}
