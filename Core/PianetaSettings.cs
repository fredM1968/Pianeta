using NINA.Profile;
using System;

namespace Pianeta.Core {

    /// <summary>
    /// Réglages de Pianeta, enregistrés dans le profil NINA actif (comme ceux de FitsAnalyse).
    /// Les valeurs « -1 » signifient « non réglé » : on garde alors la valeur actuelle de la caméra.
    /// </summary>
    internal static class PianetaSettings {

        private static PluginOptionsAccessor options;

        internal static void Initialize(PluginOptionsAccessor accessor) => options = accessor;

        private static double GetD(string key, double fallback) {
            try { return options != null ? options.GetValueDouble(key, fallback) : fallback; } catch (Exception) { return fallback; }
        }

        private static void SetD(string key, double value) {
            try { if (options != null && !double.IsNaN(value)) options.SetValueDouble(key, value); } catch (Exception) { }
        }

        private static string GetS(string key, string fallback) {
            try { return options != null ? options.GetValueString(key, fallback) : fallback; } catch (Exception) { return fallback; }
        }

        private static void SetS(string key, string value) {
            try { options?.SetValueString(key, value ?? ""); } catch (Exception) { }
        }

        private static bool GetB(string key, bool fallback) {
            try { return options != null ? options.GetValueBoolean(key, fallback) : fallback; } catch (Exception) { return fallback; }
        }

        private static void SetB(string key, bool value) {
            try { options?.SetValueBoolean(key, value); } catch (Exception) { }
        }

        /// <summary>Temps de pose de l'aperçu, en millisecondes.</summary>
        public static double ExposureMs { get => GetD(nameof(ExposureMs), 10); set => SetD(nameof(ExposureMs), value); }

        /// <summary>Gain demandé (-1 : celui de la caméra).</summary>
        public static double Gain { get => GetD(nameof(Gain), -1); set => SetD(nameof(Gain), value); }

        /// <summary>Libellé de la zone (ROI) choisie, par exemple « 640 × 480 ».</summary>
        public static string Roi { get => GetS(nameof(Roi), "640 × 480"); set => SetS(nameof(Roi), value); }

        public static double Binning { get => GetD(nameof(Binning), 1); set => SetD(nameof(Binning), value); }

        /// <summary>Centre de la zone en pixels du capteur (-1 : centre du capteur).</summary>
        public static double RoiCenterX { get => GetD(nameof(RoiCenterX), -1); set => SetD(nameof(RoiCenterX), value); }

        public static double RoiCenterY { get => GetD(nameof(RoiCenterY), -1); set => SetD(nameof(RoiCenterY), value); }

        /// <summary>Matrice de Bayer : « Auto », « Mono », « RGGB », « BGGR », « GRBG » ou « GBRG ».</summary>
        public static string Bayer { get => GetS(nameof(Bayer), "Auto"); set => SetS(nameof(Bayer), value); }

        /// <summary>Filtre passe-IR devant une caméra couleur : l'image est traitée en monochrome.</summary>
        public static bool IrMode { get => GetB(nameof(IrMode), false); set => SetB(nameof(IrMode), value); }

        /// <summary>Utiliser le mode vidéo (LiveView) du pilote quand il existe.</summary>
        public static bool UseVideo { get => GetB(nameof(UseVideo), true); set => SetB(nameof(UseVideo), value); }

        /// <summary>Gamma d'affichage (n'agit pas sur les données).</summary>
        public static double DisplayGamma { get => GetD(nameof(DisplayGamma), 1.0); set => SetD(nameof(DisplayGamma), value); }

        public static bool AutoStretch { get => GetB(nameof(AutoStretch), true); set => SetB(nameof(AutoStretch), value); }

        /// <summary>Voie rapide : SDK du fabricant en mode vidéo (ZWO au jalon 2).</summary>
        public static bool UseFastPath { get => GetB(nameof(UseFastPath), true); set => SetB(nameof(UseFastPath), value); }

        /// <summary>Voie rapide : images 16 bits (sinon 8 bits, plus rapides).</summary>
        public static bool Raw16 { get => GetB(nameof(Raw16), false); set => SetB(nameof(Raw16), value); }

        /// <summary>Voie rapide ZWO : mode haute vitesse (convertisseur 10 bits).</summary>
        public static bool HighSpeed { get => GetB(nameof(HighSpeed), true); set => SetB(nameof(HighSpeed), value); }

        /// <summary>Voie rapide ZWO : bande passante USB en % (-1 : valeur actuelle de la caméra).</summary>
        public static double UsbBandwidth { get => GetD(nameof(UsbBandwidth), -1); set => SetD(nameof(UsbBandwidth), value); }

