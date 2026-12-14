using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pianeta.Core.Poa {

    /// <summary>
    /// 1.13.0 : caméra Player One déjà ouverte par NINA (pilote Player One de NINA), retrouvée dans le SDK : même nom que dans
    /// l'onglet Caméra, et ouverte (POAGetCameraState répond « ouverte » ou « en pose » ; une caméra libre répond « fermée »).
    /// </summary>
    internal sealed class PoaCamera {

        public int Id;
        public PoaCameraProperties Props;
        public string Name = "";
        public string SdkVersion = "";
        public string DllFile = "";
        public Dictionary<PoaConfig, PoaConfigAttributes> Caps = new Dictionary<PoaConfig, PoaConfigAttributes>();

        public bool Has(PoaConfig c) => Caps.ContainsKey(c);

        public bool CanWrite(PoaConfig c) => Caps.TryGetValue(c, out var a) && a.IsWritable == PoaBool.True;

        /// <summary>Réglages proposés par le SDK pour cette caméra : « Exposure 10–2000000000, Gain 0–500… ».</summary>
        public string ControlsSummary => string.Join(", ", Caps.Values.OrderBy(c => (int)c.ConfigId).Select(Describe));

        public bool IsUsb3 => Props.IsUsb3Speed == PoaBool.True;

        public bool SupportsBin(int bin) => bin == 1 || (Props.Bins != null && Props.Bins.Contains(bin));

        public bool SupportsFormat(PoaImgFormat f) => Props.ImgFormats != null && Props.ImgFormats.Contains((int)f);

        public BayerPattern Pattern {
            get {
                if (Props.IsColorCamera != PoaBool.True) return BayerPattern.None;
                switch (Props.BayerPattern) {
                    case PoaBayer.BG: return BayerPattern.BGGR;
                    case PoaBayer.GR: return BayerPattern.GRBG;
                    case PoaBayer.GB: return BayerPattern.GBRG;
                    default: return BayerPattern.RGGB;
                }
            }
        }

        /// <summary>Valeur entière actuelle d'un réglage, ou null.</summary>
        public int? ReadInt(PoaConfig c) {
            try {
                if (!Has(c) || Caps[c].ValueType != PoaValueType.Int) return null;
                return PoaSdk.POAGetConfig(Id, c, out var v, out _) == PoaError.Ok ? v.IntValue : (int?)null;
            } catch (Exception) { return null; }
        }

        public static PoaCamera TryFind(string ninaName, out string reason) {
            reason = null;
            string dll = PoaSdk.LoadedDll();
            if (dll == null) {
                reason = "pilote Player One non chargé par NINA";
                return null;
            }
            try {
                int count = PoaSdk.POAGetCameraCount();
                var open = new List<PoaCamera>();
                for (int i = 0; i < count; i++) {
                    if (PoaSdk.POAGetCameraProperties(i, out var props) != PoaError.Ok) continue;
                    // une caméra que NINA n'a pas ouverte répond « fermée » : on ne retient que celle(s) ouverte(s) par NINA
                    if (PoaSdk.POAGetCameraState(props.CameraID, out var state) != PoaError.Ok || state == PoaCameraState.Closed) continue;
                    open.Add(new PoaCamera { Id = props.CameraID, Props = props, Name = props.Name, DllFile = dll });
                }
                var match = open.FirstOrDefault(c => SameName(c.Name, ninaName)) ?? (open.Count == 1 ? open[0] : null);
                if (match == null) {
                    reason = open.Count == 0 ? "aucune caméra Player One ouverte par NINA" : $"caméra « {ninaName} » introuvable parmi les caméras Player One ouvertes";
                    return null;
                }
                match.ReadCaps();
                match.SdkVersion = PoaSdk.Version();
                var p = match.Props;
                Logger.Info(string.Format(CultureInfo.InvariantCulture,
                    "Pianeta : voie rapide Player One, caméra {0} (n° {1}, capteur {2}, {3}), {4} × {5}, {6} bits, pixels {7:0.##} µm, {8}, binnings [{9}], formats [{10}], SDK {11} ({12})",
                    match.Name, match.Id, p.SensorName, p.IsUsb3Speed == PoaBool.True ? "USB 3" : "USB 2", p.MaxWidth, p.MaxHeight, p.BitDepth,
                    p.PixelSize, p.IsColorCamera == PoaBool.True ? "couleur " + p.BayerPattern : "monochrome",
                    string.Join(" ", (p.Bins ?? new int[0]).Where(b => b > 0)),
                    string.Join(" ", (p.ImgFormats ?? new int[0]).Where(f => f >= 0).Select(f => ((PoaImgFormat)f).ToString())),
                    match.SdkVersion, dll));
                Logger.Info($"Pianeta : réglages du SDK Player One pour {match.Name} : {match.ControlsSummary}");
                return match;
            } catch (DllNotFoundException) {
                reason = "DLL Player One introuvable";
            } catch (EntryPointNotFoundException ex) {
                reason = $"version du SDK Player One inattendue ({ex.Message})";
            } catch (Exception ex) {
                reason = ex.Message;
            }
            Logger.Warning($"Pianeta : voie rapide Player One indisponible : {reason}");
            return null;
        }

        private void ReadCaps() {
            Caps.Clear();
            if (PoaSdk.POAGetConfigsCount(Id, out int n) != PoaError.Ok) return;
            for (int i = 0; i < n; i++) {
                if (PoaSdk.POAGetConfigAttributes(Id, i, out var a) == PoaError.Ok) Caps[a.ConfigId] = a;
            }
        }

        private static string Describe(PoaConfigAttributes a) {
            string range;
            switch (a.ValueType) {
                case PoaValueType.Int: range = $"{a.MinValue.IntValue}–{a.MaxValue.IntValue}"; break;
                case PoaValueType.Float: range = string.Format(CultureInfo.InvariantCulture, "{0:0.##}–{1:0.##}", a.MinValue.FloatValue, a.MaxValue.FloatValue); break;
                default: range = "oui/non"; break;
            }
            string name = string.IsNullOrEmpty(a.Name) ? a.ConfigId.ToString() : a.Name;
            return $"{name} {range}{(a.IsWritable == PoaBool.True ? "" : " (lecture)")}";
        }

        private static bool SameName(string a, string b) {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            a = a.Trim(); b = b.Trim();
            return a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
                   a.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0 || b.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
