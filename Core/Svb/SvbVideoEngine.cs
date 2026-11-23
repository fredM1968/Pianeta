using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Svb {

    /// <summary>
    /// Voie rapide SVBony (0.9.4, sur le modèle de la voie ZWO du jalon 2) : vidéo libre du SDK (mode normal) sur la caméra
    /// que NINA a déjà ouverte, sans la déconnecter. NINA, lui, fait ses poses en mode « déclenchement logiciel » : le mode,
    /// la zone, le format et les réglages sont rétablis à la fin, ainsi que le flux de NINA s'il tournait.
    /// Débits mesurés par d'autres sur la SV605CC en vidéo libre : 116 i/s en 640 × 480, 20 i/s en plein capteur (limite du
    /// capteur) ; en poses déclenchées une à une, 32 et 6,6 i/s.
    /// Gain et pose changent à chaud ; zone, binning, format et vitesse imposent un court arrêt de la vidéo.
    /// </summary>
    internal sealed class SvbVideoEngine : IPreviewEngine {

        private readonly SvbCamera cam;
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

        public SvbVideoEngine(SvbCamera camera, Func<bool> ninaBusy) {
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
            // fil dédié : SVBGetVideoData est bloquant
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
            bool videoOn = false, ninaStream = false;
            IntPtr buffer = IntPtr.Zero;
            SavedState saved = null;

            try {
                long maxBytes = (long)cam.Property.MaxWidth * cam.Property.MaxHeight * 2;
                buffer = Marshal.AllocHGlobal(new IntPtr(maxBytes));

                // Flux de NINA en cours ? (en déclenchement logiciel, une lecture sans déclenchement répond « délai dépassé »)
                var probe = SvbSdk.SVBGetVideoData(id, buffer, (int)Math.Min(int.MaxValue, maxBytes), 1);
                ninaStream = probe == SvbError.Success || probe == SvbError.Timeout;
                SvbSdk.SVBStopVideoCapture(id);
                saved = Save();
                Logger.Info($"Pianeta : voie rapide SVBony, état de NINA : mode {saved.Mode}, flux {(ninaStream ? "en cours" : "arrêté")} ({probe})");
                if (!saved.HasMode || saved.Mode != SvbCameraMode.Normal)
                    Check(SvbSdk.SVBSetCameraMode(id, SvbCameraMode.Normal), "passage en vidéo libre");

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
                            if (videoOn) { SvbSdk.SVBStopVideoCapture(id); videoOn = false; }
                            (width, height, raw16) = ApplyFormat(next);
                        }
                        bool changed = ApplyControls(next, current) || restart;
                        if (changed) sinceChange = 0;
                        current = next;
                        appliedVersion = version;
                        if (!videoOn) {
                            Check(SvbSdk.SVBStartVideoCapture(id), "démarrage de la vidéo");
                            videoOn = true;
                            SetMode($"vidéo SDK SVBony {(raw16 ? "RAW16" : "RAW8")}{(cam.Has(SvbControl.FrameSpeedMode) ? (current.HighSpeed ? " vitesse haute" : " vitesse moyenne") : "")}");
                        }
                    }

                    int bytes = width * height * (raw16 ? 2 : 1);
                    int waitMs = (int)Math.Min(60000, current.ExposureMs * 2 + 1000);
                    long t0 = Stopwatch.GetTimestamp();
                    var err = SvbSdk.SVBGetVideoData(id, buffer, bytes, waitMs);
                    long t1 = Stopwatch.GetTimestamp();

                    if (err == SvbError.Success) {
                        errors = 0;
                        timeouts = 0;
                        if (sinceChange < int.MaxValue) sinceChange++;
                        Record(t0, t1, width, height);
                        var rec = recorder;
                        if (rec != null) Push(rec, buffer, bytes, DateTime.UtcNow);
                        // affichage : 30 images par seconde au plus, préparées hors du fil de lecture (0.9.5)
                        if (t1 - lastCopy >= Stopwatch.Frequency / 30 && Volatile.Read(ref displayBusy) == 0) {
                            lastCopy = t1;
                            OfferDisplay(buffer, width, height, raw16, current, sinceChange, t1);
                        }
                    } else if (err == SvbError.Timeout) {
                        timeouts++;
                        if (timeouts == 5) Info?.Invoke("La caméra n'envoie pas d'image (délai dépassé)…");
                        if (timeouts >= 20) { endReason = "La caméra n'envoie plus d'image."; break; }
                    } else {
                        errors++;
                        Logger.Warning($"Pianeta : SVBGetVideoData : {err}");
                        if (errors >= 3) { endReason = $"Erreur du pilote SVBony : {SvbSdk.Describe(err)}."; break; }
                        Thread.Sleep(100);
                    }

                    // Deux fois par seconde : images perdues selon le SDK, et NINA qui voudrait la caméra
                    if (t1 - lastCheck > Stopwatch.Frequency / 2) {
                        lastCheck = t1;
                        if (SvbSdk.SVBGetDroppedFrames(id, out int d) == SvbError.Success) lock (statsLock) { dropped = d; }
                        if (ninaBusy != null && ninaBusy()) { endReason = "NINA demande la caméra (séquence, mise au point…) : vidéo arrêtée."; break; }
                    }
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                endReason = $"Erreur : {ex.Message}";
            } finally {
                try { SvbSdk.SVBStopVideoCapture(id); } catch (Exception) { }
                if (saved != null) Restore(saved, ninaStream);
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                SetMode("");
                try { Ended?.Invoke(endReason); } catch (Exception) { }
            }
        }

        private static void Check(SvbError e, string what) {
            if (e != SvbError.Success) throw new InvalidOperationException($"{what} : {SvbSdk.Describe(e)}");
        }

        private static bool exUnavailable;   // SDK sans SVBSetROIFormatEx / SVBGetROIFormatEx

        /// <summary>Zone, binning (moyenne des pixels, comme NINA), format et vitesse ; renvoie la taille appliquée et le format.</summary>
        private (int Width, int Height, bool Raw16) ApplyFormat(CaptureSettings s) {
            int id = cam.Id;
            int bin = Math.Max(1, s.Binning);
            if (!cam.SupportsBin(bin)) { Info?.Invoke($"Binning {bin}×{bin} non géré : 1×1."); bin = 1; }

            int x, y, w, h;
            if (s.Roi != null) { x = s.Roi.X / bin; y = s.Roi.Y / bin; w = s.Roi.Width / bin; h = s.Roi.Height / bin; }
            else { x = 0; y = 0; w = cam.Property.MaxWidth / bin; h = cam.Property.MaxHeight / bin; }
            w -= w % 8; h -= h % 2; x -= x % 2; y -= y % 2;

            bool raw16 = s.Raw16;
            if (raw16 && !cam.SupportsFormat(SvbImgType.Raw16)) { Info?.Invoke("16 bits non proposé par la caméra : 8 bits."); raw16 = false; }
            if (cam.Has(SvbControl.FrameSpeedMode) && cam.Caps.TryGetValue(SvbControl.FrameSpeedMode, out var sp)) {
                int v = s.HighSpeed ? sp.MaxValue : Math.Min(sp.MaxValue, Math.Max(sp.MinValue, 1));   // 0 lente, 1 moyenne, 2 haute
                SvbSdk.SVBSetControlValue(id, SvbControl.FrameSpeedMode, v, 0);
            }
            Check(SvbSdk.SVBSetOutputImageType(id, raw16 ? SvbImgType.Raw16 : SvbImgType.Raw8), "format");
            SvbError e;
            if (!exUnavailable) {
                try { e = SvbSdk.SVBSetROIFormatEx(id, x, y, w, h, bin, 0); }
                catch (EntryPointNotFoundException) { exUnavailable = true; e = SvbSdk.SVBSetROIFormat(id, x, y, w, h, bin); }
            } else {
                e = SvbSdk.SVBSetROIFormat(id, x, y, w, h, bin);
            }
            Check(e, "zone");
            if (SvbSdk.SVBGetROIFormat(id, out _, out _, out int rw, out int rh, out _) == SvbError.Success) { w = rw; h = rh; }
            return (w, h, raw16);
        }

        /// <summary>Gain et pose (µs), sans automatisme, à chaud ; gamma de la caméra laissé neutre. Vrai si l'image change.</summary>
        private bool ApplyControls(CaptureSettings s, CaptureSettings previous) {
            int id = cam.Id;
            bool changed = false;
            if (previous == null && cam.Caps.TryGetValue(SvbControl.Gamma, out var gm)) {
                // gamma 100 = données linéaires (sinon la valeur par défaut de la caméra)
                int neutral = gm.MinValue <= 100 && gm.MaxValue >= 100 ? 100 : gm.DefaultValue;
                Set(id, SvbControl.Gamma, neutral);
            }
            if (s.Gain >= 0 && (previous == null || s.Gain != previous.Gain)) { Set(id, SvbControl.Gain, s.Gain); changed = true; }
            if (previous == null || Math.Abs(s.ExposureMs - previous.ExposureMs) > 1e-9) { Set(id, SvbControl.Exposure, (int)Math.Round(s.ExposureMs * 1000.0)); changed = true; }
            return changed;
        }

        private void Set(int id, SvbControl control, int value) {
            if (!cam.Caps.TryGetValue(control, out var caps)) return;
            int v = Math.Max(caps.MinValue, Math.Min(caps.MaxValue, value));
            var e = SvbSdk.SVBSetControlValue(id, control, v, 0);
            if (e != SvbError.Success) Info?.Invoke($"Réglage {control} refusé : {SvbSdk.Describe(e)}");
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

        // --- État laissé par NINA, rétabli à la fin ---

        private sealed class SavedState {
            public bool HasMode;
            public SvbCameraMode Mode;
            public bool HasRoi, RoiEx;
            public int X, Y, Width, Height, Bin, BinMode;
            public bool HasType;
            public SvbImgType Type;
            public readonly Dictionary<SvbControl, (int Value, int Auto)> Controls = new Dictionary<SvbControl, (int, int)>();
        }

        private static readonly SvbControl[] SavedControls = { SvbControl.Gain, SvbControl.Exposure, SvbControl.Gamma, SvbControl.FrameSpeedMode };

        private SavedState Save() {
            var s = new SavedState();
            int id = cam.Id;
            try {
                s.HasMode = SvbSdk.SVBGetCameraMode(id, out s.Mode) == SvbError.Success;
                if (!exUnavailable) {
                    try {
                        s.HasRoi = s.RoiEx = SvbSdk.SVBGetROIFormatEx(id, out s.X, out s.Y, out s.Width, out s.Height, out s.Bin, out s.BinMode) == SvbError.Success;
                    } catch (EntryPointNotFoundException) { exUnavailable = true; }
                }
                if (!s.HasRoi) s.HasRoi = SvbSdk.SVBGetROIFormat(id, out s.X, out s.Y, out s.Width, out s.Height, out s.Bin) == SvbError.Success;
                s.HasType = SvbSdk.SVBGetOutputImageType(id, out s.Type) == SvbError.Success;
                foreach (var c in SavedControls) {
                    if (cam.Has(c) && SvbSdk.SVBGetControlValue(id, c, out int v, out int a) == SvbError.Success) s.Controls[c] = (v, a);
                }
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état SVBony non lu ({ex.Message})");
            }
            return s;
        }

        private void Restore(SavedState s, bool restartStream) {
            int id = cam.Id;
            try {
                if (s.HasType) SvbSdk.SVBSetOutputImageType(id, s.Type);
                if (s.HasRoi) {
                    if (s.RoiEx) SvbSdk.SVBSetROIFormatEx(id, s.X, s.Y, s.Width, s.Height, s.Bin, s.BinMode);
                    else SvbSdk.SVBSetROIFormat(id, s.X, s.Y, s.Width, s.Height, s.Bin);
                }
                foreach (var kv in s.Controls) SvbSdk.SVBSetControlValue(id, kv.Key, kv.Value.Value, kv.Value.Auto);
                if (s.HasMode) SvbSdk.SVBSetCameraMode(id, s.Mode);
                // flux de NINA relancé s'il tournait avant (NINA le laisse tourner entre ses poses)
                if (restartStream) {
                    var e = SvbSdk.SVBStartVideoCapture(id);
                    if (e != SvbError.Success) Logger.Warning($"Pianeta : flux SVBony de NINA non relancé ({e})");
                }
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état SVBony non rétabli entièrement ({ex.Message})");
            }
        }
    }
}
