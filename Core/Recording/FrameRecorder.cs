using NINA.Core.Utility;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Recording {

    /// <summary>État de l'enregistrement, lu par la fenêtre deux fois par seconde.</summary>
    internal sealed class RecorderStats {
        public long Accepted;        // images reçues de la caméra et mises en file
        public long Written;         // images écrites sur le disque
        public long DroppedBuffer;   // images refusées : tampon mémoire plein (disque trop lent)
        public long Bytes;
        public double Seconds;       // chronomètre d'enregistrement, pauses exclues (affichage en direct, limite de durée)
        public double ActiveSeconds; // temps couvert par les images gardées, pauses exclues (compte rendu)
        public long Intervals;       // écarts mesurés entre images gardées (hors reprises après pause)
        public int Pauses;
        public double BufferFill;    // 0 à 1
        public double WriteMBps;
        public bool Paused;
        public bool LimitReached;
        public DateTime FirstUtc, LastUtc;
    }

    /// <summary>
    /// Enregistreur : la capture dépose chaque image dans un tampon mémoire (copie rapide), un fil séparé l'écrit sur le disque.
    /// Si le disque ne suit pas, le tampon se remplit puis les images en trop sont comptées comme perdues, sans bloquer la caméra.
    /// </summary>
    internal sealed class FrameRecorder : IFrameRecorder {

        private sealed class Slot {
            public byte[] Data;
            public long Ticks;
        }

        private readonly IVideoFile file;
        private readonly int frameBytes;
        private readonly int capacity;
        private readonly BlockingCollection<Slot> queue = new BlockingCollection<Slot>();
        private readonly Stack<Slot> free = new Stack<Slot>();
        private readonly object poolLock = new object();
        private int allocated;
        private Task writerTask;

        private readonly Stopwatch elapsed = new Stopwatch();
        private long accepted, written, droppedBuffer, bytes;
        private volatile bool paused, stopping, limitReached;
        private long firstTicks, lastTicks;
        // durée réelle hors pauses, mesurée sur les dates des images (fil de capture)
        private long prevTicks, activeTicks, intervals;
        private volatile bool gap;
        private int pauses;
        private Exception writeError;

        // débit d'écriture
        private long rateBytes;
        private readonly Stopwatch rateClock = Stopwatch.StartNew();
        private double writeMBps;

        public long LimitFrames { get; set; }
        public double LimitSeconds { get; set; }

        public IVideoFile File => file;

        public FrameRecorder(IVideoFile file, long bufferBytes) {
            this.file = file;
            frameBytes = file.FrameBytes;
            capacity = (int)Math.Max(8, Math.Min(100000, bufferBytes / Math.Max(1, frameBytes)));
        }

        public void Start() {
            elapsed.Start();
            writerTask = Task.Factory.StartNew(WriteLoop, TaskCreationOptions.LongRunning);
        }

        public bool Paused {
            get => paused;
            set {
                if (value && !paused) { Interlocked.Increment(ref pauses); gap = true; }
                paused = value;
                if (value) elapsed.Stop(); else if (!stopping) elapsed.Start();
            }
        }

        public bool LimitReached => limitReached;

        public Exception WriteError => writeError;

        /// <summary>Appelé par la capture pour chaque image. Renvoie faux si l'image n'est pas gardée.</summary>
        public bool Push(ReadOnlySpan<byte> data, DateTime utc) {
            if (stopping || paused || limitReached || writeError != null) return false;
            if (data.Length < frameBytes) return false;   // format changé : ignoré
            if ((LimitFrames > 0 && accepted >= LimitFrames) || (LimitSeconds > 0 && elapsed.Elapsed.TotalSeconds >= LimitSeconds)) {
                limitReached = true;
                return false;
            }
            var slot = Rent();
            if (slot == null) { Interlocked.Increment(ref droppedBuffer); return false; }
            data.Slice(0, frameBytes).CopyTo(slot.Data);
            slot.Ticks = utc.Ticks;
            if (Interlocked.Read(ref firstTicks) == 0) Interlocked.Exchange(ref firstTicks, slot.Ticks);
            Interlocked.Exchange(ref lastTicks, slot.Ticks);
            // l'écart avec l'image précédente compte, sauf s'il enjambe une pause
            if (prevTicks != 0 && !gap && slot.Ticks > prevTicks) {
                Interlocked.Add(ref activeTicks, slot.Ticks - prevTicks);
                Interlocked.Increment(ref intervals);
            }
            gap = false;
            prevTicks = slot.Ticks;
            Interlocked.Increment(ref accepted);
            try { queue.Add(slot); } catch (InvalidOperationException) { Return(slot); return false; }
            return true;
        }

        private Slot Rent() {
            lock (poolLock) {
                if (free.Count > 0) return free.Pop();
                if (allocated >= capacity) return null;
                allocated++;
            }
            try {
                return new Slot { Data = new byte[frameBytes] };
            } catch (OutOfMemoryException) {
                lock (poolLock) { allocated--; }
                return null;
            }
        }

        private void Return(Slot s) {
            lock (poolLock) { free.Push(s); }
        }

        private void WriteLoop() {
            try {
                foreach (var slot in queue.GetConsumingEnumerable()) {
                    try {
                        file.Write(slot.Data, slot.Ticks);
                        Interlocked.Increment(ref written);
                        Interlocked.Add(ref bytes, frameBytes);
                        Interlocked.Add(ref rateBytes, frameBytes);
                    } finally {
                        Return(slot);
                    }
                }
            } catch (Exception ex) {
                writeError = ex;
                Logger.Error($"Pianeta : écriture de {file.Path} impossible : {ex.Message}");
                // vide la file pour ne pas bloquer la capture
                while (queue.TryTake(out var s)) Return(s);
            }
        }

        /// <summary>Arrête l'enregistrement : écrit les images encore en mémoire, puis complète le fichier.</summary>
        public async Task StopAsync() {
            stopping = true;
            elapsed.Stop();
            queue.CompleteAdding();
            if (writerTask != null) await writerTask.ConfigureAwait(false);
            await Task.Run(() => file.Close()).ConfigureAwait(false);
        }

        public RecorderStats GetStats() {
            double dt = rateClock.Elapsed.TotalSeconds;
            if (dt >= 1) {
                writeMBps = Interlocked.Exchange(ref rateBytes, 0) / dt / 1e6;
                rateClock.Restart();
            }
            int inQueue = queue.Count;
            return new RecorderStats {
                Accepted = Interlocked.Read(ref accepted),
                Written = Interlocked.Read(ref written),
                DroppedBuffer = Interlocked.Read(ref droppedBuffer),
                Bytes = Interlocked.Read(ref bytes),
                Seconds = elapsed.Elapsed.TotalSeconds,
                ActiveSeconds = Interlocked.Read(ref activeTicks) / (double)TimeSpan.TicksPerSecond,
                Intervals = Interlocked.Read(ref intervals),
                Pauses = Volatile.Read(ref pauses),
                BufferFill = capacity > 0 ? Math.Min(1.0, inQueue / (double)capacity) : 0,
                WriteMBps = writeMBps,
                Paused = paused,
                LimitReached = limitReached,
                FirstUtc = new DateTime(Math.Max(0, Interlocked.Read(ref firstTicks)), DateTimeKind.Utc),
                LastUtc = new DateTime(Math.Max(0, Interlocked.Read(ref lastTicks)), DateTimeKind.Utc)
            };
        }
    }
}
