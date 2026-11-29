using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Pianeta.Core.Stacking {

    /// <summary>
    /// Lecture d'un AVI non compressé : 8 bits en niveaux de gris (Pianeta, FireCapture, SharpCap : souvent du Bayer brut),
    /// 24 ou 32 bits en couleur. Les segments AVI 2.0 (« AVIX », au-delà de 1 Go) sont parcourus aussi. Les images sont
    /// repérées en parcourant les blocs « 00db » / « 00dc » du fichier, sans se fier à l'index.
    /// </summary>
    internal sealed class AviSource : VideoSource {

        private readonly List<long> offsets = new List<long>();
        private readonly List<long> sizes = new List<long>();
        private readonly int bitCount;
        private readonly int stride;
        private readonly bool bottomUp;
        private readonly int chunkBytes;

        public AviSource(string path) {
            Path = path;
            Format = "AVI";
            OpenHandle(path);
            try {
                long length = RandomAccess.GetLength(Handle);
                var head = new byte[12];
                ReadAt(0, head, 12);
                if (Ascii(head, 0) != "RIFF" || Ascii(head, 8) != "AVI ") throw new InvalidDataException("Ce fichier n'est pas un AVI.");

                int width = 0, height = 0, bits = 0;
                uint compression = 0;
                long microSecPerFrame = 0;
                string handler = "";
                // Parcours de tous les RIFF du fichier (« AVI » puis « AVIX »)
                long pos = 0;
                bool first = true;
                while (pos + 12 <= length) {
                    ReadAt(pos, head, 12);
                    if (Ascii(head, 0) != "RIFF") break;
                    long riffSize = BitConverter.ToUInt32(head, 4);
                    long riffEnd = Math.Min(length, pos + 8 + riffSize);
                    string kind = Ascii(head, 8);
                    if (first && kind != "AVI ") break;
                    if (!first && kind != "AVIX") break;
                    Walk(pos + 12, riffEnd, ref width, ref height, ref bits, ref compression, ref microSecPerFrame, ref handler);
                    first = false;
                    pos = riffEnd + (riffEnd & 1);
                }

                if (width <= 0 || height == 0) throw new InvalidDataException("En-tête vidéo de l'AVI introuvable.");
                string fourcc = compression == 0 ? "" : Encoding.ASCII.GetString(BitConverter.GetBytes(compression));
                bool gray = bits == 8 && (compression == 0 || fourcc == "Y800" || fourcc == "Y8  " || fourcc == "GREY" || fourcc == "Y8\0\0");
                bool rgb = (bits == 24 || bits == 32) && compression == 0;
                if (!gray && !rgb) throw new NotSupportedException($"AVI compressé ou format non pris en charge ({(fourcc == "" ? bits + " bits" : fourcc)}) : utiliser un AVI non compressé ou un SER.");

                bitCount = bits;
                Width = width;
                Height = Math.Abs(height);
                // DIB (BI_RGB) : lignes de bas en haut si la hauteur est positive ; Y800 : toujours de haut en bas
                bottomUp = compression == 0 && height > 0;
                stride = compression == 0 ? ((width * bits + 31) / 32) * 4 : width * bits / 8;
                chunkBytes = stride * Height;
                BitDepth = 8;
                BytesPerSample = 1;
                FullScale = 255;
                Layout = gray ? VideoLayout.Mono : VideoLayout.Bgr;
                // blocs trop petits pour une image entière (image sautée, bloc parasite) : écartés
                for (int i = offsets.Count - 1; i >= 0; i--) {
                    if (sizes[i] < chunkBytes) { offsets.RemoveAt(i); sizes.RemoveAt(i); }
                }
                if (offsets.Count == 0) throw new InvalidDataException("Aucune image dans l'AVI.");
                FrameCount = offsets.Count;
                if (microSecPerFrame > 0) Fps = 1e6 / microSecPerFrame;

                // Matrice de Bayer : l'AVI ne la dit pas. Le compte rendu .txt de Pianeta l'indique (« Bayer RGGB »).
                if (gray) Bayer = SidecarBayer(path);
                if (Bayer != BayerPattern.None) Layout = VideoLayout.Bayer;
            } catch {
                Dispose();
                throw;
            }
        }

        private void Walk(long start, long end, ref int width, ref int height, ref int bits, ref uint compression,
                          ref long microSecPerFrame, ref string handler) {
            var h = new byte[12];
            long pos = start;
            while (pos + 8 <= end) {
                ReadAt(pos, h, 8);
                string id = Ascii(h, 0);
                long size = BitConverter.ToUInt32(h, 4);
                long data = pos + 8;
                if (id == "LIST" && pos + 12 <= end) {
                    ReadAt(pos, h, 12);
                    string type = Ascii(h, 8);
                    if (type == "movi" || type == "rec " || type == "hdrl" || type == "strl") {
                        // on descend dans la liste ; « strl » : on ne garde que le premier flux vidéo
                        if (type != "strl" || width == 0) {
                            Walk(pos + 12, Math.Min(end, data + size), ref width, ref height, ref bits, ref compression, ref microSecPerFrame, ref handler);
                        }
                    }
                } else if (id == "avih" && size >= 4) {
                    var b = new byte[4];
                    ReadAt(data, b, 4);
                    microSecPerFrame = BitConverter.ToUInt32(b, 0);
                } else if (id == "strf" && width == 0 && size >= 40) {
                    var b = new byte[40];
                    ReadAt(data, b, 40);
                    width = BitConverter.ToInt32(b, 4);
                    height = BitConverter.ToInt32(b, 8);
                    bits = BitConverter.ToUInt16(b, 14);
                    compression = BitConverter.ToUInt32(b, 16);
                } else if (id.Length == 4 && id[0] == '0' && id[1] == '0' && (id.EndsWith("db", StringComparison.Ordinal) || id.EndsWith("dc", StringComparison.Ordinal))) {
                    // bloc d'image du flux 0 ; un bloc vide (image sautée par le logiciel) est ignoré
                    if (size > 0) { offsets.Add(data); sizes.Add(size); }
                }
                pos = data + size + (size & 1);
            }
        }

        private static string Ascii(byte[] b, int offset) => Encoding.ASCII.GetString(b, offset, 4);

        /// <summary>Matrice lue dans le compte rendu .txt posé à côté de la vidéo par Pianeta (ou FireCapture : « Debayer=RGGB »).</summary>
        private static BayerPattern SidecarBayer(string video) {
            try {
                string txt = System.IO.Path.ChangeExtension(video, ".txt");
                if (!File.Exists(txt)) return BayerPattern.None;
                string all = File.ReadAllText(txt, Encoding.Latin1);
                var m = Regex.Match(all, @"Bayer\s+(RGGB|BGGR|GRBG|GBRG)\b", RegexOptions.IgnoreCase);
                if (!m.Success) m = Regex.Match(all, @"Debayer\s*=\s*(RGGB|BGGR|GRBG|GBRG)\b", RegexOptions.IgnoreCase);
                if (!m.Success) return BayerPattern.None;
                return Enum.TryParse(m.Groups[1].Value.ToUpperInvariant(), out BayerPattern p) ? p : BayerPattern.None;
            } catch (Exception) {
                return BayerPattern.None;
            }
        }

        public override FrameReader CreateReader() => new Reader(this);

        private sealed class Reader : FrameReader {
            private readonly AviSource avi;
            private readonly byte[] buffer;

            public Reader(AviSource source) : base(source) {
                avi = source;
                buffer = new byte[source.chunkBytes];
            }

            public override float[] Read(int index) {
                if (index < 0 || index >= avi.FrameCount) throw new ArgumentOutOfRangeException(nameof(index));
                avi.ReadAt(avi.offsets[index], buffer, buffer.Length);
                int w = avi.Width, h = avi.Height;
                int bpp = avi.bitCount / 8;
                for (int y = 0; y < h; y++) {
                    int srcRow = (avi.bottomUp ? h - 1 - y : y) * avi.stride;
                    if (bpp == 1) {
                        Convert(buffer, srcRow, Samples, y * w, w, 1, 1, false, false);
                    } else if (bpp == 3) {
                        Convert(buffer, srcRow, Samples, y * w * 3, w, 3, 1, false, true);
                    } else {
                        // 32 bits BGRA : on saute l'alpha
                        for (int x = 0, s = srcRow, d = y * w * 3; x < w; x++, s += 4, d += 3) {
                            Samples[d] = buffer[s + 2]; Samples[d + 1] = buffer[s + 1]; Samples[d + 2] = buffer[s];
                        }
                    }
                }
                return Samples;
            }
        }
    }
}
