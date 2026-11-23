using System;
using System.Numerics;

namespace Pianeta.Core {

    /// <summary>
    /// 0.9.5 : conversion des images brutes des voies rapides en tableau 16 bits pour l'affichage. Le 8 bits est élargi par
    /// instructions vectorielles (16 ou 32 pixels à la fois) : la boucle pixel par pixel prenait 11 ms par image de 9 Mpx sur
    /// le PC principal, bien plus sur le mini PC, et freinait la lecture de la caméra (10 i/s au lieu de 20 en plein capteur).
    /// </summary>
    internal static class FrameCopy {

        public static Frame ToFrame(byte[] data, int w, int h, bool raw16, CaptureSettings s) {
            int n = w * h;
            var px = new ushort[n];
            if (raw16) {
                Buffer.BlockCopy(data, 0, px, 0, n * 2);
            } else {
                Widen(new ReadOnlySpan<byte>(data, 0, n), px);
            }
            return new Frame {
                Pixels = px,
                Width = w,
                Height = h,
                BitDepth = raw16 ? 16 : 8,
                TimeUtc = DateTime.UtcNow,
                ExposureMs = s.ExposureMs,
                Gain = s.Gain,
                SensorX = s.Roi?.X ?? 0,
                SensorY = s.Roi?.Y ?? 0,
                Binning = Math.Max(1, s.Binning)
            };
        }

        /// <summary>Octets → mots de 16 bits, par blocs vectoriels.</summary>
        public static void Widen(ReadOnlySpan<byte> src, Span<ushort> dst) {
            int n = Math.Min(src.Length, dst.Length);
            int i = 0;
            if (Vector.IsHardwareAccelerated) {
                int vb = Vector<byte>.Count, vs = Vector<ushort>.Count;
                for (; i <= n - vb; i += vb) {
                    Vector.Widen(new Vector<byte>(src.Slice(i, vb)), out Vector<ushort> lo, out Vector<ushort> hi);
                    lo.CopyTo(dst.Slice(i, vs));
                    hi.CopyTo(dst.Slice(i + vs, vs));
                }
            }
            for (; i < n; i++) dst[i] = src[i];
        }
    }
}
