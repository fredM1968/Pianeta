using System;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Projection orthographique du disque (jalon T4) : l'ellipsoïde de la planète vu sous la latitude De, posé sur le
    /// contour ajusté de l'image. Sens direct (latitude planétographique et écart de longitude vers l'est céleste → pixel),
    /// le même que la grille de T3, et sens inverse (pixel → latitude et écart de longitude), pour la dérotation.
    /// Nord en haut et image non inversée, l'est céleste est à gauche : les longitudes (ouest) plus grandes que le méridien
    /// central y sont, et la rotation emmène les détails vers la droite.
    /// </summary>
    internal sealed class PlanetView {

        public readonly double Cx, Cy, A;
        /// <summary>Directions du nord et de l'est céleste dans l'image (vecteurs unitaires, y vers le bas).</summary>
        public readonly double Nx, Ny, Ex, Ey;
        private readonly double k2, cosD, sinD;   // k = rayon équatorial / rayon polaire

        /// <param name="o">Contour ; <c>o.Theta</c> désigne l'extrémité de l'axe qui porte le pôle nord quand <paramref name="northDown"/> est faux.</param>
        public PlanetView(DiskOutline o, PhysicalEphemeris eph, bool northDown, bool mirror) {
            Cx = o.Cx;
            Cy = o.Cy;
            A = o.A;
            double th = (o.Theta + (northDown ? 180 : 0)) * Math.PI / 180;
            Nx = Math.Sin(th);
            Ny = -Math.Cos(th);
            Ex = -Math.Cos(th);
            Ey = -Math.Sin(th);
            if (mirror) { Ex = -Ex; Ey = -Ey; }
            k2 = eph.Oblateness * eph.Oblateness;
            double de = eph.De * Math.PI / 180;
            cosD = Math.Cos(de);
            sinD = Math.Sin(de);
        }

        /// <summary>
        /// Point de latitude planétographique <paramref name="latG"/> et d'écart de longitude <paramref name="dLonEast"/> (vers
        /// l'est céleste, depuis le méridien central ; radians) → pixel. <paramref name="mu"/> est le cosinus de l'angle
        /// d'émergence (1 au centre, 0 au bord). Vrai si le point est sur la face visible.
        /// </summary>
        public bool Forward(double latG, double dLonEast, out double px, out double py, out double mu) {
            double lc = Math.Abs(latG) < 1.57078 ? Math.Atan(Math.Tan(latG) / k2) : Math.Sign(latG) * Math.PI / 2;
            double cl = Math.Cos(lc), sl = Math.Sin(lc);
            double rr = 1 / Math.Sqrt(cl * cl + sl * sl * k2);
            double x = rr * cl * Math.Cos(dLonEast), y = rr * cl * Math.Sin(dLonEast), z = rr * sl;
            double x2 = x * cosD + z * sinD, z2 = -x * sinD + z * cosD;
            px = Cx + A * (y * Ex + z2 * Nx);
            py = Cy + A * (y * Ey + z2 * Ny);
            double nz = k2 * z, nn = Math.Sqrt(x * x + y * y + nz * nz);
            mu = nn > 0 ? (x * cosD + nz * sinD) / nn : 0;
            return x2 > 0;
        }

        /// <summary>
        /// Pixel → latitude planétographique et écart de longitude vers l'est céleste (radians), par l'intersection de la ligne
        /// de visée avec l'ellipsoïde (face visible). Faux hors du disque (<paramref name="mu"/> vaut alors −1).
        /// </summary>
        public bool Inverse(double px, double py, out double latG, out double dLonEast, out double mu) {
            if (!InversePoint(px, py, out double x, out double yv, out double z, out mu)) { latG = dLonEast = 0; return false; }
            double lc = Math.Atan2(z, Math.Sqrt(x * x + yv * yv));
            latG = Math.Atan(k2 * Math.Tan(lc));
            dLonEast = Math.Atan2(yv, x);
            return true;
        }

        /// <summary>
        /// Jalon T4b : point de l'ellipsoïde vu en (px, py), dans le repère de la planète (x vers la Terre, y vers l'est
        /// céleste, z vers le pôle nord ; rayon équatorial 1). Tourner ce point autour de z de δ, c'est ajouter δ à l'écart
        /// de longitude de <see cref="Inverse"/>.
        /// </summary>
        public bool InversePoint(double px, double py, out double x, out double y, out double z, out double mu) {
            double dx = (px - Cx) / A, dy = (py - Cy) / A;
            double yv = dx * Ex + dy * Ey, z2 = dx * Nx + dy * Ny;
            // x² + y² + k²z² = 1, avec x = X2·cosD − z2·sinD et z = X2·sinD + z2·cosD : second degré en X2
            double a = cosD * cosD + k2 * sinD * sinD;
            double b = 2 * sinD * cosD * z2 * (k2 - 1);
            double c = z2 * z2 * (sinD * sinD + k2 * cosD * cosD) + yv * yv - 1;
            double disc = b * b - 4 * a * c;
            if (disc < 0) { x = y = z = 0; mu = -1; return false; }
            double x2 = (-b + Math.Sqrt(disc)) / (2 * a);
            x = x2 * cosD - z2 * sinD;
            z = x2 * sinD + z2 * cosD;
            y = yv;
            double nz = k2 * z, nn = Math.Sqrt(x * x + y * y + nz * nz);
            mu = nn > 0 ? (x * cosD + nz * sinD) / nn : 0;
            return true;
        }

        /// <summary>Jalon T4b : projection d'un point du repère de la planète (voir <see cref="InversePoint"/>).</summary>
        public void ProjectPoint(double x, double y, double z, out double px, out double py, out double mu) {
            double z2 = -x * sinD + z * cosD;
            px = Cx + A * (y * Ex + z2 * Nx);
            py = Cy + A * (y * Ey + z2 * Ny);
            double nz = k2 * z, nn = Math.Sqrt(x * x + y * y + nz * nz);
            mu = nn > 0 ? (x * cosD + nz * sinD) / nn : 0;
        }
    }
}
