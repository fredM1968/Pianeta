using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Pianeta.Core.Journal {

    /// <summary>
    /// Rapport d'une nuit (jalon 10a) : page HTML autonome (images incluses), lisible dans un navigateur et imprimable.
    /// Collimation à l'arrivée et au départ, collimations guidées, graphique de la coma, mesures avec leurs images, vidéos, notes.
    /// </summary>
    internal static class NightReport {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Color(string kind) {
            switch (kind) {
                case JournalKind.Donut: return "#2E7D32";
                case JournalKind.Focus: return "#0277BD";
                case JournalKind.Mask: return "#E65100";
                default: return "#607D8B";
            }
        }

        private static string H(string s) => WebUtility.HtmlEncode(s ?? "");
        private static string F(double? v, string f) => v.HasValue && !double.IsNaN(v.Value) ? v.Value.ToString(f, Fr) : "—";

        public static string Build(IReadOnlyList<JournalEntry> entries, string night, JournalStore store,
                                   IEnumerable<(double Value, string Label)> thresholds) {
            var list = entries.OrderBy(e => e.Utc).ToList();
            var measures = list.Where(e => e.IsMeasure).ToList();
            var sure = measures.Where(e => e.Reliable).ToList();
            var guides = list.Where(e => e.Kind == JournalKind.Guide).ToList();
            var assistants = list.Where(e => e.Kind == JournalKind.Assistant).ToList();
            var videos = list.Where(e => e.Kind == JournalKind.Video).ToList();
            var others = list.Where(e => e.Kind == JournalKind.FocusAction || e.Kind == JournalKind.Note || e.Kind == JournalKind.Star).ToList();
            string title = "Pianeta — " + JournalEntry.NightLabel(night);

            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\n<html lang=\"fr\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
            sb.Append("<title>").Append(H(title)).Append("</title>\n<style>\n");
            sb.Append(@"body{font-family:'Segoe UI',Arial,sans-serif;color:#1d2427;background:#fff;margin:0 auto;max-width:960px;padding:24px 28px;line-height:1.45}
h1{font-size:24px;margin:0 0 4px}h2{font-size:18px;margin:28px 0 8px;border-bottom:2px solid #dfe6e8;padding-bottom:4px}
.sub{color:#5b6b70;margin:0 0 16px}.cards{display:flex;flex-wrap:wrap;gap:12px;margin:12px 0}
.card{flex:1 1 200px;border:1px solid #dfe6e8;border-radius:6px;padding:10px 14px;background:#f7fafa}
.card .k{font-size:12px;color:#5b6b70;text-transform:uppercase;letter-spacing:.04em}.card .v{font-size:20px;font-weight:600;margin-top:2px}
.card .d{font-size:13px;color:#3d4a4e}table{border-collapse:collapse;width:100%;font-size:13px;margin:6px 0}
th,td{border-bottom:1px solid #e4eaec;padding:5px 8px;text-align:left;vertical-align:top}th{background:#f0f4f5;font-weight:600}
td.n{text-align:right;white-space:nowrap}.dot{display:inline-block;width:10px;height:10px;border-radius:50%;margin-right:6px;vertical-align:middle}
.m{display:flex;gap:16px;border-bottom:1px solid #e4eaec;padding:10px 0;page-break-inside:avoid}.m img{width:200px;height:200px;border-radius:4px;background:#111;flex:none}
.m .t{font-weight:600}.m .c{color:#5b6b70;font-size:13px}.m pre{white-space:pre-wrap;font-family:inherit;font-size:13px;margin:6px 0 0;color:#3d4a4e}
.sim{color:#8a5a00;font-size:12px;font-weight:600}.warn{color:#8a5a00}.foot{margin-top:32px;color:#8a989c;font-size:12px}
svg text{font-family:'Segoe UI',Arial,sans-serif}@media print{body{padding:0}h2{page-break-after:avoid}}
</style>
</head>
<body>
");
            sb.Append("<h1>").Append(H(title)).Append("</h1>\n");
            var scopes = list.Select(e => e.Telescope).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            var cams = list.Select(e => e.Camera).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            var parts = new List<string>();
            if (scopes.Count > 0) parts.Add("Télescope : " + string.Join(", ", scopes));
            if (cams.Count > 0) parts.Add("caméra : " + string.Join(", ", cams));
            if (list.Count > 0) parts.Add(string.Format(Fr, "de {0:HH:mm} à {1:HH:mm}", list.First().Local, list.Last().Local));
            sb.Append("<p class=\"sub\">").Append(H(string.Join(" · ", parts))).Append("</p>\n");
            if (list.Any(e => e.Sim)) sb.Append("<p class=\"sim\">Cette nuit comprend des mesures du simulateur (marquées « simulateur »).</p>\n");

            // --- Résumé ---
            sb.Append("<div class=\"cards\">\n");
            if (sure.Count > 0) {
                var a = sure.First();
                var b = sure.Last();
                Card(sb, "Collimation à l'arrivée", JournalEntry.Coma(a.W131, a.Sigma, a.Clock),
                    string.Format(Fr, "{0} à {1:HH:mm}", JournalKind.Label(a.Kind), a.Local));
                if (sure.Count > 1)
                    Card(sb, "Collimation au départ", JournalEntry.Coma(b.W131, b.Sigma, b.Clock),
                        string.Format(Fr, "{0} à {1:HH:mm}", JournalKind.Label(b.Kind), b.Local));
                double rms = b.W131.Value / (3 * Math.Sqrt(8));
                Card(sb, "Qualité (coma seule)", string.Format(Fr, "Strehl ≈ {0:0.00}", Math.Exp(-Math.Pow(2 * Math.PI * rms, 2))),
                    string.Format(Fr, "{0:0.000} λ RMS d'après la dernière mesure", rms));
            } else {
                Card(sb, "Collimation", "aucune mesure", measures.Count > 0 ? "mesures peu sûres seulement (loin du foyer)" : "");
            }
            if (videos.Count > 0)
                Card(sb, "Vidéos", videos.Count.ToString(Fr),
                    string.Format(Fr, "{0:N0} images · {1}", videos.Sum(v => v.FrameCount ?? 0), Size(videos.Sum(v => v.Bytes ?? 0))));
            sb.Append("</div>\n");

            // --- Collimations guidées et assistant ---
            if (guides.Count > 0 || assistants.Count > 0) {
                sb.Append("<h2>Collimations</h2>\n<table>\n<tr><th>Heure</th><th>Méthode</th><th class=\"n\">Départ</th><th class=\"n\">Arrivée</th><th class=\"n\">Seuil</th><th class=\"n\">Itérations</th><th>Issue</th></tr>\n");
                foreach (var g in guides)
                    sb.AppendFormat(Fr, "<tr><td>{0:HH:mm}</td><td>{1}{2}</td><td class=\"n\">{3} λ</td><td class=\"n\">{4} λ</td><td class=\"n\">{5} λ</td><td class=\"n\">{6}</td><td>{7}</td></tr>\n",
                        g.Local, H(g.Source), g.Sim ? " <span class=\"sim\">simulateur</span>" : "", F(g.StartW131, "0.000"), F(g.W131, "0.000"),
                        F(g.Threshold, "0.###"), g.Iterations?.ToString(Fr) ?? "—", H(g.Outcome));
                sb.Append("</table>\n");
                foreach (var a in assistants) {
                    sb.AppendFormat(Fr, "<p><b>Assistant ({0:HH:mm})</b> : {1}</p>\n", a.Local, H(a.Text));
                    if (!string.IsNullOrWhiteSpace(a.Details)) sb.Append("<pre style=\"white-space:pre-wrap;font-family:inherit;font-size:13px;color:#3d4a4e\">").Append(H(a.Details)).Append("</pre>\n");
                }
            }

            // --- Graphique ---
            var chart = ComaChart.Night(list, thresholds);
            if (!chart.Empty) {
                sb.Append("<h2>Coma au fil de la nuit</h2>\n");
                sb.Append(Svg(chart, 900, 280));
                sb.Append("<p class=\"c\" style=\"font-size:12px;color:#5b6b70\">");
                foreach (var k in new[] { JournalKind.Donut, JournalKind.Focus, JournalKind.Mask })
                    sb.AppendFormat("<span class=\"dot\" style=\"background:{0}\"></span>{1} &nbsp; ", Color(k), H(JournalKind.Label(k)));
                sb.Append("cercle vide : mesure peu sûre (loin du foyer) · barres : ± 1 σ · tirets : seuils · traits violets : vidéos</p>\n");
            }

            // --- Mesures ---
            if (measures.Count > 0) {
                sb.Append("<h2>Mesures</h2>\n");
                foreach (var e in measures) {
                    sb.Append("<div class=\"m\">");
                    string img = ImageData(store, e);
                    if (img != null) sb.Append("<img src=\"").Append(img).Append("\" alt=\"empilement\">");
                    sb.Append("<div><div class=\"t\"><span class=\"dot\" style=\"background:").Append(Color(e.Kind)).Append("\"></span>")
                      .AppendFormat(Fr, "{0:HH:mm:ss} · {1}", e.Local, H(JournalKind.Label(e.Kind)));
                    if (e.Sim) sb.Append(" <span class=\"sim\">simulateur</span>");
                    sb.Append("</div><div class=\"c\">").Append(H(e.Context)).Append("</div>");
                    sb.Append("<div>").Append(H(e.Text)).Append(e.Reliable ? "" : " <span class=\"warn\">(peu sûre)</span>").Append("</div>");
                    sb.Append("<pre>").Append(H(Conditions(e))).Append("</pre>");
                    if (!string.IsNullOrWhiteSpace(e.Details)) sb.Append("<pre>").Append(H(e.Details)).Append("</pre>");
                    sb.Append("</div></div>\n");
                }
            }

            // --- Vidéos ---
            if (videos.Count > 0) {
                sb.Append("<h2>Vidéos</h2>\n<table>\n<tr><th>Heure</th><th>Fichier</th><th>Objet</th><th>Filtre</th><th class=\"n\">Image</th><th class=\"n\">Pose</th><th class=\"n\">Gain</th><th class=\"n\">i/s</th><th class=\"n\">Durée</th><th class=\"n\">Images</th><th class=\"n\">Perdues</th><th class=\"n\">Taille</th></tr>\n");
                foreach (var v in videos)
                    sb.AppendFormat(Fr, "<tr><td>{0:HH:mm}</td><td>{1}</td><td>{2}</td><td>{3}</td><td class=\"n\">{4} × {5} · {6} bits</td><td class=\"n\">{7} ms</td><td class=\"n\">{8}</td><td class=\"n\">{9}</td><td class=\"n\">{10} s</td><td class=\"n\">{11:N0}</td><td class=\"n\">{12:N0}</td><td class=\"n\">{13}</td></tr>\n",
                        v.Local, H(v.File), H(v.Object), H(v.Filter), v.Width, v.Height, v.Bits, F(v.ExposureMs, "0.###"), F(v.Gain, "0"),
                        F(v.Fps, "0.0"), F(v.Seconds, "0.0"), v.FrameCount ?? 0, v.Dropped ?? 0, Size(v.Bytes ?? 0));
                sb.Append("</table>\n");
            }

            // --- Mises au point et notes ---
            if (others.Count > 0) {
                sb.Append(others.Any(o => o.Kind == JournalKind.Star) ? "<h2>Étoiles, mises au point et notes</h2>\n<table>\n" : "<h2>Mises au point et notes</h2>\n<table>\n");
                foreach (var o in others)
                    sb.AppendFormat(Fr, "<tr><td style=\"width:60px\">{0:HH:mm}</td><td style=\"width:120px\">{1}</td><td>{2}</td></tr>\n", o.Local, H(JournalKind.Label(o.Kind)), H(o.Text));
                sb.Append("</table>\n");
            }

            sb.AppendFormat(Fr, "<p class=\"foot\">Rapport créé par {0} le {1:dd/MM/yyyy à HH:mm}. Coma : coefficient de Seidel W131 en longueurs d'onde ; direction en heures (12 h en haut de l'image, 3 h à droite), côté de l'aigrette ou côté épais du donut.</p>\n",
                H(PianetaVersion.Text), DateTime.Now);
            sb.Append("</body>\n</html>\n");
            return sb.ToString();
        }

        private static void Card(StringBuilder sb, string k, string v, string d) =>
            sb.Append("<div class=\"card\"><div class=\"k\">").Append(H(k)).Append("</div><div class=\"v\">").Append(H(v))
              .Append("</div><div class=\"d\">").Append(H(d)).Append("</div></div>\n");

        public static string Size(long b) =>
            b >= 1L << 30 ? string.Format(Fr, "{0:0.00} Go", b / (double)(1L << 30)) : string.Format(Fr, "{0:0} Mo", b / (double)(1L << 20));

        /// <summary>Conditions de la mesure : télescope, Barlow, moteur, hauteur, images.</summary>
        public static string Conditions(JournalEntry e) {
            var p = new List<string>();
            if (e.FocalRatio.HasValue) p.Add(string.Format(Fr, "F/D {0:0.#}", e.FocalRatio.Value));
            if (e.Barlow.HasValue && e.Barlow.Value > 1.001) p.Add(string.Format(Fr, "Barlow ×{0:0.##}", e.Barlow.Value));
            if (e.LambdaNm.HasValue) p.Add(string.Format(Fr, "{0:0} nm", e.LambdaNm.Value));
            if (e.ExposureMs.HasValue && e.Kind != JournalKind.Video)
                p.Add(e.Gain.HasValue ? string.Format(Fr, "pose {0:0.###} ms, gain {1:0}", e.ExposureMs.Value, e.Gain.Value) : string.Format(Fr, "pose {0:0.###} ms", e.ExposureMs.Value));
            if (e.Frames.HasValue) p.Add(e.FramesTotal.HasValue ? string.Format(Fr, "{0:N0} images sur {1:N0}", e.Frames, e.FramesTotal) : string.Format(Fr, "{0:N0} images", e.Frames));
            if (e.FocuserPos.HasValue) p.Add(string.Format(Fr, "moteur à {0:N0}", e.FocuserPos.Value));
            if (e.FocuserTempC.HasValue) p.Add(string.Format(Fr, "{0:0.0} °C", e.FocuserTempC.Value));
            if (e.AltitudeDeg.HasValue) p.Add(string.Format(Fr, "hauteur {0:0}°", e.AltitudeDeg.Value));
            if (!string.IsNullOrWhiteSpace(e.Star)) p.Add(e.Star);
            return string.Join(" · ", p);
        }

        private static string ImageData(JournalStore store, JournalEntry e) {
            try {
                string p = store?.ImagePath(e);
                if (p == null || !File.Exists(p)) return null;
                return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(p));
            } catch (Exception) { return null; }
        }

        /// <summary>Graphique en SVG (fond clair).</summary>
        public static string Svg(ChartModel c, int w, int h) {
            const int L = 52, R = 16, T = 14, B = 34;
            double pw = w - L - R, ph = h - T - B;
            string X(double x) => (L + x * pw).ToString("0.#", Inv);
            string Y(double y) => (T + (1 - y) * ph).ToString("0.#", Inv);
            var sb = new StringBuilder();
            sb.AppendFormat(Inv, "<svg viewBox=\"0 0 {0} {1}\" width=\"100%\" style=\"max-width:{0}px\" xmlns=\"http://www.w3.org/2000/svg\">\n", w, h);
            sb.AppendFormat(Inv, "<rect x=\"{0}\" y=\"{1}\" width=\"{2:0.#}\" height=\"{3:0.#}\" fill=\"#f7fafa\" stroke=\"#dfe6e8\"/>\n", L, T, pw, ph);
            foreach (double yv in c.YTicks()) {
                string y = Y(c.Fy(yv));
                sb.AppendFormat(Inv, "<line x1=\"{0}\" y1=\"{1}\" x2=\"{2:0.#}\" y2=\"{1}\" stroke=\"#e4eaec\"/>", L, y, L + pw);
                sb.AppendFormat(Inv, "<text x=\"{0}\" y=\"{1}\" font-size=\"11\" fill=\"#5b6b70\" text-anchor=\"end\" dy=\"4\">{2}</text>\n", L - 6, y, yv.ToString("0.00", Fr));
            }
            sb.AppendFormat(Inv, "<text x=\"12\" y=\"{0:0.#}\" font-size=\"11\" fill=\"#5b6b70\" transform=\"rotate(-90 12 {0:0.#})\" text-anchor=\"middle\">coma W131 (λ)</text>\n", T + ph / 2);
            foreach (var t in c.XTicks) {
                string x = X(t.X);
                sb.AppendFormat(Inv, "<line x1=\"{0}\" y1=\"{1:0.#}\" x2=\"{0}\" y2=\"{2:0.#}\" stroke=\"#c9d3d6\"/>", x, T + ph, T + ph + 4);
                sb.AppendFormat(Inv, "<text x=\"{0}\" y=\"{1:0.#}\" font-size=\"11\" fill=\"#5b6b70\" text-anchor=\"middle\">{2}</text>\n", x, T + ph + 17, WebUtility.HtmlEncode(t.Label));
            }
            foreach (var t in c.Thresholds) {
                string y = Y(c.Fy(t.Y));
                sb.AppendFormat(Inv, "<line x1=\"{0}\" y1=\"{1}\" x2=\"{2:0.#}\" y2=\"{1}\" stroke=\"#9aa7ab\" stroke-dasharray=\"5 4\"/>", L, y, L + pw);
                sb.AppendFormat(Inv, "<text x=\"{0:0.#}\" y=\"{1}\" font-size=\"10\" fill=\"#7b898d\" text-anchor=\"end\" dy=\"-3\">{2} {3} λ</text>\n",
                    L + pw - 4, y, WebUtility.HtmlEncode(t.Label), t.Y.ToString("0.00", Fr));
            }
            foreach (double v in c.Videos)
                sb.AppendFormat(Inv, "<line x1=\"{0}\" y1=\"{1:0.#}\" x2=\"{0}\" y2=\"{2:0.#}\" stroke=\"#8E24AA\" stroke-width=\"2\"/>\n", X(v), T + ph - 10, T + ph);
            foreach (var k in c.Links)
                sb.AppendFormat(Inv, "<line x1=\"{0}\" y1=\"{1}\" x2=\"{0}\" y2=\"{2}\" stroke=\"#9aa7ab\" stroke-width=\"1.5\"/>\n", X(k.X), Y(c.Fy(k.A)), Y(c.Fy(k.B)));
            foreach (var p in c.Points) {
                string col = Color(p.Kind), x = X(p.X), y = Y(c.Fy(p.W131));
                if (p.Sigma > 0)
                    sb.AppendFormat(Inv, "<line x1=\"{0}\" y1=\"{1}\" x2=\"{0}\" y2=\"{2}\" stroke=\"{3}\" stroke-opacity=\".6\"/>",
                        x, Y(c.Fy(p.W131 - p.Sigma)), Y(c.Fy(p.W131 + p.Sigma)), col);
                bool hollow = p.Hollow || !p.Reliable;
                sb.AppendFormat(Inv, "<circle cx=\"{0}\" cy=\"{1}\" r=\"4.5\" fill=\"{2}\" stroke=\"{3}\" stroke-width=\"1.6\"><title>{4}</title></circle>\n",
                    x, y, hollow ? "#ffffff" : col, col, WebUtility.HtmlEncode(p.Label));
            }
            sb.Append("</svg>\n");
            return sb.ToString();
        }
    }
}