        // --- Enregistrement ---

        /// <summary>Dossier des vidéos (vide : dossier des images de NINA, sous-dossier Pianeta).</summary>
        public static string RecordFolder { get => GetS(nameof(RecordFolder), ""); set => SetS(nameof(RecordFolder), value); }

        public static string ObjectName { get => GetS(nameof(ObjectName), "Jupiter"); set => SetS(nameof(ObjectName), value); }

        public static string FilterName { get => GetS(nameof(FilterName), ""); set => SetS(nameof(FilterName), value); }

        /// <summary>Initiales de l'observateur (noms WinJUPOS, en-tête SER).</summary>
        public static string Observer { get => GetS(nameof(Observer), ""); set => SetS(nameof(Observer), value); }

        /// <summary>Nom du télescope écrit dans l'en-tête SER (vide : celui du profil NINA).</summary>
        public static string Telescope { get => GetS(nameof(Telescope), ""); set => SetS(nameof(Telescope), value); }

        /// <summary>Noms de fichiers à la convention WinJUPOS.</summary>
        public static bool WinJuposNames { get => GetB(nameof(WinJuposNames), false); set => SetB(nameof(WinJuposNames), value); }

        /// <summary>Limite : « Illimitée », « Secondes » ou « Images ».</summary>
        public static string LimitMode { get => GetS(nameof(LimitMode), "Secondes"); set => SetS(nameof(LimitMode), value); }

        public static double LimitValue { get => GetD(nameof(LimitValue), 60); set => SetD(nameof(LimitValue), value); }

        /// <summary>Tampon mémoire entre la caméra et le disque, en Mo.</summary>
        public static double BufferMb { get => GetD(nameof(BufferMb), 1024); set => SetD(nameof(BufferMb), value); }

        // --- Jalon 4 ---

        /// <summary>Format des vidéos : « SER » ou « AVI ».</summary>
        public static string FileFormat { get => GetS(nameof(FileFormat), "SER"); set => SetS(nameof(FileFormat), value); }

        /// <summary>Gamma de la caméra (SDK ZWO, 50 = linéaire).</summary>
        public static double CameraGamma { get => GetD(nameof(CameraGamma), 50); set => SetD(nameof(CameraGamma), value); }

        /// <summary>Réglage automatique : « Planète » ou « Lune ».</summary>
        public static string AutoMode { get => GetS(nameof(AutoMode), "Planète"); set => SetS(nameof(AutoMode), value); }

        /// <summary>Cible du réglage automatique : niveau du pic, en % de la pleine échelle.</summary>
        public static double AutoTarget { get => GetD(nameof(AutoTarget), 70); set => SetD(nameof(AutoTarget), value); }

        public static bool ShowReticle { get => GetB(nameof(ShowReticle), false); set => SetB(nameof(ShowReticle), value); }

        // --- Jalon 4b ---

        /// <summary>Zone de mesure (histogramme, réglage automatique, netteté, ADC) : côté de la zone centrale rapporté à l'image.</summary>
        public static double MeasureFraction { get => GetD(nameof(MeasureFraction), 0.5); set => SetD(nameof(MeasureFraction), value); }

        /// <summary>Pas du moteur de mise au point : petit et grand.</summary>
        public static double FocusSmallStep { get => GetD(nameof(FocusSmallStep), 10); set => SetD(nameof(FocusSmallStep), value); }
        public static double FocusLargeStep { get => GetD(nameof(FocusLargeStep), 100); set => SetD(nameof(FocusLargeStep), value); }

        /// <summary>Facteur de la Barlow en place (1 : sans Barlow).</summary>
        public static double Barlow { get => GetD(nameof(Barlow), 1); set => SetD(nameof(Barlow), value); }

        /// <summary>Aperçu à couleurs renforcées pour le réglage de l'ADC.</summary>
        public static bool AdcColors { get => GetB(nameof(AdcColors), false); set => SetB(nameof(AdcColors), value); }

        public static string IrFilter { get => GetS(nameof(IrFilter), "IR685 (685 nm)"); set => SetS(nameof(IrFilter), value); }

        /// <summary>Égalisation des couleurs de la matrice à l'affichage en mode IR.</summary>
        public static bool IrEqualize { get => GetB(nameof(IrEqualize), true); set => SetB(nameof(IrEqualize), value); }

        // --- Jalon 6 : collimation guidée ---

