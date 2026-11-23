using System;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Pianeta.Core.Journal {

    /// <summary>Genres d'entrées du journal (valeurs écrites dans le fichier : ne plus les changer).</summary>
    internal static class JournalKind {
        public const string Donut = "donut";
        public const string Focus = "foyer";
        public const string Mask = "masque";
        public const string Guide = "collimation";
        public const string Assistant = "assistant";
        public const string FocusAction = "mise-au-point";
        public const string Video = "video";
        public const string Note = "note";
        /// <summary>0.10.5 (jalon 10c) : étoile de collimation pointée (par Pianeta ou Planitario).</summary>
        public const string Star = "etoile";

        public static bool IsMeasure(string k) => k == Donut || k == Focus || k == Mask;

        public static string Label(string k) {
            switch (k) {
                case Donut: return "Donut";
                case Focus: return "Au foyer";
                case Mask: return "Masque";
                case Guide: return "Collimation guidée";
                case Assistant: return "Assistant";
                case FocusAction: return "Mise au point";
                case Video: return "Vidéo";
                case Note: return "Note";
                case Star: return "Étoile";
                default: return k ?? "";
            }
        }
    }

    /// <summary>
    /// Une ligne du journal (jalon 10a) : mesure de collimation (donut, au foyer, masque), collimation guidée, assistant,
    /// mise au point, vidéo enregistrée ou note. Une entrée par ligne JSON dans journal.jsonl ; les champs vides ne sont pas écrits.
    /// Coma : coefficient de Seidel W131 (λ), vecteur dans le repère de l'image (y vers le bas), direction en heures (12 h en haut).
    /// </summary>
    internal sealed class JournalEntry {

        // --- commun ---
        public string Id { get; set; }
        public DateTime Utc { get; set; }
        public DateTime Local { get; set; }
        /// <summary>Nuit d'observation : date locale du soir (de midi à midi), « 2026-11-21 ».</summary>
        public string Night { get; set; }
        public string Kind { get; set; }
        /// <summary>Origine : « Mesure », « Collimation guidée au masque, itération 2 », « Assistant · Contrôle extra-focal »…</summary>
        public string Context { get; set; }
        public bool Sim { get; set; }
        /// <summary>Résumé d'une ligne (en français).</summary>
        public string Text { get; set; }
        public string Details { get; set; }
        public string Version { get; set; }

        // --- matériel et conditions ---
        public string Profile { get; set; }
        public string Telescope { get; set; }
        public string Camera { get; set; }
        public double? Barlow { get; set; }
        public int? FocuserPos { get; set; }
        public double? FocuserTempC { get; set; }
        public double? AltitudeDeg { get; set; }
        public string Star { get; set; }

        // --- mesure de collimation ---
        public double? W131 { get; set; }
        public double? Sigma { get; set; }
        public double? Clock { get; set; }
        public double? ComaX { get; set; }
        public double? ComaY { get; set; }
        public double? W020 { get; set; }
        public double? SigmaW020 { get; set; }
        public double? Decenter { get; set; }
        public double? DecenterSigma { get; set; }
        public double? DonutPx { get; set; }
        public double? Strehl { get; set; }
        public double? LamN { get; set; }
        public double? FocalRatio { get; set; }
        public double? LambdaNm { get; set; }
        public bool? Coarse { get; set; }
        public double? MaskRotDeg { get; set; }
        public int? Frames { get; set; }
        public int? FramesTotal { get; set; }
        /// <summary>Image empilée avec ses repères (PNG), relative au dossier du journal.</summary>
        public string Image { get; set; }
        /// <summary>Simulateur : coma vue par l'étoile (λ) et sa direction.</summary>
        public double? SimW131 { get; set; }
        public double? SimClock { get; set; }

        // --- collimation guidée, assistant, mise au point ---
        public string Source { get; set; }
        public int? Iterations { get; set; }
        public double? StartW131 { get; set; }
        public double? Threshold { get; set; }
        public string Outcome { get; set; }

        // --- vidéo ---
        public string File { get; set; }
        public string Object { get; set; }
        public string Filter { get; set; }
        public string Format { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public int? Bits { get; set; }
        public double? ExposureMs { get; set; }
        public double? Gain { get; set; }
        public double? Fps { get; set; }
        public double? Seconds { get; set; }
        public long? FrameCount { get; set; }
        public long? Dropped { get; set; }
        public long? Bytes { get; set; }

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>
        /// Mesure assez sûre pour l'historique : au masque, près du foyer (jusqu'à 0,7 λ, la limite où la collimation guidée refait
        /// la mise au point ; au-delà la coma est nettement surestimée) ; au foyer, Strehl de l'empilement d'au moins 0,3 (sinon la
        /// mesure s'inverse) ; sur donut, toujours.
        /// </summary>
        [JsonIgnore]
        public bool Reliable {
            get {
                if (!W131.HasValue) return false;
                if (Kind == JournalKind.Mask) return Coarse != true && Sigma.HasValue && (!W020.HasValue || Math.Abs(W020.Value) <= 0.7);
                if (Kind == JournalKind.Focus) return !Strehl.HasValue || Strehl.Value >= 0.3;
                return true;
            }
        }

        [JsonIgnore]
        public bool IsMeasure => JournalKind.IsMeasure(Kind) && W131.HasValue;

        /// <summary>Ligne de la liste : heure, genre, origine, résultat.</summary>
        [JsonIgnore]
        public string Line {
            get {
                var sb = new StringBuilder();
                sb.Append(Local.ToString("HH:mm", Fr)).Append("  ").Append(JournalKind.Label(Kind));
                if (Sim) sb.Append(" (simulateur)");
                if (!string.IsNullOrEmpty(Context) && Context != "Mesure") sb.Append(" · ").Append(Context);
                if (!string.IsNullOrEmpty(Text)) sb.Append(" — ").Append(Text);
                return sb.ToString();
            }
        }

        public static string Coma(double? w, double? s, double? clock) {
            if (!w.HasValue) return "";
            string t = s.HasValue ? string.Format(Fr, "{0:0.000} ± {1:0.000} λ", w.Value, s.Value)
                                  : string.Format(Fr, "{0:0.000} λ (incertitude inconnue)", w.Value);
            bool significant = !s.HasValue || w.Value > 2 * s.Value;
            if (clock.HasValue && significant) t += string.Format(Fr, " vers {0:0.#} h", clock.Value);
            return t;
        }

        /// <summary>Nuit d'observation d'une heure locale : jusqu'à midi, c'est encore la nuit de la veille.</summary>
        public static string NightOf(DateTime local) => local.AddHours(-12).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static string NightLabel(string night) {
            if (!DateTime.TryParseExact(night, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return night;
            var next = d.AddDays(1);
            return d.Month == next.Month
                ? string.Format(Fr, "nuit du {0:%d} au {1:dd/MM/yyyy}", d, next)
                : string.Format(Fr, "nuit du {0:dd/MM} au {1:dd/MM/yyyy}", d, next);
        }
    }
}
