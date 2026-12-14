using NINA.Core.Utility;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pianeta.Core {

    /// <summary>
    /// Les SDK des fabricants (ZWO, puis SVBony, Player One en 1.13.0) sont déjà chargés par NINA quand la caméra est connectée.
    /// Pianeta réutilise exactement la même DLL, donc la même caméra ouverte : pas de seconde connexion.
    /// </summary>
    internal static class NativeLibraries {

        private static int registered;

        /// <summary>À appeler une fois, avant tout appel au SDK (fait au chargement du plugin).</summary>
        public static void Register() {
            if (Interlocked.Exchange(ref registered, 1) == 1) return;
            try {
                NativeLibrary.SetDllImportResolver(typeof(NativeLibraries).Assembly, Resolve);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : résolution des DLL des fabricants indisponible ({ex.Message})");
            }
        }

        // 0.9.5 : une DLL déjà trouvée est rendue sans nouvelle recherche ni nouvelle ligne au journal (la résolution a lieu
        // pour chaque fonction importée : une vingtaine de lignes par caméra auparavant)
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IntPtr> resolved =
            new System.Collections.Concurrent.ConcurrentDictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

        // 1.13.0 : autres noms de la même DLL selon la version du SDK (Player One : PlayerOneCamera_x64.dll dans les anciens SDK)
        private static readonly System.Collections.Generic.Dictionary<string, string[]> Aliases =
            new System.Collections.Generic.Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) {
                ["PlayerOneCamera.dll"] = new[] { "PlayerOneCamera_x64.dll" }
            };

        private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) {
            string file = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
            if (resolved.TryGetValue(file, out IntPtr known)) return known;
            string path = FindLoadedModule(file);
            if (path == null && Aliases.TryGetValue(file, out var others)) {
                foreach (var other in others) { path = FindLoadedModule(other); if (path != null) break; }
            }
            if (path != null && NativeLibrary.TryLoad(path, out IntPtr handle)) {
                if (resolved.TryAdd(file, handle)) Logger.Info($"Pianeta : {file} réutilisée depuis {path}");
                return handle;
            }
            return IntPtr.Zero;   // recherche habituelle
        }

        /// <summary>Chemin d'une DLL déjà chargée dans NINA, ou null.</summary>
        public static string FindLoadedModule(string file) {
            try {
                using var process = Process.GetCurrentProcess();
                foreach (ProcessModule m in process.Modules) {
                    if (string.Equals(m.ModuleName, file, StringComparison.OrdinalIgnoreCase)) return m.FileName;
                }
            } catch (Exception) { }
            return null;
        }
    }
}