        /// <summary>Calibration des vis : déplacement de l'étoile (px du capteur) pour un cran de calibration de chaque vis, « ax;ay;bx;by;cx;cy ».</summary>
        public static string ScrewCalibration { get => GetS(nameof(ScrewCalibration), ""); set => SetS(nameof(ScrewCalibration), value); }

        /// <summary>Positions des vis A, B, C sur le tube, vue de face (heures), « 12;4;8 ».</summary>
        public static string ScrewPositions { get => GetS(nameof(ScrewPositions), "12;4;8"); set => SetS(nameof(ScrewPositions), value); }

        /// <summary>Coma corrigée par seconde d'arc de déplacement de l'étoile (µm/″) : appris au fil des itérations.</summary>
        public static double CollimGain { get => GetD(nameof(CollimGain), 0.0055); set => SetD(nameof(CollimGain), value); }

        /// <summary>Part de la correction demandée à chaque itération (comme l'agressivité d'un guidage), en %.</summary>
        public static double CollimAggressiveness { get => GetD(nameof(CollimAggressiveness), 80); set => SetD(nameof(CollimAggressiveness), value); }

        /// <summary>Seuil de coma W131 (λ) en dessous duquel la collimation est terminée.</summary>
        public static double CollimThreshold { get => GetD(nameof(CollimThreshold), 0.10); set => SetD(nameof(CollimThreshold), value); }

        public static bool GuideSound { get => GetB(nameof(GuideSound), true); set => SetB(nameof(GuideSound), value); }

        public static bool GuideVoice { get => GetB(nameof(GuideVoice), true); set => SetB(nameof(GuideVoice), value); }

        public static bool NightMode { get => GetB(nameof(NightMode), false); set => SetB(nameof(NightMode), value); }

        // --- Jalon 7 : automatisation ---

        /// <summary>Calibration de la monture : px par ms d'impulsion Ouest et Nord, « raX;raY;decX;decY;côté du pilier ».</summary>
        public static string MountCalibration { get => GetS(nameof(MountCalibration), ""); set => SetS(nameof(MountCalibration), value); }

        public static bool AutoRecenter { get => GetB(nameof(AutoRecenter), true); set => SetB(nameof(AutoRecenter), value); }

        public static bool AutoDefocus { get => GetB(nameof(AutoDefocus), true); set => SetB(nameof(AutoDefocus), value); }

        /// <summary>Intra-focal = positions du moteur plus basses que le foyer.</summary>
        public static bool IntraIsLow { get => GetB(nameof(IntraIsLow), true); set => SetB(nameof(IntraIsLow), value); }

        public static bool ExtraCheck { get => GetB(nameof(ExtraCheck), true); set => SetB(nameof(ExtraCheck), value); }

        public static double CoarseDonutPx { get => GetD(nameof(CoarseDonutPx), 230); set => SetD(nameof(CoarseDonutPx), value); }

        public static double FineDonutPx { get => GetD(nameof(FineDonutPx), 60); set => SetD(nameof(FineDonutPx), value); }

        public static double CoarseThreshold { get => GetD(nameof(CoarseThreshold), 0.25); set => SetD(nameof(CoarseThreshold), value); }

        public static double FineThreshold { get => GetD(nameof(FineThreshold), 0.10); set => SetD(nameof(FineThreshold), value); }

        /// <summary>Jeu du moteur de mise au point (pas), compensé par Pianeta quand NINA ne le fait pas.</summary>
        public static double FocusBacklash { get => GetD(nameof(FocusBacklash), 0); set => SetD(nameof(FocusBacklash), value); }

        /// <summary>Laisser NINA compenser le jeu (réglage « Méthode de compensation du jeu » des options de mise au point).</summary>
        public static bool FocusBacklashByNina { get => GetB(nameof(FocusBacklashByNina), true); set => SetB(nameof(FocusBacklashByNina), value); }

        // Jalon 8 : contrôle au foyer
        /// <summary>Durée de la mesure au foyer (s) : 200 images au moins.</summary>
        public static double FocusMeasureSeconds { get => GetD(nameof(FocusMeasureSeconds), 8); set => SetD(nameof(FocusMeasureSeconds), value); }

        /// <summary>Seuil de coma de la collimation guidée au foyer (λ).</summary>
        public static double FocusThreshold { get => GetD(nameof(FocusThreshold), 0.05); set => SetD(nameof(FocusThreshold), value); }

        /// <summary>L'assistant finit par le contrôle au foyer (Barlow).</summary>
        public static bool FocusCheck { get => GetB(nameof(FocusCheck), true); set => SetB(nameof(FocusCheck), value); }

