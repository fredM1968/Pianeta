using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core.Poa {

    /// <summary>
    /// 1.13.0 : voie rapide Player One, sur le modèle des voies ZWO et SVBony : vidéo continue du SDK (POAStartExposure avec
    /// « image unique » à faux, puis POAGetImageData pour chaque image) sur la caméra que NINA a déjà ouverte, sans la
    /// déconnecter. NINA fait ses poses une à une : une pose éventuellement en cours est arrêtée au départ ; à la fin, zone,
    /// binning, format et réglages sont rétablis tels que NINA les avait laissés.
    /// Gain, pose et bande passante USB changent à chaud (sinon court arrêt de la vidéo, si le SDK refuse pendant la vidéo) ;
    /// zone, binning et format imposent un court arrêt de la vidéo.
    /// Écrite sans caméra Player One sous la main : les messages du journal de NINA (« Pianeta : … Player One … ») servent au
    /// premier essai.
    /// </summary>
    internal sealed class PoaVideoEngine : IPreviewEngine {

        private readonly PoaCamera cam;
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

        public PoaVideoEngine(PoaCamera camera, Func<bool> ninaBusy) {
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
            // fil dédié : POAGetImageData est bloquant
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
            SavedState saved = null;

            try {
                long maxBytes = (long)cam.Props.MaxWidth * cam.Props.MaxHeight * 2;
                buffer = Marshal.AllocHGlobal(new IntPtr(maxBytes));

                // Pose de NINA en cours (vue en direct, ou pose oubliée) ? Arrêtée d'abord : le SDK refuse les changements de zone
                // et de format pendant une pose (POA_ERROR_EXPOSING).
                var stateErr = PoaSdk.POAGetCameraState(id, out var state);
                if (stateErr == PoaError.Ok && state == PoaCameraState.Exposing) PoaSdk.POAStopExposure(id);
                saved = Save();
                Logger.Info($"Pianeta : voie rapide Player One, état laissé par NINA : {(stateErr == PoaError.Ok ? state.ToString() : stateErr.ToString())}, " +
                            $"zone {saved.Width} × {saved.Height} en ({saved.X} ; {saved.Y}), binning {saved.Bin}, format {saved.Format}, " +
                            string.Join(", ", saved.Configs.Select(kv => $"{kv.Key} {Show(kv.Key, kv.Value.Value)}{(kv.Value.Auto == PoaBool.True ? " (auto)" : "")}")));
                Prepare();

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
                                       next.Raw16 != current.Raw16;
                        if (restart) {
                            if (videoOn) { PoaSdk.POAStopExposure(id); videoOn = false; }
                            (width, height, raw16) = ApplyFormat(next);
                        }
                        bool changed = ApplyControls(next, current, out bool refusedWhileRunning) || restart;
                        if (refusedWhileRunning && videoOn) {
                            // réglage refusé pendant la vidéo : arrêt, réglages, reprise
                            Logger.Info("Pianeta : Player One, réglage refusé pendant la vidéo : courte interruption pour l'appliquer");
                            PoaSdk.POAStopExposure(id);
                            videoOn = false;
                            ApplyControls(next, null, out _);
                            changed = true;
                        }
                        if (changed) sinceChange = 0;
                        current = next;
                        appliedVersion = version;
                        if (!videoOn) {
                            Check(PoaSdk.POAStartExposure(id, PoaBool.False), "démarrage de la vidéo");
                            videoOn = true;
                            SetMode($"vidéo SDK Player One {(raw16 ? "RAW16" : "RAW8")}");
                        }
                    }

                    int bytes = width * height * (raw16 ? 2 : 1);
                    int waitMs = (int)Math.Min(60000, current.ExposureMs * 2 + 500);
                    long t0 = Stopwatch.GetTimestamp();
                    var err = PoaSdk.POAGetImageData(id, buffer, bytes, waitMs);
                    long t1 = Stopwatch.GetTimestamp();

                    if (err == PoaError.Ok) {
                        errors = 0;
                        timeouts = 0;
                        if (sinceChange < int.MaxValue) sinceChange++;
                        Record(t0, t1, width, height);
                        // enregistrement : toutes les images
                        var rec = recorder;
                        if (rec != null) Push(rec, buffer, bytes, DateTime.UtcNow);
                        // affichage : 30 images par seconde au plus, préparées hors du fil de lecture
                        if (t1 - lastCopy >= Stopwatch.Frequency / 30 && Volatile.Read(ref displayBusy) == 0) {
                            lastCopy = t1;
                            OfferDisplay(buffer, width, height, raw16, current, sinceChange, t1);
                        }
                    } else if (err == PoaError.Timeout) {
                        timeouts++;
                        if (timeouts == 5) Info?.Invoke("La caméra n'envoie pas d'image (délai dépassé)…");
                        if (timeouts >= 20) { endReason = "La caméra n'envoie plus d'image."; break; }
                    } else {
                        errors++;
                        Logger.Warning($"Pianeta : POAGetImageData : {err} (zone {width} × {height}, {(raw16 ? "RAW16" : "RAW8")}, tampon {bytes} octets)");
                        if (errors >= 3) { endReason = $"Erreur du pilote Player One : {PoaSdk.Describe(err)}."; break; }
                        Thread.Sleep(100);
                    }

                    // Deux fois par seconde : images perdues selon le SDK, et NINA qui voudrait la caméra
                    if (t1 - lastCheck > Stopwatch.Frequency / 2) {
                        lastCheck = t1;
                        if (PoaSdk.POAGetDroppedImagesCount(id, out int d) == PoaError.Ok) lock (statsLock) { dropped = d; }
                        if (ninaBusy != null && ninaBusy()) { endReason = "NINA demande la caméra (séquence, mise au point…) : vidéo arrêtée."; break; }
                    }
                }
            } catch (Exception ex) {
                Logger.Error(ex);
                endReason = $"Erreur : {ex.Message}";
            } finally {
                if (videoOn) { try { PoaSdk.POAStopExposure(id); } catch (Exception) { } }
                if (saved != null) Restore(saved);
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                SetMode("");
                try { Ended?.Invoke(endReason); } catch (Exception) { }
            }
        }

        private static void Check(PoaError e, string what) {
            if (e != PoaError.Ok) throw new InvalidOperationException($"{what} : {PoaSdk.Describe(e)}");
        }

        /// <summary>
        /// Avant la vidéo : pas de limite de cadence, binning en moyenne (comme NINA et la voie SVBony : pas de saturation en
        /// 8 bits) et matrice de Bayer gardée en binning sur une caméra couleur. Rétablis à la fin avec le reste.
        /// </summary>
        private void Prepare() {
            int id = cam.Id;
            if (cam.CanWrite(PoaConfig.FrameLimit)) SetRaw(id, PoaConfig.FrameLimit, PoaConfigValue.OfInt(0));
            if (cam.CanWrite(PoaConfig.PixelBinSum)) SetRaw(id, PoaConfig.PixelBinSum, PoaConfigValue.OfBool(false));
            if (cam.CanWrite(PoaConfig.MonoBin)) SetRaw(id, PoaConfig.MonoBin, PoaConfigValue.OfBool(false));
        }

        /// <summary>Binning, format, puis zone (dans cet ordre : le binning change la zone) ; renvoie la taille appliquée et le format.</summary>
        private (int Width, int Height, bool Raw16) ApplyFormat(CaptureSettings s) {
            int id = cam.Id;
            int bin = Math.Max(1, s.Binning);
            if (!cam.SupportsBin(bin)) { Info?.Invoke($"Binning {bin}×{bin} non géré : 1×1."); bin = 1; }

            int x, y, w, h;
            if (s.Roi != null) { x = s.Roi.X / bin; y = s.Roi.Y / bin; w = s.Roi.Width / bin; h = s.Roi.Height / bin; }
            else { x = 0; y = 0; w = cam.Props.MaxWidth / bin; h = cam.Props.MaxHeight / bin; }
            w -= w % 8; h -= h % 2; x -= x % 2; y -= y % 2;

            bool raw16 = s.Raw16;
            if (raw16 && !cam.SupportsFormat(PoaImgFormat.Raw16)) { Info?.Invoke("16 bits non proposé par la caméra : 8 bits."); raw16 = false; }

            Check(PoaSdk.POASetImageBin(id, bin), "binning");
            Check(PoaSdk.POASetImageFormat(id, raw16 ? PoaImgFormat.Raw16 : PoaImgFormat.Raw8), "format");
            // origine d'abord : une nouvelle taille ne doit pas déborder du capteur depuis l'ancienne position
            PoaSdk.POASetImageStartPos(id, 0, 0);
            Check(PoaSdk.POASetImageSize(id, w, h), "taille de la zone");
            Check(PoaSdk.POASetImageStartPos(id, x, y), "position de la zone");
            if (PoaSdk.POAGetImageSize(id, out int rw, out int rh) == PoaError.Ok && rw > 0 && rh > 0) {
                if (rw != w || rh != h) Logger.Info($"Pianeta : Player One, zone demandée {w} × {h}, appliquée {rw} × {rh}");
                w = rw; h = rh;
            }
            if (PoaSdk.POAGetImageFormat(id, out var f) == PoaError.Ok && (f == PoaImgFormat.Raw16) != raw16) {
                Logger.Warning($"Pianeta : Player One, format demandé {(raw16 ? "RAW16" : "RAW8")}, appliqué {f}");
                raw16 = f == PoaImgFormat.Raw16;
            }
            return (w, h, raw16);
        }

        /// <summary>
        /// Gain, pose (µs) et bande passante USB, sans automatisme. Vrai si l'image change. refusedWhileRunning : le SDK a
        /// répondu « pose en cours » à un réglage (il faut alors arrêter la vidéo pour l'appliquer).
        /// </summary>
        private bool ApplyControls(CaptureSettings s, CaptureSettings previous, out bool refusedWhileRunning) {
            int id = cam.Id;
            bool changed = false, refused = false;
            void apply(PoaConfig c, int value) {
                if (SetInt(id, c, value) == PoaError.Exposing) refused = true;
            }
            if (s.Gain >= 0 && (previous == null || s.Gain != previous.Gain)) { apply(PoaConfig.Gain, s.Gain); changed = true; }
            if (previous == null || Math.Abs(s.ExposureMs - previous.ExposureMs) > 1e-9) { apply(PoaConfig.Exposure, (int)Math.Round(s.ExposureMs * 1000.0)); changed = true; }
            if (s.UsbBandwidth >= 0 && (previous == null || s.UsbBandwidth != previous.UsbBandwidth)) apply(PoaConfig.UsbBandwidthLimit, s.UsbBandwidth);
            refusedWhileRunning = refused;
            return changed;
        }

        /// <summary>
        /// Réglage numérique borné aux limites annoncées par le SDK (entier, ou réel si le SDK le déclare ainsi) ; sans effet si
        /// la caméra ne le propose pas ou ne permet pas de l'écrire.
        /// </summary>
        private PoaError SetInt(int id, PoaConfig config, int value) {
            if (!cam.Caps.TryGetValue(config, out var a) || a.IsWritable != PoaBool.True) return PoaError.Ok;
            PoaConfigValue v;
            if (a.ValueType == PoaValueType.Int) v = PoaConfigValue.OfInt(Math.Max(a.MinValue.IntValue, Math.Min(a.MaxValue.IntValue, value)));
            else if (a.ValueType == PoaValueType.Float) v = new PoaConfigValue { FloatValue = Math.Max(a.MinValue.FloatValue, Math.Min(a.MaxValue.FloatValue, value)) };
            else return PoaError.Ok;
            var e = PoaSdk.POASetConfig(id, config, v, PoaBool.False);
            if (e != PoaError.Ok && e != PoaError.Exposing) Info?.Invoke($"Réglage {config} refusé : {PoaSdk.Describe(e)}");
            return e;
        }

        private void SetRaw(int id, PoaConfig config, PoaConfigValue value) {
            var e = PoaSdk.POASetConfig(id, config, value, PoaBool.False);
            if (e != PoaError.Ok) Logger.Warning($"Pianeta : Player One, réglage {config} refusé ({e})");
        }

        private string Show(PoaConfig c, PoaConfigValue v) {
            if (!cam.Caps.TryGetValue(c, out var a)) return v.IntValue.ToString();
            switch (a.ValueType) {
                case PoaValueType.Float: return v.FloatValue.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                case PoaValueType.Bool: return v.BoolValue == PoaBool.True ? "oui" : "non";
                default: return v.IntValue.ToString();
            }
        }

        private static unsafe void Push(IFrameRecorder rec, IntPtr buffer, int bytes, DateTime utc) {
            try { rec.Push(new ReadOnlySpan<byte>((void*)buffer, bytes), utc); } catch (Exception ex) { Logger.Error(ex); }
        }

        // --- Affichage : le fil de lecture ne fait qu'une copie brute ; la conversion en 16 bits et le traitement de l'image
        //     (FrameReady) se font sur un autre fil, une image à la fois (les suivantes attendent leur tour ou passent).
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
            public bool HasBin, HasFormat, HasSize, HasPos;
            public int Bin, Width, Height, X, Y;
            public PoaImgFormat Format;
            public readonly Dictionary<PoaConfig, (PoaConfigValue Value, PoaBool Auto)> Configs = new Dictionary<PoaConfig, (PoaConfigValue, PoaBool)>();
        }

        private static readonly PoaConfig[] SavedConfigs = {
            PoaConfig.Exposure, PoaConfig.Gain, PoaConfig.UsbBandwidthLimit, PoaConfig.FrameLimit, PoaConfig.PixelBinSum, PoaConfig.MonoBin
        };

        private SavedState Save() {
            var s = new SavedState();
            int id = cam.Id;
            try {
                s.HasBin = PoaSdk.POAGetImageBin(id, out s.Bin) == PoaError.Ok;
                s.HasFormat = PoaSdk.POAGetImageFormat(id, out s.Format) == PoaError.Ok;
                s.HasSize = PoaSdk.POAGetImageSize(id, out s.Width, out s.Height) == PoaError.Ok;
                s.HasPos = PoaSdk.POAGetImageStartPos(id, out s.X, out s.Y) == PoaError.Ok;
                foreach (var c in SavedConfigs) {
                    if (cam.CanWrite(c) && PoaSdk.POAGetConfig(id, c, out var v, out var a) == PoaError.Ok) s.Configs[c] = (v, a);
                }
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état Player One non lu ({ex.Message})");
            }
            return s;
        }

        private void Restore(SavedState s) {
            int id = cam.Id;
            try {
                // même ordre qu'à l'application : binning, format, puis zone
                if (s.HasBin) PoaSdk.POASetImageBin(id, s.Bin);
                if (s.HasFormat) PoaSdk.POASetImageFormat(id, s.Format);
                if (s.HasSize) {
                    PoaSdk.POASetImageStartPos(id, 0, 0);
                    PoaSdk.POASetImageSize(id, s.Width, s.Height);
                }
                if (s.HasPos) PoaSdk.POASetImageStartPos(id, s.X, s.Y);
                foreach (var kv in s.Configs) {
                    var e = PoaSdk.POASetConfig(id, kv.Key, kv.Value.Value, kv.Value.Auto);
                    if (e != PoaError.Ok) Logger.Warning($"Pianeta : Player One, réglage {kv.Key} non rétabli ({e})");
                }
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : état Player One non rétabli entièrement ({ex.Message})");
            }
        }
    }
}
