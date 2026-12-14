using NINA.Core.Utility;
using NINA.Equipment.Interfaces;
using System;
using System.Globalization;
using System.Reflection;

namespace Pianeta.Core.Toup {

    /// <summary>
    /// 1.15.0 : caméra de la famille ToupTek déjà ouverte par NINA (Altair, ToupTek, Omegon, RisingCam, OGMA, MallinCam, et les
    /// SVBony récentes passées par le même pilote). NINA ne propose pas de vue en direct pour ces caméras (CanShowLiveView est
    /// toujours faux) : la voie NINA enchaîne des poses une à une.
    /// Le SDK de ces marques tient la caméra par un « handle » que NINA garde pour lui ; une seconde ouverture serait refusée.
    /// On reprend donc l'objet SDK de NINA lui-même (champ privé « sdk » du pilote ToupTekAlikeCamera, interface publique
    /// IToupTekAlikeCameraSDK), et le rappel par lequel le SDK annonce chaque image (champ « toupTekAlikeCallback » de
    /// l'adaptateur de marque). Lu dans NINA.Equipment 3.2.0.9001.
    /// </summary>
    internal sealed class ToupCamera {

        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Pilote de NINA (ToupTekAlikeCamera).</summary>
        public object Driver;
        public IToupTekAlikeCameraSDK Sdk;
        /// <summary>Champ de l'adaptateur de marque qui reçoit les événements du SDK (rappel de NINA).</summary>
        public FieldInfo CallbackField;
        /// <summary>Zone demandée par NINA à sa dernière pose (champ « roiInfo » : Rectangle? ; null = plein capteur).</summary>
        public FieldInfo RoiField;

        public string Brand = "ToupTek";
        public string SdkVersion = "";
        public int SensorWidth, SensorHeight;
        /// <summary>Profondeur du capteur relevée par NINA à la connexion (mode haute profondeur).</summary>
        public int NativeBits = 12;
        public bool Mono;
        public uint MaxSpeed;
        public ushort GainMin, GainMax, GainDefault;
        public uint ExposureMinUs, ExposureMaxUs;

        /// <summary>Zone de la dernière pose de NINA, à rétablir à la fin de la vidéo (null : plein capteur).</summary>
        public System.Drawing.Rectangle? NinaRoi() {
            try {
                if (RoiField?.GetValue(Driver) is System.Drawing.Rectangle r && r.Width > 0 && r.Height > 0) return r;
            } catch (Exception) { }
            return null;
        }

        public string Describe() => string.Format(CultureInfo.InvariantCulture,
            "{0} {1} × {2}, {3} bits, {4}, gain {5}–{6} (défaut {7}), pose {8}–{9} µs, vitesse 0–{10}, SDK {11}",
            Brand, SensorWidth, SensorHeight, NativeBits, Mono ? "monochrome" : "couleur", GainMin, GainMax, GainDefault,
            ExposureMinUs, ExposureMaxUs, MaxSpeed, SdkVersion);

