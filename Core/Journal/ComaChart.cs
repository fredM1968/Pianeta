using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pianeta.Core.Journal {

    internal sealed class ChartPoint {
        public double X;            // 0 à 1 sur l'axe horizontal
        public double W131, Sigma;  // λ
        public string Kind;
        public bool Reliable = true;
        public bool Hollow;         // évolution : première mesure de la nuit (état à l'arrivée)
        public string Label = "";
        public string Id;
    }

    /// <summary>Données d'un graphique de coma, dessiné dans la fenêtre (WPF) et dans le rapport (SVG).</summary>
    internal sealed class ChartModel {
        public readonly List<ChartPoint> Points = new List<ChartPoint>();
        public readonly List<(double X, string Label)> XTicks = new List<(double, string)>();
        public readonly List<(double Y, string Label)> Thresholds = new List<(double, string)>();
        public readonly List<double> Videos = new List<double>();           // repères des vidéos (X)
        public readonly List<(double X, double A, double B)> Links = new List<(double, double, double)>();   // arrivée → départ
        public double YMax = 0.2;
        public bool Empty => Points.Count == 0;

        /// <summary>Hauteur d'un point (0 en bas, 1 en haut), bornée au graphique.</summary>
        public double Fy(double w) => Math.Max(0, Math.Min(1, w / YMax));

        public IEnumerable<double> YTicks() {
            double step = YMax <= 0.25 ? 0.05 : YMax <= 0.6 ? 0.1 : YMax <= 1.2 ? 0.2 : 0.5;
            for (double y = 0; y <= YMax + 1e-9; y += step) yield return y;
        }
    }

    internal static class ComaChart {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private static double NiceMax(double v) {
            foreach (double m in new[] { 0.15, 0.2, 0.3, 0.4, 0.5, 0.6, 0.8, 1.0, 1.5, 2.0 }) if (v <= m) return m;
            return 2.0;
        }

        private static void AddThresholds(ChartModel c, IEnumerable<(double Value, string Label)> thresholds) {
            var merged = thresholds.Where(th => th.Value > 0 && th.Value < c.YMax)
                                   .GroupBy(th => Math.Round(th.Value, 3))
                                   .Select(g => (g.Key, string.Join(" · ", g.Select(th => th.Label).Distinct())));
            foreach (var t in merged) c.Thresholds.Add(t);
        }

        /// <summary>Une nuit : chaque mesure à son heure, repères des vidéos en bas.</summary>
        public static ChartModel Night(IEnumerable<JournalEntry> nightEntries, IEnumerable<(double Value, string Label)> thresholds) {
            var c = new ChartModel();
            var list = nightEntries.OrderBy(e => e.Utc).ToList();
            var measures = list.Where(e => e.IsMeasure).ToList();
            if (measures.Count == 0) return c;
            var timed = list.Where(e => e.IsMeasure || e.Kind == JournalKind.Video).ToList();
            DateTime t0 = timed.First().Local, t1 = timed.Last().Local;
            double span = Math.Max(20, (t1 - t0).TotalMinutes);
            t0 = t0.AddMinutes(-0.05 * span);
            t1 = t0.AddMinutes(1.1 * span);
            double total = (t1 - t0).TotalMinutes;
            double X(DateTime t) => (t - t0).TotalMinutes / total;

            c.YMax = NiceMax(Math.Max(0.12, measures.Where(e => e.Reliable).Select(e => e.W131.Value + (e.Sigma ?? 0)).DefaultIfEmpty(0).Max()));
            foreach (var e in measures)
                c.Points.Add(new ChartPoint {
                    X = X(e.Local), W131 = e.W131.Value, Sigma = e.Sigma ?? 0, Kind = e.Kind, Reliable = e.Reliable, Id = e.Id,
                    Label = e.Local.ToString("HH:mm", Fr) + " " + JournalKind.Label(e.Kind) + " " + JournalEntry.Coma(e.W131, e.Sigma, e.Clock)
                });
            foreach (var e in list.Where(e => e.Kind == JournalKind.Video)) c.Videos.Add(X(e.Local));

            double stepMin = total <= 45 ? 10 : total <= 100 ? 15 : total <= 200 ? 30 : total <= 420 ? 60 : 120;
            var first = new DateTime(t0.Year, t0.Month, t0.Day, t0.Hour, 0, 0);
            for (var t = first; t <= t1; t = t.AddMinutes(stepMin))
                if (t >= t0) c.XTicks.Add((X(t), t.ToString("HH:mm", Fr)));
            AddThresholds(c, thresholds);
            return c;
        }

        /// <summary>
        /// D'une nuit à l'autre (30 dernières nuits avec une mesure sûre) : première mesure de la nuit (état à l'arrivée, cercle vide)
        /// et dernière (état au départ, point plein).
        /// </summary>
        public static ChartModel Evolution(IEnumerable<JournalEntry> all, IEnumerable<(double Value, string Label)> thresholds, int maxNights = 30) {
            var c = new ChartModel();
            var nights = all.Where(e => e.IsMeasure && e.Reliable).GroupBy(e => e.Night).OrderBy(g => g.Key).ToList();
            if (nights.Count > maxNights) nights = nights.Skip(nights.Count - maxNights).ToList();
            if (nights.Count == 0) return c;
            double max = 0;
            int n = nights.Count;
            for (int i = 0; i < n; i++) {
                var g = nights[i].OrderBy(e => e.Utc).ToList();
                double x = (i + 0.5) / n;
                var a = g.First();
                var b = g.Last();
                string day = DateTime.TryParseExact(nights[i].Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d.ToString("dd/MM", Fr) : nights[i].Key;
                if (g.Count > 1) {
                    c.Points.Add(new ChartPoint { X = x, W131 = a.W131.Value, Sigma = a.Sigma ?? 0, Kind = a.Kind, Hollow = true, Id = a.Id,
                        Label = day + " arrivée " + JournalEntry.Coma(a.W131, a.Sigma, a.Clock) });
                    c.Links.Add((x, a.W131.Value, b.W131.Value));
                    max = Math.Max(max, a.W131.Value + (a.Sigma ?? 0));
                }
                c.Points.Add(new ChartPoint { X = x, W131 = b.W131.Value, Sigma = b.Sigma ?? 0, Kind = b.Kind, Id = b.Id,
                    Label = day + " départ " + JournalEntry.Coma(b.W131, b.Sigma, b.Clock) });
                max = Math.Max(max, b.W131.Value + (b.Sigma ?? 0));
                // une étiquette sur deux ou trois si les nuits sont nombreuses
                int every = n <= 8 ? 1 : n <= 16 ? 2 : 3;
                if (i % every == 0 || i == n - 1) c.XTicks.Add((x, day));
            }
            c.YMax = NiceMax(Math.Max(0.12, max));
            AddThresholds(c, thresholds);
            return c;
        }
    }
}
