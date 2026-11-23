using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pianeta.Core.Svb {

    /// <summary>
    /// Caméra SVBony déjà ouverte par NINA, retrouvée dans le SDK : même nom que dans l'onglet Caméra (« SVBONY SV605CC »),
    /// et ouverte (le SDK répond à la lecture de sa zone ; une caméra fermée répond « caméra fermée »).
    /// </summary>
    internal sealed class SvbCamera {

        public int Id;
        public SvbCameraInfo Info;
        public SvbCameraProperty Property;
        public string Name = "";
        public string SdkVersion = "";
        public Dictionary<SvbControl, SvbControlCaps> Caps = new Dictionary<SvbControl, SvbControlCaps>();

        public bool Has(SvbControl c) => Caps.ContainsKey(c);

        public string ControlsSummary => string.Join(", ", Caps.Values.OrderBy(c => c.ControlType)
            .Select(c => $"{c.Name} {c.MinValue}–{c.MaxValue}{(c.IsWritable == 1 ? "" : " (lecture)")}"));

        public bool IsUsb3 => (Info.PortType ?? "").IndexOf("3", StringComparison.Ordinal) >= 0;

        public bool SupportsBin(int bin) => bin == 1 || (Property.SupportedBins != null && Property.SupportedBins.Contains(bin));

        public bool SupportsFormat(SvbImgType t) => Property.SupportedVideoFormat != null && Property.SupportedVideoFormat.Contains((int)t);

        public BayerPattern Pattern {
            get {
                if (Property.IsColorCam != 1) return BayerPattern.None;
                switch ((SvbBayer)Property.BayerPattern) {
                    case SvbBayer.BG: return BayerPattern.BGGR;
                    case SvbBayer.GR: return BayerPattern.GRBG;
                    case SvbBayer.GB: return BayerPattern.GBRG;
                    default: return BayerPattern.RGGB;
                }
            }
        }

        public int? Read(SvbControl c) {
            try { return Has(c) && SvbSdk.SVBGetControlValue(Id, c, out int v, out _) == SvbError.Success ? v : (int?)null; } catch (Exception) { return null; }
        }

        public static SvbCamera TryFind(string ninaName, out string reason) {
            reason = null;
            if (NativeLibraries.FindLoadedModule(SvbSdk.DllFile) == null) {
                reason = "pilote SVBony non chargé par NINA";
                return null;
            }
            try {
                int count = SvbSdk.SVBGetNumOfConnectedCameras();
                var open = new List<SvbCamera>();
                for (int i = 0; i < count; i++) {
                    if (SvbSdk.SVBGetCameraInfo(out var info, i) != SvbError.Success) continue;
                    // une caméra non ouverte répond « caméra fermée » : on ne retient que celle(s) ouverte(s) par NINA
                    if (SvbSdk.SVBGetROIFormat(info.CameraID, out _, out _, out _, out _, out _) != SvbError.Success) continue;
                    if (SvbSdk.SVBGetCameraProperty(info.CameraID, out var prop) != SvbError.Success) continue;
                    open.Add(new SvbCamera { Id = info.CameraID, Info = info, Property = prop, Name = info.Name });
                }
                var match = open.FirstOrDefault(c => SameName(c.Name, ninaName)) ?? (open.Count == 1 ? open[0] : null);
                if (match == null) {
                    reason = open.Count == 0 ? "aucune caméra SVBony ouverte par NINA" : $"caméra « {ninaName} » introuvable parmi les caméras SVBony ouvertes";
                    return null;
                }
                match.ReadCaps();
                match.SdkVersion = SvbSdk.Version();
                Logger.Info($"Pianeta : voie rapide SVBony, caméra {match.Name} (n° {match.Id}, {match.Info.PortType}), {match.Property.MaxWidth} × {match.Property.MaxHeight}, {match.Property.MaxBitDepth} bits, SDK {match.SdkVersion}");
                Logger.Info($"Pianeta : réglages du SDK SVBony pour {match.Name} : {match.ControlsSummary}");
                return match;
            } catch (DllNotFoundException) {
                reason = "DLL SVBony introuvable";
            } catch (EntryPointNotFoundException ex) {
                reason = $"version du SDK SVBony inattendue ({ex.Message})";
            } catch (Exception ex) {
                reason = ex.Message;
            }
            Logger.Warning($"Pianeta : voie rapide SVBony indisponible : {reason}");
            return null;
        }

        private void ReadCaps() {
            Caps.Clear();
            if (SvbSdk.SVBGetNumOfControls(Id, out int n) != SvbError.Success) return;
            for (int i = 0; i < n; i++) {
                if (SvbSdk.SVBGetControlCaps(Id, i, out var caps) == SvbError.Success) Caps[(SvbControl)caps.ControlType] = caps;
            }
        }

        private static bool SameName(string a, string b) {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            a = a.Trim(); b = b.Trim();
            return a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
                   a.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0 || b.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
