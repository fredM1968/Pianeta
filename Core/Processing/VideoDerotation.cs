using System;

namespace Pianeta.Core.Processing {

    /// <summary>
    /// Dérotation d'une vidéo pendant l'empilement (jalon T4b). Le contour est ajusté sur un premier empilement rapide (les
    /// 40 meilleures images), dans le cadre de la référence ; chaque point du disque y est un point de l'ellipsoïde, vu à
    /// l'heure du milieu de l'empilement. Pour une image prise à un autre instant, la planète a tourné de δ = MC(milieu) −
    /// MC(image) : le point, tourné de δ autour de l'axe des pôles puis reprojeté, donne où lire le détail dans cette image
    /// (avant son décalage d'alignement). Hors du disque, et en fondu près du bord, on garde le simple décalage.
    /// Mêmes conventions que la dérotation d'images (T4a, vérifiée sur la série de Fred du 06/02/2026). Contrôle sur une
    /// vidéo synthétique de 4 min (±1,2°) : une image dérotée retrouve la référence à 0,0001 près (0,0075 sans dérotation).
    /// </summary>
    internal sealed class VideoDerotation {

        /// <summary>Boîte du disque (bornes comprises) où chaque pixel a sa propre position de lecture.</summary>
        public readonly int X0, Y0, X1, Y1;
        public int BoxWidth => X1 - X0 + 1;
        public int BoxHeight => Y1 - Y0 + 1;

        private readonly PlanetView view;
        private readonly float[] px, py, pz, mu0;

        public VideoDerotation(DiskOutline o, PhysicalEphemeris eph0, bool northDown, bool mirror, int width, int height) {
            view = new PlanetView(o, eph0, northDown, mirror);
            double r = o.A * 1.05 + 4;
            X0 = Math.Max(0, (int)Math.Floor(o.Cx - r));
            X1 = Math.Min(width - 1, (int)Math.Ceiling(o.Cx + r));
            Y0 = Math.Max(0, (int)Math.Floor(o.Cy - r));
            Y1 = Math.Min(height - 1, (int)Math.Ceiling(o.Cy + r));
            if (X1 < X0) X1 = X0;
            if (Y1 < Y0) Y1 = Y0;
            int n = BoxWidth * BoxHeight;
            px = new float[n];
            py = new float[n];
            pz = new float[n];
            mu0 = new float[n];
            for (int y = Y0; y <= Y1; y++)
                for (int x = X0; x <= X1; x++) {
                    int j = (y - Y0) * BoxWidth + (x - X0);
                    if (view.InversePoint(x, y, out double a, out double b, out double c, out double mu) && mu > 0) {
                        px[j] = (float)a; py[j] = (float)b; pz[j] = (float)c; mu0[j] = (float)mu;
                    } else {
                        mu0[j] = -1;
                    }
                }
        }

        /// <summary>
        /// Positions de lecture (cadre de la référence, avant le décalage d'alignement de l'image) pour une rotation
        /// <paramref name="delta"/> (radians) : <paramref name="mapX"/> et <paramref name="mapY"/>, de la taille de la boîte.
        /// </summary>
        public void Map(double delta, float[] mapX, float[] mapY) {
            double c = Math.Cos(delta), s = Math.Sin(delta);
            int bw = BoxWidth;
            for (int j = 0; j < mu0.Length; j++) {
                int x = X0 + j % bw, y = Y0 + j / bw;
                float m0 = mu0[j];
                if (m0 <= 0) { mapX[j] = x; mapY[j] = y; continue; }
                double xr = px[j] * c - py[j] * s, yr = px[j] * s + py[j] * c;
                view.ProjectPoint(xr, yr, pz[j], out double qx, out double qy, out double mu);
                if (mu < 0.05) { mapX[j] = x; mapY[j] = y; continue; }
                // fondu vers le simple décalage tout près du bord (le flou y mélange disque et fond)
                double t = m0 / 0.1;
                double b = t >= 1 ? 1 : t * t * (3 - 2 * t);
                mapX[j] = (float)(x + b * (qx - x));
                mapY[j] = (float)(y + b * (qy - y));
            }
        }
    }
}
