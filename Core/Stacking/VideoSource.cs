using Microsoft.Win32.SafeHandles;
using System;
using System.IO;

namespace Pianeta.Core.Stacking {

    /// <summary>Organisation des pixels d'une vidéo, telle qu'elle est dans le fichier.</summary>
    internal enum VideoLayout { Mono, Bayer, Rgb, Bgr }

    /// <summary>
    /// Vidéo planétaire ouverte en lecture (jalon E1) : SER ou AVI non compressé. Les images sont lues à la demande,
    /// à n'importe quelle position et depuis plusieurs fils à la fois (lectures positionnées, sans curseur partagé).
    /// </summary>
    internal abstract class VideoSource : IDisposable {

        public string Path { get; protected set; }
        public string Format { get; protected set; }
        public int Width { get; protected set; }
        public int Height { get; protected set; }
        public int FrameCount { get; protected set; }
        /// <summary>Bits utiles déclarés (8, 10, 12, 14, 16).</summary>
        public int BitDepth { get; protected set; }
        /// <summary>Octets par valeur dans le fichier : 1 ou 2.</summary>
        public int BytesPerSample { get; protected set; }
        public VideoLayout Layout { get; protected set; }
        /// <summary>Matrice de Bayer déclarée par le fichier (None : monochrome, couleur ou inconnue).</summary>
        public BayerPattern Bayer { get; protected set; } = BayerPattern.None;
        /// <summary>Valeur maximale possible d'un pixel (255, 4095, 65535…).</summary>
        public double FullScale { get; protected set; } = 255;
        /// <summary>Date de chaque image (UTC), ou null si le fichier n'en a pas.</summary>
        public DateTime[] TimesUtc { get; protected set; }
        /// <summary>Date de début (UTC) si connue, sinon DateTime.MinValue.</summary>
        public DateTime StartUtc { get; protected set; } = DateTime.MinValue;
        /// <summary>Cadence (images par seconde), NaN si inconnue.</summary>
        public double Fps { get; protected set; } = double.NaN;
        public string Camera { get; protected set; } = "";
        public string Observer { get; protected set; } = "";
        public string Telescope { get; protected set; } = "";
        /// <summary>1.7.1 : réglages de la prise de vue rangés par FireCapture dans l'en-tête SER (gain, pose…), vide sinon.</summary>
        public string CaptureSettings { get; protected set; } = "";
        /// <summary>Remarque de lecture (format corrigé, fichier tronqué…), vide sinon.</summary>
        public string Notice { get; protected set; } = "";

        /// <summary>Plans de couleur après lecture : 3 pour une vidéo déjà en couleur, 1 sinon (monochrome ou Bayer brut).</summary>
        public int Planes => Layout == VideoLayout.Rgb || Layout == VideoLayout.Bgr ? 3 : 1;

        protected SafeFileHandle Handle;

        /// <summary>Lecteur pour un fil de calcul : ses tampons lui sont propres.</summary>
        public abstract FrameReader CreateReader();

        /// <summary>Ouvre un SER ou un AVI d'après l'extension.</summary>
        public static VideoSource Open(string path) {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("Vidéo introuvable.", path);
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            switch (ext) {
                case ".ser": return new SerSource(path);
                case ".avi": return new AviSource(path);
                default: throw new NotSupportedException("Format non pris en charge : SER ou AVI seulement.");
            }
        }

        protected void OpenHandle(string path) {
            Handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.RandomAccess);
        }

        /// <summary>Lecture positionnée, sûre entre fils (RandomAccess ne partage aucun curseur).</summary>
        internal void ReadAt(long offset, byte[] buffer, int count) {
            int done = 0;
            while (done < count) {
                int n = RandomAccess.Read(Handle, new Span<byte>(buffer, done, count - done), offset + done);
                if (n <= 0) throw new EndOfStreamException("Fin de fichier inattendue : vidéo incomplète ?");
                done += n;
            }
        }

        public void Dispose() {
            try { Handle?.Dispose(); } catch (Exception) { }
            Handle = null;
        }
    }

    /// <summary>
    /// Lit une image et la rend en valeurs flottantes, lignes de haut en bas, plans entrelacés dans l'ordre R, V, B
    /// pour une vidéo en couleur, un seul plan sinon (le Bayer reste brut).
    /// </summary>
    internal abstract class FrameReader {
        protected readonly VideoSource Source;
        public readonly float[] Samples;

        protected FrameReader(VideoSource source) {
            Source = source;
            Samples = new float[source.Width * source.Height * source.Planes];
        }

        /// <summary>Lit l'image <paramref name="index"/> dans <see cref="Samples"/>.</summary>
        public abstract float[] Read(int index);

        /// <summary>Conversion d'une ligne d'octets (8 ou 16 bits) en flottants, avec remise des plans BGR en RVB.</summary>
        protected static void Convert(byte[] src, int srcOffset, float[] dst, int dstOffset, int pixels, int planes, int bytesPerSample,
                                      bool bigEndian, bool bgr) {
            int n = pixels * planes;
            if (bytesPerSample == 1) {
                if (!bgr) {
                    for (int i = 0; i < n; i++) dst[dstOffset + i] = src[srcOffset + i];
                } else {
                    for (int p = 0, s = srcOffset, d = dstOffset; p < pixels; p++, s += 3, d += 3) {
                        dst[d] = src[s + 2]; dst[d + 1] = src[s + 1]; dst[d + 2] = src[s];
                    }
                }
                return;
            }
            // 16 bits
            if (!bgr) {
                for (int i = 0, s = srcOffset; i < n; i++, s += 2)
                    dst[dstOffset + i] = bigEndian ? (src[s] << 8) | src[s + 1] : src[s] | (src[s + 1] << 8);
            } else {
                for (int p = 0, s = srcOffset, d = dstOffset; p < pixels; p++, s += 6, d += 3) {
                    for (int c = 0; c < 3; c++) {
                        int o = s + 2 * c;
                        dst[d + 2 - c] = bigEndian ? (src[o] << 8) | src[o + 1] : src[o] | (src[o + 1] << 8);
                    }
                }
            }
        }
    }
}
