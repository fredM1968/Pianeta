using System;

namespace Pianeta.Core {

    /// <summary>Dispersion atmosphérique : écart entre l'image bleue et l'image rouge d'un astre selon sa hauteur.</summary>
    internal static class Atmosphere {

        /// <summary>Réfractivité (n − 1) de l'air sec standard (15 °C, 1013,25 hPa), formule d'Edlén (1966) ; λ en µm.</summary>
        public static double Refractivity(double lambdaUm) {
            double s2 = 1.0 / (lambdaUm * lambdaUm);
            return 1e-8 * (8342.13 + 2406030.0 / (130.0 - s2) + 15997.0 / (38.9 - s2));
        }

        /// <summary>
        /// Écart de réfraction entre deux longueurs d'onde (µm), en secondes d'arc, pour un astre à la hauteur donnée (degrés).
        /// Approximation de l'atmosphère plane, valable au-dessus de 10° de hauteur environ ; à 30° de hauteur, 450–650 nm : 1,5″.
        /// </summary>
        public static double Dispersion(double altitudeDeg, double lambda1Um, double lambda2Um) {
            double z = (90.0 - Math.Max(1.0, Math.Min(90.0, altitudeDeg))) * Math.PI / 180.0;
            return Math.Abs(Refractivity(lambda1Um) - Refractivity(lambda2Um)) * Math.Tan(z) * 206264.8;
        }
    }
}
