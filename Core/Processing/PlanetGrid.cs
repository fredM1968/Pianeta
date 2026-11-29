using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Grille planétographique sur l'image (jalon T3) : contour, parallèles et méridiens tous les 15°, équateur et méridien
    /// central en jaune. Projection orthographique de l'ellipsoïde vu sous la latitude De. Nord en haut et image non inversée
    /// (orientation du ciel), l'est céleste est à gauche : c'est de ce côté que se trouvent les longitudes (ouest) plus grandes
    /// que le méridien central, les détails y apparaissent puis traversent le disque vers la droite.
    /// </summary>
    internal static class PlanetGrid {

        public sealed class Line {
            public bool Emphasis;
            public readonly List<(double X, double Y)> Points = new List<(double X, double Y)>();
        }

        /// <param name="o">Contour ; <c>o.Theta</c> désigne l'extrémité de l'axe qui porte le pôle nord quand <paramref name="northDown"/> est faux.</param>
        public static List<Line> Build(DiskOutline o, PhysicalEphemeris eph, bool northDown, bool mirror, int step = 15) {
            var lines = new List<Line>();
            // jalon T4 : la projection est partagée avec la dérotation
            var view = new PlanetView(o, eph, northDown, mirror);
            bool Project(double latG, double dLonEast, out double px, out double py) =>
                view.Forward(latG * Math.PI / 180, dLonEast, out px, out py, out _);

            for (int lat = -75; lat <= 75; lat += step) {
                var line = new Line { Emphasis = lat == 0 };
                for (double l = -90; l <= 90.01; l += 1) {
                    if (Project(lat, l * Math.PI / 180, out double px, out double py)) line.Points.Add((px, py));
                    else if (line.Points.Count > 1) { lines.Add(line); line = new Line { Emphasis = lat == 0 }; }
                }
                if (line.Points.Count > 1) lines.Add(line);
            }
            for (int dl = -90; dl <= 90; dl += step) {
                var line = new Line { Emphasis = dl == 0 };
                // longitude ouest L = MC + dl : côté est céleste (la planète tourne de l'est vers l'ouest du ciel)
                for (double lat = -89; lat <= 89.01; lat += 1)
                    if (Project(lat, dl * Math.PI / 180, out double px, out double py)) line.Points.Add((px, py));
                if (line.Points.Count > 1) lines.Add(line);
            }
            // contour
            var outline = new Line { Emphasis = false };
            double t = o.Theta * Math.PI / 180;
            for (int i = 0; i <= 360; i++) {
                double a = i * Math.PI / 180, u = o.A * Math.Cos(a), v = o.A * o.Q * Math.Sin(a);
                outline.Points.Add((o.Cx - u * Math.Cos(t) + v * Math.Sin(t), o.Cy - u * Math.Sin(t) - v * Math.Cos(t)));
            }
            lines.Add(outline);
            return lines;
        }

        /// <summary>Trace les lignes dans une image BGR 8 bits (points tous les 0,4 px, répartis sur les 4 pixels voisins).</summary>
        public static void Draw(byte[] bgr, int w, int h, List<Line> lines) {
            foreach (var line in lines) {
                byte r = line.Emphasis ? (byte)255 : (byte)120, g = line.Emphasis ? (byte)200 : (byte)220, b = line.Emphasis ? (byte)40 : (byte)120;
                float alpha = line.Emphasis ? 0.9f : 0.55f;
                for (int i = 1; i < line.Points.Count; i++) {
                    var p0 = line.Points[i - 1]; var p1 = line.Points[i];
                    double len = Math.Sqrt((p1.X - p0.X) * (p1.X - p0.X) + (p1.Y - p0.Y) * (p1.Y - p0.Y));
                    int steps = Math.Max(1, (int)(len / 0.4));
                    for (int s = 0; s <= steps; s++) {
                        double x = p0.X + (p1.X - p0.X) * s / steps, y = p0.Y + (p1.Y - p0.Y) * s / steps;
                        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
                        double fx = x - x0, fy = y - y0;
                        Splat(bgr, w, h, x0, y0, (1 - fx) * (1 - fy) * alpha, r, g, b);
                        Splat(bgr, w, h, x0 + 1, y0, fx * (1 - fy) * alpha, r, g, b);
                        Splat(bgr, w, h, x0, y0 + 1, (1 - fx) * fy * alpha, r, g, b);
                        Splat(bgr, w, h, x0 + 1, y0 + 1, fx * fy * alpha, r, g, b);
                    }
                }
            }
        }

        private static void Splat(byte[] bgr, int w, int h, int x, int y, double a, byte r, byte g, byte b) {
            if (x < 0 || y < 0 || x >= w || y >= h || a <= 0) return;
            a = Math.Min(1, a * 0.6);
            int o = (y * w + x) * 3;
            bgr[o] = (byte)(bgr[o] + (b - bgr[o]) * a);
            bgr[o + 1] = (byte)(bgr[o + 1] + (g - bgr[o + 1]) * a);
            bgr[o + 2] = (byte)(bgr[o + 2] + (r - bgr[o + 2]) * a);
        }

        // ---------------- Date et planète tirées du nom du fichier ----------------

        private static readonly string[] DateFormats = {
            "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFF", "yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFF", "yyyy-MM-ddTHH:mm",
            "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm:ss", "d/M/yyyy H:mm"
        };

        /// <summary>Date saisie (UT) : « 2026-02-24 21:21:11 », « 24/02/2026 21:21 », ou un nom à la WinJUPOS « 2026-02-24-2121.1 ».</summary>
        public static bool ParseUtc(string text, out DateTime utc) {
            text = (text ?? "").Trim().Replace("UTC", "").Replace("UT", "").Replace("Z", "").Trim();
            if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture,
                                       DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc) && utc.Year >= 1900 && utc.Year <= 2100) {
                utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
                return true;
            }
            return DateFromName(text, out utc);
        }

        /// <summary>
        /// Nom à la WinJUPOS d'une image prise à <paramref name="utc"/> : « 2026-02-24-2103_1-Jup » (dixièmes de minute),
        /// que <see cref="DateFromName"/> et <see cref="PlanetFromName"/> relisent.
        /// </summary>
        public static string WinJuposName(DateTime utc, Planet planet) {
            var t = utc.AddSeconds(-utc.Second % 6).AddMilliseconds(-utc.Millisecond);
            string p = planet == Planet.Jupiter ? "Jup" : planet == Planet.Saturn ? "Sat" : "Mars";
            return string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd-HHmm}_{1}-{2}", t, t.Second / 6, p);
        }

        /// <summary>
        /// Date (UT) lue dans le nom : FireCapture « 2026-02-24-2121_1 » (dixièmes de minute), WinJUPOS « 2026-02-24-2121.1 »,
        /// Pianeta « 2026-11-25_153339UT », ou « 2026-02-24 21h21m30 ». Faux si rien ne correspond.
        /// </summary>
        public static bool DateFromName(string name, out DateTime utc) {
            utc = DateTime.MinValue;
            if (string.IsNullOrEmpty(name)) return false;
            var m = Regex.Match(name, @"(\d{4})-(\d{2})-(\d{2})_(\d{2})(\d{2})(\d{2})UT");
            if (m.Success) return Make(m, 6, out utc, -1);
            m = Regex.Match(name, @"(\d{4})-(\d{2})-(\d{2})-(\d{2})(\d{2})[_.](\d)(?!\d)");
            if (m.Success) return Make(m, 5, out utc, 6);
            m = Regex.Match(name, @"(\d{4})-(\d{2})-(\d{2})[ T_-](\d{2})[h:]?(\d{2})(?:[m:]?(\d{2}))?");
            if (m.Success) return Make(m, m.Groups[6].Success ? 6 : 5, out utc, -1);
            return false;
        }

        private static bool Make(Match m, int lastGroup, out DateTime utc, int tenthGroup) {
            utc = DateTime.MinValue;
            try {
                int Y = Int(m, 1), Mo = Int(m, 2), D = Int(m, 3), H = Int(m, 4), Mi = Int(m, 5);
                int S = lastGroup >= 6 && tenthGroup < 0 ? Int(m, 6) : 0;
                utc = new DateTime(Y, Mo, D, H, Mi, S, DateTimeKind.Utc);
                if (tenthGroup > 0) utc = utc.AddSeconds(6 * Int(m, tenthGroup));
                return utc.Year >= 1990 && utc.Year <= 2100;
            } catch (ArgumentOutOfRangeException) {
                return false;
            }
        }

        private static int Int(Match m, int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);

        /// <summary>Planète devinée d'après le nom (« Jup », « Sat », « Mars »).</summary>
        public static Planet? PlanetFromName(string name) {
            if (string.IsNullOrEmpty(name)) return null;
            string s = name.ToLowerInvariant();
            if (Regex.IsMatch(s, @"(^|[^a-z])(jup|jupiter)")) return Planet.Jupiter;
            if (Regex.IsMatch(s, @"(^|[^a-z])(sat|saturn|saturne)")) return Planet.Saturn;
            if (Regex.IsMatch(s, @"(^|[^a-z])(mar|mars)([^a-z]|$)")) return Planet.Mars;
            return null;
        }
    }
}
