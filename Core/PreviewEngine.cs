using NINA.Core.Model.Equipment;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Model;
using NINA.Image.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core {

    /// <summary>Mesures de débit, lues par la fenêtre deux fois par seconde.</summary>
    internal sealed class EngineStats {
        public double CameraFps;
        public double AcquireMs;      // de la demande d'image à sa réception
        public double ConvertMs;      // conversion en tableau de pixels (ToImageData)
        public long Frames;
        public string Mode = "";
        public int Width;
        public int Height;
        /// <summary>Images perdues signalées par le SDK (-1 : inconnu, voie NINA).</summary>
        public long Dropped = -1;
    }

    /// <summary>
    /// Boucle d'aperçu sur la caméra de NINA (« voie NINA » du jalon 1) : mode vidéo du pilote (LiveView) quand il existe,
    /// sinon poses courtes en boucle. Les réglages sont appliqués entre deux images ; l'état initial de la caméra
    /// (binning, zone, gain) est rétabli à l'arrêt pour que NINA la retrouve telle qu'il l'a laissée.
    /// </summary>
    internal sealed class PreviewEngine : IPreviewEngine {

        private readonly ICamera camera;
        private CancellationTokenSource cts;
        private Task loopTask;

        private CaptureSettings pending;
        private int pendingVersion;

        private readonly object statsLock = new object();
        private readonly Queue<long> frameTicks = new Queue<long>();
        private readonly Queue<double> acquireTimes = new Queue<double>();
        private readonly Queue<double> convertTimes = new Queue<double>();
        private long frameCount;
        private string mode = "";
        private int lastWidth, lastHeight;

        // État de la caméra avant l'aperçu
        private object savedSubSample, savedX, savedY, savedW, savedH, savedBin;
        private int savedGain = int.MinValue;

        /// <summary>Nouvelle image (appelé sur le fil de capture).</summary>
        public event Action<Frame> FrameReady;

        /// <summary>Fin de la boucle, avec la raison (null pour un arrêt demandé).</summary>
        public event Action<string> Ended;

        /// <summary>Message d'information (changement de mode, réglage refusé…).</summary>
        public event Action<string> Info;

        private volatile IFrameRecorder recorder;
        public IFrameRecorder Recorder { get => recorder; set => recorder = value; }

        public PreviewEngine(ICamera camera) {
            this.camera = camera;
        }

        public bool IsRunning => loopTask != null && !loopTask.IsCompleted;

        public bool CanVideo => Reflect.Bool(Reflect.Get(camera, "CanShowLiveView"));

        public void Start(CaptureSettings settings) {
            if (IsRunning) return;
            Update(settings);
            lock (statsLock) { frameTicks.Clear(); acquireTimes.Clear(); convertTimes.Clear(); frameCount = 0; }
            cts = new CancellationTokenSource();
            var token = cts.Token;
            loopTask = Task.Run(() => LoopAsync(token));
        }

        /// <summary>Nouveaux réglages, pris en compte avant l'image suivante.</summary>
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

        /// <summary>Arrêt synchrone (fermeture de NINA).</summary>
        public void StopNow() {
            try { cts?.Cancel(); loopTask?.Wait(TimeSpan.FromSeconds(3)); } catch (Exception) { }
        }

        public EngineStats GetStats() {
            lock (statsLock) {
                var s = new EngineStats { Frames = frameCount, Mode = mode, Width = lastWidth, Height = lastHeight };
                if (frameTicks.Count >= 2) {
                    double seconds = (frameTicks.Last() - frameTicks.Peek()) / (double)Stopwatch.Frequency;
                    if (seconds > 0) s.CameraFps = (frameTicks.Count - 1) / seconds;
                }
                // plus d'image depuis 3 s : débit nul
                if (frameTicks.Count > 0 && (Stopwatch.GetTimestamp() - frameTicks.Last()) / (double)Stopwatch.Frequency > 3) s.CameraFps = 0;
                if (acquireTimes.Count > 0) s.AcquireMs = acquireTimes.Average();
                if (convertTimes.Count > 0) s.ConvertMs = convertTimes.Average();
                return s;
            }
        }

        private void Record(long t0, long t1, long t2, int w, int h) {
            lock (statsLock) {
                frameCount++;
                lastWidth = w;
                lastHeight = h;
                frameTicks.Enqueue(t2);
                while (frameTicks.Count > 2 && (t2 - frameTicks.Peek()) / (double)Stopwatch.Frequency > 2.0) frameTicks.Dequeue();
                acquireTimes.Enqueue((t1 - t0) * 1000.0 / Stopwatch.Frequency);
                convertTimes.Enqueue((t2 - t1) * 1000.0 / Stopwatch.Frequency);
                while (acquireTimes.Count > 30) acquireTimes.Dequeue();
                while (convertTimes.Count > 30) convertTimes.Dequeue();
            }
        }

        private void SetMode(string m) {
            lock (statsLock) { mode = m; }
        }

        private async Task LoopAsync(CancellationToken token) {
            string endReason = null;
            bool videoOn = false;
            bool videoFailed = false;
            int appliedVersion = -1;
            CaptureSettings current = null;
            int errors = 0;
            int sinceChange = 0;   // images reçues depuis le dernier changement de réglage

            SaveCameraState();
            try {
                while (!token.IsCancellationRequested) {
                    int version = Volatile.Read(ref pendingVersion);
                    if (version != appliedVersion) {
                        var next = Volatile.Read(ref pending);
                        bool restartVideo = current == null || next.Binning != current.Binning || !RoiRect.Same(next.Roi, current.Roi) ||
                                            Math.Abs(next.ExposureMs - current.ExposureMs) > 1e-9 || next.UseVideo != current.UseVideo;
                        if (videoOn && restartVideo) { StopVideo(); videoOn = false; }
                        Apply(next, current);
                        current = next;
                        appliedVersion = version;
                        sinceChange = 0;
                    }

                    double seconds = Math.Max(1e-6, current.ExposureMs / 1000.0);
                    var sequence = new CaptureSequence(seconds, CaptureSequence.ImageTypes.SNAPSHOT, new FilterInfo(),
                                                       new BinningMode((short)current.Binning, (short)current.Binning), 1);
                    bool wantVideo = current.UseVideo && !videoFailed && CanVideo;

                    long t0 = Stopwatch.GetTimestamp();
                    IExposureData data;
                    try {
                        if (wantVideo) {
                            if (!videoOn) {
                                try {
                                    Reflect.Call(camera, "StartLiveView", sequence);
                                    videoOn = true;
                                    SetMode("vidéo (LiveView du pilote)");
                                    Info?.Invoke("Mode vidéo du pilote actif.");
                                } catch (Exception ex) {
                                    videoFailed = true;
                                    Logger.Warning($"Pianeta : mode vidéo refusé par le pilote ({ex.Message}) : poses en boucle");
                                    Info?.Invoke($"Mode vidéo refusé par le pilote ({ex.Message}) : poses en boucle.");
                                    continue;
                                }
                            }
                            data = await Reflect.CallAsync(camera, "DownloadLiveView", token).ConfigureAwait(false) as IExposureData;
                        } else {
                            SetMode("poses en boucle");
                            await StartExposureWhenIdleAsync(sequence, seconds, token).ConfigureAwait(false);
                            await camera.WaitUntilExposureIsReady(token).ConfigureAwait(false);
                            data = await camera.DownloadExposure(token).ConfigureAwait(false);
                        }
                    } catch (OperationCanceledException) {
                        throw;
                    } catch (Exception ex) when (!token.IsCancellationRequested) {
                        errors++;
                        Logger.Error($"Pianeta : image non reçue ({ex.Message})");
                        Info?.Invoke($"Image non reçue : {ex.Message}");
                        if (videoOn) { StopVideo(); videoOn = false; }
                        if (errors >= 3) { endReason = $"Trois erreurs de suite : {ex.Message}"; break; }
                        await Task.Delay(500, token).ConfigureAwait(false);
                        continue;
                    }
                    if (data == null) {
                        errors++;
                        if (errors >= 3) { endReason = "La caméra ne renvoie pas d'image."; break; }
                        continue;
                    }

                    long t1 = Stopwatch.GetTimestamp();
                    var image = await data.ToImageData(null, token).ConfigureAwait(false);
                    long t2 = Stopwatch.GetTimestamp();
                    errors = 0;

                    var roi = current.Roi;
                    var frame = new Frame {
                        Pixels = image.Data.FlatArray,
                        Width = image.Properties.Width,
                        Height = image.Properties.Height,
                        BitDepth = SafeBitDepth(),
                        TimeUtc = DateTime.UtcNow,
                        ExposureMs = current.ExposureMs,
                        Gain = current.Gain,
                        SettledFrames = ++sinceChange,
                        SensorX = roi?.X ?? 0,
                        SensorY = roi?.Y ?? 0,
                        Binning = current.Binning
                    };
                    Record(t0, t1, t2, frame.Width, frame.Height);
                    var rec = recorder;
                    if (rec != null) PushFrame(rec, frame);
                    lock (statsLock) { frame.Index = frameCount; }
                    try { FrameReady?.Invoke(frame); } catch (Exception ex) { Logger.Error(ex); }
                }
            } catch (OperationCanceledException) {
                // arrêt demandé
            } catch (Exception) when (token.IsCancellationRequested) {
                // erreur du pilote pendant l'arrêt demandé : sans conséquence
            } catch (Exception ex) {
                Logger.Error(ex);
                endReason = $"Erreur : {ex.Message}";
            } finally {
                if (videoOn) StopVideo();
                else { try { camera.AbortExposure(); } catch (Exception) { /* aucune pose en cours */ } }
                RestoreCameraState();
                SetMode("");
                try { Ended?.Invoke(endReason); } catch (Exception) { }
            }
        }

        /// <summary>Enregistrement d'une image de la voie NINA (16 bits). Hors de la méthode asynchrone : un Span n'y est pas permis.</summary>
        private static void PushFrame(IFrameRecorder rec, Frame frame) {
            try { rec.Push(MemoryMarshal.AsBytes(frame.Pixels.AsSpan(0, frame.Width * frame.Height)), frame.TimeUtc); } catch (Exception ex) { Logger.Error(ex); }
        }

        private int SafeBitDepth() {
            try { return camera.BitDepth > 0 ? camera.BitDepth : 16; } catch (Exception) { return 16; }
        }

        private void StopVideo() {
            try { Reflect.Call(camera, "StopLiveView"); } catch (Exception ex) { Logger.Warning($"Pianeta : arrêt du mode vidéo : {ex.Message}"); }
        }

        /// <summary>Lance une pose ; si la caméra n'est pas encore au repos, annule et réessaie quelques secondes (repris d'Internal Guider).</summary>
        private async Task StartExposureWhenIdleAsync(CaptureSequence sequence, double exposure, CancellationToken token) {
            var limit = DateTime.UtcNow.AddSeconds(exposure + 8);
            while (true) {
                try {
                    camera.StartExposure(sequence);
                    return;
                } catch (Exception ex) when (DateTime.UtcNow < limit && !token.IsCancellationRequested &&
                                             ex.Message.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0) {
                    try { camera.AbortExposure(); } catch (Exception) { /* rien à annuler */ }
                    await Task.Delay(300, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Applique binning, zone et gain. Les coordonnées de zone sont en pixels non binnés, comme dans NINA.</summary>
        private void Apply(CaptureSettings next, CaptureSettings previous) {
            if (previous == null || next.Binning != previous.Binning) {
                bool ok = false;
                try { Reflect.Call(camera, "SetBinning", (short)next.Binning, (short)next.Binning); ok = true; } catch (Exception) { }
                if (!ok) ok = Reflect.Set(camera, "BinX", (short)next.Binning) & Reflect.Set(camera, "BinY", (short)next.Binning);
                if (!ok) Info?.Invoke($"Binning {next.Binning}×{next.Binning} refusé par la caméra.");
            }

            if (previous == null || !RoiRect.Same(next.Roi, previous.Roi)) {
                bool canSub = Reflect.Bool(Reflect.Get(camera, "CanSubSample"));
                if (next.Roi != null && canSub) {
                    Reflect.Set(camera, "SubSampleX", next.Roi.X);
                    Reflect.Set(camera, "SubSampleY", next.Roi.Y);
                    Reflect.Set(camera, "SubSampleWidth", next.Roi.Width);
                    Reflect.Set(camera, "SubSampleHeight", next.Roi.Height);
                    Reflect.Set(camera, "EnableSubSample", true);
                } else {
                    if (next.Roi != null) Info?.Invoke("Cette caméra ne gère pas de zone (ROI) : plein capteur.");
                    Reflect.Set(camera, "EnableSubSample", false);
                }
            }

            if (next.Gain >= 0 && (previous == null || next.Gain != previous.Gain)) {
                try {
                    if (camera.CanSetGain) {
                        int g = Math.Max(camera.GainMin, Math.Min(camera.GainMax, next.Gain));
                        if (camera.Gain != g) camera.Gain = g;
                    }
                } catch (Exception ex) {
                    Info?.Invoke($"Gain refusé : {ex.Message}");
                }
            }
        }

        private void SaveCameraState() {
            savedSubSample = Reflect.Get(camera, "EnableSubSample");
            savedX = Reflect.Get(camera, "SubSampleX");
            savedY = Reflect.Get(camera, "SubSampleY");
            savedW = Reflect.Get(camera, "SubSampleWidth");
            savedH = Reflect.Get(camera, "SubSampleHeight");
            savedBin = Reflect.Get(camera, "BinX");
            try { savedGain = camera.CanSetGain ? camera.Gain : int.MinValue; } catch (Exception) { savedGain = int.MinValue; }
        }

        private void RestoreCameraState() {
            try {
                if (savedBin != null) {
                    try { Reflect.Call(camera, "SetBinning", savedBin, savedBin); } catch (Exception) { Reflect.Set(camera, "BinX", savedBin); Reflect.Set(camera, "BinY", savedBin); }
                }
                if (savedX != null) Reflect.Set(camera, "SubSampleX", savedX);
                if (savedY != null) Reflect.Set(camera, "SubSampleY", savedY);
                if (savedW != null) Reflect.Set(camera, "SubSampleWidth", savedW);
                if (savedH != null) Reflect.Set(camera, "SubSampleHeight", savedH);
                if (savedSubSample != null) Reflect.Set(camera, "EnableSubSample", savedSubSample);
                if (savedGain != int.MinValue && camera.CanSetGain && camera.Gain != savedGain) camera.Gain = savedGain;
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état de la caméra non rétabli entièrement ({ex.Message})");
            }
        }
    }
}