        /// <summary>
        /// Caméra de la famille ToupTek connectée dans NINA, ou null. reason est null quand la caméra n'est pas de cette famille
        /// (rien à signaler), et explique sinon pourquoi la voie rapide reste fermée.
        /// </summary>
        public static ToupCamera TryFind(ICamera camera, out string reason) {
            reason = null;
            object driver = FindDriver(camera, 0);
            if (driver == null) return null;   // pas une caméra de la famille ToupTek

            try {
                var sdkField = SdkField(driver.GetType());
                var sdk = sdkField?.GetValue(driver) as IToupTekAlikeCameraSDK;
                if (sdk == null) { reason = "SDK ToupTek de NINA non ouvert (caméra déconnectée ?)"; return null; }

                var cbField = FindCallbackField(sdk.GetType());
                if (cbField == null) {
                    reason = $"pilote NINA inattendu ({sdk.GetType().Name} sans rappel d'images) : version de NINA différente ?";
                    Logger.Warning("Pianeta : voie rapide ToupTek fermée, " + reason);
                    return null;
                }
                if (!(cbField.GetValue(sdk) is ToupTekAlikeCallback)) {
                    reason = "rappel d'images de NINA absent (caméra pas encore démarrée ?)";
                    return null;
                }

                var cam = new ToupCamera {
                    Driver = driver,
                    Sdk = sdk,
                    CallbackField = cbField,
                    RoiField = FindField(driver.GetType(), "roiInfo")
                };
                try { cam.Brand = string.IsNullOrWhiteSpace(sdk.Category) ? "ToupTek" : sdk.Category; } catch (Exception) { }
                try { cam.SdkVersion = sdk.Version() ?? ""; } catch (Exception) { }
                try { cam.Mono = sdk.MonoMode; } catch (Exception) { }
                try { cam.MaxSpeed = sdk.MaxSpeed; } catch (Exception) { }

                // taille du capteur : celle de NINA (pixels non binnés), sinon celle du SDK
                try { cam.SensorWidth = camera.CameraXSize; cam.SensorHeight = camera.CameraYSize; } catch (Exception) { }
                if (cam.SensorWidth <= 0 || cam.SensorHeight <= 0) {
                    int w = 0, h = 0;
                    try { sdk.get_Size(out w, out h); } catch (Exception) { }
                    cam.SensorWidth = w;
                    cam.SensorHeight = h;
                }
                if (cam.SensorWidth <= 0 || cam.SensorHeight <= 0) { reason = "taille du capteur inconnue"; return null; }

                // profondeur : relevée par NINA à la connexion (mode haute profondeur), sinon format brut du SDK
                int bits = 0;
                try { if (FindField(driver.GetType(), "nativeBitDepth")?.GetValue(driver) is int nb) bits = nb; } catch (Exception) { }
                if (bits <= 0) {
                    uint fourcc = 0, bpp = 0;
                    try { if (sdk.get_RawFormat(out fourcc, out bpp)) bits = (int)bpp; } catch (Exception) { }
                }
                cam.NativeBits = bits >= 8 && bits <= 16 ? bits : 12;

                try {
                    ushort gmin = 0, gmax = 0, gdef = 0;
                    sdk.get_ExpoAGainRange(out gmin, out gmax, out gdef);
                    cam.GainMin = gmin; cam.GainMax = gmax; cam.GainDefault = gdef;
                } catch (Exception) { }
                try {
                    uint emin = 0, emax = 0, edef = 0;
                    sdk.get_ExpTimeRange(out emin, out emax, out edef);
                    cam.ExposureMinUs = emin; cam.ExposureMaxUs = emax;
                } catch (Exception) { }

                Logger.Info("Pianeta : voie rapide ToupTek possible, " + cam.Describe() +
                            $" (pilote NINA {driver.GetType().Name}, adaptateur {sdk.GetType().Name})");
                return cam;
            } catch (Exception ex) {
                Logger.Error(ex);
                reason = "pilote ToupTek de NINA illisible : " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Le pilote ToupTek de NINA, éventuellement enveloppé (NINA peut envelopper la caméra dans un objet qui mémorise ses
        /// réglages, avec une propriété « Camera »).
        /// </summary>
        private static object FindDriver(object o, int depth) {
            if (o == null || depth > 3) return null;
            if (SdkField(o.GetType()) != null) return o;
            for (var t = o.GetType(); t != null && t != typeof(object); t = t.BaseType) {
                foreach (var f in t.GetFields(Fields | BindingFlags.DeclaredOnly)) {
                    if (!typeof(ICamera).IsAssignableFrom(f.FieldType)) continue;
                    object inner = null;
                    try { inner = f.GetValue(o); } catch (Exception) { }
                    if (inner == null || ReferenceEquals(inner, o)) continue;
                    var found = FindDriver(inner, depth + 1);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static FieldInfo SdkField(Type t) {
            var f = FindField(t, "sdk");
            return f != null && typeof(IToupTekAlikeCameraSDK).IsAssignableFrom(f.FieldType) ? f : null;
        }

        private static FieldInfo FindCallbackField(Type t) {
            var f = FindField(t, "toupTekAlikeCallback");
            if (f != null && f.FieldType == typeof(ToupTekAlikeCallback)) return f;
            // nom différent dans une autre version de NINA : le seul champ de ce type
            FieldInfo only = null;
            for (var x = t; x != null && x != typeof(object); x = x.BaseType) {
                foreach (var g in x.GetFields(Fields | BindingFlags.DeclaredOnly)) {
                    if (g.FieldType != typeof(ToupTekAlikeCallback)) continue;
                    if (only != null) return null;
                    only = g;
                }
            }
            return only;
        }

        private static FieldInfo FindField(Type t, string name) {
            for (; t != null && t != typeof(object); t = t.BaseType) {
                var f = t.GetField(name, Fields | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }
    }
}
