using System;

namespace Pianeta.Core.Processing {

    internal enum Planet { Jupiter, Saturn, Mars }

    /// <summary>Éphémérides physiques d'une planète à un instant (jalon T3).</summary>
    internal sealed class PhysicalEphemeris {
        public Planet Planet;
        public DateTime Utc;
        public double DistanceAu, LightTimeMinutes;
        /// <summary>Latitude planétocentrique de la Terre (De) et du Soleil (Ds), en degrés.</summary>
        public double De, Ds;
        /// <summary>Angle de position du pôle nord sur le ciel, compté du nord vers l'est (degrés).</summary>
        public double P;
        /// <summary>Angle de phase (Soleil - planète - Terre), en degrés.</summary>
        public double Phase;
        /// <summary>Diamètres apparents équatorial et polaire (secondes d'arc).</summary>
        public double EquatorialDiameter, PolarDiameter;
        /// <summary>Méridiens centraux géométriques (longitudes ouest, degrés) : Jupiter I, II, III ; Saturne III ; Mars (dans Cm3).
        /// Ce sont eux que suivent la grille et la dérotation.</summary>
        public double Cm1 = double.NaN, Cm2 = double.NaN, Cm3 = double.NaN;
        /// <summary>
        /// 1.8.1 : correction de phase (degrés) qui donne le méridien central du disque éclairé, celui qu'affichent WinJUPOS et
        /// l'Astronomical Almanac : milieu, sur l'équateur, entre le bord et le terminateur. −0,14° pour Jupiter le 06/02/2026
        /// (phase 5,6°), jusqu'à ±0,6° en quadrature ; plusieurs degrés pour Mars.
        /// </summary>
        public double PhaseCm;
        /// <summary>Rapport rayon équatorial / rayon polaire.</summary>
        public double Oblateness;
        public double RaDeg, DecDeg;

        /// <summary>Rapport des diamètres apparents polaire / équatorial (forme du contour).</summary>
        public double AxisRatio => PolarDiameter / EquatorialDiameter;

        /// <summary>Méridien central utilisé pour la grille : système II pour Jupiter (Grande Tache rouge), III pour Saturne, Mars.</summary>
        public double GridCm => Planet == Planet.Jupiter ? Cm2 : Cm3;

        /// <summary>Méridien central du disque éclairé (convention de WinJUPOS), à partir d'un méridien géométrique.</summary>
        public double Lit(double cm) => double.IsNaN(cm) ? cm : ((cm + PhaseCm) % 360 + 360) % 360;
    }

    /// <summary>
    /// Éphémérides physiques de Jupiter, Saturne et Mars (jalon T3). Positions : 1.8.1, VSOP87 tronqué pour Jupiter et
    /// Saturne (<see cref="Vsop87"/>), éléments képlériens du JPL valables de 1800 à 2050 pour la Terre et Mars ; temps de
    /// lumière, puis pôle et méridien origine de l'UAI (Jupiter : systèmes I, II et III). Vérifié sur les exemples 42.a et
    /// 43.a de Meeus (De, Ds et P à 0,02° près), sur la Grande Tache rouge de la vidéo de Fred du 06/02/2026 (longitude II
    /// d'environ 82°, celle de JUPOS) et sur WinJUPOS 12.3.12 le même soir à 20:01 UT : méridiens du disque éclairé I 151,4°,
    /// II 108,4°, III 5,9° contre 151,3°, 108,4°, 5,9°.
    /// </summary>
    internal static class PlanetEphemeris {

        private const double D2R = Math.PI / 180;
        private const double AuKm = 149597870.7;
        private const double LightAuPerDay = 173.1446327;
        private const double Obliquity = 23.43928 * D2R;
        /// <summary>TT − UTC (s) pour 2026.</summary>
        public const double DeltaT = 69.2;

        private sealed class Orbit {
            public double A, E, I, L, Peri, Node, dA, dE, dI, dL, dPeri, dNode;
            public Orbit(double a, double e, double i, double l, double peri, double node, double da, double de, double di, double dl, double dperi, double dnode) {
                A = a; E = e; I = i; L = l; Peri = peri; Node = node; dA = da; dE = de; dI = di; dL = dl; dPeri = dperi; dNode = dnode;
            }
        }

