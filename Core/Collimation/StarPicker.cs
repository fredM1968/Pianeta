using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pianeta.Core.Collimation {

    /// <summary>Une étoile de la liste à un instant donné : hauteur, azimut, angle horaire, distance au télescope.</summary>
    internal sealed class StarSky {
        public CollimStarEntry Star;
        public double AltDeg, AzDeg;
        /// <summary>Angle horaire en heures, de -12 à +12 : négatif à l'est du méridien (l'étoile monte).</summary>
        public double HaHours;
        /// <summary>Distance au télescope en degrés (NaN : position du télescope inconnue).</summary>
        public double DistDeg = double.NaN;

        public string Label => StarPicker.Label(Star);
    }

    /// <summary>
    /// Jalon 10c : choix de l'étoile de collimation dans la liste intégrée (CollimationStars). Positions calculées à partir des
    /// coordonnées J2000 du catalogue (précession IAU 1976, temps sidéral de Greenwich), sans réfraction : largement assez pour
    /// trier et conseiller ; le pointage, lui, est fait par NINA.
    /// </summary>
    internal static class StarPicker {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private const double Deg = Math.PI / 180;

        public const string SortNearScope = "Près du télescope";
        public const string SortHighest = "Les plus hautes";
        public const string SortMeridian = "Près du méridien";
        public static readonly string[] Sorts = { SortNearScope, SortHighest, SortMeridian };

        public static string Label(CollimStarEntry s) =>
            string.IsNullOrEmpty(s.Name) ? s.Designation : string.IsNullOrEmpty(s.Designation) ? s.Name : s.Name + " (" + s.Designation + ")";

        public static double JulianDate(DateTime utc) => utc.ToOADate() + 2415018.5;

        /// <summary>Temps sidéral local en degrés (longitude positive à l'est, comme dans NINA).</summary>
        public static double LocalSiderealDeg(DateTime utc, double lonDeg) {
            double jd = JulianDate(utc), t = (jd - 2451545.0) / 36525;
            double gmst = 280.46061837 + 360.98564736629 * (jd - 2451545.0) + 0.000387933 * t * t - t * t * t / 38710000;
            return Norm360(gmst + lonDeg);
        }

        /// <summary>Précession J2000 → date (IAU 1976), degrés.</summary>
        public static (double Ra, double Dec) OfDate(double raDeg, double decDeg, DateTime utc) {
            double t = (JulianDate(utc) - 2451545.0) / 36525;
            double zeta = (2306.2181 * t + 0.30188 * t * t) / 3600 * Deg;
            double z = (2306.2181 * t + 1.09468 * t * t) / 3600 * Deg;
            double theta = (2004.3109 * t - 0.42665 * t * t) / 3600 * Deg;
            double a = raDeg * Deg, d = decDeg * Deg;
            double A = Math.Cos(d) * Math.Sin(a + zeta);
            double B = Math.Cos(theta) * Math.Cos(d) * Math.Cos(a + zeta) - Math.Sin(theta) * Math.Sin(d);
            double C = Math.Sin(theta) * Math.Cos(d) * Math.Cos(a + zeta) + Math.Cos(theta) * Math.Sin(d);
            return (Norm360((Math.Atan2(A, B) + z) / Deg), Math.Asin(Math.Max(-1, Math.Min(1, C))) / Deg);
        }

        /// <summary>Distance angulaire entre deux directions (degrés).</summary>
        public static double Separation(double ra1, double dec1, double ra2, double dec2) {
            double d1 = dec1 * Deg, d2 = dec2 * Deg, da = (ra2 - ra1) * Deg;
            double c = Math.Sin(d1) * Math.Sin(d2) + Math.Cos(d1) * Math.Cos(d2) * Math.Cos(da);
            return Math.Acos(Math.Max(-1, Math.Min(1, c))) / Deg;
        }

        /// <summary>Hauteur, azimut (depuis le nord, vers l'est) et angle horaire d'une étoile du catalogue (J2000).</summary>
        public static StarSky Locate(CollimStarEntry s, DateTime utc, double latDeg, double lonDeg) {
            var (ra, dec) = OfDate(s.RaDeg, s.DecDeg, utc);
            double ha = Norm180(LocalSiderealDeg(utc, lonDeg) - ra);
            double h = ha * Deg, d = dec * Deg, phi = latDeg * Deg;
            double sinAlt = Math.Sin(phi) * Math.Sin(d) + Math.Cos(phi) * Math.Cos(d) * Math.Cos(h);
            double az = Math.Atan2(-Math.Cos(d) * Math.Sin(h), Math.Sin(d) * Math.Cos(phi) - Math.Cos(d) * Math.Sin(phi) * Math.Cos(h)) / Deg;
            return new StarSky {
                Star = s,
                AltDeg = Math.Asin(Math.Max(-1, Math.Min(1, sinAlt))) / Deg,
                AzDeg = Norm360(az),
                HaHours = ha / 15
            };
        }

        /// <summary>Étoiles assez hautes, triées selon le choix (le tri « Près du télescope » demande la position du télescope).</summary>
        public static List<StarSky> Rank(DateTime utc, double latDeg, double lonDeg, (double Ra, double Dec)? scope, double minAltDeg, string sort) {
            var list = new List<StarSky>();
            foreach (var s in CollimationStars.All) {
                var k = Locate(s, utc, latDeg, lonDeg);
                if (k.AltDeg < minAltDeg) continue;
                if (scope.HasValue) k.DistDeg = Separation(scope.Value.Ra, scope.Value.Dec, s.RaDeg, s.DecDeg);
                list.Add(k);
            }
            IOrderedEnumerable<StarSky> sorted;
            if (sort == SortNearScope && scope.HasValue) sorted = list.OrderBy(k => k.DistDeg);
            else if (sort == SortMeridian) sorted = list.OrderBy(k => Math.Abs(k.HaHours));
            else sorted = list.OrderByDescending(k => k.AltDeg);
            return sorted.ThenBy(k => k.Star.Mag).ToList();
        }

        /// <summary>Étoile de la liste la plus proche d'une direction J2000, à moins de maxDeg ; null sinon.</summary>
        public static CollimStarEntry? Nearest(double raDeg, double decDeg, double maxDeg) {
            CollimStarEntry? best = null;
            double bestD = maxDeg;
            foreach (var s in CollimationStars.All) {
                double d = Separation(raDeg, decDeg, s.RaDeg, s.DecDeg);
                if (d <= bestD) { bestD = d; best = s; }
            }
            return best;
        }

        public static CollimStarEntry? ByHip(int hip) {
            foreach (var s in CollimationStars.All) if (s.Hip == hip) return s;
            return null;
        }

        /// <summary>Direction en clair : N, NE, E, SE, S, SO, O, NO.</summary>
        public static string Compass(double azDeg) {
            string[] p = { "N", "NE", "E", "SE", "S", "SO", "O", "NO" };
            return p[(int)Math.Floor(Norm360(azDeg + 22.5) / 45) % 8];
        }

        /// <summary>« méridien dans 1 h 20 », « méridien passé de 0 h 40 ».</summary>
        public static string MeridianText(double haHours) {
            double m = Math.Abs(haHours) * 60;
            string t = string.Format(Fr, "{0} h {1:00}", (int)(m / 60), (int)(m % 60));
            return haHours < 0 ? "méridien dans " + t : "méridien passé de " + t;
        }

        /// <summary>Détail d'une ligne : hauteur, direction, méridien, distance au télescope.</summary>
        public static string Details(StarSky k) {
            string s = string.Format(Fr, "hauteur {0:0}° {1} · {2}", k.AltDeg, Compass(k.AzDeg), MeridianText(k.HaHours));
            if (k.HaHours < 0 && k.HaHours > -0.5) s += " (bientôt)";
            if (!double.IsNaN(k.DistDeg)) s += k.DistDeg < 0.5 ? " · le télescope y est" : string.Format(Fr, " · à {0:0}° du télescope", k.DistDeg);
            return s;
        }

        public static string Title(StarSky k) => string.Format(Fr, "{0} · mag {1:0.0}", k.Label, k.Star.Mag);

        private static double Norm360(double a) { a %= 360; return a < 0 ? a + 360 : a; }
        private static double Norm180(double a) { a = Norm360(a); return a > 180 ? a - 360 : a; }
    }
}

namespace Pianeta.Core.Collimation {

    /// <summary>Étoile choisie pour la collimation (pointée par Pianeta ou par Planitario), gardée tant que NINA tourne.</summary>
    internal sealed class ChosenStar {
        public string Label;
        public int Hip;
        public double RaDeg, DecDeg, Mag = double.NaN;
        public DateTime Utc;
        /// <summary>« Pianeta » ou « Planitario ».</summary>
        public string Source;
        public bool Centered;
    }

    internal static class CollimStarState {
        /// <summary>Dernière étoile pointée (null : aucune, ou le télescope a été pointé ailleurs par Planitario).</summary>
        public static ChosenStar Current { get; set; }
    }
}
