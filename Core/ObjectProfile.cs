using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pianeta.Core {

    /// <summary>
    /// Profil d'un objet (jalon 9) : réglages d'acquisition retenus pour Jupiter, Saturne, Mars, la Lune… Choisir l'objet applique
    /// son profil ; le quitter (ou lancer un enregistrement) y range les réglages du moment. Valeur absente (NaN, null) : réglage
    /// laissé tel quel (gain inconnu d'un profil par défaut, Barlow…).
    /// </summary>
    internal sealed class ObjectProfile {
        public string Roi;                 // libellé de la zone (« 640 × 480 », « Plein capteur »)
        public int Binning = 1;
        public bool Raw16;
        public double ExposureMs = double.NaN;
        public double Gain = double.NaN;
        public string AutoMode;            // « Planète » ou « Lune »
        public double AutoTarget = double.NaN;
        public string LimitMode;           // « Secondes », « Images », « Illimitée »
        public double LimitValue = double.NaN;
        public string FileFormat;          // « SER » ou « AVI »
        public string FilterName;
        public bool? IrMode;
        public double Barlow = double.NaN;
        public bool Track;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Serialize() {
            var p = new List<string> {
                "roi=" + Esc(Roi), "bin=" + Binning.ToString(Inv), "raw16=" + (Raw16 ? "1" : "0"),
                "exp=" + D(ExposureMs), "gain=" + D(Gain), "auto=" + Esc(AutoMode), "target=" + D(AutoTarget),
                "limit=" + Esc(LimitMode), "limitv=" + D(LimitValue), "file=" + Esc(FileFormat), "filter=" + Esc(FilterName),
                "ir=" + (IrMode.HasValue ? (IrMode.Value ? "1" : "0") : ""), "barlow=" + D(Barlow), "track=" + (Track ? "1" : "0")
            };
            return string.Join(";", p);
        }

        public static ObjectProfile Parse(string text) {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var d = new Dictionary<string, string>();
            foreach (var part in text.Split(';')) {
                int i = part.IndexOf('=');
                if (i > 0) d[part.Substring(0, i)] = Unesc(part.Substring(i + 1));
            }
            if (d.Count == 0) return null;
            var p = new ObjectProfile();
            p.Roi = S(d, "roi");
            p.Binning = (int)Math.Max(1, P(d, "bin", 1));
            p.Raw16 = S(d, "raw16") == "1";
            p.ExposureMs = P(d, "exp", double.NaN);
            p.Gain = P(d, "gain", double.NaN);
            p.AutoMode = S(d, "auto");
            p.AutoTarget = P(d, "target", double.NaN);
            p.LimitMode = S(d, "limit");
            p.LimitValue = P(d, "limitv", double.NaN);
            p.FileFormat = S(d, "file");
            p.FilterName = d.TryGetValue("filter", out var fv) ? fv : null;   // vide : pas de filtre (appliqué)
            string ir = S(d, "ir");
            p.IrMode = ir == "1" ? true : ir == "0" ? (bool?)false : null;
            p.Barlow = P(d, "barlow", double.NaN);
            p.Track = S(d, "track") == "1";
            return p;
        }

        private static string D(double v) => double.IsNaN(v) ? "" : v.ToString("R", Inv);
        private static string Esc(string s) => (s ?? "").Replace("%", "%25").Replace(";", "%3B").Replace("=", "%3D");
        private static string Unesc(string s) => (s ?? "").Replace("%3D", "=").Replace("%3B", ";").Replace("%25", "%");
        private static string S(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) && v.Length > 0 ? v : null;
        private static double P(Dictionary<string, string> d, string k, double fallback) =>
            d.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, Inv, out double x) ? x : fallback;

        /// <summary>
        /// Profils de départ pour un C8 et une caméra à petits pixels : zone, pose de départ, durée conseillée (rotation de la
        /// planète : au-delà, les détails se brouillent à 2 m de focale ; WinJUPOS permet d'aller plus loin), suivi.
        /// Gain et Barlow non imposés.
        /// </summary>
        public static ObjectProfile Default(string key) {
            var p = new ObjectProfile { AutoMode = "Planète", LimitMode = "Secondes", FileFormat = "SER", Track = true, Binning = 1 };
            switch (key) {
                case "lune":
                    p.Roi = "Plein capteur"; p.Raw16 = true; p.ExposureMs = 3; p.AutoMode = "Lune"; p.LimitValue = 30; p.Track = false; break;
                case "soleil":
                    p.Roi = "Plein capteur"; p.Raw16 = true; p.ExposureMs = 1; p.AutoMode = "Lune"; p.LimitValue = 30; p.Track = false; break;
                case "mercure":
                    p.Roi = "320 × 240"; p.ExposureMs = 2; p.LimitValue = 60; break;
                case "venus":
                    p.Roi = "640 × 480"; p.ExposureMs = 1; p.LimitValue = 60; break;
                case "mars":
                    p.Roi = "320 × 240"; p.ExposureMs = 4; p.LimitValue = 120; break;
                case "jupiter":
                    p.Roi = "640 × 480"; p.ExposureMs = 8; p.LimitValue = 90; break;
                case "saturne":
                    p.Roi = "640 × 480"; p.ExposureMs = 15; p.LimitValue = 150; break;
                case "uranus":
                case "neptune":
                    p.Roi = "320 × 240"; p.ExposureMs = 30; p.LimitValue = 300; break;
                case "etoile":
                    p.Roi = "640 × 480"; p.ExposureMs = 10; p.LimitValue = 30; p.Track = false; break;
                default:
                    return null;
            }
            return p;
        }

        /// <summary>Résumé lisible du profil.</summary>
        public string Describe() {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(Roi)) parts.Add("zone " + Roi + (Binning > 1 ? " (bin " + Binning + ")" : ""));
            parts.Add(Raw16 ? "16 bits" : "8 bits");
            if (!double.IsNaN(ExposureMs)) parts.Add("pose " + ExposureMs.ToString("0.###", fr) + " ms");
            if (!double.IsNaN(Gain)) parts.Add("gain " + Gain.ToString("0", fr));
            if (!string.IsNullOrEmpty(AutoMode)) parts.Add("Auto " + AutoMode);
            if (LimitMode == "Secondes" && !double.IsNaN(LimitValue)) parts.Add(LimitValue.ToString("0.#", fr) + " s");
            else if (LimitMode == "Images" && !double.IsNaN(LimitValue)) parts.Add(LimitValue.ToString("0", fr) + " images");
            else if (LimitMode == "Illimitée") parts.Add("durée illimitée");
            if (!string.IsNullOrEmpty(FileFormat)) parts.Add(FileFormat);
            if (!string.IsNullOrEmpty(FilterName)) parts.Add("filtre " + FilterName);
            if (IrMode == true) parts.Add("mode IR");
            if (!double.IsNaN(Barlow)) parts.Add(Barlow > 1.001 ? "Barlow ×" + Barlow.ToString("0.##", fr) : "sans Barlow");
            parts.Add(Track ? "suivi" : "sans suivi");
            return string.Join(", ", parts);
        }
    }
}
