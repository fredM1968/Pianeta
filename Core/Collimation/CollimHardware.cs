using NINA.Core.Enum;
using NINA.Equipment.Interfaces.Mediator;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Collimation {

    internal enum PulseDir { North, South, East, West }

    /// <summary>Monture vue par la collimation (jalon 7) : de petites impulsions de guidage pour recentrer l'étoile.</summary>
    internal interface ICollimMount {
        bool Available { get; }
        /// <summary>Côté du pilier (monture équatoriale allemande) : la calibration s'inverse après un retournement.</summary>
        string PierSide { get; }
        double? AltitudeDeg { get; }
        Task PulseAsync(PulseDir dir, int ms, CancellationToken token);
    }

    /// <summary>Monture de NINA (onglet Monture), par les impulsions de guidage (comme le guidage direct de NINA).</summary>
    internal sealed class NinaCollimMount : ICollimMount {
        private readonly ITelescopeMediator mediator;

        public NinaCollimMount(ITelescopeMediator mediator) { this.mediator = mediator; }

        public bool Available {
            get { try { return mediator?.GetInfo()?.Connected == true; } catch (Exception) { return false; } }
        }

        public string PierSide {
            get { try { return mediator?.GetInfo()?.SideOfPier.ToString() ?? ""; } catch (Exception) { return ""; } }
        }

        public double? AltitudeDeg {
            get {
                try {
                    var info = mediator?.GetInfo();
                    return info != null && info.Connected ? info.Altitude : (double?)null;
                } catch (Exception) { return null; }
            }
        }

        public async Task PulseAsync(PulseDir dir, int ms, CancellationToken token) {
            if (ms <= 0) return;
            GuideDirections d;
            switch (dir) {
                case PulseDir.North: d = GuideDirections.guideNorth; break;
                case PulseDir.South: d = GuideDirections.guideSouth; break;
                case PulseDir.East: d = GuideDirections.guideEast; break;
                default: d = GuideDirections.guideWest; break;
            }
            var watch = Stopwatch.StartNew();
            await Task.Run(() => mediator.PulseGuide(d, ms), token).ConfigureAwait(false);
            // certains pilotes rendent la main tout de suite : on attend la fin de l'impulsion
            int remaining = ms - (int)watch.ElapsedMilliseconds;
            if (remaining > 0) await Task.Delay(remaining, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Monture simulée : chaque impulsion déplace l'étoile du simulateur (ascension droite et déclinaison inclinées de l'angle de
    /// la caméra), avec un jeu en déclinaison à chaque inversion. Les impulsions durent 4 fois moins longtemps qu'en vrai.
    /// </summary>
    internal sealed class SimCollimMount : ICollimMount {
        private readonly Func<SimulatorSettings> settings;
        private readonly Action<double, double> move;   // déplacement de l'étoile (px), appliqué sur le fil de l'interface
        private PulseDir? lastDec;
        private double backlashLeft;

        public SimCollimMount(Func<SimulatorSettings> settings, Action<double, double> move) {
            this.settings = settings;
            this.move = move;
        }

        public bool Available => true;
        public string PierSide => "simulation";
        public double? AltitudeDeg => 65;

        public async Task PulseAsync(PulseDir dir, int ms, CancellationToken token) {
            if (ms <= 0) return;
            await Task.Delay(Math.Max(20, ms / 4), token).ConfigureAwait(false);
            var s = settings();
            double ang = s.CameraAngleDeg * Math.PI / 180;
            double eff = ms * s.Barlow, dx, dy;   // la Barlow agrandit le déplacement en pixels
            if (dir == PulseDir.North || dir == PulseDir.South) {
                if (lastDec != dir) backlashLeft = s.DecBacklashMs;
                lastDec = dir;
                double eaten = Math.Min(backlashLeft, ms);
                backlashLeft -= eaten;
                eff = (ms - eaten) * s.Barlow;
                double sign = dir == PulseDir.North ? 1 : -1;
                // déclinaison : vers le haut de l'image tournée de l'angle de la caméra
                dx = sign * Math.Sin(ang) * s.DecPxPerMs * eff;
                dy = -sign * Math.Cos(ang) * s.DecPxPerMs * eff;
            } else {
                double sign = dir == PulseDir.West ? 1 : -1;
                dx = sign * Math.Cos(ang) * s.RaPxPerMs * eff;
                dy = sign * Math.Sin(ang) * s.RaPxPerMs * eff;
            }
            move(dx, dy);
        }
    }

    /// <summary>Calibration de la monture : déplacement de l'étoile (px du capteur) par milliseconde d'impulsion Ouest et Nord.</summary>
    internal sealed class MountCalibration {
        public double RaX, RaY, DecX, DecY;
        public string PierSide = "";

        public bool Valid => Math.Sqrt(RaX * RaX + RaY * RaY) > 1e-4 && Math.Sqrt(DecX * DecX + DecY * DecY) > 1e-4
                             && Math.Abs(RaX * DecY - RaY * DecX) > 1e-9;

        /// <summary>Changement de Barlow : les vitesses en pixels changent dans le rapport des grossissements.</summary>
        public void Scale(double ratio) { RaX *= ratio; RaY *= ratio; DecX *= ratio; DecY *= ratio; }

        public string Serialize() => string.Join(";", new[] { RaX, RaY, DecX, DecY }.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + ";" + PierSide;

        public static MountCalibration Parse(string text) {
            var p = (text ?? "").Split(';');
            var c = new MountCalibration();
            if (p.Length < 4) return c;
            double[] v = new double[4];
            for (int i = 0; i < 4; i++) if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return new MountCalibration();
            c.RaX = v[0]; c.RaY = v[1]; c.DecX = v[2]; c.DecY = v[3];
            c.PierSide = p.Length > 4 ? p[4] : "";
            return c;
        }

        /// <summary>Calibration valable pour le côté du pilier actuel : inversée après un retournement au méridien.</summary>
        public MountCalibration ForPier(string pier) {
            if (string.IsNullOrEmpty(pier) || string.IsNullOrEmpty(PierSide) || pier == PierSide || pier.Contains("Unknown") || PierSide.Contains("Unknown"))
                return this;
            return new MountCalibration { RaX = -RaX, RaY = -RaY, DecX = -DecX, DecY = -DecY, PierSide = pier };
        }

        /// <summary>Durées d'impulsion (ms ; + = Ouest et Nord, − = Est et Sud) pour déplacer l'étoile de (ex, ey) pixels.</summary>
        public (double RaMs, double DecMs) Solve(double ex, double ey) {
            double det = RaX * DecY - RaY * DecX;
            double a = (ex * DecY - ey * DecX) / det;
            double b = (RaX * ey - RaY * ex) / det;
            return (a, b);
        }

        /// <summary>Angle entre les deux axes dans l'image (90° attendus).</summary>
        public double AxesAngleDeg {
            get {
                double cos = (RaX * DecX + RaY * DecY) / (Math.Sqrt(RaX * RaX + RaY * RaY) * Math.Sqrt(DecX * DecX + DecY * DecY));
                return Math.Acos(Math.Max(-1, Math.Min(1, cos))) * 180 / Math.PI;
            }
        }
    }

    /// <summary>Moteur de mise au point vu par la collimation : position et déplacement absolu.</summary>
    internal interface ICollimFocuser {
        bool Available { get; }
        int Position { get; }
        /// <summary>Température du moteur (sonde du tube), null si inconnue : notée dans le journal (jalon 10a).</summary>
        double? TemperatureC { get; }
        Task MoveToAsync(int position, CancellationToken token);
    }

    /// <summary>Moteur de mise au point de NINA (onglet Équipement), appelé comme dans l'aide à la mise au point (jalon 4b).</summary>
    internal sealed class NinaCollimFocuser : ICollimFocuser {
        private readonly IFocuserMediator mediator;

        public NinaCollimFocuser(IFocuserMediator mediator) { this.mediator = mediator; }

        public bool Available {
            get {
                if (mediator == null) return false;
                try { return Reflect.Bool(Reflect.Get(Reflect.Call(mediator, "GetInfo"), "Connected")); } catch (Exception) { return false; }
            }
        }

        public int Position {
            get {
                try { return (int)Math.Round(Reflect.Num(Reflect.Get(Reflect.Call(mediator, "GetInfo"), "Position"), 0)); } catch (Exception) { return 0; }
            }
        }

        public double? TemperatureC {
            get {
                try {
                    double t = Reflect.Num(Reflect.Get(Reflect.Call(mediator, "GetInfo"), "Temperature"), double.NaN);
                    return double.IsNaN(t) || t < -60 || t > 80 ? (double?)null : t;
                } catch (Exception) { return null; }
            }
        }

        public Task MoveToAsync(int position, CancellationToken token) => Reflect.CallAsync(mediator, "MoveFocuser", position, token);
    }

    /// <summary>Moteur de mise au point simulé : il règle le diamètre du donut du simulateur.</summary>
    internal sealed class SimCollimFocuser : ICollimFocuser {
        private readonly Func<SimulatorSettings> settings;
        private readonly Action<double> setPosition;

        public SimCollimFocuser(Func<SimulatorSettings> settings, Action<double> setPosition) {
            this.settings = settings;
            this.setPosition = setPosition;
        }

        public bool Available => true;
        public int Position => (int)Math.Round(settings().FocuserPos);
        public double? TemperatureC => null;

        public async Task MoveToAsync(int position, CancellationToken token) {
            int delta = Math.Abs(position - Position);
            await Task.Delay(Math.Min(2000, 100 + delta), token).ConfigureAwait(false);
            setPosition(position);
        }
    }

    /// <summary>
    /// Courbe en V de la défocalisation : diamètre du donut (px) en fonction de la position du moteur. Loin du foyer, le diamètre
    /// croît linéairement : D = k |p − p0|. Ajustement de p0 et k par moindres carrés sur les points mesurés (assez loin du foyer).
    /// </summary>
    internal sealed class VCurve {
        public readonly List<(double Pos, double Diam)> Points = new List<(double, double)>();
        public double Focus = double.NaN;      // p0
        public double Slope = double.NaN;      // k (px par pas)

        public bool Valid => !double.IsNaN(Focus) && Slope > 0;

        /// <summary>
        /// Diamètre en dessous duquel un point est ignoré (px) : 15 px au moins, et une défocalisation de 2 λ au moins (16 λN/pixel),
        /// sous laquelle la diffraction et la turbulence déforment la figure (courbe non linéaire).
        /// </summary>
        public double MinDiameter = 15;

        /// <summary>Courbe oubliée (Barlow changée : foyer et pente ne sont plus les mêmes).</summary>
        public void Reset() {
            Points.Clear();
            Focus = double.NaN;
            Slope = double.NaN;
        }

        public void Add(double pos, double diam) {
            Points.Add((pos, diam));
            Fit();
        }

        /// <summary>
        /// Ajustement, en ignorant les points sous MinDiameter (étoile presque au point, dominée par la diffraction et la turbulence) :
        /// soit tous les points sont du même côté du foyer (droite D = a + b p, foyer en −a/b, hors de l'intervalle des points),
        /// soit ils l'encadrent (V : pour chaque p0 de l'intervalle, k par moindres carrés ; on garde le meilleur p0).
        /// </summary>
        public void Fit() {
            var pts = Points.Where(p => p.Diam >= Math.Max(15, MinDiameter)).ToList();
            if (pts.Count < 2) return;
            double minP = pts.Min(p => p.Pos), maxP = pts.Max(p => p.Pos);
            if (maxP - minP < 1e-6) return;
            double best = double.MaxValue, bestP = double.NaN, bestK = double.NaN;

            // un seul côté : droite
            double n = pts.Count, sx = pts.Sum(p => p.Pos), sy = pts.Sum(p => p.Diam);
            double sxx = pts.Sum(p => p.Pos * p.Pos), sxy = pts.Sum(p => p.Pos * p.Diam);
            double den = n * sxx - sx * sx;
            if (Math.Abs(den) > 1e-12) {
                double b = (n * sxy - sx * sy) / den, a = (sy - b * sx) / n;
                if (Math.Abs(b) > 1e-9) {
                    double p0 = -a / b;
                    if (p0 <= minP || p0 >= maxP) {
                        best = pts.Sum(p => Math.Pow(a + b * p.Pos - p.Diam, 2));
                        bestP = p0;
                        bestK = Math.Abs(b);
                    }
                }
            }

            // de part et d'autre : V
            double lo = minP, hi = maxP;
            for (int pass = 0; pass < 3; pass++) {
                double step = (hi - lo) / 400, passBest = double.MaxValue, passP = double.NaN;
                if (step <= 0) break;
                for (double p0 = lo; p0 <= hi; p0 += step) {
                    double qxy = 0, qxx = 0;
                    foreach (var p in pts) { double x = Math.Abs(p.Pos - p0); qxy += x * p.Diam; qxx += x * x; }
                    if (qxx <= 0) continue;
                    double k = qxy / qxx, err = 0;
                    foreach (var p in pts) { double r = k * Math.Abs(p.Pos - p0) - p.Diam; err += r * r; }
                    if (err < passBest) { passBest = err; passP = p0; }
                    if (err < best) { best = err; bestP = p0; bestK = k; }
                }
                if (double.IsNaN(passP)) break;
                lo = Math.Max(minP, passP - 2 * step);
                hi = Math.Min(maxP, passP + 2 * step);
            }
            if (double.IsNaN(bestP) || !(bestK > 0)) return;
            Focus = bestP;
            Slope = bestK;
        }

        /// <summary>Position du moteur donnant un donut de « diameter » px, du côté intra (positions basses) ou extra.</summary>
        public double PositionFor(double diameter, bool lowSide) => Focus + (lowSide ? -1 : 1) * diameter / Slope;
    }
}
