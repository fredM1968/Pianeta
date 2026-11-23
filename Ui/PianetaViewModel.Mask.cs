using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pianeta.Ui {

    /// <summary>Segment tracé sur l'empilement au masque (aigrette ajustée).</summary>
    public sealed class MaskSegment {
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public Brush Stroke { get; set; }
    }

    /// <summary>
    /// Jalon 9b : masque tri-Bahtinov. Mesure (empilement de plusieurs secondes, 9 aigrettes ajustées, coma et défocalisation),
    /// mise au point au masque par le moteur, collimation guidée au masque, banc d'essai sur le simulateur.
    /// </summary>
    public sealed partial class PianetaViewModel {

        private double? maskRotHint;                       // orientation du masque retenue (garde le même signe de défocalisation)
        private double maskFocusSlope = double.NaN;        // défocalisation mesurée au masque (λ) par pas du moteur, signe compris
        private const double MaskRefocusLimit = 0.7;       // au-delà (λ), la collimation au masque refait la mise au point

        private static readonly Brush MaskCentralBrush = Frozen(Color.FromArgb(0xDD, 0xFF, 0xC8, 0x57));
        private static readonly Brush MaskOuterBrush = Frozen(Color.FromArgb(0xDD, 0x4F, 0xC3, 0xF7));   // Frozen : voir Guide.cs

        #region Propriétés affichées

        public ICommand MaskMeasureCommand { get; private set; }
        public ICommand MaskGuideCommand { get; private set; }
        public ICommand MaskFocusCommand { get; private set; }

        public string MaskGuideButtonText => guideRunning && guideSource == GuideSource.Mask ? "Arrêter la collimation" : "Collimation au masque";

        // 0.9.3 : aperçu étiré pour voir les aigrettes (le cœur sature, les aigrettes sont à quelques dizaines d'ADU du fond)
        private volatile bool maskStretchCache;
        private bool maskStretch;
        public bool MaskStretch {
            get => maskStretch;
            set { if (SetField(ref maskStretch, value)) maskStretchCache = value; }
        }

        private string maskStatus = "Masque sur le tube, étoile brillante au centre, sans Barlow : « Mesurer au masque », puis la collimation guidée au masque.";
        public string MaskStatus { get => maskStatus; private set => SetField(ref maskStatus, value); }

        private string maskResult = "";
        public string MaskResult { get => maskResult; private set => SetField(ref maskResult, value); }

        private string maskDetails = "";
        public string MaskDetails { get => maskDetails; private set => SetField(ref maskDetails, value); }

        private ImageSource maskStackImage;
        public ImageSource MaskStackImage { get => maskStackImage; private set => SetField(ref maskStackImage, value); }
        private double maskStackSize = 100, mArrowX1, mArrowY1, mArrowX2, mArrowY2;
        public double MaskStackSizePx { get => maskStackSize; private set { if (SetField(ref maskStackSize, value)) RaisePropertyChanged(nameof(MaskStroke)); } }
        public double MaskStroke => Math.Max(0.5, maskStackSize / 220);
        public double MaskArrowX1 { get => mArrowX1; private set => SetField(ref mArrowX1, value); }
        public double MaskArrowY1 { get => mArrowY1; private set => SetField(ref mArrowY1, value); }
        public double MaskArrowX2 { get => mArrowX2; private set => SetField(ref mArrowX2, value); }
        public double MaskArrowY2 { get => mArrowY2; private set => SetField(ref mArrowY2, value); }
        private IReadOnlyList<MaskSegment> maskSegments = new List<MaskSegment>();
        public IReadOnlyList<MaskSegment> MaskSegments { get => maskSegments; private set => SetField(ref maskSegments, value); }
        private bool hasMaskMeasure;
        public bool HasMaskMeasure { get => hasMaskMeasure; private set => SetField(ref hasMaskMeasure, value); }

        public string MaskSecondsText {
            get => PianetaSettings.MaskSeconds.ToString("0.#", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.MaskSeconds = Clamp(v, 3, 120); RaisePropertyChanged(); }
        }

        public string MaskThresholdText {
            get => PianetaSettings.MaskThreshold.ToString("0.###", Fr);
            set { if (TryParse(value, out double v)) PianetaSettings.MaskThreshold = Clamp(v, 0.02, 0.5); RaisePropertyChanged(); }
        }

        public string MaskProbeText {
            get => PianetaSettings.MaskProbeSteps.ToString("0", Fr);
            set { if (TryParse(value, out double v)) { PianetaSettings.MaskProbeSteps = Clamp(Math.Round(v), 1, 100000); maskFocusSlope = double.NaN; } RaisePropertyChanged(); }
        }

        /// <summary>Échantillonnage et zone nécessaire : les aigrettes sont mesurées entre 68 et 156 λN/pixel du centre.</summary>
        public string MaskSamplingText {
            get {
                var o = FocusOpticsNow(SimForOptics);
                if (!o.Valid) return "Échantillonnage inconnu : F/D effectif (section Mesure du décentrement) ou taille des pixels manquants.";
                double r1 = TriBahtinovCollector.R1LamN * o.LamN, r2 = TriBahtinovCollector.R2LamN * o.LamN;
                string barlowText = barlow > 1.001 ? "Barlow ×" + barlow.ToString("0.##", Fr) : "sans Barlow";
                return string.Format(Fr,
                    "F/D {0:0.#} ({1}), pixels de {2:0.##} µm : aigrettes mesurées de {3:0} à {4:0} px du centre ; zone de ± {5:0} px autour de l'étoile pour tout prendre (± {6:0} px au moins).{7}",
                    o.N, barlowText, o.PixelUm, r1, r2, r2 + Math.Max(8, 5.5 * o.LamN) + 6, r1 + 40 * o.LamN + Math.Max(8, 5.5 * o.LamN) + 6,
                    barlow > 1.001 ? " Le masque s'utilise de préférence sans Barlow." : "");
            }
        }

        #endregion

        private void InitMask() {
            MaskMeasureCommand = new PianetaCommand(async _ => await AcquireMaskMeasureAsync(PianetaSettings.MaskSeconds),
                _ => IsRunning && !measuring && !actionRunning && !benchRunning);
            MaskGuideCommand = new PianetaCommand(_ => ToggleMaskGuide(),
                _ => (guideRunning && guideSource == GuideSource.Mask && !assistantRunning)
                     || (IsRunning && !guideRunning && !measuring && !assistantRunning && !actionRunning));
            MaskFocusCommand = new PianetaCommand(async _ => await RunFocusActionAsync(ct => MaskFocusAsync(ct, null), t => MaskStatus = t), _ => CanAct);
        }

        #region Mesure

        /// <summary>Mesure au masque pendant « seconds » secondes : résultat affiché et renvoyé (null si échec).</summary>
        private async Task<(TriBahtinovMeasure Measure, SimulatorSettings Sim)> AcquireMaskMeasureAsync(double seconds) {
            if (!IsRunning || measuring) return (null, null);
            measuring = true;
            CommandManager.InvalidateRequerySuggested();
            var simRun = (engine as SimulatorEngine)?.Settings;
            var bayer = simRun != null ? BayerPattern.None : (BayerPattern)Volatile.Read(ref bayerCache);
            var optics = FocusOpticsNow(simRun);
            try {
                if (!optics.Valid) {
                    MaskStatus = "Mesure au masque impossible : " + MaskSamplingText;
                    return (null, simRun);
                }
                var collector = new TriBahtinovCollector(bayer, optics) { RotHint = maskRotHint };
                MaskStatus = string.Format(Fr, "Acquisition au masque pendant {0:0.#} s…", seconds);
                if (simRun != null) await Task.Delay(150);
                await CollectAsync(collector.Add, seconds,
                    (t, n) => MaskStatus = string.Format(Fr, "Acquisition au masque : {0:0.0} / {1:0.#} s · {2} images", t, seconds, n), CancellationToken.None);
                MaskStatus = "Empilement et ajustement des aigrettes…";
                var m = await Task.Run(() => collector.Measure());
                var simNow = (engine as SimulatorEngine)?.Settings;
                if (simRun != null && simNow != simRun) {
                    MaskStatus = "Réglages du simulateur changés pendant la mesure : recommencer la mesure.";
                    return (null, simRun);
                }
                ShowMaskMeasure(m, collector, simRun);
                if (m.Valid) maskRotHint = m.RotDeg;
                return (m.Valid ? m : null, simRun);
            } catch (Exception ex) {
                Logger.Error(ex);
                MaskStatus = $"Mesure au masque impossible : {ex.Message}";
                return (null, simRun);
            } finally {
                collecting = false;
                measuring = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// 0.10.4 : passe fine impossible près du foyer avec un cœur non saturé : les aigrettes sont trop faibles (pose courte),
        /// pas trop élargies (au test du 22/11, 0,5 ms au foyer donnait « Loin du foyer : défocalisation 0 λ »).
        /// </summary>
        private static bool FaintSpikes(TriBahtinovMeasure m) => m != null && m.Coarse && m.Saturated == 0 && Math.Abs(m.W020) < 0.5;

        private void ShowMaskMeasure(TriBahtinovMeasure m, TriBahtinovCollector collector, SimulatorSettings sim) {
            if (m == null || !m.Valid) {
                HasMaskMeasure = false;
                MaskResult = "";
                MaskDetails = "";
                MaskStatus = string.Format(Fr, "Mesure au masque impossible : {0} ({1} images retenues sur {2}).",
                    m?.Error ?? "aucun résultat", collector.Count, collector.Total);
                // 0.10.3 : trop peu d'images parce que la pose est longue (2 s : 8 images en 15 s au test du 22/11)
                if (collector.Total < 20 && exposureMs >= 100)
                    MaskStatus += string.Format(Fr, " Pose de {0:0} ms : trop longue pour le masque, qui veut beaucoup d'images courtes. Quelques millisecondes suffisent, cœur saturé.", exposureMs);
                return;
            }
            double sig = double.IsNaN(m.Sigma) ? 0 : m.Sigma;
            bool significant = double.IsNaN(m.Sigma) || m.W131 > 2 * m.Sigma;
            if (m.Coarse && FaintSpikes(m))
                MaskResult = "Aigrettes trop faibles pour la mesure fine : allonge la pose (cœur saturé), puis mesure la coma.";
            else if (m.Coarse)
                MaskResult = string.Format(Fr, "Loin du foyer : défocalisation {0:+0.00;-0.00;0} λ. Mets au point, puis mesure la coma.", m.W020);
            else
                MaskResult = string.Format(Fr, "Coma au masque {0:0.000} {1}{2} · défocalisation {3:+0.00;-0.00;0} λ",
                    m.W131, double.IsNaN(m.Sigma) ? "λ (incertitude inconnue : trop peu d'images, mesure peu sûre)" : string.Format(Fr, "± {0:0.000} λ", sig),
                    significant ? string.Format(Fr, ", aigrette vers {0:0.#} h", m.Clock) : " (non significative)", m.W020);

            var (a, _) = TriBahtinovMask.Coefficients();
            var det = new StringBuilder();
            det.AppendFormat(Fr,
                "{0} images empilées sur {1}{2} ; λN/pixel = {3:0.00} ; aigrettes de {4:0} à {5:0} px du centre, contraste {6:0} au moins ; masque orienté à {7:0.#}°. Décalage du croisement des X par secteur : {8:+0.00;-0.00;0} / {9:+0.00;-0.00;0} / {10:+0.00;-0.00;0} px.",
                m.FramesUsed, m.FramesTotal, m.Saturated > 0 ? string.Format(Fr, " ({0} au cœur saturé, sans gêne)", m.Saturated) : "",
                m.LamN, m.R1, m.R2, m.MinContrast, m.RotDeg, m.Offsets[0], m.Offsets[1], m.Offsets[2]);
            det.AppendLine();
            det.AppendFormat(Fr,
                "Défocalisation {0:+0.000;-0.000;0} {1} ({2:+0.00;-0.00;0} px en moyenne ; son signe dépend de l'orientation du masque, la mise au point au masque l'apprend avec le moteur).",
                m.W020, double.IsNaN(m.SigmaW020) ? "λ" : string.Format(Fr, "± {0:0.000} λ", m.SigmaW020), m.W020 * m.Kappa * a);
            if (!m.Coarse && Math.Abs(m.W020) > 0.5)
                det.Append(" Au-delà de 0,5 λ de défocalisation, la coma est surestimée (jusqu'à 20 à 40 % à 1 λ) : mets au point pour une mesure juste.");
            if (m.Coarse) det.Append(" Aigrettes trop élargies pour la passe fine : coma non fiable.");
            // 0.10.3 : pose trop courte (« Auto » vise 65 % du maximum) : aigrettes faibles, incertitude 3 à 4 fois plus grande
            if (m.Saturated == 0)
                det.Append(" Cœur non saturé : la pose est courte pour le masque et les aigrettes sont faibles. Allonge la pose (5 à 10 fois) jusqu'à saturer le cœur : la mesure sera plus précise (le réglage « Auto » ne convient pas au masque).");
            if (sim != null) {
                var c = sim.TotalComaUm();
                double ex = c.X / sim.LambdaUm, ey = c.Y / sim.LambdaUm;
                det.AppendLine();
                det.AppendFormat(Fr, "Simulateur : coma vue par l'étoile {0:0.000} λ vers {1:0.#} h ; écart de la mesure {2:0.000} λ ; défocalisation W020 = {3:+0.00;-0.00;0} λ ; masque orienté à {4:0.#}°.",
                    Math.Sqrt(ex * ex + ey * ey), SimulatorSettings.ClockOf(ex, ey), Math.Sqrt(Math.Pow(m.ComaX - ex, 2) + Math.Pow(m.ComaY - ey, 2)), sim.W020, sim.MaskRotDeg);
            }
            MaskDetails = det.ToString();
            MaskStatus = string.Format(Fr, "Mesure au masque du {0:HH:mm:ss}.{1}", DateTime.Now,
                m.Saturated == 0 ? " Cœur non saturé : allonge la pose pour des aigrettes plus nettes." : "");

            // empilement (étirement logarithmique sur les aigrettes), aigrettes ajustées, flèche de la coma
            MaskStackImage = ToMaskBitmap(m.Stack, m.StackSize);
            MaskStackSizePx = m.StackSize;
            var segs = new List<MaskSegment>();
            for (int j = 0; j < 9; j++) {
                var n = TriBahtinovMask.Unit(m.LinePa[j] + 90);
                var d = TriBahtinovMask.Unit(m.LinePa[j]);
                double k = m.LineC[j] - (n.X * m.CenterX + n.Y * m.CenterY);
                double px = m.CenterX + k * n.X, py = m.CenterY + k * n.Y;     // pied de la perpendiculaire issue du centre
                var brush = j % 3 == 0 ? MaskCentralBrush : MaskOuterBrush;
                foreach (double sg in new[] { 1.0, -1.0 })
                    segs.Add(new MaskSegment {
                        X1 = px + sg * m.R1 * d.X, Y1 = py + sg * m.R1 * d.Y, X2 = px + sg * m.R2 * d.X, Y2 = py + sg * m.R2 * d.Y, Stroke = brush
                    });
            }
            MaskSegments = segs;
            double len = m.Coarse ? 0 : Math.Min(m.R2, m.R2 * m.W131 / 0.3);
            double ux = m.W131 > 0 ? m.ComaX / m.W131 : 0, uy = m.W131 > 0 ? m.ComaY / m.W131 : 0;
            MaskArrowX1 = m.CenterX; MaskArrowY1 = m.CenterY;
            MaskArrowX2 = m.CenterX + ux * len; MaskArrowY2 = m.CenterY + uy * len;
            HasMaskMeasure = true;
            JournalMask(m, sim);   // jalon 10a
        }

        /// <summary>Empilement au masque : étirement logarithmique calé sur les aigrettes (99,5 % des pixels), le cœur sature.</summary>
        private static ImageSource ToMaskBitmap(float[] st, int size) {
            if (st == null || size <= 0) return null;
            var pos = st.Where(v => v > 0).ToArray();
            if (pos.Length == 0) return null;
            Array.Sort(pos);
            double p = Math.Max(1e-9, pos[(int)(0.995 * (pos.Length - 1))]);
            var px = new byte[size * size];
            for (int i = 0; i < px.Length; i++) {
                double t = Math.Max(0, st[i]) / p;
                px[i] = (byte)Math.Round(255 * Math.Min(1, Math.Log10(1 + 9 * t)));
            }
            var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Gray8, null, px, size);
            bmp.Freeze();
            return bmp;
        }

        #endregion

        #region Mise au point au masque

        /// <summary>
        /// Mise au point au masque par le moteur : la défocalisation mesurée au masque (signe compris) et la pente apprise
        /// (λ par pas, sens et valeur) donnent la position du foyer ; la pente s'apprend par un déplacement d'essai (demi-λ d'après
        /// la courbe en V si elle est connue, sinon le pas d'essai réglé, triplé tant que l'effet n'est pas net), puis se corrige à
        /// chaque déplacement. Jusqu'à 0,1 λ près, quatre déplacements au plus.
        /// </summary>
        private async Task<string> MaskFocusAsync(CancellationToken ct, TriBahtinovMeasure first) {
            var foc = Focuser;
            if (foc == null || !foc.Available)
                throw new InvalidOperationException("Moteur de mise au point non connecté dans NINA : mets au point à la main (les X doivent croiser l'aigrette du milieu de chaque secteur).");
            double secs = Math.Max(4, PianetaSettings.MaskSeconds / 3);
            async Task<TriBahtinovMeasure> Measure() {
                ShowGuideMessage("Mise au point au masque", string.Format(Fr, "Mesure de {0:0.#} s : ne touche à rien.", secs));
                TriBahtinovMeasure mm;
                journalMute++;      // mesures intermédiaires de la mise au point : pas dans le journal
                try { (mm, _) = await AcquireMaskMeasureAsync(secs); } finally { journalMute--; }
                ct.ThrowIfCancellationRequested();
                if (mm == null) throw new InvalidOperationException("Mise au point au masque : " + MaskStatus);
                return mm;
            }
            var m = first ?? await Measure();
            for (int iter = 0; iter < 5; iter++) {
                if (Math.Abs(m.W020) <= 0.1 && !m.Coarse)
                    return string.Format(Fr, "Mise au point au masque : défocalisation {0:+0.00;-0.00;0} λ à {1:N0}.", m.W020, foc.Position);
                if (double.IsNaN(maskFocusSlope)) {
                    // déplacement d'essai : sens et pente de la mise au point. Trop loin (plus de mesure) : retour, autre sens,
                    // pas divisé par deux ; effet trop faible : pas triplé
                    var o = FocusOpticsNow((engine as SimulatorEngine)?.Settings);
                    double spl = vcurve.Valid ? o.StepsPerLambda(vcurve.Slope) : double.NaN;
                    int probe = !double.IsNaN(spl) && spl > 0 ? Math.Max(1, (int)Math.Round(0.5 * spl)) : Math.Max(1, (int)PianetaSettings.MaskProbeSteps);
                    int dir = 1;
                    for (int attempt = 0; attempt < 5 && double.IsNaN(maskFocusSlope); attempt++) {
                        int p0 = foc.Position;
                        ShowGuideMessage("Mise au point au masque", string.Format(Fr, "Déplacement d'essai de {0:+0;-0} pas : ne touche à rien.", dir * probe));
                        await MoveFocuserToAsync(foc, p0 + dir * probe, ct);
                        await Task.Delay(400, ct);
                        TriBahtinovMeasure m2;
                        try { m2 = await Measure(); } catch (InvalidOperationException) { m2 = null; }
                        if (m2 == null) {
                            await MoveFocuserToAsync(foc, p0, ct);
                            await Task.Delay(400, ct);
                            dir = -dir;
                            probe = Math.Max(1, probe / 2);
                            continue;
                        }
                        double dW = m2.W020 - m.W020, noise = double.IsNaN(m2.SigmaW020) ? 0.05 : m2.SigmaW020;
                        int moved = foc.Position - p0;
                        if (moved != 0 && Math.Abs(dW) > Math.Max(0.15, 4 * noise)) maskFocusSlope = dW / moved;
                        else probe *= 3;
                        m = m2;
                    }
                    if (double.IsNaN(maskFocusSlope))
                        throw new InvalidOperationException("La défocalisation mesurée au masque ne change pas avec le moteur : vérifie le moteur, ou change le pas d'essai.");
                    continue;
                }
                int before = foc.Position;
                int target = before - (int)Math.Round(m.W020 / maskFocusSlope);
                ShowGuideMessage("Mise au point au masque", string.Format(Fr, "Défocalisation {0:+0.00;-0.00;0} λ : moteur à {1:N0}.", m.W020, target));
                await MoveFocuserToAsync(foc, target, ct);
                await Task.Delay(400, ct);
                TriBahtinovMeasure m3;
                try { m3 = await Measure(); } catch (InvalidOperationException) { m3 = null; }
                if (m3 == null) {
                    // trop loin après le déplacement (pente fausse) : retour et nouvel essai
                    await MoveFocuserToAsync(foc, before, ct);
                    await Task.Delay(400, ct);
                    maskFocusSlope = double.NaN;
                    continue;
                }
                int movedBy = foc.Position - before;
                double dW3 = m3.W020 - m.W020;
                if (Math.Abs(m3.W020) > Math.Abs(m.W020) + 0.1) maskFocusSlope = double.NaN;          // sens perdu (masque tourné ?) : nouvel essai
                else if (movedBy != 0 && Math.Abs(dW3) > 0.15) maskFocusSlope = dW3 / movedBy;        // pente corrigée
                m = m3;
            }
            if (Math.Abs(m.W020) <= 0.2 && !m.Coarse)
                return string.Format(Fr, "Mise au point au masque : défocalisation {0:+0.00;-0.00;0} λ à {1:N0}.", m.W020, foc.Position);
            throw new InvalidOperationException(string.Format(Fr, "Mise au point au masque inachevée (défocalisation {0:+0.00;-0.00;0} λ) : à finir à la main.", m.W020));
        }

        #endregion

        #region Collimation guidée au masque

        private void ToggleMaskGuide() {
            if (guideRunning) { if (guideSource == GuideSource.Mask) StopGuide("Collimation au masque arrêtée."); return; }
            ToggleGuide(GuideSource.Mask);
        }

        /// <summary>
        /// Coma pour la collimation guidée au masque. Loin du foyer (au-delà de 0,7 λ, ou aigrettes trop larges), la coma est
        /// surestimée : avec le moteur, mise au point au masque puis nouvelle mesure ; sans moteur, simple avertissement.
        /// </summary>
        private async Task<(bool Ok, double X, double Y, double W131, double Sigma, SimulatorSettings Sim, string Error)> AcquireMaskComaAsync() {
            var (m, sim) = await AcquireMaskMeasureAsync(PianetaSettings.MaskSeconds);
            if (m == null) return (false, 0, 0, 0, 0, sim, MaskStatus + " Vérifie l'étoile, la pose et la mise au point, puis relance.");   // 0.10.1 : préfixe en double
            // 0.10.4 : aigrettes trop faibles au foyer (pose trop courte) : une mise au point n'y changerait rien ; la mesure est
            // refaite une fois (à 0,75 ms, l'échec de la passe fine est occasionnel), puis la collimation s'arrête avec le conseil
            if (m.Coarse && FaintSpikes(m)) {
                GuideInfo = "Aigrettes trop faibles pour la mesure fine (cœur non saturé) : nouvelle mesure. Allonge la pose pour l'éviter.";
                (m, sim) = await AcquireMaskMeasureAsync(PianetaSettings.MaskSeconds);
                if (guideState != GuideState.Measure) return (false, 0, 0, 0, 0, sim, "Arrêté.");
                if (m == null) return (false, 0, 0, 0, 0, sim, MaskStatus);
                if (m.Coarse && FaintSpikes(m))
                    return (false, 0, 0, 0, 0, sim, "Aigrettes trop faibles pour mesurer la coma au masque (cœur non saturé) : allonge la pose de 5 à 10 fois, puis relance.");
            }
            // 0.10.1 : près du seuil (coma sous deux fois le seuil), mise au point refaite dès 0,3 λ : les vis déplacent le foyer et,
            // à 0,5 λ, l'incertitude grandit (± 0,017 au lieu de ± 0,010 λ au test du 22/11), ce qui retarde la fin
            bool nearEnd = m.W131 < 2 * GuideThreshold(GuideSource.Mask) && Math.Abs(m.W020) > 0.3;
            if (Math.Abs(m.W020) > MaskRefocusLimit || (m.Coarse && !FaintSpikes(m)) || nearEnd) {
                var foc = Focuser;
                if (foc != null && foc.Available) {
                    try {
                        GuideTitle = "Mise au point au masque…";
                        string fine = await MaskFocusAsync(guideCts?.Token ?? CancellationToken.None, m);
                        if (guideState != GuideState.Measure) return (false, 0, 0, 0, 0, sim, "Arrêté.");
                        GuideInfo = fine;
                        GuideTitle = "Mesure en cours…";
                        GuideDetail = string.Format(Fr, "Itération {0} (au masque) : ne touche à rien pendant {1:0.#} s.", iteration, PianetaSettings.MaskSeconds);
                        (m, sim) = await AcquireMaskMeasureAsync(PianetaSettings.MaskSeconds);
                        if (m == null) return (false, 0, 0, 0, 0, sim, MaskStatus);
                    } catch (OperationCanceledException) {
                        return (false, 0, 0, 0, 0, sim, "Arrêté.");
                    } catch (Exception ex) {
                        Logger.Error(ex);
                        return (false, 0, 0, 0, 0, sim, ex.Message);
                    }
                } else {
                    GuideInfo = string.Format(Fr, "Défocalisation de {0:0.0} λ : la coma est surestimée. Mets au point (les X croisent l'aigrette du milieu), sans toucher aux vis.", Math.Abs(m.W020));
                }
                if (m.Coarse) return (false, 0, 0, 0, 0, sim, "Étoile trop loin du foyer pour mesurer la coma au masque : mets au point, puis relance.");
            }
            // 0.10.1 : incertitude inconnue (moins de 3 sous-paquets mesurables, peu d'images retenues) : la mesure n'est pas sûre
            // (au test du 22/11, 0,108 λ « ± 0 » pour 0,183 λ simulés) ; on la refait une fois, sinon la collimation s'arrête
            if (double.IsNaN(m.Sigma)) {
                GuideInfo = string.Format(Fr, "Mesure peu sûre ({0} images retenues sur {1}, incertitude inconnue) : nouvelle mesure.", m.FramesUsed, m.FramesTotal);
                GuideDetail = string.Format(Fr, "Itération {0} (au masque) : ne touche à rien pendant {1:0.#} s.", iteration, PianetaSettings.MaskSeconds);
                (m, sim) = await AcquireMaskMeasureAsync(PianetaSettings.MaskSeconds);
                if (guideState != GuideState.Measure) return (false, 0, 0, 0, 0, sim, "Arrêté.");
                if (m == null) return (false, 0, 0, 0, 0, sim, MaskStatus);
                if (double.IsNaN(m.Sigma) || m.Coarse || Math.Abs(m.W020) > MaskRefocusLimit)
                    return (false, 0, 0, 0, 0, sim, string.Format(Fr,
                        "Mesure au masque peu sûre deux fois ({0} images retenues sur {1}) : vérifie que l'étoile est au centre et nette, et retire la Barlow si elle est en place, puis relance.",
                        m.FramesUsed, m.FramesTotal));
            }
            double lam = FocusOpticsNow(sim).LambdaUm;
            return (true, m.ComaX * lam, m.ComaY * lam, m.W131, m.Sigma, sim, "");
        }

        #endregion

        #region Banc d'essai

        /// <summary>
        /// Banc d'essai au masque : 5 mesures de 300 images simulées (réglages du simulateur), comparées à la coma et à la
        /// défocalisation simulées : biais, erreur réelle et incertitude annoncée.
        /// </summary>
        private async Task BenchMaskAsync(SimulatorSettings settings) {
            var optics = new FocusOptics(settings.N, settings.LambdaUm, settings.PixelUm, settings.Obstruction);
            settings.StarX = settings.StarY = 0;
            int half = (int)Math.Ceiling(TriBahtinovCollector.R2LamN * optics.LamN + Math.Max(8, 5.5 * optics.LamN) + 12);
            settings.SensorWidth = settings.SensorHeight = 2 * half + 2;
            var c = settings.TotalComaUm();
            double ex = c.X / settings.LambdaUm, ey = c.Y / settings.LambdaUm;
            const int runs = 5, frames = 300;
            var mx = new List<double>();
            var my = new List<double>();
            var mw = new List<double>();
            var errs = new List<double>();
            var sigmas = new List<double>();
            int w = settings.SensorWidth;
            for (int run = 0; run < runs; run++) {
                BenchText = string.Format(Fr, "Banc d'essai au masque : mesure {0} sur {1}{2}…", run + 1, runs, run == 0 ? " (préparation du masque simulé)" : "");
                int seed = 3000 + run;
                var m = await Task.Run(() => {
                    var sim = new TriBahtinovSimulator(settings, seed);
                    var col = new TriBahtinovCollector(BayerPattern.None, optics) { RotHint = settings.MaskRotDeg };
                    for (int i = 0; i < frames; i++) {
                        var px = sim.Frame(0, 0, w, w, 3000);
                        col.Add(new Frame { Pixels = px, Width = w, Height = w, BitDepth = 16, Index = i });
                    }
                    return col.Measure();
                });
                if (m == null || !m.Valid) { BenchText = "Banc d'essai au masque : " + (m?.Error ?? "mesure impossible"); continue; }
                mx.Add(m.ComaX);
                my.Add(m.ComaY);
                mw.Add(m.W020);
                errs.Add(Math.Sqrt((m.ComaX - ex) * (m.ComaX - ex) + (m.ComaY - ey) * (m.ComaY - ey)));
                if (!double.IsNaN(m.Sigma)) sigmas.Add(m.Sigma);
            }
            if (mx.Count == 0) return;
            double ax = mx.Average(), ay = my.Average();
            double rmsErr = Math.Sqrt(errs.Average(e => e * e) / 2);
            BenchText = string.Format(Fr,
                "Banc d'essai au masque ({0} mesures de {1} images simulées, F/D {2:0.#}, λN/pixel {3:0.00}, r0 = {4:0} mm) : coma simulée {5:0.000} λ vers {6:0.#} h, mesurée {7:0.000} λ vers {8:0.#} h en moyenne ; erreur réelle ± {9:0.000} λ pour ± {10:0.000} λ annoncés. Défocalisation simulée {11:+0.00;-0.00;0} λ, mesurée {12:+0.00;-0.00;0} λ.",
                mx.Count, frames, settings.N, optics.LamN, settings.R0Mm,
                Math.Sqrt(ex * ex + ey * ey), SimulatorSettings.ClockOf(ex, ey), Math.Sqrt(ax * ax + ay * ay), SimulatorSettings.ClockOf(ax, ay),
                rmsErr, sigmas.DefaultIfEmpty(double.NaN).Average(), settings.W020, mw.Average());
        }

        #endregion
    }
}
