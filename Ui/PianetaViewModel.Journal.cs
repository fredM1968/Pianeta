using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using Pianeta.Core.Journal;
using Pianeta.Core.Recording;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Pianeta.Ui {

    /// <summary>Nuit du sélecteur de l'onglet Historique.</summary>
    public sealed class JournalNight : System.ComponentModel.INotifyPropertyChanged {
        private string label;
        public string Label {
            get => label;
            set {
                if (label == value) return;
                label = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Label)));
            }
        }
        internal string Key;
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>Ligne de la liste de l'onglet Historique.</summary>
    public sealed class JournalRow {
        public string Line { get; set; }
        public Brush Dot { get; set; }
        internal JournalEntry Entry;
    }

    /// <summary>
    /// Jalon 10a : journal des mesures de collimation, des collimations guidées, de l'assistant, des mises au point et des vidéos ;
    /// onglet Historique (nuit choisie, graphique de la coma, évolution d'une nuit à l'autre), rapport HTML de la nuit, export CSV.
    /// </summary>
    public sealed partial class PianetaViewModel {

        private JournalStore journal;
        private string journalContext;          // origine imposée d'une mesure (contrôle extra-focal…) ; null : déduite de l'état
        private int journalMute;                // mesures intermédiaires non notées (mise au point au masque)
        private bool guideLogPending;           // collimation guidée en cours, à noter à sa fin
        private GuideSource guideLogSource;
        private int guideMeasured;
        private double guideFirstW131 = double.NaN;
        private string selectedEntryId;
        private bool refreshingHistory;         // listes reconstruites : les sélections remises à vide par WPF sont ignorées

        public ICommand ReportCommand { get; private set; }
        public ICommand CsvCommand { get; private set; }
        public ICommand OpenJournalFolderCommand { get; private set; }
        public ICommand DeleteEntryCommand { get; private set; }
        public ICommand ClearSimCommand { get; private set; }
        public ICommand AddNoteCommand { get; private set; }

        public ObservableCollection<JournalNight> Nights { get; } = new ObservableCollection<JournalNight>();
        public ObservableCollection<JournalRow> JournalRows { get; } = new ObservableCollection<JournalRow>();

        private JournalNight selectedNight;
        public JournalNight SelectedNight {
            get => selectedNight;
            set {
                if (refreshingHistory) return;
                if (SetField(ref selectedNight, value)) { selectedEntryId = null; FillNight(); }
            }
        }

        private JournalRow selectedJournalRow;
        public JournalRow SelectedJournalRow {
            get => selectedJournalRow;
            set {
                if (refreshingHistory) return;
                if (!SetField(ref selectedJournalRow, value)) return;
                selectedEntryId = value?.Entry?.Id;
                ShowEntry(value?.Entry);
                DrawNightChart();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private ImageSource nightChart, evolutionChart, entryImage;
        public ImageSource NightChart { get => nightChart; private set => SetField(ref nightChart, value); }
        public ImageSource EvolutionChart { get => evolutionChart; private set => SetField(ref evolutionChart, value); }
        public ImageSource EntryImage { get => entryImage; private set { if (SetField(ref entryImage, value)) RaisePropertyChanged(nameof(HasEntryImage)); } }
        public bool HasEntryImage => entryImage != null;

        private string entryDetails = "", lastCollimText = "", historyInfo = "", historyStatus = "", noteText = "";
        public string EntryDetails { get => entryDetails; private set => SetField(ref entryDetails, value ?? ""); }
        public string LastCollimText { get => lastCollimText; private set => SetField(ref lastCollimText, value ?? ""); }
        public string HistoryInfo { get => historyInfo; private set => SetField(ref historyInfo, value ?? ""); }
        public string HistoryStatus { get => historyStatus; private set => SetField(ref historyStatus, value ?? ""); }
        public string NoteText { get => noteText; set { if (SetField(ref noteText, value ?? "")) CommandManager.InvalidateRequerySuggested(); } }

        public bool HistoryShowSim {
            get => PianetaSettings.HistoryShowSim;
            set {
                if (PianetaSettings.HistoryShowSim == value) return;
                PianetaSettings.HistoryShowSim = value;
                RaisePropertyChanged();
                RefreshHistory();
            }
        }

        private void InitJournal() {
            try {
                journal = new JournalStore();
                journal.Changed += () => RunOnUi(RefreshHistory);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : journal indisponible ({ex.Message})");
                journal = null;
            }
            ReportCommand = new PianetaCommand(_ => ExportReport(), _ => journal != null && selectedNight != null);
            CsvCommand = new PianetaCommand(_ => ExportCsv(), _ => journal != null);
            OpenJournalFolderCommand = new PianetaCommand(_ => OpenPath(journal?.Folder, null), _ => journal != null);
            DeleteEntryCommand = new PianetaCommand(_ => DeleteSelectedEntry(), _ => journal != null && selectedJournalRow != null);
            ClearSimCommand = new PianetaCommand(_ => ClearSimEntries(), _ => journal != null);
            AddNoteCommand = new PianetaCommand(_ => AddNote(), _ => journal != null && !string.IsNullOrWhiteSpace(noteText));
            RefreshHistory();
        }

        #region Écriture

        private static double? Num(double v) => double.IsNaN(v) || double.IsInfinity(v) ? (double?)null : v;

        private static string SourceLabel(GuideSource s) => s == GuideSource.Focus ? "au foyer" : s == GuideSource.Mask ? "au masque" : "sur donut";

        /// <summary>Origine d'une mesure : imposée, collimation guidée (source, itération) ou bouton ; « Assistant · » devant si l'assistant tourne.</summary>
        private string JournalContextNow() {
            string c = journalContext;
            if (c == null && guideActive && guideState == GuideState.Measure)
                c = string.Format(Fr, "Collimation guidée {0}, itération {1}{2}", SourceLabel(guideSource), iteration,
                    repCount > 0 ? string.Format(Fr, " (mesure {0}, moyennée)", repCount + 1) : "");
            if (c == null) c = "Mesure";
            return assistantRunning ? "Assistant · " + c : c;
        }

        /// <summary>Nouvelle entrée avec le matériel et les conditions du moment.</summary>
        private JournalEntry NewEntry(string kind, SimulatorSettings sim = null) {
            var now = DateTime.UtcNow;
            bool simOn = sim != null || engine is SimulatorEngine;
            var e = new JournalEntry {
                Kind = kind, Utc = now, Local = now.ToLocalTime(), Context = JournalContextNow(), Sim = simOn,
                Camera = simOn ? "Simulateur" : CameraName,
                Barlow = barlow > 1.001 ? barlow : (double?)null,
                // 0.10.3 : pose et gain du moment (une pose trop courte explique une mesure au masque peu précise)
                ExposureMs = exposureMs > 0 ? exposureMs : (double?)null,
                Gain = gain >= 0 ? gain : (double?)null
            };
            e.Night = JournalEntry.NightOf(e.Local);
            try { e.Profile = Reflect.GetPath(profile, "ActiveProfile.Name") as string; } catch (Exception) { }
            try {
                e.Telescope = !string.IsNullOrWhiteSpace(Telescope) ? Telescope : Reflect.GetPath(profile, "ActiveProfile.TelescopeSettings.Name") as string;
            } catch (Exception) { }
            try {
                var foc = Focuser;
                if (foc != null && foc.Available) { e.FocuserPos = foc.Position; e.FocuserTempC = foc.TemperatureC; }
                var mount = Mount;
                if (mount != null && mount.Available) e.AltitudeDeg = mount.AltitudeDeg;
            } catch (Exception) { }
            // 0.10.5 (jalon 10c) : étoile visée par le télescope (étoile pointée, ou étoile de la liste à moins de 0,5°)
            if (!simOn) e.Star = JournalStar();
            return e;
        }

        private void AddEntry(JournalEntry e, byte[] png = null) {
            if (journal == null || e == null) return;
            try {
                if (png != null) e.Image = journal.SaveImage(e, png);
                journal.Add(e);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : journal ({ex.Message})");
            }
        }

        private static void SimTruth(JournalEntry e, SimulatorSettings sim) {
            if (sim == null || !(sim.LambdaUm > 0)) return;
            var c = sim.TotalComaUm();
            double x = c.X / sim.LambdaUm, y = c.Y / sim.LambdaUm;
            e.SimW131 = Math.Sqrt(x * x + y * y);
            e.SimClock = SimulatorSettings.ClockOf(x, y);
        }

        /// <summary>Mesure sur donut (appelée par ShowMeasure, mesure valide).</summary>
        private void JournalDonut(DonutMeasure m, SimulatorSettings sim, double n, double lam, double pix) {
            if (journal == null || journalMute > 0 || m == null || !m.Valid) return;
            try {
                var e = NewEntry(JournalKind.Donut, sim);
                e.Decenter = m.Decenter;
                e.DecenterSigma = Num(m.Sigma);
                e.DonutPx = 2 * m.OuterR;
                e.Frames = m.FramesUsed;
                e.FramesTotal = m.FramesTotal;
                if (n > 0) e.FocalRatio = n;
                if (lam > 0) e.LambdaNm = lam * 1000;
                if (CollimationMath.Coma(m, n, lam, pix, out double cx, out double cy, out double w, out double sw)) {
                    e.W131 = w;
                    e.Sigma = Num(sw);
                    e.ComaX = cx / lam;
                    e.ComaY = cy / lam;
                    e.Clock = SimulatorSettings.ClockOf(cx, cy);
                    e.W020 = m.OuterR * pix / (4 * n * lam);
                    e.Text = string.Format(Fr, "Coma {0} · décentrement {1:0.00} % · donut de {2:0} px",
                        JournalEntry.Coma(e.W131, e.Sigma, e.Clock), m.Decenter * 100, 2 * m.OuterR);
                } else {
                    e.Text = string.Format(Fr, "Décentrement {0:0.00} ± {1:0.00} % (coma non calculée : F/D inconnu)", m.Decenter * 100, (double.IsNaN(m.Sigma) ? 0 : m.Sigma) * 100);
                }
                e.Details = MeasureDetails;
                SimTruth(e, sim);
                var png = JournalCharts.StackPng(StackImage, m.StackSize, (dc, s) => {
                    var green = JournalCharts.Stroke(Color.FromArgb(0xCC, 0x00, 0xE6, 0x76), 1.5 * s);
                    var orange = JournalCharts.Stroke(Color.FromArgb(0xCC, 0xFF, 0xA0, 0x40), 1.5 * s);
                    var red = JournalCharts.Stroke(Color.FromRgb(0xFF, 0x5A, 0x4A), 2 * s);
                    dc.DrawEllipse(null, green, new Point(m.OuterX + 0.5, m.OuterY + 0.5), m.OuterR, m.OuterR);
                    dc.DrawEllipse(null, orange, new Point(m.InnerX + 0.5, m.InnerY + 0.5), m.InnerR, m.InnerR);
                    dc.DrawLine(red, new Point(m.OuterX + 0.5, m.OuterY + 0.5), new Point(m.OuterX + 0.5 + 5 * m.Vx, m.OuterY + 0.5 + 5 * m.Vy));
                });
                AddEntry(e, png);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : journal ({ex.Message})");
            }
        }

        /// <summary>Mesure au foyer (appelée par ShowFocusMeasure, hors point de coma en direct).</summary>
        private void JournalFocus(FocusMeasure m, SimulatorSettings sim, FocusOptics optics) {
            if (journal == null || journalMute > 0 || m == null || !m.Valid) return;
            try {
                var e = NewEntry(JournalKind.Focus, sim);
                e.W131 = m.W131;
                e.Sigma = Num(m.Sigma);
                e.ComaX = m.W131X;
                e.ComaY = m.W131Y;
                e.Clock = m.Clock;
                e.Strehl = m.Strehl;
                e.LamN = m.LamN;
                e.Frames = m.FramesUsed;
                e.FramesTotal = m.FramesTotal;
                if (optics.N > 0) e.FocalRatio = optics.N;
                if (optics.LambdaUm > 0) e.LambdaNm = optics.LambdaUm * 1000;
                e.Text = string.Format(Fr, "Coma {0} · Strehl de l'empilement {1:0.00}", JournalEntry.Coma(e.W131, e.Sigma, e.Clock), m.Strehl);
                e.Details = FocusDetails;
                SimTruth(e, sim);
                double c0 = m.StackSize / 2.0;
                double len = Math.Min(m.StackSize / 2.0 - 1, 10 * m.LamN * m.W131);
                double ux = m.W131 > 0 ? m.W131X / m.W131 : 0, uy = m.W131 > 0 ? m.W131Y / m.W131 : 0;
                var png = JournalCharts.StackPng(FocusStackImage, m.StackSize, (dc, s) => {
                    var ring = JournalCharts.Stroke(Color.FromArgb(0x99, 0x4F, 0xC3, 0xF7), 1.2 * s);
                    var red = JournalCharts.Stroke(Color.FromRgb(0xFF, 0x5A, 0x4A), 2 * s);
                    dc.DrawEllipse(null, ring, new Point(c0, c0), m.R1, m.R1);
                    dc.DrawEllipse(null, ring, new Point(c0, c0), m.R2, m.R2);
                    dc.DrawLine(red, new Point(c0, c0), new Point(c0 + ux * len, c0 + uy * len));
                });
                AddEntry(e, png);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : journal ({ex.Message})");
            }
        }

        /// <summary>Mesure au masque (appelée par ShowMaskMeasure ; pas pendant la mise au point au masque).</summary>
        private void JournalMask(TriBahtinovMeasure m, SimulatorSettings sim) {
            if (journal == null || journalMute > 0 || m == null || !m.Valid) return;
            try {
                var e = NewEntry(JournalKind.Mask, sim);
                e.W131 = m.W131;
                e.Sigma = Num(m.Sigma);
                e.ComaX = m.ComaX;
                e.ComaY = m.ComaY;
                e.Clock = m.Clock;
                e.W020 = m.W020;
                e.SigmaW020 = Num(m.SigmaW020);
                e.Coarse = m.Coarse ? true : (bool?)null;
                e.MaskRotDeg = m.RotDeg;
                e.LamN = m.LamN;
                e.Frames = m.FramesUsed;
                e.FramesTotal = m.FramesTotal;
                var optics = FocusOpticsNow(sim);
                if (optics.N > 0) e.FocalRatio = optics.N;
                if (optics.LambdaUm > 0) e.LambdaNm = optics.LambdaUm * 1000;
                e.Text = m.Coarse && FaintSpikes(m)
                    ? string.Format(Fr, "Aigrettes trop faibles (cœur non saturé, défocalisation {0:+0.00;-0.00;0} λ) : coma non fiable", m.W020)
                    : m.Coarse
                    ? string.Format(Fr, "Loin du foyer : défocalisation {0:+0.00;-0.00;0} λ (coma non fiable)", m.W020)
                    : string.Format(Fr, "Coma {0} · défocalisation {1:+0.00;-0.00;0} λ{2}", JournalEntry.Coma(e.W131, e.Sigma, e.Clock), m.W020,
                        Math.Abs(m.W020) > 0.5 ? " (coma surestimée loin du foyer)" : "");
                e.Details = MaskDetails;
                SimTruth(e, sim);
                var segs = MaskSegments;
                double len = m.Coarse ? 0 : Math.Min(m.R2, m.R2 * m.W131 / 0.3);
                double ux = m.W131 > 0 ? m.ComaX / m.W131 : 0, uy = m.W131 > 0 ? m.ComaY / m.W131 : 0;
                var png = JournalCharts.StackPng(MaskStackImage, m.StackSize, (dc, s) => {
                    foreach (var sg in segs) {
                        var pen = new Pen(sg.Stroke, 1.3 * s);
                        pen.Freeze();
                        dc.DrawLine(pen, new Point(sg.X1, sg.Y1), new Point(sg.X2, sg.Y2));
                    }
                    if (len > 0) dc.DrawLine(JournalCharts.Stroke(Color.FromRgb(0xFF, 0x5A, 0x4A), 2 * s),
                        new Point(m.CenterX, m.CenterY), new Point(m.CenterX + ux * len, m.CenterY + uy * len));
                });
                AddEntry(e, png);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : journal ({ex.Message})");
            }
        }

        private double GuideThreshold(GuideSource s) =>
            thresholdOverride ?? (s == GuideSource.Focus ? PianetaSettings.FocusThreshold
                                  : s == GuideSource.Mask ? PianetaSettings.MaskThreshold : PianetaSettings.CollimThreshold);

        /// <summary>Début d'une collimation guidée : elle sera notée à sa fin (seuil atteint ou arrêt).</summary>
        private void JournalGuideStart(GuideSource source) {
            guideLogPending = true;
            guideLogSource = source;
            guideMeasured = 0;
            guideFirstW131 = double.NaN;
        }

        /// <summary>Mesure d'une itération réussie.</summary>
        private void JournalGuideMeasured(double w131) {
            if (guideMeasured == 0) guideFirstW131 = w131;
            guideMeasured = Math.Max(guideMeasured, Math.Max(1, iteration));   // itérations, pas mesures répétées (0.10.3)
        }

        /// <summary>Fin d'une collimation guidée (au moins une mesure) : de la coma de départ à la dernière.</summary>
        private void JournalGuideEnd(double w131, double sigma, string outcome) {
            if (!guideLogPending) return;
            guideLogPending = false;
            if (guideMeasured == 0) return;
            var e = NewEntry(JournalKind.Guide);
            e.Context = assistantRunning ? "Assistant" : "Bouton";
            e.Source = SourceLabel(guideLogSource);
            e.Iterations = guideMeasured;
            e.StartW131 = Num(guideFirstW131);
            e.W131 = Num(w131);
            e.Sigma = Num(sigma);
            e.Threshold = GuideThreshold(guideLogSource);
            e.Outcome = outcome;
            e.Text = string.Format(Fr, "{0} : {1:0.000} → {2:0.000} ± {3:0.000} λ en {4} itération{5} (seuil {6:0.###} λ) — {7}",
                char.ToUpper(e.Source[0]) + e.Source.Substring(1), guideFirstW131, w131, double.IsNaN(sigma) ? 0 : sigma,
                guideMeasured, guideMeasured > 1 ? "s" : "", e.Threshold, outcome);
            AddEntry(e);
        }

        private void JournalAssistant(string text, string outcome) {
            var e = NewEntry(JournalKind.Assistant);
            e.Context = "Assistant";
            e.Outcome = outcome;
            e.Text = text;
            e.Details = string.Join(Environment.NewLine, AssistantSteps.Select(s => (string.IsNullOrEmpty(s.Mark) ? "·" : s.Mark) + " " + s.Text));
            e.W131 = Num(lastW131);
            e.Sigma = Num(lastSigma);
            AddEntry(e);
        }

        /// <summary>Résultat d'une action sans le conseil final (« Lance … ») : le journal garde le fait.</summary>
        private static string TrimAdvice(string text) {
            if (string.IsNullOrEmpty(text)) return text;
            int i = text.IndexOf(" Lance ", StringComparison.Ordinal);
            return i > 0 ? text.Substring(0, i).TrimEnd() : text;
        }

        private void JournalFocusAction(string text) {
            if (string.IsNullOrWhiteSpace(text)) return;
            var e = NewEntry(JournalKind.FocusAction);
            e.Context = assistantRunning ? "Assistant" : "Bouton";
            e.Text = text;
            AddEntry(e);
        }

        private void JournalVideo(string path, RecorderStats s, double fps, double seconds, long cameraDropped, CaptureSettings c) {
            var e = NewEntry(JournalKind.Video);
            e.Context = null;      // 0.10.1 : « Vidéo · Enregistrement » disait deux fois la même chose
            e.File = Path.GetFileName(path);
            e.Object = recordObject;
            e.Filter = FilterName;
            e.Format = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            e.Width = recordWidth;
            e.Height = recordHeight;
            e.Bits = recordDepth;
            e.ExposureMs = c?.ExposureMs;
            e.Gain = c != null && c.Gain >= 0 ? c.Gain : (double?)null;
            e.Fps = Num(fps);
            e.Seconds = Num(seconds);
            e.FrameCount = s.Written;
            e.Dropped = cameraDropped + s.DroppedBuffer;
            e.Bytes = s.Bytes;
            e.Text = string.Format(Fr, "{0} · {1} · {2:N0} images · {3:0.0} i/s · {4:0.0} s · {5}{6}",
                e.File, recordObject, s.Written, fps, seconds, NightReport.Size(s.Bytes),
                e.Dropped > 0 ? string.Format(Fr, " · {0:N0} perdues", e.Dropped) : "");
            AddEntry(e);
        }

        private void AddNote() {
            string t = (noteText ?? "").Trim();
            if (t.Length == 0) return;
            var e = NewEntry(JournalKind.Note);
            // 0.10.1 : une note est le texte de l'utilisateur, jamais une entrée du simulateur (elle ne doit être ni masquée ni
            // effacée avec lui) ; pas d'origine « Note » répétée après le genre
            e.Context = null;
            e.Sim = false;
            e.Camera = null;
            e.ExposureMs = null;
            e.Gain = null;
            e.Text = t;
            AddEntry(e);
            NoteText = "";
            HistoryStatus = "Note ajoutée au journal.";
        }

        #endregion

        #region Onglet Historique

        private IEnumerable<(double Value, string Label)> Thresholds() => new[] {
            (PianetaSettings.FocusThreshold, "au foyer"), (PianetaSettings.MaskThreshold, "masque"),
            (PianetaSettings.FineThreshold, "donut fin"), (PianetaSettings.CoarseThreshold, "donut grossier")
        };

        private List<JournalEntry> Visible() {
            var all = journal?.Snapshot() ?? new List<JournalEntry>();
            return HistoryShowSim ? all : all.Where(e => !e.Sim).ToList();
        }

        /// <summary>Nuits, dernière mesure, graphique d'évolution ; garde la nuit choisie (sinon la plus récente).</summary>
        private void RefreshHistory() {
            if (journal == null) {
                HistoryInfo = "Journal indisponible (voir le journal de NINA).";
                return;
            }
            var all = journal.Snapshot();
            var list = Visible();
            int hiddenSim = all.Count - list.Count;
            // la nuit choisie est gardée ; si c'était la plus récente, on suit la plus récente (une nouvelle nuit commence)
            string keep = selectedNight?.Key;
            bool followLatest = keep == null || keep == Nights.FirstOrDefault()?.Key;
            var nights = list.GroupBy(e => e.Night).OrderByDescending(g => g.Key).Select(g => {
                int meas = g.Count(e => e.IsMeasure), vid = g.Count(e => e.Kind == JournalKind.Video);
                var parts = new List<string>();
                if (meas > 0) parts.Add(string.Format(Fr, "{0} mesure{1}", meas, meas > 1 ? "s" : ""));
                if (vid > 0) parts.Add(string.Format(Fr, "{0} vidéo{1}", vid, vid > 1 ? "s" : ""));
                if (parts.Count == 0) parts.Add(string.Format(Fr, "{0} entrée{1}", g.Count(), g.Count() > 1 ? "s" : ""));
                string label = JournalEntry.NightLabel(g.Key);
                // 0.10.1 : mêmes objets d'une mise à jour à l'autre (la liste déroulante garde sa sélection)
                var night = Nights.FirstOrDefault(x => x.Key == g.Key) ?? new JournalNight { Key = g.Key };
                night.Label = char.ToUpper(label[0]) + label.Substring(1) + " (" + string.Join(", ", parts) + ")";
                return night;
            }).ToList();
            refreshingHistory = true;
            try { Sync(Nights, nights); } finally { refreshingHistory = false; }
            var pick = (followLatest ? null : nights.FirstOrDefault(n => n.Key == keep)) ?? nights.FirstOrDefault();
            if (pick?.Key != keep) selectedEntryId = null;
            selectedNight = pick;
            RaisePropertyChanged(nameof(SelectedNight));
            FillNight();

            var last = list.LastOrDefault(e => e.IsMeasure && e.Reliable);
            LastCollimText = last == null
                ? "Aucune mesure de collimation dans le journal."
                : string.Format(Fr, "Dernière mesure : {0:dd/MM/yyyy HH:mm}, {1}{2}, coma {3}.", last.Local, JournalKind.Label(last.Kind).ToLowerInvariant(),
                    last.Sim ? " (simulateur)" : "", JournalEntry.Coma(last.W131, last.Sigma, last.Clock));
            EvolutionChart = JournalCharts.Render(ComaChart.Evolution(list, Thresholds()), 340, 150);
            var info = new StringBuilder();
            info.AppendFormat(Fr, "{0:N0} entrée{1} dans le journal", all.Count, all.Count > 1 ? "s" : "");
            if (hiddenSim > 0) info.AppendFormat(Fr, " · {0:N0} du simulateur masquée{1}", hiddenSim, hiddenSim > 1 ? "s" : "");
            if (journal.Unreadable > 0) info.AppendFormat(Fr, " · {0} ligne{1} illisible{1}", journal.Unreadable, journal.Unreadable > 1 ? "s" : "");
            info.Append(".");
            HistoryInfo = info.ToString();
            CommandManager.InvalidateRequerySuggested();
        }

        private void FillNight() {
            var night = selectedNight?.Key;
            var list = night == null ? new List<JournalEntry>() : Visible().Where(e => e.Night == night).OrderByDescending(e => e.Utc).ToList();
            JournalRow pick = null;
            // 0.10.1 : les lignes déjà affichées sont gardées (mêmes objets), les nouvelles insérées à leur place : la liste ne se
            // vide plus à chaque entrée et la ligne choisie reste choisie (elle se perdait à l'arrivée d'une vidéo ou d'une mesure)
            var rows = new List<JournalRow>();
            foreach (var e in list) {
                var row = JournalRows.FirstOrDefault(x => x.Entry?.Id == e.Id && x.Entry.Utc == e.Utc)
                          ?? new JournalRow { Line = e.Line, Dot = JournalCharts.KindBrush(e.Kind), Entry = e };
                rows.Add(row);
                if (e.Id == selectedEntryId) pick = row;
            }
            refreshingHistory = true;
            try { Sync(JournalRows, rows); } finally { refreshingHistory = false; }
            if (pick == null) selectedEntryId = null;
            selectedJournalRow = pick;
            RaisePropertyChanged(nameof(SelectedJournalRow));
            ShowEntry(pick?.Entry);
            DrawNightChart();
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>Met « target » dans l'ordre de « wanted » par retraits, déplacements et insertions (sans tout vider).</summary>
        private static void Sync<T>(ObservableCollection<T> target, IList<T> wanted) where T : class {
            for (int i = target.Count - 1; i >= 0; i--)
                if (!wanted.Contains(target[i])) target.RemoveAt(i);
            for (int i = 0; i < wanted.Count; i++) {
                if (i < target.Count && ReferenceEquals(target[i], wanted[i])) continue;
                int j = target.IndexOf(wanted[i]);
                if (j >= 0) target.Move(j, i);
                else target.Insert(i, wanted[i]);
            }
        }

        private void DrawNightChart() {
            var night = selectedNight?.Key;
            var list = night == null ? new List<JournalEntry>() : Visible().Where(e => e.Night == night).ToList();
            NightChart = JournalCharts.Render(ComaChart.Night(list, Thresholds()), 340, 170, selectedEntryId);
        }

        private void ShowEntry(JournalEntry e) {
            if (e == null) {
                EntryImage = null;
                EntryDetails = JournalRows.Count > 0 ? "Choisis une ligne pour voir son détail." : "";
                return;
            }
            EntryImage = JournalCharts.Load(journal?.ImagePath(e));
            var sb = new StringBuilder();
            sb.AppendFormat(Fr, "{0:dddd d MMMM yyyy, HH:mm:ss} · {1}{2}", e.Local, JournalKind.Label(e.Kind), e.Sim ? " (simulateur)" : "");
            if (!string.IsNullOrEmpty(e.Context)) sb.Append(" · ").Append(e.Context);
            sb.AppendLine();
            if (!string.IsNullOrEmpty(e.Text)) sb.AppendLine(e.Text);
            if (e.IsMeasure && !e.Reliable) sb.AppendLine("Mesure peu sûre (loin du foyer) : hors de l'historique.");
            string cond = NightReport.Conditions(e);
            var scope = new List<string>();
            if (!string.IsNullOrWhiteSpace(e.Telescope)) scope.Add(e.Telescope);
            if (!string.IsNullOrWhiteSpace(e.Camera)) scope.Add(e.Camera);
            if (!string.IsNullOrWhiteSpace(e.Profile)) scope.Add("profil " + e.Profile);
            if (scope.Count > 0) sb.AppendLine(string.Join(" · ", scope));
            if (cond.Length > 0) sb.AppendLine(cond);
            if (e.SimW131.HasValue)
                sb.AppendLine(string.Format(Fr, "Simulateur : coma vue par l'étoile {0:0.000} λ vers {1:0.#} h.", e.SimW131.Value, e.SimClock ?? 0));
            if (!string.IsNullOrWhiteSpace(e.Details)) sb.Append(e.Details.Trim());
            EntryDetails = sb.ToString().TrimEnd();
        }

        /// <summary>Dossier des rapports : sous-dossier « Rapports » du dossier des vidéos.</summary>
        private string ReportFolder => Path.Combine(RecordFolder, "Rapports");

        private void ExportReport() {
            var night = selectedNight?.Key;
            if (journal == null || night == null) return;
            try {
                var list = Visible().Where(e => e.Night == night).ToList();
                string html = NightReport.Build(list, night, journal, Thresholds());
                Directory.CreateDirectory(ReportFolder);
                string path = Path.Combine(ReportFolder, "Pianeta_nuit_" + night + (HistoryShowSim && list.Any(e => e.Sim) ? "_avec_simulateur" : "") + ".html");
                File.WriteAllText(path, html, new UTF8Encoding(false));
                HistoryStatus = "Rapport écrit : " + path;
                OpenPath(path, null);
            } catch (Exception ex) {
                Logger.Error(ex);
                HistoryStatus = "Rapport impossible : " + ex.Message;
            }
        }

        private void ExportCsv() {
            if (journal == null) return;
            try {
                Directory.CreateDirectory(ReportFolder);
                string path = Path.Combine(ReportFolder, "Pianeta_journal.csv");
                File.WriteAllText(path, JournalStore.ToCsv(Visible()), new UTF8Encoding(true));
                HistoryStatus = "Journal exporté : " + path;
                OpenPath(null, path);
            } catch (Exception ex) {
                Logger.Error(ex);
                HistoryStatus = "Export impossible (fichier ouvert dans Excel ?) : " + ex.Message;
            }
        }

        /// <summary>Ouvre un fichier ou un dossier (open), ou montre un fichier dans l'explorateur (select).</summary>
        private void OpenPath(string open, string select) {
            try {
                if (select != null) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + select + "\"") { UseShellExecute = true });
                else if (open != null) {
                    if (!File.Exists(open)) Directory.CreateDirectory(open);
                    Process.Start(new ProcessStartInfo(open) { UseShellExecute = true });
                }
            } catch (Exception ex) {
                HistoryStatus = "Ouverture impossible : " + ex.Message;
            }
        }

        private void DeleteSelectedEntry() {
            var e = selectedJournalRow?.Entry;
            if (journal == null || e == null) return;
            var r = MessageBox.Show("Supprimer cette entrée du journal ?\n\n" + e.Line, "Pianeta", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            selectedEntryId = null;
            journal.Remove(x => x.Id == e.Id && x.Utc == e.Utc);
            HistoryStatus = "Entrée supprimée (copie de secours : journal.jsonl.bak).";
        }

        private void ClearSimEntries() {
            if (journal == null) return;
            int n = journal.Snapshot().Count(x => x.Sim);
            if (n == 0) { HistoryStatus = "Aucune entrée du simulateur."; return; }
            string what = n > 1 ? string.Format(Fr, "les {0:N0} entrées du simulateur", n) : "l'entrée du simulateur";
            var r = MessageBox.Show("Supprimer " + what + " (et leurs images) ?", "Pianeta",
                MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (r != MessageBoxResult.OK) return;
            journal.Remove(x => x.Sim);
            HistoryStatus = string.Format(Fr, "{0:N0} entrée{1} du simulateur supprimée{1} (copie de secours : journal.jsonl.bak).", n, n > 1 ? "s" : "");
        }

        #endregion
    }
}
