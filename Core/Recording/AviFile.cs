using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Pianeta.Core.Recording {

    /// <summary>Fichier vidéo en cours d'écriture (SER ou AVI), alimenté par le fil d'écriture de l'enregistreur.</summary>
    internal interface IVideoFile {
        string Path { get; }
        /// <summary>Octets d'une image reçue de la caméra.</summary>
        int FrameBytes { get; }
        void Write(byte[] data, long utcTicks);
        void Close();
    }

    /// <summary>
    /// AVI non compressé 8 bits (palette de gris, une image brute par bloc « 00db »), lu par AutoStakkert, RegiStax,
    /// PIPP, Siril. Au-delà de 1 Go, le fichier passe au format AVI 2.0 (OpenDML) : segments « AVIX » de 1 Go au plus,
    /// index « ix00 » par segment et super-index « indx » dans l'en-tête, comme FFmpeg et VirtualDub. Un fichier de
    /// moins de 1 Go reste un AVI 1.0 simple. Les lignes sont écrites de bas en haut (règle des images DIB) : un lecteur
    /// retrouve donc l'image d'origine et la matrice de Bayer (RGGB…) est conservée.
    /// L'AVI n'a pas de date par image : la cadence moyenne mesurée est écrite dans l'en-tête à la fermeture.
    /// </summary>
    internal sealed class AviFile : IVideoFile, IDisposable {

        private const int SuperIndexSlots = 256;          // 256 segments de 1 Go : 256 Go
        private const uint AvifHasIndex = 0x10;
        private const uint AviifKeyframe = 0x10;

        private readonly FileStream stream;
        private readonly BinaryWriter w;
        private readonly long segmentLimit;
        private readonly int width, height, stride, chunkBytes;
        private readonly byte[] flipped;
        private bool closed;

        public string Path { get; }
        public int FrameBytes { get; }

        // Positions des champs complétés à la fermeture
        private readonly long avihMicroSecPos, avihMaxBytesPos, avihTotalFramesPos;
        private readonly long strhScalePos, strhLengthPos;
        private readonly long indxPos, odmlPos, dmlhFramesPos;

        // Segment en cours
        private long riffPos;        // position du mot « RIFF »
        private long moviPos;        // position du mot « movi » (base des index)
        private readonly List<uint> segmentOffsets = new List<uint>();   // position de chaque bloc « 00db » depuis moviPos
        private bool firstSegment = true;
        private int firstSegmentFrames;
        private readonly List<(long Offset, int Size, int Frames)> superIndex = new List<(long, int, int)>();

        private int totalFrames;
        private long firstTicks, lastTicks;

        public int FrameCount => totalFrames;

        /// <param name="segmentLimit">Taille maximale d'un segment RIFF (1 Go ; plus petit pour les essais).</param>
        public AviFile(string path, int width, int height, long segmentLimit = 1L << 30) {
            if (width <= 0 || height <= 0) throw new ArgumentException("Taille d'image invalide.");
            Path = path;
            this.width = width;
            this.height = height;
            this.segmentLimit = segmentLimit;
            stride = (width + 3) & ~3;
            chunkBytes = stride * height;
            FrameBytes = width * height;
            flipped = new byte[chunkBytes];

            stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            w = new BinaryWriter(stream, Encoding.ASCII, true);

            // --- RIFF 'AVI ' / LIST 'hdrl' ---
            riffPos = 0;
            Fourcc("RIFF"); w.Write(0u); Fourcc("AVI ");
            long hdrl = StartList("hdrl");

            // avih : en-tête principal (56 octets)
            Fourcc("avih"); w.Write(56u);
            avihMicroSecPos = stream.Position; w.Write(0u);           // dwMicroSecPerFrame
            avihMaxBytesPos = stream.Position; w.Write(0u);           // dwMaxBytesPerSec
            w.Write(0u);                                              // dwPaddingGranularity
            w.Write(AvifHasIndex);                                    // dwFlags
            avihTotalFramesPos = stream.Position; w.Write(0u);        // dwTotalFrames (premier segment)
            w.Write(0u);                                              // dwInitialFrames
            w.Write(1u);                                              // dwStreams
            w.Write((uint)chunkBytes);                                // dwSuggestedBufferSize
            w.Write((uint)width);
            w.Write((uint)height);
            w.Write(0u); w.Write(0u); w.Write(0u); w.Write(0u);       // dwReserved[4]

            long strl = StartList("strl");
            // strh : en-tête du flux vidéo (56 octets)
            Fourcc("strh"); w.Write(56u);
            Fourcc("vids");
            Fourcc("DIB ");                                           // fccHandler
            w.Write(0u);                                              // dwFlags
            w.Write((ushort)0); w.Write((ushort)0);                   // wPriority, wLanguage
            w.Write(0u);                                              // dwInitialFrames
            strhScalePos = stream.Position;
            w.Write(1000u);                                           // dwScale
            w.Write(30000u);                                          // dwRate : 30 i/s en attendant la mesure
            w.Write(0u);                                              // dwStart
            strhLengthPos = stream.Position; w.Write(0u);             // dwLength (toutes les images)
            w.Write((uint)chunkBytes);                                // dwSuggestedBufferSize
            w.Write(uint.MaxValue);                                   // dwQuality
            w.Write(0u);                                              // dwSampleSize
            w.Write((short)0); w.Write((short)0); w.Write((short)width); w.Write((short)height);   // rcFrame

            // strf : BITMAPINFOHEADER + palette de 256 gris
            Fourcc("strf"); w.Write(40u + 256u * 4u);
            w.Write(40u);                                             // biSize
            w.Write(width);
            w.Write(height);                                          // positif : lignes de bas en haut
            w.Write((ushort)1);                                       // biPlanes
            w.Write((ushort)8);                                       // biBitCount
            w.Write(0u);                                              // biCompression = BI_RGB
            w.Write((uint)chunkBytes);                                // biSizeImage
            w.Write(0); w.Write(0);                                   // résolution
            w.Write(256u); w.Write(256u);                             // biClrUsed, biClrImportant
            for (int i = 0; i < 256; i++) { w.Write((byte)i); w.Write((byte)i); w.Write((byte)i); w.Write((byte)0); }

            // super-index, réservé sous forme de « JUNK » : il ne devient « indx » que si le fichier dépasse un segment
            indxPos = stream.Position;
            Fourcc("JUNK"); w.Write((uint)(24 + 16 * SuperIndexSlots));
            w.Write((ushort)4);                                       // wLongsPerEntry
            w.Write((byte)0);                                         // bIndexSubType
            w.Write((byte)0);                                         // bIndexType = AVI_INDEX_OF_INDEXES
            w.Write(0u);                                              // nEntriesInUse
            Fourcc("00db");                                           // dwChunkId
            w.Write(0u); w.Write(0u); w.Write(0u);                    // dwReserved[3]
            w.Write(new byte[16 * SuperIndexSlots]);
            EndChunk(strl);

            // en-tête OpenDML, réservé de la même façon
            odmlPos = stream.Position;
            Fourcc("JUNK"); w.Write(260u);
            Fourcc("odml");
            Fourcc("dmlh"); w.Write(248u);
            dmlhFramesPos = stream.Position;
            w.Write(new byte[248]);
            EndChunk(hdrl);

            StartMovi();
        }

        /// <summary>Ajoute une image 8 bits (lignes de haut en bas, sans marge).</summary>
        public void Write(byte[] data, long utcTicks) {
            // Segment plein : on le termine et on en ouvre un nouveau (AVIX)
            long indexReserve = 32 + 8L * (segmentOffsets.Count + 1) + (firstSegment ? 8 + 16L * (segmentOffsets.Count + 1) : 0);
            if (segmentOffsets.Count > 0 && stream.Position + 8 + chunkBytes + indexReserve - riffPos > segmentLimit) {
                EndSegment(true);
                riffPos = stream.Position;
                Fourcc("RIFF"); w.Write(0u); Fourcc("AVIX");
                StartMovi();
            }

            // Lignes de bas en haut, complétées à un multiple de 4 octets
            for (int y = 0; y < height; y++) {
                Buffer.BlockCopy(data, y * width, flipped, (height - 1 - y) * stride, width);
            }

            segmentOffsets.Add((uint)(stream.Position - moviPos));
            Fourcc("00db"); w.Write((uint)chunkBytes);
            w.Write(flipped, 0, chunkBytes);

            if (totalFrames == 0) firstTicks = utcTicks;
            lastTicks = utcTicks;
            totalFrames++;
        }

        /// <summary>Termine le dernier segment et complète les en-têtes.</summary>
        public void Close() {
            if (closed) return;
            closed = true;
            try {
                bool openDml = !firstSegment;
                EndSegment(openDml);
                long end = stream.Position;

                // Cadence moyenne mesurée sur les dates des images
                double fps = 30;
                if (totalFrames > 1 && lastTicks > firstTicks) fps = (totalFrames - 1) / ((lastTicks - firstTicks) / (double)TimeSpan.TicksPerSecond);
                fps = Math.Max(0.01, Math.Min(100000, fps));

                Patch(avihMicroSecPos, (uint)Math.Round(1e6 / fps));
                Patch(avihMaxBytesPos, (uint)Math.Min(uint.MaxValue, Math.Round(fps * (chunkBytes + 8))));
                Patch(avihTotalFramesPos, (uint)(openDml ? firstSegmentFrames : totalFrames));
                stream.Seek(strhScalePos, SeekOrigin.Begin);
                w.Write(1000u);
                w.Write((uint)Math.Max(1, Math.Round(fps * 1000)));
                Patch(strhLengthPos, (uint)totalFrames);

                if (openDml) {
                    // le super-index devient « indx »
                    stream.Seek(indxPos, SeekOrigin.Begin);
                    Fourcc("indx");
                    stream.Seek(indxPos + 12, SeekOrigin.Begin);
                    w.Write((uint)superIndex.Count);                  // nEntriesInUse
                    stream.Seek(indxPos + 32, SeekOrigin.Begin);
                    foreach (var e in superIndex) {
                        w.Write(e.Offset);                            // qwOffset : position de « ix00 »
                        w.Write((uint)e.Size);                        // dwSize : bloc entier
                        w.Write((uint)e.Frames);                      // dwDuration : images indexées
                    }
                    // l'en-tête OpenDML devient une liste « odml »
                    stream.Seek(odmlPos, SeekOrigin.Begin);
                    Fourcc("LIST");
                    Patch(dmlhFramesPos, (uint)totalFrames);
                }
                stream.Seek(end, SeekOrigin.Begin);
                w.Flush();
                stream.Flush(true);
            } finally {
                w.Dispose();
                stream.Dispose();
            }
        }

        private void StartMovi() {
            Fourcc("LIST"); w.Write(0u);
            moviPos = stream.Position;
            Fourcc("movi");
            segmentOffsets.Clear();
        }

        /// <summary>Index du segment (« ix00 » en AVI 2.0), fin de la liste « movi », « idx1 » pour le premier segment, taille du RIFF.</summary>
        private void EndSegment(bool writeStandardIndex) {
            if (writeStandardIndex) {
                if (superIndex.Count >= SuperIndexSlots) throw new IOException("Vidéo AVI trop longue (256 Go) : utiliser le SER.");
                long ix = stream.Position;
                Fourcc("ix00"); w.Write((uint)(24 + 8 * segmentOffsets.Count));
                w.Write((ushort)2);                                   // wLongsPerEntry
                w.Write((byte)0);                                     // bIndexSubType
                w.Write((byte)1);                                     // bIndexType = AVI_INDEX_OF_CHUNKS
                w.Write((uint)segmentOffsets.Count);                  // nEntriesInUse
                Fourcc("00db");                                       // dwChunkId
                w.Write(moviPos);                                     // qwBaseOffset
                w.Write(0u);                                          // dwReserved
                foreach (uint off in segmentOffsets) {
                    w.Write(off + 8);                                 // début des données depuis qwBaseOffset
                    w.Write((uint)chunkBytes);                        // bit 31 à 0 : image clé
                }
                superIndex.Add((ix, (int)(stream.Position - ix), segmentOffsets.Count));
            }
            Patch(moviPos - 4, (uint)(stream.Position - moviPos));   // taille de la liste « movi »

            if (firstSegment) {
                Fourcc("idx1"); w.Write((uint)(16 * segmentOffsets.Count));
                foreach (uint off in segmentOffsets) {
                    Fourcc("00db");
                    w.Write(AviifKeyframe);
                    w.Write(off);                                     // position du bloc depuis « movi »
                    w.Write((uint)chunkBytes);
                }
                firstSegmentFrames = segmentOffsets.Count;
                firstSegment = false;
            }
            Patch(riffPos + 4, (uint)(stream.Position - riffPos - 8));   // taille du RIFF
        }

        private void Fourcc(string code) => w.Write(Encoding.ASCII.GetBytes(code));

        private long StartList(string type) {
            Fourcc("LIST");
            long sizePos = stream.Position;
            w.Write(0u);
            Fourcc(type);
            return sizePos;
        }

        private void EndChunk(long sizePos) => Patch(sizePos, (uint)(stream.Position - sizePos - 4));

        /// <summary>Écrit une valeur plus haut dans le fichier, puis revient à la fin.</summary>
        private void Patch(long pos, uint value) {
            long here = stream.Position;
            stream.Seek(pos, SeekOrigin.Begin);
            w.Write(value);
            stream.Seek(here, SeekOrigin.Begin);
        }

        public void Dispose() => Close();
    }
}
