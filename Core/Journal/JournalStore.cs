using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pianeta.Core.Journal {

    /// <summary>
    /// Journal de Pianeta (jalon 10a) : %LOCALAPPDATA%\NINA\Pianeta\Journal\journal.jsonl, une entrée JSON par ligne, ajoutée à la
    /// fin du fichier (rien n'est perdu si NINA s'arrête) ; images empilées dans images\nuit\. Le fichier se lit dans un éditeur de
    /// texte et se recharge à chaque ouverture de la fenêtre. Une ligne illisible est ignorée (et laissée dans le fichier).
    /// </summary>
    internal sealed class JournalStore {

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,     // accents lisibles dans le fichier
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        private readonly object gate = new object();
        private readonly List<JournalEntry> entries = new List<JournalEntry>();
        private int unreadable;

        public string Folder { get; }
        public string FilePath => Path.Combine(Folder, "journal.jsonl");

        public event Action Changed;

        public JournalStore(string folder = null) {
            Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Pianeta", "Journal");
            Load();
        }

        /// <summary>Lignes du fichier qui n'ont pas pu être lues au chargement.</summary>
        public int Unreadable => unreadable;

        public List<JournalEntry> Snapshot() { lock (gate) return entries.ToList(); }

        private void Load() {
            lock (gate) {
                entries.Clear();
                unreadable = 0;
                try {
                    if (!File.Exists(FilePath)) return;
                    foreach (var line in File.ReadLines(FilePath, Encoding.UTF8)) {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try {
                            var e = JsonSerializer.Deserialize<JournalEntry>(line, Json);
                            if (e != null && !string.IsNullOrEmpty(e.Kind)) entries.Add(e);
                            else unreadable++;
                        } catch (Exception) { unreadable++; }
                    }
                    entries.Sort((a, b) => a.Utc.CompareTo(b.Utc));
                } catch (Exception ex) {
                    Logger.Warning($"Pianeta : journal illisible ({ex.Message})");
                }
            }
        }

        /// <summary>Complète l'entrée (identifiant, heures, nuit, version), l'ajoute au fichier et à la liste.</summary>
        public void Add(JournalEntry e) {
            if (e == null) return;
            if (e.Utc == default) e.Utc = DateTime.UtcNow;
            if (e.Local == default) e.Local = e.Utc.ToLocalTime();
            if (string.IsNullOrEmpty(e.Night)) e.Night = JournalEntry.NightOf(e.Local);
            if (string.IsNullOrEmpty(e.Id)) e.Id = e.Utc.ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture) + "-" + e.Kind;
            e.Version = PianetaVersion.Number;
            lock (gate) {
                try {
                    Directory.CreateDirectory(Folder);
                    File.AppendAllText(FilePath, JsonSerializer.Serialize(e, Json) + "\n", new UTF8Encoding(false));
                } catch (Exception ex) {
                    Logger.Warning($"Pianeta : entrée du journal non écrite ({ex.Message})");
                }
                entries.Add(e);
            }
            Changed?.Invoke();
        }

        /// <summary>Image d'une entrée (PNG) : écrite sous images\nuit\, chemin relatif au dossier du journal (null si échec).</summary>
        public string SaveImage(JournalEntry e, byte[] png) {
            if (png == null || png.Length == 0) return null;
            try {
                var local = e.Local == default ? DateTime.Now : e.Local;
                string night = string.IsNullOrEmpty(e.Night) ? JournalEntry.NightOf(local) : e.Night;
                string rel = Path.Combine("images", night, local.ToString("HHmmss_fff", CultureInfo.InvariantCulture) + "_" + e.Kind + ".png");
                string full = Path.Combine(Folder, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllBytes(full, png);
                return rel;
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : image du journal non écrite ({ex.Message})");
                return null;
            }
        }

        public string ImagePath(JournalEntry e) => string.IsNullOrEmpty(e?.Image) ? null : Path.Combine(Folder, e.Image);

        /// <summary>Retire des entrées (et leurs images), puis réécrit le fichier (copie de secours journal.jsonl.bak).</summary>
        public int Remove(Func<JournalEntry, bool> which) {
            int n;
            lock (gate) {
                var gone = entries.Where(which).ToList();
                n = gone.Count;
                if (n == 0) return 0;
                foreach (var e in gone) entries.Remove(e);
                try {
                    Directory.CreateDirectory(Folder);
                    if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true);
                    var sb = new StringBuilder();
                    foreach (var e in entries) sb.Append(JsonSerializer.Serialize(e, Json)).Append('\n');
                    // les lignes illisibles sont perdues ici : elles restent dans la copie de secours
                    File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
                    unreadable = 0;
                } catch (Exception ex) {
                    Logger.Warning($"Pianeta : journal non réécrit ({ex.Message})");
                }
                foreach (var e in gone) {
                    try { string p = ImagePath(e); if (p != null && File.Exists(p)) File.Delete(p); } catch (Exception) { }
                }
            }
            Changed?.Invoke();
            return n;
        }

        /// <summary>Dernière mesure de collimation sûre (hors simulateur sauf demande) : base du contrôle de dérive (jalon 10b).</summary>
        public JournalEntry LastMeasure(bool includeSim = false) {
            lock (gate) return entries.LastOrDefault(e => e.IsMeasure && e.Reliable && (includeSim || !e.Sim));
        }

        /// <summary>Export pour un tableur : point-virgule et virgule décimale (Excel en français), UTF-8 avec BOM.</summary>
        public static string ToCsv(IEnumerable<JournalEntry> list) {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            string N(double? v, string f) => v.HasValue && !double.IsNaN(v.Value) ? v.Value.ToString(f, fr) : "";
            string I(long? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "";
            string Q(string s) => string.IsNullOrEmpty(s) ? "" : "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(";", new[] {
                "Date", "Heure", "Nuit", "Genre", "Origine", "Simulateur", "Résumé",
                "Coma W131 (λ)", "± (λ)", "Direction (h)", "Défocalisation W020 (λ)", "± W020 (λ)", "Décentrement (%)", "Strehl", "Images", "Images vues",
                "Seuil (λ)", "Itérations", "Coma au départ (λ)", "Issue",
                "Fichier", "Objet", "Filtre", "Format", "Largeur", "Hauteur", "Bits", "Pose (ms)", "Gain", "i/s", "Durée (s)", "Images enregistrées", "Perdues", "Octets",
                "Télescope", "Caméra", "Barlow", "Position du moteur", "Température du moteur (°C)", "Hauteur (°)", "Étoile", "Profil NINA", "Version" }));
            foreach (var e in list) {
                sb.AppendLine(string.Join(";", new[] {
                    e.Local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), e.Local.ToString("HH:mm:ss", CultureInfo.InvariantCulture), e.Night,
                    JournalKind.Label(e.Kind), Q(e.Context), e.Sim ? "oui" : "", Q(e.Text),
                    N(e.W131, "0.0000"), N(e.Sigma, "0.0000"), N(e.Clock, "0.0"), N(e.W020, "0.000"), N(e.SigmaW020, "0.000"),
                    N(e.Decenter * 100, "0.00"), N(e.Strehl, "0.000"), I(e.Frames), I(e.FramesTotal),
                    N(e.Threshold, "0.000"), I(e.Iterations), N(e.StartW131, "0.0000"), Q(e.Outcome),
                    Q(e.File), Q(e.Object), Q(e.Filter), e.Format ?? "", I(e.Width), I(e.Height), I(e.Bits), N(e.ExposureMs, "0.###"), N(e.Gain, "0"),
                    N(e.Fps, "0.0"), N(e.Seconds, "0.0"), I(e.FrameCount), I(e.Dropped), I(e.Bytes),
                    Q(e.Telescope), Q(e.Camera), N(e.Barlow, "0.##"), I(e.FocuserPos), N(e.FocuserTempC, "0.0"), N(e.AltitudeDeg, "0"), Q(e.Star), Q(e.Profile), e.Version ?? "" }));
            }
            return sb.ToString();
        }
    }
}