        // Table 1 du JPL (« Approximate Positions of the Planets »), écliptique et équinoxe J2000, taux par siècle
        private static readonly Orbit Earth = new Orbit(1.00000261, 0.01671123, -0.00001531, 100.46457166, 102.93768193, 0.0,
                                                        0.00000562, -0.00004392, -0.01294668, 35999.37244981, 0.32327364, 0.0);
        private static readonly Orbit MarsOrbit = new Orbit(1.52371034, 0.09339410, 1.84969142, -4.55343205, -23.94362959, 49.55953891,
                                                            0.00001847, 0.00007882, -0.00813131, 19140.30268499, 0.44441088, -0.29257343);
        // 1.8.1 : Jupiter et Saturne par VSOP87 (Vsop87.cs) ; leurs éléments de la table 1 se trompaient jusqu'à 0,2° sur le
        // méridien central (Jupiter vers 2047, Saturne vers 2000).

        public static PhysicalEphemeris Compute(Planet planet, DateTime utc) {
            var t = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc;
            double jde = 2451545.0 + (t - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays + DeltaT / 86400.0;
            Orbit orbit = MarsOrbit;

            var earth = Heliocentric(Earth, (jde - 2451545.0) / 36525.0);
            double tau = 0, dist = 0;
            double[] p = null, g = null;
            for (int k = 0; k < 4; k++) {
                p = planet == Planet.Mars ? Heliocentric(orbit, (jde - tau - 2451545.0) / 36525.0) : Vsop87.Heliocentric(planet, jde - tau);
                g = new[] { p[0] - earth[0], p[1] - earth[1], p[2] - earth[2] };
                dist = Norm(g);
                tau = dist / LightAuPerDay;
            }

            // Pôle et méridien origine (UAI), à l'instant où la lumière a quitté la planète
            double d = jde - tau - 2451545.0, tc = d / 36525.0;
            double a0, d0, req, rpol;
            double w1 = double.NaN, w2 = double.NaN, w3;
            switch (planet) {
                case Planet.Jupiter:
                    a0 = 268.056595 - 0.006499 * tc; d0 = 64.495303 + 0.002413 * tc;
                    w1 = 67.1 + 877.900 * d; w2 = 43.3 + 870.270 * d; w3 = 284.95 + 870.5360000 * d;
                    req = 71492; rpol = 66854;
                    break;
                case Planet.Saturn:
                    a0 = 40.589 - 0.036 * tc; d0 = 83.537 - 0.004 * tc;
                    w3 = 38.90 + 810.7939024 * d;
                    req = 60268; rpol = 54364;
                    break;
                default:
                    a0 = 317.681 - 0.108 * tc; d0 = 52.886 - 0.061 * tc;
                    w3 = 176.630 + 350.89198226 * d;
                    req = 3396.19; rpol = 3376.20;
                    break;
            }
            a0 *= D2R; d0 *= D2R;
            var pole = new[] { Math.Cos(d0) * Math.Cos(a0), Math.Cos(d0) * Math.Sin(a0), Math.Sin(d0) };
            var node = new[] { Math.Cos(a0 + Math.PI / 2), Math.Sin(a0 + Math.PI / 2), 0.0 };
            var ydir = Cross(pole, node);
            var e = new[] { -g[0] / dist, -g[1] / dist, -g[2] / dist };   // de la planète vers la Terre
            double de = Math.Asin(Clamp1(Dot(e, pole)));
            double phi = Math.Atan2(Dot(e, ydir), Dot(e, node)) / D2R;     // angle du point sous-terrestre depuis le nœud, vers l'est

            double ra = Math.Atan2(g[1], g[0]), dec = Math.Asin(Clamp1(g[2] / dist));
            double pAngle = Math.Atan2(Math.Cos(d0) * Math.Sin(a0 - ra), Math.Sin(d0) * Math.Cos(dec) - Math.Cos(d0) * Math.Sin(dec) * Math.Cos(a0 - ra)) / D2R;

            double r = Norm(p), rEarth = Norm(earth);
            var s = new[] { -p[0] / r, -p[1] / r, -p[2] / r };
            double ds = Math.Asin(Clamp1(Dot(s, pole)));
            double phase = Math.Acos(Clamp1((r * r + dist * dist - rEarth * rEarth) / (2 * r * dist)));

            // 1.8.1 : correction de phase du méridien central. Sur l'équateur, l'arc visible et éclairé va du bord au
            // terminateur ; son milieu sur le ciel est à (1 − cos δ)/2 rayon du centre, δ étant l'écart en longitude entre le
            // point sous-terrestre et le point sous-solaire.
            double phiSun = Math.Atan2(Dot(s, ydir), Dot(s, node)) / D2R;
            double delta = ((phiSun - phi) % 360 + 540) % 360 - 180;
            double half = Math.Sin(delta / 2 * D2R);
            double phaseCm = -Math.Sign(delta) * Math.Asin(Clamp1(half * half)) / D2R;

            double rpApp = Math.Sqrt(Sq(rpol * Math.Cos(de)) + Sq(req * Math.Sin(de)));
            return new PhysicalEphemeris {
                Planet = planet, Utc = t, DistanceAu = dist, LightTimeMinutes = tau * 1440,
                De = de / D2R, Ds = ds / D2R, P = Mod360(pAngle), Phase = phase / D2R,
                EquatorialDiameter = 2 * Math.Atan(req / (dist * AuKm)) / D2R * 3600,
                PolarDiameter = 2 * Math.Atan(rpApp / (dist * AuKm)) / D2R * 3600,
                Cm1 = double.IsNaN(w1) ? double.NaN : Mod360(w1 - phi),
                Cm2 = double.IsNaN(w2) ? double.NaN : Mod360(w2 - phi),
                Cm3 = Mod360(w3 - phi),
                PhaseCm = phaseCm,
                Oblateness = req / rpol,
                RaDeg = Mod360(ra / D2R), DecDeg = dec / D2R
            };
        }

        /// <summary>Position héliocentrique équatoriale J2000 (ua) à <paramref name="T"/> siècles juliens de J2000.</summary>
        private static double[] Heliocentric(Orbit o, double T) {
            double a = o.A + o.dA * T, e = o.E + o.dE * T, inc = (o.I + o.dI * T) * D2R;
            double L = o.L + o.dL * T, peri = o.Peri + o.dPeri * T, nodeL = o.Node + o.dNode * T;
            double om = (peri - nodeL) * D2R;
            double M = (((L - peri + 180) % 360 + 360) % 360 - 180) * D2R;
            nodeL *= D2R;
            double E = M + e * Math.Sin(M);
            for (int k = 0; k < 30; k++) {
                double dE = (M - (E - e * Math.Sin(E))) / (1 - e * Math.Cos(E));
                E += dE;
                if (Math.Abs(dE) < 1e-12) break;
            }
            double xp = a * (Math.Cos(E) - e), yp = a * Math.Sqrt(1 - e * e) * Math.Sin(E);
            double co = Math.Cos(om), so = Math.Sin(om), cO = Math.Cos(nodeL), sO = Math.Sin(nodeL), cI = Math.Cos(inc), sI = Math.Sin(inc);
            double x = (co * cO - so * sO * cI) * xp + (-so * cO - co * sO * cI) * yp;
            double y = (co * sO + so * cO * cI) * xp + (-so * sO + co * cO * cI) * yp;
            double z = (so * sI) * xp + (co * sI) * yp;
            return new[] { x, y * Math.Cos(Obliquity) - z * Math.Sin(Obliquity), y * Math.Sin(Obliquity) + z * Math.Cos(Obliquity) };
        }

        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        private static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
        private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        private static double Clamp1(double v) => v < -1 ? -1 : (v > 1 ? 1 : v);
        private static double Sq(double v) => v * v;
        private static double Mod360(double v) => ((v % 360) + 360) % 360;
    }
}
