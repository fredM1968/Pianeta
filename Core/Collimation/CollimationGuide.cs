using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pianeta.Core.Collimation {

    /// <summary>
    /// Calibration des vis du secondaire : déplacement de l'étoile dans l'image (pixels du capteur) quand on serre chaque vis
    /// d'un « cran » de calibration (1/16 de tour conseillé). Elle intègre l'orientation de la caméra : à refaire si on la tourne.
    /// </summary>
    internal sealed class ScrewCalibration {
        public readonly double[] Vx = new double[3], Vy = new double[3];
        public const double StepTurns = 1.0 / 16;

        public bool Valid => Enumerable.Range(0, 3).All(i => Length(i) > 3);

        public double Length(int i) => Math.Sqrt(Vx[i] * Vx[i] + Vy[i] * Vy[i]);

        /// <summary>Changement de Barlow : les déplacements en pixels changent dans le rapport des grossissements.</summary>
        public void Scale(double ratio) {
            for (int i = 0; i < 3; i++) { Vx[i] *= ratio; Vy[i] *= ratio; }
        }

        public string Serialize() => string.Join(";", Enumerable.Range(0, 3).SelectMany(i => new[] { Vx[i], Vy[i] })
            .Select(v => v.ToString("0.###", CultureInfo.InvariantCulture)));

        public static ScrewCalibration Parse(string text) {
            var c = new ScrewCalibration();
            var parts = (text ?? "").Split(';');
            if (parts.Length != 6) return c;
            for (int i = 0; i < 3; i++) {
                if (!double.TryParse(parts[2 * i], NumberStyles.Float, CultureInfo.InvariantCulture, out c.Vx[i])) return new ScrewCalibration();
                if (!double.TryParse(parts[2 * i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out c.Vy[i])) return new ScrewCalibration();
            }
            return c;
        }

        /// <summary>
        /// Contrôle de cohérence : serrer les trois vis d'autant ne fait qu'avancer le secondaire (l'étoile revient presque à sa
        /// place), et les trois déplacements sont à peu près à 120° les uns des autres. Renvoie null si tout va bien.
        /// </summary>
        public string Check() {
            if (!Valid) return "une vis n'a presque pas déplacé l'étoile";
            double mean = (Length(0) + Length(1) + Length(2)) / 3;
            double sx = Vx.Sum(), sy = Vy.Sum();
            double closure = Math.Sqrt(sx * sx + sy * sy) / mean;
            for (int i = 0; i < 3; i++) {
                int j = (i + 1) % 3;
                double cos = (Vx[i] * Vx[j] + Vy[i] * Vy[j]) / (Length(i) * Length(j));
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, cos))) * 180 / Math.PI;
                if (ang < 70) return string.Format(CultureInfo.GetCultureInfo("fr-FR"),
                    "les vis {0} et {1} poussent l'étoile presque dans la même direction ({2:0}° d'écart)", Name(i), Name(j), ang);
            }
            if (closure > 0.6) return "les trois déplacements ne se compensent pas (des crans très inégaux ?) : la calibration reste utilisable, la cible corrigera";
            return null;
        }

        /// <summary>1.14.0 : deux vis poussent l'étoile à moins de 70° l'une de l'autre (cran partiel, mauvaise vis) : calibration à refaire.</summary>
        public bool SameDirection {
            get {
                if (!Valid) return false;
                for (int i = 0; i < 3; i++) {
                    int j = (i + 1) % 3;
                    double cos = (Vx[i] * Vx[j] + Vy[i] * Vy[j]) / (Length(i) * Length(j));
                    if (Math.Acos(Math.Max(-1, Math.Min(1, cos))) * 180 / Math.PI < 70) return true;
                }
                return false;
            }
        }

        public static string Name(int i) => i == 0 ? "A" : i == 1 ? "B" : "C";
    }

    /// <summary>Une étape de réglage : une vis, de combien de crans de calibration, et le déplacement de l'étoile attendu.</summary>
    internal sealed class GuideStep {
        public int Screw;          // 0, 1, 2 ; -1 : sans calibration (amener l'étoile sur la cible avec la bonne vis)
        public double Steps;       // en crans de calibration (> 0 : serrer)
        public double Dx, Dy;      // déplacement attendu de l'étoile (px du capteur)
    }

    /// <summary>Correction proposée après une mesure.</summary>
    internal sealed class GuidePlan {
        public double ComaX, ComaY;      // coma (µm), orientée vers le côté épais du donut
        public double ComaLambda, SigmaLambda;
        public double ThickClock;        // côté épais, en heures
        public double MoveX, MoveY;      // déplacement total voulu de l'étoile (px du capteur)
        public readonly List<GuideStep> Steps = new List<GuideStep>();
        public double MoveLength => Math.Sqrt(MoveX * MoveX + MoveY * MoveY);
    }

    /// <summary>
    /// Calculs de la collimation guidée (jalon 6). Règle de Starizona et Celestron : en tournant une vis, on amène l'étoile vers
    /// le côté épais du donut, puis on la recentre avec la monture. Dans l'image, la coma diminue en proportion du déplacement :
    /// C_après = C_avant − g · Δs, avec g en µm de coma W131 par seconde d'arc, appris au fil des itérations.
    /// </summary>
    internal static class CollimationMath {

        /// <summary>
        /// Coma mesurée, en vecteur (µm) orienté vers le côté épais : W131 = (2/3) d W020 / (1 − ε²), W020 = R pix / (4 N λ).
        /// pixelUm : taille d'un pixel de l'image mesurée (binning compris).
        /// </summary>
        public static bool Coma(DonutMeasure m, double focalRatio, double lambdaUm, double pixelUm,
                                out double cx, out double cy, out double lambdaW131, out double sigmaW131) {
            cx = cy = lambdaW131 = sigmaW131 = 0;
            if (m == null || !m.Valid || m.OuterR <= 0 || !(focalRatio > 0) || !(lambdaUm > 0) || !(pixelUm > 0)) return false;
            double eps = Math.Min(0.9, m.Obstruction);
            double w020 = m.OuterR * pixelUm / (4 * focalRatio * lambdaUm);
            double k = 2.0 / 3.0 * w020 / (1 - eps * eps);          // λ de coma par unité de décentrement
            double dx = -m.Vx / m.OuterR, dy = -m.Vy / m.OuterR;     // vers le côté épais
            cx = k * dx * lambdaUm;
            cy = k * dy * lambdaUm;
            lambdaW131 = k * m.Decenter;
            sigmaW131 = double.IsNaN(m.Sigma) ? double.NaN : k * m.Sigma;
            return true;
        }

        /// <summary>
        /// Correction : déplacement de l'étoile = part « aggressiveness » de C / g, réparti sur une ou deux vis en serrant
        /// (« serrer B et C » plutôt que « desserrer A »). arcsecPerPx : échelle du capteur (pixels non binnés).
        /// </summary>
        public static GuidePlan Plan(double cx, double cy, double lambdaW131, double sigmaW131,
                                     double gainUmPerArcsec, double arcsecPerPx, double aggressiveness, ScrewCalibration cal) {
            var p = new GuidePlan { ComaX = cx, ComaY = cy, ComaLambda = lambdaW131, SigmaLambda = sigmaW131 };
            p.ThickClock = SimulatorSettings.ClockOf(cx, cy);
            double gPx = gainUmPerArcsec * arcsecPerPx;           // µm de coma par pixel de déplacement
            if (gPx <= 0) return p;
            p.MoveX = aggressiveness * cx / gPx;
            p.MoveY = aggressiveness * cy / gPx;
            if (cal != null && cal.Valid) p.Steps.AddRange(Decompose(p.MoveX, p.MoveY, cal));
            else p.Steps.Add(new GuideStep { Screw = -1, Dx = p.MoveX, Dy = p.MoveY });
            return p;
        }

        /// <summary>Décomposition d'un déplacement sur deux vis voisines, en serrant ; une seule vis si l'autre compte peu.</summary>
        public static List<GuideStep> Decompose(double mx, double my, ScrewCalibration cal) {
            var steps = new List<GuideStep>();
            int bi = -1, bj = -1;
            double ba = 0, bb = 0, best = double.MaxValue;
            for (int i = 0; i < 3; i++) {
                int j = (i + 1) % 3;
                double det = cal.Vx[i] * cal.Vy[j] - cal.Vy[i] * cal.Vx[j];
                if (Math.Abs(det) < 1e-6) continue;
                double a = (mx * cal.Vy[j] - my * cal.Vx[j]) / det;
                double b = (cal.Vx[i] * my - cal.Vy[i] * mx) / det;
                if (a < -0.02 || b < -0.02) continue;
                a = Math.Max(0, a); b = Math.Max(0, b);
                if (a + b < best) { best = a + b; bi = i; bj = j; ba = a; bb = b; }
            }
            if (bi < 0) {
                // vis presque alignées (calibration douteuse) : la vis qui pousse le mieux dans le bon sens
                int k = Enumerable.Range(0, 3).OrderByDescending(i => (mx * cal.Vx[i] + my * cal.Vy[i]) / cal.Length(i)).First();
                double s = Math.Max(0, (mx * cal.Vx[k] + my * cal.Vy[k]) / (cal.Length(k) * cal.Length(k)));
                steps.Add(new GuideStep { Screw = k, Steps = s, Dx = s * cal.Vx[k], Dy = s * cal.Vy[k] });
                return steps;
            }
            // une seule vis quand l'autre ne ferait presque rien
            if (bb < 0.15 * ba || ba < 0.15 * bb) {
                int k = ba >= bb ? bi : bj;
                double s = Math.Max(0, (mx * cal.Vx[k] + my * cal.Vy[k]) / (cal.Length(k) * cal.Length(k)));
                steps.Add(new GuideStep { Screw = k, Steps = s, Dx = s * cal.Vx[k], Dy = s * cal.Vy[k] });
                return steps;
            }
            var first = new GuideStep { Screw = bi, Steps = ba, Dx = ba * cal.Vx[bi], Dy = ba * cal.Vy[bi] };
            var second = new GuideStep { Screw = bj, Steps = bb, Dx = bb * cal.Vx[bj], Dy = bb * cal.Vy[bj] };
            // la plus grande d'abord
            if (bb > ba) { steps.Add(second); steps.Add(first); } else { steps.Add(first); steps.Add(second); }
            return steps;
        }

        /// <summary>
        /// Apprentissage de g après une itération : g observé = (C_avant − C_après) · Δs / |Δs|² (µm par pixel), ramené en µm/″,
        /// borné à [g/3 ; 3 g] et moyenné (géométriquement) avec la valeur précédente. Renvoie g inchangé si le déplacement est trop
        /// petit pour conclure.
        /// </summary>
        public static double UpdateGain(double gainUmPerArcsec, double arcsecPerPx, double cbx, double cby, double cax, double cay,
                                        double dsx, double dsy, out double observed) {
            observed = double.NaN;
            double n2 = dsx * dsx + dsy * dsy;
            if (n2 < 100 || arcsecPerPx <= 0) return gainUmPerArcsec;
            double gPx = ((cbx - cax) * dsx + (cby - cay) * dsy) / n2;
            observed = gPx / arcsecPerPx;
            if (!(observed > 0)) return gainUmPerArcsec;
            double g = Math.Max(gainUmPerArcsec / 3, Math.Min(3 * gainUmPerArcsec, observed));
            return Math.Sqrt(gainUmPerArcsec * g);
        }

        /// <summary>Fraction de tour lisible : « 1/24 de tour », « 0,6 tour ».</summary>
        public static string TurnsText(double turns) {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            turns = Math.Abs(turns);
            if (turns < 1e-3) return "un rien";
            if (turns >= 0.4) return turns.ToString("0.0", fr) + " tour";
            return "1/" + Math.Max(2, (int)Math.Round(1 / turns)).ToString(fr) + " de tour";
        }
    }
}
