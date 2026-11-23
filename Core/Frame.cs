using System;

namespace Pianeta.Core {

    internal enum BayerPattern { None, RGGB, BGGR, GRBG, GBRG }

    /// <summary>Une image brute reçue de la caméra.</summary>
    internal sealed class Frame {
        public ushort[] Pixels;
        public int Width;
        public int Height;
        public int BitDepth;
        public long Index;
        public DateTime TimeUtc;
        public double ExposureMs;
        /// <summary>Gain demandé pour cette image (-1 : inconnu) : le réglage automatique attend les images au nouveau réglage.</summary>
        public int Gain = -1;
        /// <summary>Images reçues depuis le dernier changement de réglage, celle-ci comprise (1 = première image après le changement).
        /// Les premières peuvent encore avoir été exposées avec l'ancien réglage.</summary>
        public int SettledFrames = int.MaxValue;
        /// <summary>Position de l'image sur le capteur (pixels non binnés) et binning, pour convertir un clic en position capteur.</summary>
        public int SensorX;
        public int SensorY;
        public int Binning = 1;
    }

    /// <summary>Zone du capteur lue par la caméra, en pixels non binnés.</summary>
    internal sealed class RoiRect : IEquatable<RoiRect> {
        public int X;
        public int Y;
        public int Width;
        public int Height;

        public bool Equals(RoiRect other) => other != null && X == other.X && Y == other.Y && Width == other.Width && Height == other.Height;

        public override bool Equals(object obj) => Equals(obj as RoiRect);

        public override int GetHashCode() => HashCode.Combine(X, Y, Width, Height);

        public override string ToString() => $"{Width} × {Height} en ({X} ; {Y})";

        public static bool Same(RoiRect a, RoiRect b) => a == null ? b == null : a.Equals(b);
    }

    /// <summary>Réglages demandés au moteur d'aperçu ; appliqués entre deux images.</summary>
    internal sealed class CaptureSettings {
        public double ExposureMs = 10;
        public int Gain = -1;
        public int Binning = 1;
        public RoiRect Roi;          // null : plein capteur
        public bool UseVideo = true;
        // Voie rapide uniquement
        public bool Raw16;
        public bool HighSpeed = true;
        public int UsbBandwidth = -1;   // -1 : valeur actuelle de la caméra
        public int Gamma = -1;          // gamma de la caméra (SDK ZWO : 50 = linéaire) ; -1 : non modifié

        public CaptureSettings Clone() {
            var c = (CaptureSettings)MemberwiseClone();
            c.Roi = Roi == null ? null : new RoiRect { X = Roi.X, Y = Roi.Y, Width = Roi.Width, Height = Roi.Height };
            return c;
        }
    }
}
