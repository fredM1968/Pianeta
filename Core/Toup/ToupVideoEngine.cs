using NINA.Core.Utility;
using NINA.Equipment.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Toup {

    /// <summary>
    /// 1.15.0 : voie rapide de la famille ToupTek (Altair, ToupTek, Omegon, RisingCam, OGMA, MallinCam, SVBony récentes).
    /// NINA ouvre ces caméras en « mode déclenché » : une image par déclenchement logiciel, annoncée par un rappel du SDK puis
    /// lue par PullImage. Ici, sur le même objet SDK que NINA (sans rouvrir la caméra) :
    ///  1. le rappel de NINA est remplacé par celui de Pianeta (le SDK continue d'appeler l'adaptateur de NINA, qui transmet) ;
    ///  2. la caméra passe en mode vidéo (OPTION_TRIGGER = 0) : elle envoie les images en continu ;
    ///  3. chaque annonce d'image réveille la boucle, qui lit toutes les images en attente.
    /// À l'arrêt : retour au mode déclenché, file d'images vidée, profondeur, binning, zone, gain et vitesse rétablis tels que
    /// NINA les attend, file vidée à nouveau, puis rappel de NINA remis en place. L'ordre compte : une image de la vidéo arrivée
    /// chez NINA après coup serait lue dans un tableau taillé pour sa propre zone.
    /// Données brutes : 8 bits (OPTION_BITDEPTH = 0) ou profondeur du capteur sur 16 bits, cadrée sur les bits de poids faible ;
    /// Pianeta la décale vers les poids forts, comme les autres voies rapides (fichiers SER et affichage sur 16 bits).
    /// Écrite sans caméra de cette famille sous la main : le journal de NINA (« Pianeta : … ToupTek … ») sert au premier essai.
    /// </summary>
    internal sealed class ToupVideoEngine : IPreviewEngine {

        private const int NoValue = int.MinValue;

        /// <summary>Profondeur en place dans le SDK : celle de NINA au départ (OPTION_BITDEPTH = 1, haute profondeur).</summary>
        private bool depth16 = true;

        private readonly ToupCamera cam;
        private readonly Func<bool> ninaBusy;
        private readonly ToupTekAlikeCallback myCallback;
        private readonly AutoResetEvent frameSignal = new AutoResetEvent(false);
        private volatile ToupTekAlikeCallback ninaCallback;
        private volatile string sdkProblem;
        private int noFrameEvents;

        private CancellationTokenSource cts;
        private Task loopTask;

        private CaptureSettings pending;
        private int pendingVersion;

        private readonly object statsLock = new object();
        private readonly Queue<long> frameTicks = new Queue<long>();
        private readonly Queue<double> waitTimes = new Queue<double>();
        private readonly Queue<double> copyTimes = new Queue<double>();
        private long frameCount;
        private long dropped;
        private string mode = "";
        private int lastWidth, lastHeight;

        // Cadrage des données 16 bits : null tant qu'aucune image non nulle n'a été vue
        private bool? msbAligned;

        public event Action<Frame> FrameReady;
        public event Action<string> Ended;
        public event Action<string> Info;

        private volatile IFrameRecorder recorder;
        public IFrameRecorder Recorder { get => recorder; set => recorder = value; }

        public ToupVideoEngine(ToupCamera camera, Func<bool> ninaBusy) {
            cam = camera;
            this.ninaBusy = ninaBusy;
            myCallback = new ToupTekAlikeCallback(OnSdkEvent);
        }

        public bool IsRunning => loopTask != null && !loopTask.IsCompleted;

        public void Start(CaptureSettings settings) {
            if (IsRunning) return;
            Update(settings);
            lock (statsLock) { frameTicks.Clear(); waitTimes.Clear(); copyTimes.Clear(); frameCount = 0; dropped = 0; }
            sdkProblem = null;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            loopTask = Task.Factory.StartNew(() => Run(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Update(CaptureSettings settings) {
            Volatile.Write(ref pending, settings.Clone());
            Interlocked.Increment(ref pendingVersion);
        }

        public async Task StopAsync() {
            var task = loopTask;
            try { cts?.Cancel(); } catch (Exception) { }
            if (task != null) {
                try { await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false); } catch (Exception) { }
            }
            cts?.Dispose();
            cts = null;
        }

        public void StopNow() {
            try { cts?.Cancel(); loopTask?.Wait(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        }

        public EngineStats GetStats() {
            lock (statsLock) {
                var s = new EngineStats { Frames = frameCount, Mode = mode, Width = lastWidth, Height = lastHeight, Dropped = dropped };
                if (frameTicks.Count >= 2) {
                    double seconds = (frameTicks.Last() - frameTicks.Peek()) / (double)Stopwatch.Frequency;
                    if (seconds > 0) s.CameraFps = (frameTicks.Count - 1) / seconds;
                }
                if (frameTicks.Count > 0 && (Stopwatch.GetTimestamp() - frameTicks.Last()) / (double)Stopwatch.Frequency > 3) s.CameraFps = 0;
                if (waitTimes.Count > 0) s.AcquireMs = waitTimes.Average();
                if (copyTimes.Count > 0) s.ConvertMs = copyTimes.Average();
                return s;
            }
        }

        private void Record(long t0, long t1, int w, int h) {
            lock (statsLock) {
                frameCount++;
                lastWidth = w;
                lastHeight = h;
                frameTicks.Enqueue(t1);
                while (frameTicks.Count > 2 && (t1 - frameTicks.Peek()) / (double)Stopwatch.Frequency > 2.0) frameTicks.Dequeue();
                waitTimes.Enqueue((t1 - t0) * 1000.0 / Stopwatch.Frequency);
                while (waitTimes.Count > 200) waitTimes.Dequeue();
            }
        }

        private void RecordCopy(long t1, long t2) {
            lock (statsLock) {
                copyTimes.Enqueue((t2 - t1) * 1000.0 / Stopwatch.Frequency);
                while (copyTimes.Count > 30) copyTimes.Dequeue();
            }
        }

        private void SetMode(string m) {
            lock (statsLock) { mode = m; }
        }

        /// <summary>
        /// Événements du SDK, sur son propre fil : rien de long ici. Les pannes (erreur, caméra débranchée) sont aussi
        /// transmises à NINA, pour qu'il sache que la caméra est perdue.
        /// </summary>
        private void OnSdkEvent(ToupTekAlikeEvent e) {
            try {
                switch (e) {
                    case ToupTekAlikeEvent.EVENT_IMAGE:
                        frameSignal.Set();
                        break;
                    case ToupTekAlikeEvent.EVENT_ERROR:
                    case ToupTekAlikeEvent.EVENT_DISCONNECTED:
                        sdkProblem = e == ToupTekAlikeEvent.EVENT_DISCONNECTED ? "La caméra a été débranchée." : "Erreur signalée par le SDK de la caméra.";
                        frameSignal.Set();
                        try { ninaCallback?.Invoke(e); } catch (Exception) { }
                        break;
                    case ToupTekAlikeEvent.EVENT_NOFRAMETIMEOUT:
                    case ToupTekAlikeEvent.EVENT_NOPACKETTIMEOUT:
                        Interlocked.Increment(ref noFrameEvents);
                        break;
                }
            } catch (Exception) { }
        }

        private void Run(CancellationToken token) {
            var sdk = cam.Sdk;
            string endReason = null;
            bool videoOn = false, swapped = false;
            SavedState saved = null;
            ushort[] buf = null;
            var waits = new WaitHandle[] { frameSignal, token.WaitHandle };

            try {
                // Tampon de lecture : plein capteur sur 16 bits (le SDK écrit sans vérifier la taille du tableau)
                long maxPixels = (long)cam.SensorWidth * cam.SensorHeight;
                int sw = 0, sh = 0;
                try { sdk.get_Size(out sw, out sh); } catch (Exception) { }
                maxPixels = Math.Max(maxPixels, (long)sw * sh);
                buf = new ushort[maxPixels + 4096];

                saved = Save();
                Logger.Info($"Pianeta : voie rapide {cam.Brand}, état laissé par NINA : déclenchement {Show(saved.Trigger)}, profondeur {Show(saved.BitDepth)}, " +
                            $"binning {Show(saved.Binning)}, cadence max {Show(saved.FrameRate)}, gain {(saved.HasGain ? saved.Gain.ToString() : "?")}, " +
                            $"vitesse {(saved.HasSpeed ? saved.Speed.ToString() : "?")}/{cam.MaxSpeed}, zone NINA {(cam.NinaRoi()?.ToString() ?? "plein capteur")}");

                // Rappel : celui de NINA est gardé pour être remis à la fin
                var original = cam.CallbackField.GetValue(sdk) as ToupTekAlikeCallback;
                if (original == null) throw new InvalidOperationException("rappel d'images de NINA introuvable");
                ninaCallback = original;
                cam.CallbackField.SetValue(sdk, myCallback);
                swapped = true;

                // Pas de limite de cadence pendant la vidéo
                if (saved.FrameRate != NoValue && saved.FrameRate != 0) sdk.put_Option(ToupTekAlikeOption.OPTION_FRAMERATE, 0);

                CaptureSettings current = null, shown = null;
                int appliedVersion = -1;
                int expW = 0, expH = 0;
                bool transport16 = false;
                long droppedBase = Math.Max(0, ReadOption(ToupTekAlikeOption.OPTION_NUMBER_DROP_FRAME));
                long lastCopy = 0, lastCheck = Stopwatch.GetTimestamp();
                int timeouts = 0;
                int sinceChange = 0;
                byte[] out8 = null;
                ushort[] out16 = null;

                while (!token.IsCancellationRequested) {
                    int version = Volatile.Read(ref pendingVersion);
                    if (version != appliedVersion) {
                        var next = Volatile.Read(ref pending);
                        bool restart = current == null || next.Binning != current.Binning || !RoiRect.Same(next.Roi, current.Roi) ||
                                       next.Raw16 != current.Raw16;
                        if (restart) {
                            if (videoOn) { StopVideo(buf, current?.ExposureMs ?? 10); videoOn = false; }
                            var f = ApplyFormat(next);
                            expW = f.Width;
                            expH = f.Height;
                            transport16 = f.Transport16;
                            shown = next.Clone();
                            shown.Binning = f.Bin;
                            if (!f.RoiApplied) shown.Roi = null;
                        } else {
                            // seuls gain, pose ou vitesse changent : la zone affichée reste celle appliquée
                            var keepRoi = shown.Roi;
                            int keepBin = shown.Binning;
                            shown = next.Clone();
                            shown.Roi = keepRoi;
                            shown.Binning = keepBin;
                        }
                        if (ApplyControls(next, restart ? null : current, saved) || restart) sinceChange = 0;
                        current = next;
                        appliedVersion = version;
                        if (!videoOn) {
                            if (!sdk.put_Option(ToupTekAlikeOption.OPTION_TRIGGER, 0))
                                throw new InvalidOperationException("la caméra refuse le mode vidéo (OPTION_TRIGGER = 0)");
                            videoOn = true;
                            SetMode(string.Format("vidéo SDK {0} {1}{2}", cam.Brand,
                                transport16 ? cam.NativeBits + " bits" : "8 bits",
                                transport16 == current.Raw16 ? "" : current.Raw16 ? " → 16 bits" : " → 8 bits"));
                        }
                    }

                    int waitMs = (int)Math.Min(60000, current.ExposureMs * 2 + 1000);
                    long t0 = Stopwatch.GetTimestamp();
                    int which = WaitHandle.WaitAny(waits, waitMs);
                    if (token.IsCancellationRequested) break;
                    if (sdkProblem != null) { endReason = sdkProblem; break; }

                    // Toutes les images en attente (une annonce peut en couvrir plusieurs) ; après un délai dépassé, un essai
                    // quand même, au cas où une annonce aurait été perdue.
                    int got = 0;
                    while (got < 8) {
                        var info = new ToupTekAlikeFrameInfo();
                        if (!sdk.PullImage(buf, transport16 ? cam.NativeBits : 8, out info)) break;
                        long t1 = Stopwatch.GetTimestamp();
                        got++;
                        int w = (int)info.width, h = (int)info.height;
                        if (w <= 0 || h <= 0 || (long)w * h > maxPixels) { w = expW; h = expH; }
                        if (w <= 0 || h <= 0) continue;
                        int n = w * h;
                        if (sinceChange < int.MaxValue) sinceChange++;
                        Record(t0, t1, w, h);
                        t0 = t1;

                        // Mise au format demandé : 8 bits, ou 16 bits cadrés sur les poids forts
                        ReadOnlySpan<byte> data;
                        if (!transport16) {
                            var raw8 = MemoryMarshal.AsBytes(buf.AsSpan()).Slice(0, n);
                            if (!current.Raw16) {
                                data = raw8;
                            } else {
                                if (out16 == null || out16.Length < n) out16 = new ushort[n];
                                var o = out16.AsSpan(0, n);
                                FrameCopy.Widen(raw8, o);
                                ShiftLeft(o, 8);
                                data = MemoryMarshal.AsBytes(o);
                            }
                        } else {
                            var px = buf.AsSpan(0, n);
                            if (msbAligned == null) DetectAlignment(px);
                            bool msb = msbAligned == true;
                            if (current.Raw16) {
                                ShiftLeft(px, msb ? 0 : 16 - cam.NativeBits);
                                data = MemoryMarshal.AsBytes(px);
                            } else {
                                if (out8 == null || out8.Length < n) out8 = new byte[n];
                                var o = out8.AsSpan(0, n);
                                Narrow(px, o, msb ? 8 : Math.Max(0, cam.NativeBits - 8));
                                data = o;
                            }
                        }

                        var rec = recorder;
                        if (rec != null) {
                            try { rec.Push(data, DateTime.UtcNow); } catch (Exception ex) { Logger.Error(ex); }
                        }
                        if (t1 - lastCopy >= Stopwatch.Frequency / 30 && Volatile.Read(ref displayBusy) == 0) {
                            lastCopy = t1;
                            OfferDisplay(data, w, h, current.Raw16, shown, sinceChange, t1);
                        }
                    }

                    if (got > 0) {
                        timeouts = 0;
                    } else if (which == WaitHandle.WaitTimeout) {
                        timeouts++;
                        if (timeouts == 5) Info?.Invoke("La caméra n'envoie pas d'image (délai dépassé)…");
                        if (timeouts >= 20) { endReason = "La caméra n'envoie plus d'image."; break; }
                    }

                    // Deux fois par seconde : images perdues selon le SDK, et NINA qui voudrait la caméra
                    long now = Stopwatch.GetTimestamp();
                    if (now - lastCheck > Stopwatch.Frequency / 2) {
                        lastCheck = now;
                        int d = ReadOption(ToupTekAlikeOption.OPTION_NUMBER_DROP_FRAME);
                        if (d != NoValue && d >= droppedBase) lock (statsLock) { dropped = d - droppedBase; }
                        if (ninaBusy != null && ninaBusy()) { endReason = "NINA demande la caméra (séquence, mise au point…) : vidéo arrêtée."; break; }
                    }
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                endReason = $"Erreur : {ex.Message}";
            } finally {
                if (videoOn) { try { StopVideo(buf, pending?.ExposureMs ?? 10); } catch (Exception ex) { Logger.Error(ex); } }
                if (saved != null) Restore(saved);
                Drain(buf);
                if (swapped) {
                    try {
                        if (ReferenceEquals(cam.CallbackField.GetValue(sdk), myCallback)) cam.CallbackField.SetValue(sdk, ninaCallback);
                    } catch (Exception ex) {
                        Logger.Error(ex);
                    }
                }
                ninaCallback = null;
                int nf = Interlocked.Exchange(ref noFrameEvents, 0);
                if (nf > 0) Logger.Info($"Pianeta : {cam.Brand}, {nf} annonce(s) « pas d'image » du SDK pendant la vidéo");
                SetMode("");
                try { Ended?.Invoke(endReason); } catch (Exception) { }
            }
        }

        private static string Show(int v) => v == NoValue ? "?" : v.ToString();

        private int ReadOption(ToupTekAlikeOption o) {
            // paramètre « out » : en cas d'échec, la valeur rendue n'est pas fiable (0 ou valeur d'avant) ; lue seulement pour
            // le journal, le binning de NINA (vérifié) et les images perdues, jamais pour décider du format des données
            int v = NoValue;
            try { cam.Sdk.get_Option(o, out v); } catch (Exception) { return NoValue; }
            return v;
        }

        private bool PutOption(ToupTekAlikeOption o, int v) {
            try { return cam.Sdk.put_Option(o, v); } catch (Exception ex) { Logger.Warning($"Pianeta : {cam.Brand}, {o} = {v} : {ex.Message}"); return false; }
        }

        /// <summary>Retour au mode déclenché (sans déclenchement : plus d'image), puis file d'images vidée.</summary>
        private void StopVideo(ushort[] buf, double exposureMs) {
            PutOption(ToupTekAlikeOption.OPTION_TRIGGER, 1);
            // image en cours de lecture : laissée arriver avant de vider la file
            Thread.Sleep((int)Math.Min(300, Math.Max(30, exposureMs + 20)));
            Drain(buf);
        }

        /// <summary>Vide la file du SDK (et de la caméra) : plus aucune image ancienne ne doit traîner.</summary>
        private void Drain(ushort[] buf) {
            PutOption(ToupTekAlikeOption.OPTION_FLUSH, 3);
            if (buf == null) return;
            try {
                for (int i = 0; i < 16; i++) {
                    var info = new ToupTekAlikeFrameInfo();
                    if (!cam.Sdk.PullImage(buf, 16, out info)) break;
                }
            } catch (Exception) { }
        }

        private readonly struct FormatResult {
            public readonly int Width, Height, Bin;
            public readonly bool Transport16, RoiApplied;
            public FormatResult(int w, int h, int bin, bool t16, bool roi) { Width = w; Height = h; Bin = bin; Transport16 = t16; RoiApplied = roi; }
        }

        /// <summary>Binning (moyenne, comme NINA par défaut), profondeur, puis zone ; vidéo arrêtée.</summary>
        private FormatResult ApplyFormat(CaptureSettings s) {
            var sdk = cam.Sdk;

            int bin = Math.Max(1, Math.Min(4, s.Binning));
            if (!PutOption(ToupTekAlikeOption.OPTION_BINNING, bin > 1 ? (0x80 | bin) : 1)) {
                if (bin > 1) Info?.Invoke($"Binning {bin}×{bin} refusé par la caméra : 1×1.");
                bin = 1;
                PutOption(ToupTekAlikeOption.OPTION_BINNING, 1);
            }

            bool want16 = s.Raw16 && cam.NativeBits > 8;
            if (s.Raw16 && !want16) Info?.Invoke("Capteur 8 bits : données élargies à 16 bits pour le fichier.");
            // Profondeur d'après la réponse du SDK (la relecture n'est pas fiable) ; refusée : la précédente reste en place
            // (au départ celle de NINA, 16 bits)
            if (PutOption(ToupTekAlikeOption.OPTION_BITDEPTH, want16 ? 1 : 0)) {
                depth16 = want16;
            } else {
                Logger.Info($"Pianeta : {cam.Brand}, profondeur {(want16 ? "16" : "8")} bits refusée : {(depth16 ? "16" : "8")} bits gardés, conversion par Pianeta");
            }
            bool transport16 = depth16;

            // Zone : coordonnées paires, côtés pairs d'au moins 16 px ; le SDK compte les lignes depuis le bas du capteur
            // (même conversion que le pilote de NINA)
            int w = cam.SensorWidth, h = cam.SensorHeight;
            bool roi = false;
            if (s.Roi != null) {
                int x = Math.Max(0, s.Roi.X) & ~1, y = Math.Max(0, s.Roi.Y) & ~1;
                int rw = Math.Min(Math.Max(16, s.Roi.Width), cam.SensorWidth - x) & ~1;
                int rh = Math.Min(Math.Max(16, s.Roi.Height), cam.SensorHeight - y) & ~1;
                int yFlip = Math.Max(0, cam.SensorHeight - y - rh) & ~1;
                if (rw >= 16 && rh >= 16 && sdk.put_ROI((uint)x, (uint)yFlip, (uint)rw, (uint)rh)) {
                    w = rw;
                    h = rh;
                    roi = true;
                } else {
                    Info?.Invoke($"Zone {s.Roi} refusée par la caméra : plein capteur.");
                }
            }
            if (!roi) sdk.put_ROI(0, 0, 0, 0);

            int ew = (w / bin) & ~1, eh = (h / bin) & ~1;
            Logger.Info($"Pianeta : {cam.Brand}, vidéo {ew} × {eh}, binning {bin}, {(transport16 ? cam.NativeBits + " bits" : "8 bits")}" +
                        (roi ? $", zone {s.Roi}" : ", plein capteur"));
            return new FormatResult(ew, eh, bin, transport16, roi);
        }

        /// <summary>Gain, pose (µs) et vitesse de lecture ; tous changent pendant la vidéo. Vrai si l'image change.</summary>
        private bool ApplyControls(CaptureSettings s, CaptureSettings previous, SavedState saved) {
            var sdk = cam.Sdk;
            bool changed = false;
            if (s.Gain >= 0 && (previous == null || s.Gain != previous.Gain)) {
                int max = cam.GainMax > 0 ? cam.GainMax : ushort.MaxValue;
                var g = (ushort)Math.Max(cam.GainMin, Math.Min(max, s.Gain));
                try { if (!sdk.put_ExpoAGain(g)) Info?.Invoke($"Gain {g} refusé par la caméra."); } catch (Exception ex) { Logger.Warning($"Pianeta : gain {g} : {ex.Message}"); }
                changed = true;
            }
            if (previous == null || Math.Abs(s.ExposureMs - previous.ExposureMs) > 1e-9) {
                double us = Math.Round(s.ExposureMs * 1000.0);
                if (cam.ExposureMaxUs > 0) us = Math.Min(us, cam.ExposureMaxUs);
                us = Math.Max(Math.Max(1.0, (double)cam.ExposureMinUs), us);
                try { if (!sdk.put_ExpoTime((uint)us)) Info?.Invoke($"Pose de {s.ExposureMs:0.###} ms refusée par la caméra."); } catch (Exception ex) { Logger.Warning($"Pianeta : pose {us} µs : {ex.Message}"); }
                changed = true;
            }
            if (cam.MaxSpeed > 0 && (previous == null || s.HighSpeed != previous.HighSpeed)) {
                ushort speed = s.HighSpeed ? (ushort)Math.Min(cam.MaxSpeed, ushort.MaxValue) : saved.HasSpeed ? saved.Speed : (ushort)0;
                if (s.HighSpeed || saved.HasSpeed) {
                    try { if (!sdk.put_Speed(speed)) Logger.Warning($"Pianeta : {cam.Brand}, vitesse {speed} refusée"); } catch (Exception) { }
                }
            }
            return changed;
        }

        // --- Conversions (vectorisées : elles se font sur le fil de lecture, pour chaque image) ---

        /// <summary>Cadrage des données 16 bits : sur les poids forts si les bits de poids faible sont toujours nuls.</summary>
        private void DetectAlignment(ReadOnlySpan<ushort> px) {
            int shift = 16 - cam.NativeBits;
            if (shift <= 0) { msbAligned = true; return; }
            int step = Math.Max(1, px.Length / 100000);
            int or = 0;
            for (int i = 0; i < px.Length; i += step) or |= px[i];
            if (or == 0) return;   // image noire : on décidera sur la suivante
            msbAligned = (or & ((1 << shift) - 1)) == 0;
            Logger.Info($"Pianeta : {cam.Brand}, données 16 bits cadrées sur les poids {(msbAligned == true ? "forts" : "faibles")} " +
                        $"({cam.NativeBits} bits utiles)");
        }

        private static void ShiftLeft(Span<ushort> px, int shift) {
            if (shift <= 0) return;
            int i = 0, n = px.Length;
            if (Vector.IsHardwareAccelerated) {
                int vs = Vector<ushort>.Count;
                for (; i <= n - vs; i += vs) {
                    var v = new Vector<ushort>(px.Slice(i, vs));
                    Vector.ShiftLeft(v, shift).CopyTo(px.Slice(i, vs));
                }
            }
            for (; i < n; i++) px[i] = (ushort)(px[i] << shift);
        }

        private static void Narrow(ReadOnlySpan<ushort> src, Span<byte> dst, int shift) {
            int n = Math.Min(src.Length, dst.Length), i = 0;
            if (Vector.IsHardwareAccelerated) {
                int vs = Vector<ushort>.Count, vb = Vector<byte>.Count;
                var max = new Vector<ushort>(255);
                for (; i <= n - vb; i += vb) {
                    var lo = Vector.Min(Vector.ShiftRightLogical(new Vector<ushort>(src.Slice(i, vs)), shift), max);
                    var hi = Vector.Min(Vector.ShiftRightLogical(new Vector<ushort>(src.Slice(i + vs, vs)), shift), max);
                    Vector.Narrow(lo, hi).CopyTo(dst.Slice(i, vb));
                }
            }
            for (; i < n; i++) {
                int v = src[i] >> shift;
                dst[i] = (byte)(v > 255 ? 255 : v);
            }
        }

        // --- Affichage : copie brute sur le fil de lecture, conversion et traitement sur un autre fil ---
        private byte[] displayRaw;
        private int displayBusy;

        private void OfferDisplay(ReadOnlySpan<byte> data, int width, int height, bool raw16, CaptureSettings s, int settled, long t1) {
            int bytes = width * height * (raw16 ? 2 : 1);
            if (data.Length < bytes) return;
            if (displayRaw == null || displayRaw.Length < bytes) displayRaw = new byte[bytes];
            data.Slice(0, bytes).CopyTo(displayRaw);
            RecordCopy(t1, Stopwatch.GetTimestamp());
            long index;
            lock (statsLock) { index = frameCount; }
            var raw = displayRaw;
            Volatile.Write(ref displayBusy, 1);
            Task.Run(() => {
                try {
                    var frame = FrameCopy.ToFrame(raw, width, height, raw16, s);
                    frame.SettledFrames = settled;
                    frame.Index = index;
                    FrameReady?.Invoke(frame);
                } catch (Exception ex) {
                    Logger.Error(ex);
                } finally {
                    Volatile.Write(ref displayBusy, 0);
                }
            });
        }

        // --- État laissé par NINA, rétabli à la fin ---

        private sealed class SavedState {
            public int Trigger = NoValue, BitDepth = NoValue, Binning = NoValue, FrameRate = NoValue;
            public bool HasGain, HasSpeed;
            public ushort Gain, Speed;
        }

        private SavedState Save() {
            var s = new SavedState {
                Trigger = ReadOption(ToupTekAlikeOption.OPTION_TRIGGER),
                BitDepth = ReadOption(ToupTekAlikeOption.OPTION_BITDEPTH),
                Binning = ReadOption(ToupTekAlikeOption.OPTION_BINNING),
                FrameRate = ReadOption(ToupTekAlikeOption.OPTION_FRAMERATE)
            };
            try { if (cam.Sdk.get_ExpoAGain(out ushort g)) { s.Gain = g; s.HasGain = true; } } catch (Exception) { }
            try { ushort sp = ushort.MaxValue; cam.Sdk.get_Speed(out sp); if (sp != ushort.MaxValue) { s.Speed = sp; s.HasSpeed = true; } } catch (Exception) { }
            return s;
        }

        /// <summary>
        /// Mode déclenché, profondeur 16 bits, binning et zone tels que NINA les attend (sa prochaine lecture d'image se fait
        /// dans un tableau taillé d'après eux), puis cadence, gain et vitesse d'avant la vidéo.
        /// </summary>
        private void Restore(SavedState s) {
            var sdk = cam.Sdk;
            try {
                // mode déclenché et haute profondeur : ce que NINA règle à la connexion et ne change jamais ensuite
                PutOption(ToupTekAlikeOption.OPTION_TRIGGER, 1);
                if (PutOption(ToupTekAlikeOption.OPTION_BITDEPTH, 1)) depth16 = true;
                int b = s.Binning & 0x3f;
                if (s.Binning > 0 && s.Binning < 0x100 && b >= 1 && b <= 8) PutOption(ToupTekAlikeOption.OPTION_BINNING, s.Binning);
                else PutOption(ToupTekAlikeOption.OPTION_BINNING, 1);
                var r = cam.NinaRoi();
                bool ok = r.HasValue ? sdk.put_ROI((uint)r.Value.X, (uint)r.Value.Y, (uint)r.Value.Width, (uint)r.Value.Height) : sdk.put_ROI(0, 0, 0, 0);
                if (!ok) Logger.Warning($"Pianeta : {cam.Brand}, zone de NINA non rétablie");
                if (s.FrameRate != NoValue && s.FrameRate != 0) PutOption(ToupTekAlikeOption.OPTION_FRAMERATE, s.FrameRate);
                if (s.HasGain) sdk.put_ExpoAGain(s.Gain);
                if (s.HasSpeed) sdk.put_Speed(s.Speed);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état {cam.Brand} non rétabli entièrement ({ex.Message})");
            }
        }
    }
}
