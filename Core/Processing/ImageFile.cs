using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pianeta.Core.Processing {

    /// <summary>Image à traiter (jalon T1) : valeurs de 0 à 1, plans entrelacés R, V, B (ou un seul plan).</summary>
    internal sealed class FloatImage {
        public int Width, Height, Planes;
        public float[] Data;
        /// <summary>Fichier d'origine (image, ou vidéo quand l'image vient de la fenêtre Empilement).</summary>
        public string SourcePath = "";
        /// <summary>Nom de base proposé à l'enregistrement (sans extension).</summary>
        public string BaseName = "image";
        public string Description = "";
        public FitsMeta Meta = new FitsMeta();

        public FloatImage Clone() {
            var c = (FloatImage)MemberwiseClone();
            c.Data = (float[])Data.Clone();
            return c;
        }
    }

    /// <summary>Renseignements repris dans l'en-tête FITS à l'enregistrement.</summary>
    internal sealed class FitsMeta {
        public DateTime DateObs = DateTime.MinValue;
        public string Instrument = "", Telescope = "", Observer = "", Source = "";
        public int Combined;
    }

    /// <summary>Lecture des images à traiter : TIFF, PNG, JPEG, BMP (8 ou 16 bits) et FITS (8, 16, 32 bits, flottants).</summary>
    internal static class ImageFile {

        public static FloatImage Load(string path) {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("Image introuvable.", path);
            string ext = Path.GetExtension(path).ToLowerInvariant();
            var img = ext == ".fit" || ext == ".fits" || ext == ".fts" ? LoadFits(path) : LoadBitmap(path);
            img.SourcePath = path;
            img.BaseName = Path.GetFileNameWithoutExtension(path);
            return img;
        }

        private static FloatImage LoadBitmap(string path) {
            BitmapFrame frame;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                frame = dec.Frames[0];
            }
            var pf = frame.Format;
            bool gray = pf == PixelFormats.Gray16 || pf == PixelFormats.Gray8 || pf == PixelFormats.Gray32Float
                     || pf == PixelFormats.Gray4 || pf == PixelFormats.Gray2 || pf == PixelFormats.BlackWhite;
            int w = frame.PixelWidth, h = frame.PixelHeight, planes = gray ? 1 : 3;
            BitmapSource src = frame;
            var target = gray ? PixelFormats.Gray16 : PixelFormats.Rgb48;
            if (pf != target) src = new FormatConvertedBitmap(frame, target, null, 0);
            var px = new ushort[w * h * planes];
            src.CopyPixels(px, w * planes * 2, 0);
            var data = new float[px.Length];
            const float k = 1f / 65535f;
            for (int i = 0; i < px.Length; i++) data[i] = px[i] * k;
            int channels = pf.Masks != null && pf.Masks.Count > 0 ? pf.Masks.Count : (gray ? 1 : 3);
            int bits = pf.BitsPerPixel / Math.Max(1, channels);
            return new FloatImage {
                Width = w, Height = h, Planes = planes, Data = data,
                Description = string.Format(CultureInfo.GetCultureInfo("fr-FR"), "{0} · {1} × {2} · {3} · {4} bits par couleur",
                    Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), w, h, gray ? "monochrome" : "couleur", Math.Max(1, bits))
            };
        }

        /// <summary>FITS : en-tête de cartes de 80 caractères, données gros-boutistes ; ROWORDER « BOTTOM-UP » retourné.</summary>
        private static FloatImage LoadFits(string path) {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                int bitpix = 0, naxis = 0, n1 = 0, n2 = 0, n3 = 1;
                double bzero = 0, bscale = 1;
                bool bottomUp = false;
                var meta = new FitsMeta();
                var card = new byte[80];
                bool end = false;
                long headerCards = 0;
                while (!end) {
                    if (fs.Read(card, 0, 80) != 80) throw new InvalidDataException("En-tête FITS incomplet.");
                    headerCards++;
                    string c = Encoding.ASCII.GetString(card);
                    string key = c.Substring(0, 8).Trim();
                    if (key == "END") { end = true; break; }
                    if (c.Length < 10 || c[8] != '=') continue;
                    string val = c.Substring(10);
                    int slash = StringValueEnd(val);
                    string raw = (slash >= 0 ? val.Substring(0, slash) : val).Trim();
                    string text = raw.Trim('\'').Trim();
                    switch (key) {
                        case "BITPIX": bitpix = (int)Num(raw); break;
                        case "NAXIS": naxis = (int)Num(raw); break;
                        case "NAXIS1": n1 = (int)Num(raw); break;
                        case "NAXIS2": n2 = (int)Num(raw); break;
                        case "NAXIS3": n3 = (int)Num(raw); break;
                        case "BZERO": bzero = Num(raw); break;
                        case "BSCALE": bscale = Num(raw); break;
                        case "ROWORDER": bottomUp = text.StartsWith("BOTTOM", StringComparison.OrdinalIgnoreCase); break;
                        case "DATE-OBS":
                            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)) meta.DateObs = d;
                            break;
                        case "INSTRUME": meta.Instrument = text; break;
                        case "TELESCOP": meta.Telescope = text; break;
                        case "OBSERVER": meta.Observer = text; break;
                    }
                }
                if (naxis < 2 || n1 <= 0 || n2 <= 0) throw new InvalidDataException("FITS sans image (NAXIS).");
                if (naxis == 2) n3 = 1;
                if (n3 != 1 && n3 != 3) throw new NotSupportedException($"FITS à {n3} plans : seuls le monochrome et la couleur à 3 plans sont pris en charge.");
                int bytes = Math.Abs(bitpix) / 8;
                if (bytes != 1 && bytes != 2 && bytes != 4 && bytes != 8) throw new NotSupportedException($"BITPIX {bitpix} non pris en charge.");
                long dataStart = (headerCards * 80 + 2879) / 2880 * 2880;
                fs.Seek(dataStart, SeekOrigin.Begin);

                int w = n1, h = n2, planes = n3, n = w * h;
                var values = new double[n * planes];
                var buf = new byte[w * bytes];
                double max = double.MinValue, min = double.MaxValue;
                for (int c = 0; c < planes; c++) {
                    for (int y = 0; y < h; y++) {
                        int read = 0;
                        while (read < buf.Length) {
                            int r = fs.Read(buf, read, buf.Length - read);
                            if (r <= 0) throw new EndOfStreamException("Données FITS incomplètes.");
                            read += r;
                        }
                        int row = bottomUp ? h - 1 - y : y;
                        for (int x = 0; x < w; x++) {
                            double v = Sample(buf, x * bytes, bitpix);
                            v = bzero + bscale * v;
                            values[(row * w + x) * planes + c] = v;
                            if (v > max) max = v;
                            if (v < min) min = v;
                        }
                    }
                }
                // Échelle : pleine échelle connue pour les entiers, sinon le maximum de l'image
                double full;
                if (bitpix == 8) full = 255;
                else if (bitpix == 16) full = bzero >= 32767 ? 65535 : 32767;
                else if (bitpix == 32 && bzero >= 2147483647.0) full = 4294967295.0;
                else if (bitpix < 0) full = max <= 1.5 ? 1 : max;
                else full = Math.Max(1, max);
                var data = new float[values.Length];
                for (int i = 0; i < data.Length; i++) {
                    double v = values[i] / full;
                    data[i] = (float)(v < 0 ? 0 : v);
                }
                return new FloatImage {
                    Width = w, Height = h, Planes = planes, Data = data, Meta = meta,
                    Description = string.Format(CultureInfo.GetCultureInfo("fr-FR"), "FITS · {0} × {1} · {2} · BITPIX {3}",
                        w, h, planes == 3 ? "couleur" : "monochrome", bitpix)
                };
            }
        }

        /// <summary>Fin de la valeur d'une carte : la barre oblique hors des apostrophes.</summary>
        private static int StringValueEnd(string v) {
            bool inQuote = false;
            for (int i = 0; i < v.Length; i++) {
                if (v[i] == '\'') inQuote = !inQuote;
                else if (v[i] == '/' && !inQuote) return i;
            }
            return -1;
        }

        private static double Num(string s) =>
            double.TryParse(s.Replace('D', 'E'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

        private static double Sample(byte[] b, int o, int bitpix) {
            switch (bitpix) {
                case 8: return b[o];
                case 16: return (short)((b[o] << 8) | b[o + 1]);
                case 32: return (int)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);
                case -32: {
                    int bitsInt = (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
                    float f = BitConverter.Int32BitsToSingle(bitsInt);
                    return float.IsNaN(f) ? 0 : f;
                }
                case -64: {
                    long l = 0;
                    for (int i = 0; i < 8; i++) l = (l << 8) | b[o + i];
                    double d = BitConverter.Int64BitsToDouble(l);
                    return double.IsNaN(d) ? 0 : d;
                }
                default: return 0;
            }
        }
    }
}
