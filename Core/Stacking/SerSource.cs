using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Pianeta.Core.Stacking {

    /// <summary>
    /// Lecture d'un fichier SER : en-tête de 178 octets, images à la suite, horodatages UTC éventuels à la fin.
    /// Monochrome, Bayer (RGGB, GRBG, GBRG, BGGR) ou couleur RVB / BVR, 8 ou 16 bits.
    /// </summary>
    internal sealed class SerSource : VideoSource {

        private const int HeaderSize = 178;
        private readonly long frameBytes;
        private readonly bool bigEndian;
        private readonly bool bgr;

        public SerSource(string path) {
            Path = path;
            Format = "SER";
            OpenHandle(path);
            try {
                long length = RandomAccess.GetLength(Handle);
                if (length < HeaderSize) throw new InvalidDataException("Fichier SER trop court.");
                var h = new byte[HeaderSize];
                ReadAt(0, h, HeaderSize);
                string id = Encoding.ASCII.GetString(h, 0, 14);
                if (!id.StartsWith("LUCAM-RECORDER", StringComparison.Ordinal))
                    Notice = "En-tête SER inhabituel (« " + id.Trim('\0', ' ') + " ») : lecture tentée quand même.";

                int colorId = BitConverter.ToInt32(h, 18);
                int width = BitConverter.ToInt32(h, 26);
                int height = BitConverter.ToInt32(h, 30);
                int depth = BitConverter.ToInt32(h, 34);
                int frames = BitConverter.ToInt32(h, 38);
                if (width <= 0 || height <= 0 || width > 20000 || height > 20000) throw new InvalidDataException("Taille d'image invalide dans l'en-tête SER.");
                if (depth <= 0 || depth > 16) depth = 8;

                Width = width;
                Height = height;
                BitDepth = depth;
                BytesPerSample = depth <= 8 ? 1 : 2;
                switch (colorId) {
                    case 0: Layout = VideoLayout.Mono; break;
                    case 8: Layout = VideoLayout.Bayer; Bayer = BayerPattern.RGGB; break;
                    case 9: Layout = VideoLayout.Bayer; Bayer = BayerPattern.GRBG; break;
                    case 10: Layout = VideoLayout.Bayer; Bayer = BayerPattern.GBRG; break;
                    case 11: Layout = VideoLayout.Bayer; Bayer = BayerPattern.BGGR; break;
                    case 100: Layout = VideoLayout.Rgb; break;
                    case 101: Layout = VideoLayout.Bgr; break;
                    default:
                        Layout = VideoLayout.Mono;
                        Notice = $"Codage couleur {colorId} (matrice CMJ ?) non pris en charge : vidéo lue en monochrome.";
                        break;
                }
                bgr = Layout == VideoLayout.Bgr;
                frameBytes = (long)width * height * Planes * BytesPerSample;
                FullScale = BytesPerSample == 1 ? 255 : (1 << depth) - 1;

                // Nombre d'images : celui de l'en-tête, borné par ce que contient vraiment le fichier (enregistrement interrompu)
                long available = (length - HeaderSize) / frameBytes;
                if (frames <= 0 || frames > available) {
                    if (frames > available) Notice = $"Fichier incomplet : {available:N0} images lisibles sur {frames:N0} annoncées.";
                    frames = (int)Math.Min(int.MaxValue, available);
                }
                if (frames <= 0) throw new InvalidDataException("Aucune image dans le fichier SER.");
                FrameCount = frames;

                Observer = Text(h, 42);
                Camera = Text(h, 82);
                Telescope = Text(h, 122);
                ReadFireCapture();

                // Horodatages : 8 octets par image après les images
                long trailer = HeaderSize + frameBytes * frames;
                if (length >= trailer + 8L * frames) {
                    var t = new byte[8 * frames];
                    ReadAt(trailer, t, t.Length);
                    var times = new DateTime[frames];
                    bool ok = true;
                    for (int i = 0; i < frames && ok; i++) {
                        long ticks = BitConverter.ToInt64(t, 8 * i);
                        ok = Plausible(ticks);
                        if (ok) times[i] = new DateTime(ticks, DateTimeKind.Utc);
                    }
                    if (ok) TimesUtc = times;
                }
                long utc = BitConverter.ToInt64(h, 170);
                if (TimesUtc != null) StartUtc = TimesUtc[0];
                else if (Plausible(utc)) StartUtc = new DateTime(utc, DateTimeKind.Utc);

                if (TimesUtc != null && frames > 1) {
                    double span = (TimesUtc[frames - 1] - TimesUtc[0]).TotalSeconds;
                    if (span > 0) Fps = (frames - 1) / span;
                }

                // 16 bits : le drapeau « LittleEndian » est lu à l'envers selon les logiciels ; on garde l'ordre qui donne
                // l'image la plus lisse (une erreur d'ordre des octets fait du bruit d'un pixel à l'autre)
                if (BytesPerSample == 2) bigEndian = GuessBigEndian();
            } catch {
                Dispose();
                throw;
            }
        }

        private static bool Plausible(long ticks) {
            if (ticks <= 0 || ticks >= DateTime.MaxValue.Ticks) return false;
            int year = new DateTime(ticks).Year;
            return year >= 1990 && year <= 2200;
        }

        /// <summary>Champ texte de 40 octets, coupé au premier octet nul (SER Player laisse des octets quelconques après).</summary>
        private static string Text(byte[] h, int offset) {
            int len = 0;
            while (len < 40 && h[offset + len] != 0) len++;
            var sb = new StringBuilder(len);
            for (int i = 0; i < len; i++) {
                byte b = h[offset + i];
                sb.Append(b >= 32 && b < 127 ? (char)b : ' ');
            }
            return sb.ToString().Trim();
        }

        // 1.7.1 : FireCapture range ses réglages dans les trois champs texte de l'en-tête : observateur « gamma=51 »,
        // instrument « ASI=ZWO ASI224MCtemp=16.5 », télescope « fps=80.00gain=387exp=7.75 » (clés collées les unes aux autres)
        private static readonly Regex FcKey = new Regex(@"(fps|gain|exp|gamma|temp|offset|bin|usb|brightness|wbr|wbb|wb_r|wb_b|sharp|shutter)=",
                                                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Champ « clé=valeur » collés : réglages trouvés, et ce qui précède la première clé connue.</summary>
        private static List<KeyValuePair<string, string>> Pairs(string field, out string lead) {
            var list = new List<KeyValuePair<string, string>>();
            var ms = FcKey.Matches(field);
            lead = ms.Count > 0 ? field.Substring(0, ms[0].Index).Trim() : field.Trim();
            for (int i = 0; i < ms.Count; i++) {
                int start = ms[i].Index + ms[i].Length;
                int end = i + 1 < ms.Count ? ms[i + 1].Index : field.Length;
                list.Add(new KeyValuePair<string, string>(ms[i].Groups[1].Value.ToLowerInvariant(), field.Substring(start, end - start).Trim()));
            }
            return list;
        }

        private void ReadFireCapture() {
            var all = new List<KeyValuePair<string, string>>();
            all.AddRange(Pairs(Observer, out string obsLead));
            all.AddRange(Pairs(Camera, out string camLead));
            all.AddRange(Pairs(Telescope, out string telLead));
            // FireCapture : au moins deux réglages, et rien d'autre dans l'observateur et le télescope
            if (all.Count < 2 || obsLead.Length > 0 || telLead.Length > 0) return;
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            var inv = CultureInfo.InvariantCulture;
            string Num(string v, string format) =>
                double.TryParse(v, NumberStyles.Float, inv, out double d) ? d.ToString(format, fr) : v;
            var parts = new List<string>();
            foreach (var key in new[] { "gain", "exp", "fps", "gamma", "temp" }) {
                foreach (var kv in all) {
                    if (kv.Key != key) continue;
                    switch (key) {
                        case "gain": parts.Add("gain " + Num(kv.Value, "0.##")); break;
                        case "exp": parts.Add("pose " + Num(kv.Value, "0.###") + " ms"); break;
                        case "fps": parts.Add(Num(kv.Value, "0.##") + " i/s demandées"); break;
                        case "gamma": parts.Add("gamma " + Num(kv.Value, "0.##")); break;
                        case "temp": parts.Add("capteur " + Num(kv.Value, "0.#") + " °C"); break;
                    }
                }
            }
            foreach (var kv in all)
                if (Array.IndexOf(new[] { "gain", "exp", "fps", "gamma", "temp" }, kv.Key) < 0) parts.Add(kv.Key + " " + kv.Value);
            CaptureSettings = string.Join(" · ", parts);
            // « ASI=ZWO ASI224MC » : marque de la caméra pour FireCapture, puis son nom
            var m = Regex.Match(camLead, @"^[A-Za-z0-9_]+=(.+)$");
            Camera = m.Success ? m.Groups[1].Value.Trim() : camLead;
            Observer = "";
            Telescope = "";
        }

        private bool GuessBigEndian() {
            int n = (int)Math.Min(frameBytes, 4L * 1024 * 1024);
            var b = new byte[n];
            ReadAt(HeaderSize, b, n);
            int step = 2 * Planes;
            double le = 0, be = 0;
            int prevLe = -1, prevBe = -1;
            for (int i = 0; i + 1 < n; i += step) {
                int vLe = b[i] | (b[i + 1] << 8);
                int vBe = (b[i] << 8) | b[i + 1];
                if (prevLe >= 0) { le += Math.Abs(vLe - prevLe); be += Math.Abs(vBe - prevBe); }
                prevLe = vLe;
                prevBe = vBe;
            }
            return be < le * 0.5;
        }

        public override FrameReader CreateReader() => new Reader(this);

        private sealed class Reader : FrameReader {
            private readonly SerSource ser;
            private readonly byte[] buffer;

            public Reader(SerSource source) : base(source) {
                ser = source;
                buffer = new byte[source.frameBytes];
            }

            public override float[] Read(int index) {
                if (index < 0 || index >= ser.FrameCount) throw new ArgumentOutOfRangeException(nameof(index));
                ser.ReadAt(HeaderSize + ser.frameBytes * index, buffer, buffer.Length);
                Convert(buffer, 0, Samples, 0, ser.Width * ser.Height, ser.Planes, ser.BytesPerSample, ser.bigEndian, ser.bgr);
                return Samples;
            }
        }
    }
}