        /// <summary>Pose maximale du réglage automatique pour un objet (figer la turbulence), en ms.</summary>
        public static double GetMaxExposure(string obj) => GetD("AutoMaxExp." + Key(obj), DefaultMaxExposure(obj));

        public static void SetMaxExposure(string obj, double ms) => SetD("AutoMaxExp." + Key(obj), ms);

        /// <summary>Valeurs de départ : courtes pour les objets brillants ou à fort grossissement, plus longues pour les planètes lointaines.</summary>
        public static double DefaultMaxExposure(string obj) {
            switch (Key(obj)) {
                case "lune": return 5;
                case "soleil": return 2;
                case "mercure": return 3;
                case "venus": return 2;
                case "mars": return 6;
                case "jupiter": return 10;
                case "saturne": return 20;
                case "uranus": return 40;
                case "neptune": return 50;
                case "etoile": return 20;
                default: return 10;
            }
        }

        // Jalon 9b : masque tri-Bahtinov
        /// <summary>Durée de la mesure au masque (s) : la turbulence agite les aigrettes les unes par rapport aux autres.</summary>
        public static double MaskSeconds { get => GetD(nameof(MaskSeconds), 15); set => SetD(nameof(MaskSeconds), value); }

        /// <summary>Seuil de coma de la collimation guidée au masque (λ).</summary>
        public static double MaskThreshold { get => GetD(nameof(MaskThreshold), 0.05); set => SetD(nameof(MaskThreshold), value); }

        /// <summary>Déplacement d'essai du moteur (pas) pour apprendre le sens et la pente de la mise au point au masque.</summary>
        public static double MaskProbeSteps { get => GetD(nameof(MaskProbeSteps), 20); set => SetD(nameof(MaskProbeSteps), value); }

        // Jalon 10a : journal
        /// <summary>Historique : montrer aussi les mesures du simulateur.</summary>
        public static bool HistoryShowSim { get => GetB(nameof(HistoryShowSim), false); set => SetB(nameof(HistoryShowSim), value); }

        // 1.0.1 : ergonomie
        /// <summary>Rubriques ouvertes des onglets Acquisition et Collimation, séparées par des virgules (null : jamais réglé).</summary>
        public static string OpenSections { get => GetS(nameof(OpenSections), null); set => SetS(nameof(OpenSections), value); }

        /// <summary>Ouvrir la fenêtre Pianeta au démarrage de NINA (case du panneau).</summary>
        public static bool OpenOnStartup { get => GetB(nameof(OpenOnStartup), false); set => SetB(nameof(OpenOnStartup), value); }

        // Jalon 10c : étoile de collimation
        /// <summary>Tri de la liste : « Près du télescope », « Les plus hautes » ou « Près du méridien ».</summary>
        public static string StarSort { get => GetS(nameof(StarSort), "Près du télescope"); set => SetS(nameof(StarSort), value); }

        /// <summary>Hauteur minimale des étoiles proposées (degrés) : plus haut, moins de turbulence et de dispersion.</summary>
        public static double StarMinAlt { get => GetD(nameof(StarMinAlt), 40); set => SetD(nameof(StarMinAlt), value); }

        // Jalon 9 : profils par objet et suivi de planète
        /// <summary>Clé d'un objet : minuscules sans accents (« Vénus » → « venus »).</summary>
        public static string ObjectKey(string obj) => Key(obj);

        /// <summary>Profil enregistré d'un objet (texte de ObjectProfile), vide s'il n'y en a pas.</summary>
        public static string GetProfile(string obj) => GetS("Profile." + Key(obj), "");

        public static void SetProfile(string obj, string text) => SetS("Profile." + Key(obj), text);

        /// <summary>Suivi de planète en marche (repris au démarrage de l'aperçu si le profil le demande).</summary>
        public static bool TrackPlanet { get => GetB(nameof(TrackPlanet), false); set => SetB(nameof(TrackPlanet), value); }

        /// <summary>Écart toléré (px du capteur) avant une correction du suivi.</summary>
        public static double TrackDeadband { get => GetD(nameof(TrackDeadband), 8); set => SetD(nameof(TrackDeadband), value); }

        /// <summary>Part de l'écart corrigée à chaque fois (%).</summary>
        public static double TrackAggressiveness { get => GetD(nameof(TrackAggressiveness), 70); set => SetD(nameof(TrackAggressiveness), value); }

        private static string Key(string obj) {
            if (string.IsNullOrWhiteSpace(obj)) return "autre";
            var sb = new System.Text.StringBuilder();
            foreach (char c in obj.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)) {
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                sb.Append(char.IsLetterOrDigit(c) ? c : '-');
            }
            return sb.ToString();
        }
    }
}
