using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Pianeta.Core.Zwo {

    /// <summary>
    /// Caméra ZWO déjà ouverte par NINA, retrouvée dans le SDK : même nom que dans l'onglet Caméra,
    /// et ouverte (le SDK répond à la lecture de sa zone ; une caméra fermée répond « caméra fermée »).
    /// </summary>
    internal sealed class ZwoCamera {

        public int Id;
        public AsiCameraInfo Info;
        public string Name = "";
        public Dictionary<AsiControl, AsiControlCaps> Caps = new Dictionary<AsiControl, AsiControlCaps>();

        public bool Has(AsiControl c) => Caps.ContainsKey(c);

        /// <summary>Réglages proposés par le SDK pour cette caméra : « Gain 0–600, Exposure 32–2000000000… ».</summary>
        public string ControlsSummary => string.Join(", ", Caps.Values.OrderBy(c => c.ControlType)
            .Select(c => $"{c.Name} {c.MinValue}–{c.MaxValue}{(c.IsWritable == 1 ? "" : " (lecture)")}"));

        public bool IsUsb3 => Info.IsUSB3Camera == 1 && Info.IsUSB3Host == 1;

        public bool SupportsBin(int bin) => bin == 1 || (Info.SupportedBins != null && Info.SupportedBins.Contains(bin));

        public BayerPattern Pattern {
            get {
                if (Info.IsColorCam != 1) return BayerPattern.None;
                switch ((AsiBayer)Info.BayerPattern) {
                    case AsiBayer.BG: return BayerPattern.BGGR;
                    case AsiBayer.GR: return BayerPattern.GRBG;
                    case AsiBayer.GB: return BayerPattern.GBRG;
                    default: return BayerPattern.RGGB;
                }
            }
        }

        /// <summary>Valeur actuelle d'un réglage, ou null.</summary>
        public int? Read(AsiControl c) {
            try { return Has(c) && AsiSdk.ASIGetControlValue(Id, c, out int v, out _) == AsiError.Success ? v : (int?)null; } catch (Exception) { return null; }
        }

        public static ZwoCamera TryFind(string ninaName, out string reason) {
            reason = null;
            if (NativeLibraries.FindLoadedModule(AsiSdk.DllFile) == null) {
                reason = "pilote ZWO non chargé par NINA (caméra d'une autre marque ?)";
                return null;
            }
            try {
                int count = AsiSdk.ASIGetNumOfConnectedCameras();
                var open = new List<ZwoCamera>();
                for (int i = 0; i < count; i++) {
                    if (AsiSdk.ASIGetCameraProperty(out var info, i) != AsiError.Success) continue;
                    // une caméra non ouverte répond « caméra fermée » : on ne retient que celle(s) ouverte(s) par NINA
                    if (AsiSdk.ASIGetROIFormat(info.CameraID, out _, out _, out _, out _) != AsiError.Success) continue;
                    open.Add(new ZwoCamera { Id = info.CameraID, Info = info, Name = info.Name });
                }
                var match = open.FirstOrDefault(c => SameName(c.Name, ninaName)) ?? (open.Count == 1 ? open[0] : null);
                if (match == null) {
                    reason = open.Count == 0 ? "aucune caméra ZWO ouverte par NINA" : $"caméra « {ninaName} » introuvable parmi les caméras ZWO ouvertes";
                    return null;
                }
                match.ReadCaps();
                Logger.Info($"Pianeta : voie rapide ZWO, caméra {match.Name} (n° {match.Id}), {match.Info.MaxWidth} × {match.Info.MaxHeight}, USB3 caméra {match.Info.IsUSB3Camera} / port {match.Info.IsUSB3Host}");
                Logger.Info($"Pianeta : réglages du SDK ZWO pour {match.Name} : {match.ControlsSummary}");
                return match;
            } catch (DllNotFoundException) {
                reason = "DLL ZWO introuvable";
            } catch (EntryPointNotFoundException ex) {
                reason = $"version du SDK ZWO inattendue ({ex.Message})";
            } catch (Exception ex) {
                reason = ex.Message;
            }
            Logger.Warning($"Pianeta : voie rapide ZWO indisponible : {reason}");
            return null;
        }

        private void ReadCaps() {
            Caps.Clear();
            if (AsiSdk.ASIGetNumOfControls(Id, out int n) != AsiError.Success) return;
            for (int i = 0; i < n; i++) {
                if (AsiSdk.ASIGetControlCaps(Id, i, out var caps) == AsiError.Success) Caps[(AsiControl)caps.ControlType] = caps;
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
