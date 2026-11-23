using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Pianeta.Core.Recording {

    /// <summary>Codes de couleur du format SER (champ ColorID).</summary>
    internal enum SerColor { Mono = 0, BayerRGGB = 8, BayerGRBG = 9, BayerGBRG = 10, BayerBGGR = 11 }

    /// <summary>
    /// Fichier SER (format de Lucam Recorder, lu par AutoStakkert, Siril, PIPP, WinJUPOS…) :
    /// en-tête de 178 octets, images brutes à la suite, puis l'horodatage UTC de chaque image.
    /// Les dates sont en « ticks » .NET (100 ns depuis le 1er janvier de l'an 1), comme le prévoit le format.
    /// </summary>
    internal sealed class SerFile : IVideoFile, IDisposable {

        public const int HeaderSize = 178;

        private readonly FileStream stream;
        private readonly List<long> timestamps = new List<long>();
        private int frameCount;
        private bool closed;

        public string Path { get; }
        public int Width { get; }
        public int Height { get; }
        public int BitDepth { get; }
        public int FrameBytes { get; }
        public long BytesWritten { get; private set; }
        public int FrameCount => frameCount;

        private readonly SerColor color;
        private readonly string observer, instrument, telescope;
        private DateTime firstUtc;

        public SerFile(string path, int width, int height, int bitDepth, SerColor color, string observer, string instrument, string telescope) {
            Path = path;
            Width = width;
            Height = height;
            BitDepth = bitDepth <= 8 ? 8 : 16;
            FrameBytes = width * height * (BitDepth == 8 ? 1 : 2);
            this.color = color;
            this.observer = observer ?? "";
            this.instrument = instrument ?? "";
            this.telescope = telescope ?? "";
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            WriteHeader();   // provisoire : nombre d'images et dates écrits à la fermeture
        }

        /// <summary>Ajoute une image (déjà au bon format : 8 bits, ou 16 bits petit-boutiste).</summary>
        public void Write(byte[] data, long utcTicks) {
            if (frameCount == 0) firstUtc = new DateTime(utcTicks, DateTimeKind.Utc);
            stream.Write(data, 0, FrameBytes);
            timestamps.Add(utcTicks);
            frameCount++;
            BytesWritten += FrameBytes;
        }

        /// <summary>Écrit les horodatages et complète l'en-tête.</summary>
        public void Close() {
            if (closed) return;
            closed = true;
            try {
                stream.Seek(HeaderSize + (long)FrameBytes * frameCount, SeekOrigin.Begin);
                var buffer = new byte[8];
                foreach (long t in timestamps) {
                    BitConverter.TryWriteBytes(buffer, t);
                    stream.Write(buffer, 0, 8);
                }
                stream.Seek(0, SeekOrigin.Begin);
                WriteHeader();
                stream.Flush(true);
            } finally {
                stream.Dispose();
            }
        }

        private void WriteHeader() {
            var h = new byte[HeaderSize];
            Encoding.ASCII.GetBytes("LUCAM-RECORDER").CopyTo(h, 0);
            Int(h, 14, 0);                     // LuID
            Int(h, 18, (int)color);            // ColorID
            // « LittleEndian » : la plupart des logiciels (Siril, FireCapture…) le lisent à l'envers de la spécification ;
            // 0 = données 16 bits petit-boutistes pour eux. On suit l'usage.
            Int(h, 22, 0);
            Int(h, 26, Width);
            Int(h, 30, Height);
            Int(h, 34, BitDepth);
            Int(h, 38, frameCount);
            Text(h, 42, observer);
            Text(h, 82, instrument);
            Text(h, 122, telescope);
            var utc = frameCount > 0 ? firstUtc : DateTime.UtcNow;
            Long(h, 162, utc.ToLocalTime().Ticks);
            Long(h, 170, utc.Ticks);
            stream.Write(h, 0, h.Length);
        }

        private static void Int(byte[] b, int offset, int v) => BitConverter.TryWriteBytes(new Span<byte>(b, offset, 4), v);

        private static void Long(byte[] b, int offset, long v) => BitConverter.TryWriteBytes(new Span<byte>(b, offset, 8), v);

        private static void Text(byte[] b, int offset, string s) {
            var bytes = Encoding.ASCII.GetBytes(s ?? "");
            Array.Copy(bytes, 0, b, offset, Math.Min(40, bytes.Length));
        }

        public void Dispose() => Close();
    }
}
