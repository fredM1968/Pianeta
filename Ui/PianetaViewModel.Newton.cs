using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pianeta.Ui {

    /// <summary>
    /// 1.14.0 : mode Newton de la collimation (première étape). Même méthode que pour le Schmidt-Cassegrain (donut, vis,
    /// recentrage par la monture), mais sur les trois vis de collimation du primaire, à l'arrière du tube. Calibration des vis,
    /// positions des vis et effet appris d'un déplacement sont gardés à part pour chaque tube. Effet de départ d'après le
    /// diamètre et le F/D : basculer le primaire de δ déplace l'étoile de 2 δ (sur le ciel) et l'axe de δ, et la coma d'un
    /// paraboloïde vaut W131 = θ D / (32 N²), d'où g = D / (64 N²) par radian de déplacement de l'étoile.
    /// Le secondaire se règle avant, au laser ou au Cheshire : la caméra au foyer ne le voit pas.
    /// La mesure au foyer et le masque tri-Bahtinov restent calés pour un SCT sans araignée (étape suivante).
    /// </summary>
    public sealed partial class PianetaViewModel {

        public IReadOnlyList<string> TubeTypes { get; } = new[] { "Schmidt-Cassegrain", "Newton" };

        public string SelectedTubeType {
            get => IsNewton ? TubeTypes[1] : TubeTypes[0];
            set {
                if (value == null || value == SelectedTubeType) return;
                if (guideRunning || assistantRunning || actionRunning || measuring) {
                    // pas de changement de tube au milieu d'un réglage
                    RaisePropertyChanged();
                    return;
                }
                PianetaSettings.CollimTube = value == TubeTypes[1] ? "Newton" : "SCT";
                OnTubeChanged();
            }
        }

        public bool IsNewton => PianetaSettings.CollimNewton;

        private void OnTubeChanged() {
            LoadTubeGuideSettings();
            // simulateur : le tube choisi (Newton : 200/1000 PDS, à modifier dans la rubrique Source d'images)
            simSettings.ApplyTube(IsNewton);
            RaiseSimState();
            foreach (var p in new[] {
                nameof(SelectedTubeType), nameof(IsNewton), nameof(TubeInfoText), nameof(GainText), nameof(ScrewPositionsText),
                nameof(ScrewSchemaTip), nameof(ScrewPositionsTip), nameof(SimScrewsTitle), nameof(SimScrewHint), nameof(SimFocalRatioText),
                nameof(SimObstructionText), nameof(SimVanesText), nameof(SimVaneWidthText), nameof(SimApertureText), nameof(AssistantText),
                nameof(SimScrewRange), nameof(SimScrewMin) })
                RaisePropertyChanged(p);
            if (!assistantRunning) {
                BuildSteps();
                AssistantText = DefaultAssistantText;
            }
        }

        /// <summary>Calibration et positions des vis du tube choisi.</summary>
        private void LoadTubeGuideSettings() {
            calibration = ScrewCalibration.Parse(ScrewCalibrationSetting);
            var parts = ScrewPositionsSetting.Split(';');
            screwClock = parts.Length == 3 && parts.All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                ? parts.Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray()
                : new double[] { 12, 4, 8 };
            UpdateScrewMarks(-1);
            UpdateCalibrationText();
        }

        private string ScrewCalibrationSetting {
            get => IsNewton ? PianetaSettings.ScrewCalibrationNewton : PianetaSettings.ScrewCalibration;
            set { if (IsNewton) PianetaSettings.ScrewCalibrationNewton = value; else PianetaSettings.ScrewCalibration = value; }
        }

        private string ScrewPositionsSetting {
            get => IsNewton ? PianetaSettings.ScrewPositionsNewton : PianetaSettings.ScrewPositions;
            set { if (IsNewton) PianetaSettings.ScrewPositionsNewton = value; else PianetaSettings.ScrewPositions = value; }
        }

        /// <summary>Effet d'un déplacement de l'étoile sur la coma (µm/″) pour le tube choisi ; Newton : valeur de départ calculée.</summary>
        private double CollimGainSetting {
            get {
                if (!IsNewton) return PianetaSettings.CollimGain;
                double g = PianetaSettings.CollimGainNewton;
                return g > 0 ? g : NewtonStartGain();
            }
            set { if (IsNewton) PianetaSettings.CollimGainNewton = value; else PianetaSettings.CollimGain = value; }
        }

        /// <summary>Diamètre (mm) et F/D natif du Newton : simulateur s'il est choisi, sinon profil de NINA, sinon 200 mm à F/5.</summary>
        private (double D, double N, string Source) NewtonOptics() {
            if (UseSimulator || engine is SimulatorEngine) return (simSettings.ApertureMm, simSettings.FocalRatio, "simulateur");
            double f = FocalLengthMm, n = FocalRatio;
            if (f > 0 && n > 0) return (f / n, n, "profil de NINA");
            return (200, 5, "valeur par défaut, profil de NINA incomplet");
        }

        /// <summary>g = D / (64 N²) µm par radian de déplacement de l'étoile, ramené à la seconde d'arc.</summary>
        private double NewtonStartGain() {
            var (d, n, _) = NewtonOptics();
            return d * 1000 / (64 * n * n) / 206265;
        }

        public string TubeInfoText {
            get {
                if (!IsNewton)
                    return "Réglage par les trois vis du secondaire, à l'avant du tube (lame de fermeture). Le miroir primaire sert à la mise au point : Pianeta arrive toujours au foyer dans le même sens.";
                var (d, n, source) = NewtonOptics();
                // écart de l'axe au foyer pour une coma de 0,1 λ (550 nm) : θ = 0,055 × 32 N² / D, écart = θ N D = 1,76 N³ µm
                double tolMm = 0.055 * 32 * n * n * n / 1000;
                return string.Format(Fr,
                    "Newton de {0:0} mm à F/{1:0.#} ({2}). Réglage fin du primaire par ses trois vis de collimation, à l'arrière. " +
                    "Avant : secondaire centré et orienté au laser ou au Cheshire (la caméra au foyer ne le voit pas), vis de blocage du primaire desserrées d'un demi-tour. " +
                    "À la fin : resserrer doucement les vis de blocage, puis refaire une mesure (le blocage décale souvent le réglage). " +
                    "Tolérance : l'axe doit tomber à {3:0.##} mm du centre du capteur pour une coma de 0,1 λ. Effet de départ d'un déplacement : {4:0.#####} µm/″ (appris ensuite).",
                    d, n, source, tolMm, CollimGainSetting);
            }
        }

        public string ScrewSchemaTip => IsNewton
            ? "Tube vu de l'arrière (côté primaire) : positions des vis de collimation A, B, C"
            : "Tube vu de face (côté lame de fermeture) : positions des vis A, B, C";

        public string ScrewPositionsTip => IsNewton
            ? "Positions des vis de collimation du primaire, tube vu de l'arrière, en heures : pour le schéma et les messages"
            : "Positions des vis sur le tube vu de face (côté lame de fermeture), en heures : pour le schéma et les messages";

        // --- Simulateur ---

        /// <summary>Course des glissières des vis simulées (tours) : ± 1/4 pour le SCT, ± 1 pour le Newton (à F/5, 1/16 de tour ne
        /// corrige qu'environ 0,2 λ : une forte coma demande plusieurs dixièmes de tour).</summary>
        public double SimScrewRange => IsNewton ? 1.0 : 0.25;

        public double SimScrewMin => -SimScrewRange;

        public string SimScrewsTitle => IsNewton ? "Vis du primaire simulées (vers la droite : serrer)" : "Vis du secondaire simulées (vers la droite : serrer)";

        public string SimScrewHint => string.Format(Fr,
            "Glissières : la flèche du clavier tourne d'un millième de tour, un clic sur la piste de 1/16. Chaque vis déplace l'étoile et change la coma, comme sur le télescope : 1/16 de tour pousse l'étoile d'environ {0:0} px.",
            simSettings.ScrewStepPx * simSettings.Barlow);

        public string SimApertureText {
            get => SimNumber(simSettings.ApertureMm);
            set {
                if (TryParse(value, out double v)) SetSim(s => { s.ApertureMm = Clamp(v, 50, 1000); s.UpdateNewtonModel(); }, nameof(SimApertureText));
                else RaisePropertyChanged();
                RaisePropertyChanged(nameof(SimScrewHint));
                RaisePropertyChanged(nameof(TubeInfoText));
            }
        }

        public string SimVanesText {
            get => simSettings.Vanes.ToString(Fr);
            set {
                if (TryParseAny(value, out double v)) SetSim(s => s.Vanes = (int)Clamp(Math.Round(v), 0, 4), nameof(SimVanesText));
                else RaisePropertyChanged();
            }
        }

        public string SimVaneWidthText {
            get => SimNumber(simSettings.VaneMm);
            set {
                if (TryParseAny(value, out double v)) SetSim(s => s.VaneMm = Clamp(v, 0, 10), nameof(SimVaneWidthText));
                else RaisePropertyChanged();
            }
        }
    }
}
