using NINA.Core.Utility;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace Pianeta.Core {

    /// <summary>
    /// Accès à la caméra connectée dans l'onglet Caméra de NINA. L'API publique du médiateur ne donne pas l'objet caméra :
    /// on le retrouve par réflexion, comme dans le mode caméra unique d'Internal Guider.
    /// </summary>
    internal static class NinaCamera {

        /// <summary>Caméra connectée dans NINA, ou null.</summary>
        public static ICamera Find(ICameraMediator mediator) {
            if (mediator == null) { Logger.Warning("Pianeta : médiateur Caméra indisponible"); return null; }
            // 0.10.2 : caméra non connectée dans NINA → rien à chercher. Avant, la recherche de secours lisait par réflexion toutes
            // les propriétés des objets de NINA : celles d'une caméra ZWO choisie mais fermée appelaient le SDK
            // (ASI_ERROR_CAMERA_CLOSED, arrêt du débogueur) et d'autres levaient des ObjectDisposedException en série.
            if (!Describe(mediator).Connected) return null;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var seen = new List<string>();
            try {
                foreach (var m in mediator.GetType().GetMethods(all)) {
                    if (m.GetParameters().Length == 0 && typeof(ICamera).IsAssignableFrom(m.ReturnType)) {
                        if (m.Invoke(mediator, null) is ICamera c) { Logger.Info($"Pianeta : caméra trouvée par {m.Name}()"); return c; }
                    }
                }
                var found = Search(mediator, 0, "médiateur", seen);
                if (found != null) return found;
            } catch (Exception ex) {
                Logger.Error(ex);
            }
            Logger.Warning("Pianeta : caméra de NINA introuvable. Membres examinés : " + string.Join(", ", seen));
            return null;
        }

        private static ICamera Search(object obj, int depth, string path, List<string> seen) {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var t = obj.GetType(); t != null && t != typeof(object); t = t.BaseType) {
                foreach (var f in t.GetFields(all)) {
                    object v = null;
                    try { v = f.GetValue(obj); } catch (Exception) { }
                    seen.Add($"{path}.{f.Name}:{f.FieldType.Name}");
                    if (v is ICamera c) { Logger.Info($"Pianeta : caméra trouvée dans {path}.{f.Name}"); return c; }
                    if (v != null && depth < 2 && IsNinaObject(v)) { var r = Search(v, depth + 1, path + "." + f.Name, seen); if (r != null) return r; }
                }
                foreach (var p in t.GetProperties(all)) {
                    if (p.GetIndexParameters().Length > 0 || !p.CanRead) continue;
                    object v = null;
                    try { v = p.GetValue(obj); } catch (Exception) { }
                    seen.Add($"{path}.{p.Name}:{p.PropertyType.Name}");
                    if (v is ICamera c) { Logger.Info($"Pianeta : caméra trouvée dans {path}.{p.Name}"); return c; }
                    if (v != null && depth < 1 && IsNinaObject(v)) { var r = Search(v, depth + 1, path + "." + p.Name, seen); if (r != null) return r; }
                }
            }
            return null;
        }

        private static bool IsNinaObject(object v) {
            string ns = v.GetType().Namespace ?? "";
            return ns.StartsWith("NINA") && !(v is System.Collections.IEnumerable);
        }

        /// <summary>Vrai si NINA lui-même est en train de poser (séquence, mise au point, astrométrie…).</summary>
        public static bool NinaIsExposing(ICameraMediator mediator) {
            try { return Reflect.Bool(Reflect.Get(mediator?.GetInfo(), "IsExposing")); } catch (Exception) { return false; }
        }

        /// <summary>Nom et état de la caméra de l'onglet Caméra, pour le panneau.</summary>
        public static (bool Connected, string Name) Describe(ICameraMediator mediator) {
            try {
                var info = mediator?.GetInfo();
                bool connected = Reflect.Bool(Reflect.Get(info, "Connected"));
                string name = Reflect.Get(info, "Name") as string;
                return (connected, string.IsNullOrWhiteSpace(name) ? "caméra" : name);
            } catch (Exception) {
                return (false, "caméra");
            }
        }

        /// <summary>Matrice de Bayer annoncée par la caméra (None pour une caméra monochrome).</summary>
        public static BayerPattern SensorPattern(ICamera camera) {
            string s = Reflect.Get(camera, "SensorType")?.ToString() ?? "";
            switch (s.ToUpperInvariant()) {
                case "RGGB": return BayerPattern.RGGB;
                case "BGGR": return BayerPattern.BGGR;
                case "GRBG": return BayerPattern.GRBG;
                case "GBRG": return BayerPattern.GBRG;
                case "COLOR": return BayerPattern.RGGB;   // caméra couleur sans motif précis : RGGB, le plus courant
                default: return BayerPattern.None;
            }
        }
    }
}
