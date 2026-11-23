using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Zwo {

    /// <summary>
    /// Voie rapide ZWO (jalon 2) : mode vidéo du SDK sur la caméra que NINA a déjà ouverte, sans la déconnecter.
    /// Toutes les images sont lues (pour compter le débit réel et, au jalon 3, les enregistrer) ; 30 par seconde au plus
    /// sont copiées pour l'affichage. Gain, pose et bande passante changent à chaud ; zone, binning, format et haute vitesse
    /// imposent un court arrêt de la vidéo. À la fin, la zone, le format et les réglages d'origine sont rétablis.
    /// </summary>
    internal sealed class ZwoVideoEngine : IPreviewEngine {

        private readonly ZwoCamera cam;
        private readonly Func<bool> ninaBusy;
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

        public event Action<Frame> FrameReady;
        public event Action<string> Ended;
        public event Action<string> Info;

        private volatile IFrameRecorder recorder;
        public IFrameRecorder Recorder { get => recorder; set => recorder = value; }

        public ZwoVideoEngine(ZwoCamera camera, Func<bool> ninaBusy) {
            cam = camera;
            this.ninaBusy = ninaBusy;
        }

        public bool IsRunning => loopTask != null && !loopTask.IsCompleted;

        public void Start(CaptureSettings settings) {
            if (IsRunning) return;
            Update(settings);
            lock (statsLock) { frameTicks.Clear(); waitTimes.Clear(); copyTimes.Clear(); frameCount = 0; dropped = 0; }
            cts = new CancellationTokenSource();
            var token = cts.Token;
            // fil dédié : ASIGetVideoData est bloquant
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

        private void Run(CancellationToken token) {
            int id = cam.Id;
            string endReason = null;
            bool videoOn = false;
            IntPtr buffer = IntPtr.Zero;
            var saved = Save();

            try {
                long maxBytes = (long)cam.Info.MaxWidth * cam.Info.MaxHeight * 2;
                buffer = Marshal.AllocHGlobal(new IntPtr(maxBytes));

                CaptureSettings current = null;
                int appliedVersion = -1;
                int width = 0, height = 0;
                bool raw16 = false;
                long lastCopy = 0, lastCheck = Stopwatch.GetTimestamp();
                int errors = 0, timeouts = 0;
                int sinceChange = 0;   // images reçues depuis le dernier changement de réglage

                while (!token.IsCancellationRequested) {
                    int version = Volatile.Read(ref pendingVersion);
                    if (version != appliedVersion) {
                        var next = Volatile.Read(ref pending);
                        bool restart = current == null || next.Binning != current.Binning || !RoiRect.Same(next.Roi, current.Roi) ||
                                       next.Raw16 != current.Raw16 || next.HighSpeed != current.HighSpeed;
                        if (restart) {
                            if (videoOn) { AsiSdk.ASIStopVideoCapture(id); videoOn = false; }
                            (width, height) = ApplyFormat(next);
                            raw16 = next.Raw16;
                        }
                        bool changed = ApplyControls(next, current) || restart;
                        if (changed) sinceChange = 0;
                        current = next;
                        appliedVersion = version;
                        if (!videoOn) {
                            Check(AsiSdk.ASIStartVideoCapture(id), "démarrage de la vidéo");
                            videoOn = true;
                            SetMode($"vidéo SDK ZWO {(raw16 ? "RAW16" : "RAW8")}{(cam.Has(AsiControl.HighSpeedMode) && current.HighSpeed ? " haute vitesse" : "")}");
                        }
                    }

                    int bytes = width * height * (raw16 ? 2 : 1);
                    int waitMs = (int)Math.Min(60000, current.ExposureMs * 2 + 500);
                    long t0 = Stopwatch.GetTimestamp();
                    var err = AsiSdk.ASIGetVideoData(id, buffer, bytes, waitMs);
                    long t1 = Stopwatch.GetTimestamp();

                    if (err == AsiError.Success) {
                        errors = 0;
                        timeouts = 0;
                        if (sinceChange < int.MaxValue) sinceChange++;
                        Record(t0, t1, width, height);
                        // enregistrement : toutes les images
                        var rec = recorder;
                        if (rec != null) Push(rec, buffer, bytes, DateTime.UtcNow);
                        // affichage : 30 images par seconde au plus, préparées hors du fil de lecture (0.9.5)
                        if (t1 - lastCopy >= Stopwatch.Frequency / 30 && Volatile.Read(ref displayBusy) == 0) {
                            lastCopy = t1;
                            OfferDisplay(buffer, width, height, raw16, current, sinceChange, t1);
                        }
                    } else if (err == AsiError.Timeout) {
                        timeouts++;
                        if (timeouts == 5) Info?.Invoke("La caméra n'envoie pas d'image (délai dépassé)…");
                        if (timeouts >= 20) { endReason = "La caméra n'envoie plus d'image."; break; }
                    } else {
                        errors++;
                        Logger.Warning($"Pianeta : ASIGetVideoData : {err}");
                        if (errors >= 3) { endReason = $"Erreur du pilote ZWO : {AsiSdk.Describe(err)}."; break; }
                        Thread.Sleep(100);
                    }

                    // Deux fois par seconde : images perdues selon le SDK, et NINA qui voudrait la caméra
                    if (t1 - lastCheck > Stopwatch.Frequency / 2) {
                        lastCheck = t1;
                        if (AsiSdk.ASIGetDroppedFrames(id, out int d) == AsiError.Success) lock (statsLock) { dropped = d; }
                        if (ninaBusy != null && ninaBusy()) { endReason = "NINA demande la caméra (séquence, mise au point…) : vidéo arrêtée."; break; }
                    }
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                endReason = $"Erreur : {ex.Message}";
            } finally {
                if (videoOn) { try { AsiSdk.ASIStopVideoCapture(id); } catch (Exception) { } }
                Restore(saved);
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                SetMode("");
                try { Ended?.Invoke(endReason); } catch (Exception) { }
            }
        }

        private static void Check(AsiError e, string what) {
            if (e != AsiError.Success) throw new InvalidOperationException($"{what} : {AsiSdk.Describe(e)}");
        }

        /// <summary>Zone, binning, format et haute vitesse ; renvoie la taille réellement appliquée (pixels binnés).</summary>
        private (int Width, int Height) ApplyFormat(CaptureSettings s) {
            int id = cam.Id;
            int bin = Math.Max(1, s.Binning);
            if (!cam.SupportsBin(bin)) { Info?.Invoke($"Binning {bin}×{bin} non géré : 1×1."); bin = 1; }

            int x, y, w, h;
            if (s.Roi != null) { x = s.Roi.X / bin; y = s.Roi.Y / bin; w = s.Roi.Width / bin; h = s.Roi.Height / bin; }
            else { x = 0; y = 0; w = cam.Info.MaxWidth / bin; h = cam.Info.MaxHeight / bin; }
            w -= w % 8; h -= h % 2; x -= x % 2; y -= y % 2;

            if (cam.Has(AsiControl.HighSpeedMode)) AsiSdk.ASISetControlValue(id, AsiControl.HighSpeedMode, s.HighSpeed ? 1 : 0, 0);
            Check(AsiSdk.ASISetROIFormat(id, w, h, bin, s.Raw16 ? AsiImgType.Raw16 : AsiImgType.Raw8), "zone et format");
            Check(AsiSdk.ASISetStartPos(id, x, y), "position de la zone");
            if (AsiSdk.ASIGetROIFormat(id, out int rw, out int rh, out _, out _) == AsiError.Success) { w = rw; h = rh; }
            return (w, h);
        }

        /// <summary>Gain, pose, bande passante USB et gamma : appliqués à chaud. Renvoie vrai si un réglage de l'image a changé.</summary>
        private bool ApplyControls(CaptureSettings s, CaptureSettings previous) {
            int id = cam.Id;
            bool changed = false;
            if (s.Gain >= 0 && (previous == null || s.Gain != previous.Gain)) { Set(id, AsiControl.Gain, s.Gain); changed = true; }
            if (previous == null || Math.Abs(s.ExposureMs - previous.ExposureMs) > 1e-9) { Set(id, AsiControl.Exposure, (int)Math.Round(s.ExposureMs * 1000.0)); changed = true; }
            if (s.UsbBandwidth >= 0 && (previous == null || s.UsbBandwidth != previous.UsbBandwidth)) Set(id, AsiControl.BandwidthOverload, s.UsbBandwidth);
            if (s.Gamma >= 0 && (previous == null || s.Gamma != previous.Gamma)) { Set(id, AsiControl.Gamma, s.Gamma); changed = true; }
            return changed;
        }

        private void Set(int id, AsiControl control, int value) {
            if (!cam.Caps.TryGetValue(control, out var caps)) return;
            int v = Math.Max(caps.MinValue, Math.Min(caps.MaxValue, value));
            var e = AsiSdk.ASISetControlValue(id, control, v, 0);
            if (e != AsiError.Success) Info?.Invoke($"Réglage {control} refusé : {AsiSdk.Describe(e)}");
        }

        private static unsafe void Push(IFrameRecorder rec, IntPtr buffer, int bytes, DateTime utc) {
            try { rec.Push(new ReadOnlySpan<byte>((void*)buffer, bytes), utc); } catch (Exception ex) { Logger.Error(ex); }
        }

        // --- Affichage (0.9.5) : le fil de lecture ne fait qu'une copie brute ; la conversion en 16 bits et le traitement
        //     de l'image (FrameReady) se font sur un autre fil, une image à la fois (les suivantes attendent leur tour ou passent).
        private byte[] displayRaw;
        private int displayBusy;

        private unsafe void OfferDisplay(IntPtr buffer, int width, int height, bool raw16, CaptureSettings s, int settled, long t1) {
            int bytes = width * height * (raw16 ? 2 : 1);
            if (displayRaw == null || displayRaw.Length < bytes) displayRaw = new byte[bytes];
            fixed (byte* d = displayRaw) Buffer.MemoryCopy((void*)buffer, d, bytes, bytes);
            RecordCopy(t1, Stopwatch.GetTimestamp());
            long index;
            lock (statsLock) { index = frameCount; }
            var data = displayRaw;
            Volatile.Write(ref displayBusy, 1);
            Task.Run(() => {
                try {
                    var frame = FrameCopy.ToFrame(data, width, height, raw16, s);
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

        // --- État d'origine de la caméra, rétabli à la fin ---

        private sealed class SavedState {
            public bool HasFormat;
            public int Width, Height, Bin;
            public AsiImgType Type;
            public bool HasPos;
            public int X, Y;
            public readonly Dictionary<AsiControl, (int Value, int Auto)> Controls = new Dictionary<AsiControl, (int, int)>();
        }

        private static readonly AsiControl[] SavedControls = { AsiControl.Gain, AsiControl.Exposure, AsiControl.BandwidthOverload, AsiControl.HighSpeedMode, AsiControl.Gamma };

        private SavedState Save() {
            var s = new SavedState();
            int id = cam.Id;
            try {
                s.HasFormat = AsiSdk.ASIGetROIFormat(id, out s.Width, out s.Height, out s.Bin, out s.Type) == AsiError.Success;
                s.HasPos = AsiSdk.ASIGetStartPos(id, out s.X, out s.Y) == AsiError.Success;
                foreach (var c in SavedControls) {
                    if (cam.Has(c) && AsiSdk.ASIGetControlValue(id, c, out int v, out int a) == AsiError.Success) s.Controls[c] = (v, a);
                }
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état ZWO non lu ({ex.Message})");
            }
            return s;
        }

        private void Restore(SavedState s) {
            int id = cam.Id;
            try {
                foreach (var kv in s.Controls) AsiSdk.ASISetControlValue(id, kv.Key, kv.Value.Value, kv.Value.Auto);
                if (s.HasFormat) AsiSdk.ASISetROIFormat(id, s.Width, s.Height, s.Bin, s.Type);
                if (s.HasPos) AsiSdk.ASISetStartPos(id, s.X, s.Y);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état ZWO non rétabli entièrement ({ex.Message})");
            }
        }
    }
}
