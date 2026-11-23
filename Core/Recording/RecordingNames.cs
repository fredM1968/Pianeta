using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Pianeta.Core.Recording {

    /// <summary>Noms des fichiers enregistrés.</summary>
    internal static class RecordingNames {

        /// <summary>« Jupiter_2026-11-19_203612UT_IR685 » (heure de début, en temps universel).</summary>
        public static string Standard(string obj, string filter, DateTime startUtc) =>
            Join("_", Clean(obj), startUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                 startUtc.ToString("HHmmss", CultureInfo.InvariantCulture) + "UT", Clean(filter));

        /// <summary>
        /// Convention WinJUPOS : « 2026-11-19-2036_4-FM-IR685-Jupiter », heure du milieu de la vidéo en temps universel,
        /// le chiffre après « _ » étant le dixième de minute (arrondi au plus proche : écart de 3 s au plus).
        /// </summary>
        public static string WinJupos(DateTime midUtc, string observer, string filter, string obj) {
            long step = TimeSpan.TicksPerSecond * 6;
            var t = new DateTime((midUtc.Ticks + step / 2) / step * step, DateTimeKind.Utc);
            string time = t.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture) + "_" + (t.Second / 6).ToString(CultureInfo.InvariantCulture);
            return Join("-", time, Clean(observer), Clean(filter), Clean(obj));
        }

        /// <summary>Chemin libre dans le dossier : ajoute « _2 », « _3 »… si le nom existe déjà.</summary>
        public static string Unique(string folder, string baseName, string extension) {
            string path = Path.Combine(folder, baseName + extension);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{baseName}_{i}{extension}");
            return path;
        }

        private static string Clean(string s) {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var invalid = Path.GetInvalidFileNameChars();
            var chars = s.Trim().Select(c => invalid.Contains(c) || c == '_' ? '-' : (char.IsWhiteSpace(c) ? '-' : c)).ToArray();
            return new string(chars);
        }

        private static string Join(string sep, params string[] parts) => string.Join(sep, parts.Where(p => !string.IsNullOrEmpty(p)));
    }
}
