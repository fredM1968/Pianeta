using NINA.Core.Model;
using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Collimation;
using Pianeta.Core.Journal;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace Pianeta.Ui {

    /// <summary>Ligne de la liste des étoiles de collimation (gardée d'un calcul à l'autre : la sélection ne saute pas).</summary>
    public sealed class StarRow : INotifyPropertyChanged {
        private string title = "", details = "";
        public string Title { get => title; set { if (title != value) { title = value; Raise(); } } }
        public string Details { get => details; set { if (details != value) { details = value; Raise(); } } }
        internal int Hip;
        internal StarSky Sky;
        public event PropertyChangedEventHandler PropertyChanged;
        private void Raise([CallerMemberName] string n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>
    /// Jalon 10c : étoile de collimation. Liste intégrée d'étoiles brillantes et isolées (CollimationStars), triée pour le moment
    /// présent (près du télescope, les plus hautes ou près du méridien) ; « Pointer et centrer » par l'instruction Centrer de NINA
    /// (astrométrie avec la caméra : l'aperçu se met en pause) ou « Pointer seulement ». L'étoile est notée dans le journal, et
    /// chaque mesure qui suit porte son nom tant que le télescope y reste (à moins de 0,5°). Lien avec Planitario : ses pointages
    /// sont annoncés par message (pause de l'aperçu pendant l'astrométrie, étoile reprise dans le journal).
    /// </summary>
    public sealed partial class PianetaViewModel {

        private NinaServices ninaServices;

        /// <summary>1.0.1 : rubriques repliables des onglets Acquisition et Collimation.</summary>
        public FoldStates Folds { get; } = new FoldStates();
        private CancellationTokenSource pointCts;
        private bool pausedForNina;            // aperçu arrêté pour un centrage lancé par Planitario
        private DateTime lastStarRefresh = DateTime.MinValue, lastStarNow = DateTime.MinValue, lastCameraCheck = DateTime.MinValue;
        private bool? lastNinaCameraConnected;
        private const double OnStarDeg = 0.5;  // le télescope « est sur » l'étoile à moins de 0,5°

        public ObservableCollection<StarRow> StarRows { get; } = new ObservableCollection<StarRow>();
        public IReadOnlyList<string> StarSorts => StarPicker.Sorts;

        public ICommand PointCenterCommand { get; private set; }
        public ICommand PointSlewCommand { get; private set; }
        public ICommand CancelPointCommand { get; private set; }

        private void InitStars(NinaServices services) {
            ninaServices = services;
            selectedStarSort = StarPicker.Sorts.Contains(PianetaSettings.StarSort) ? PianetaSettings.StarSort : StarPicker.SortNearScope;
            starMinAlt = Clamp(PianetaSettings.StarMinAlt, 0, 85);
            PointCenterCommand = new PianetaCommand(async _ => await PointAsync(true), _ => pointCts == null && selectedStarRow != null);
            PointSlewCommand = new PianetaCommand(async _ => await PointAsync(false), _ => pointCts == null && selectedStarRow != null);
            CancelPointCommand = new PianetaCommand(_ => pointCts?.Cancel(), _ => pointCts != null);
            PluginLink.SlewStartedHandler = OnPlanitarioSlewStarted;
            PluginLink.SlewEndedHandler = OnPlanitarioSlewEnded;
            RefreshStars();
            UpdateStarNow();
        }

        /// <summary>Fermeture de la fenêtre : Planitario ne parle plus à cette fenêtre.</summary>
        private void ShutdownStars() {
            if (PluginLink.SlewStartedHandler == (Func<PlanitarioSlew, Task>)OnPlanitarioSlewStarted) PluginLink.SlewStartedHandler = null;
            if (PluginLink.SlewEndedHandler == (Func<PlanitarioSlew, Task>)OnPlanitarioSlewEnded) PluginLink.SlewEndedHandler = null;
            try { pointCts?.Cancel(); } catch (Exception) { }
        }

        /// <summary>Appelé par la minuterie de la fenêtre (2 fois par seconde) : liste toutes les 30 s, ligne d'état toutes les 2 s.</summary>
        private void TickStars() {
            var now = DateTime.UtcNow;
            if ((now - lastStarRefresh).TotalSeconds >= 30) RefreshStars();
            if ((now - lastStarNow).TotalSeconds >= 2) UpdateStarNow();
            // 0.10.6 : caméra connectée (ou déconnectée) dans NINA pendant que l'aperçu est arrêté : prise en compte sans « Actualiser »
            if (!IsRunning && pointCts == null && (now - lastCameraCheck).TotalSeconds >= 2) {
                lastCameraCheck = now;
                bool connected = NinaCamera.Describe(mediator).Connected;
                // seulement quand l'état change dans NINA (pas de nouvelle recherche toutes les 2 s si la caméra reste introuvable)
                if (lastNinaCameraConnected.HasValue && connected != lastNinaCameraConnected.Value && connected != HasCamera) RefreshCamera();
                lastNinaCameraConnected = connected;
            }
        }

        #region Réglages et liste

        private string selectedStarSort = StarPicker.SortNearScope;
        public string SelectedStarSort {
            get => selectedStarSort;
            set { if (value != null && SetField(ref selectedStarSort, value)) { PianetaSettings.StarSort = value; RefreshStars(); } }
        }

        private double starMinAlt = 40;
        public string StarMinAltText {
            get => starMinAlt.ToString("0", Fr);
            set {
                string t = (value ?? "").Trim().Replace(',', '.');
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) {
                    starMinAlt = Clamp(v, 0, 85);
                    PianetaSettings.StarMinAlt = starMinAlt;
                    RefreshStars();
                }
                RaisePropertyChanged();
            }
        }

        private StarRow selectedStarRow;
        public StarRow SelectedStarRow {
            get => selectedStarRow;
            set {
                // liste mise à jour : WPF peut remettre la sélection à vide, on garde alors la ligne choisie
                if (value == null && refreshingStars) return;
                if (SetField(ref selectedStarRow, value)) CommandManager.InvalidateRequerySuggested();
            }
        }
        private bool refreshingStars;

        private string starListInfo = "";
        public string StarListInfo { get => starListInfo; private set => SetField(ref starListInfo, value); }

        private string starNowText = "";
        public string StarNowText { get => starNowText; private set => SetField(ref starNowText, value); }

        private string starStatus = "";
        public string StarStatus { get => starStatus; private set => SetField(ref starStatus, value); }

        private bool pointing;
        public bool Pointing { get => pointing; private set { if (SetField(ref pointing, value)) CommandManager.InvalidateRequerySuggested(); } }

        /// <summary>Lieu du profil NINA (Options › Général › Astrométrie), longitude positive à l'est.</summary>
        private (double Lat, double Lon, bool Known) Site() {
            double lat = Reflect.Num(Reflect.GetPath(profile, "ActiveProfile.AstrometrySettings.Latitude"), double.NaN);
            double lon = Reflect.Num(Reflect.GetPath(profile, "ActiveProfile.AstrometrySettings.Longitude"), double.NaN);
            bool known = !double.IsNaN(lat) && !double.IsNaN(lon) && !(lat == 0 && lon == 0);
            return (double.IsNaN(lat) ? 45 : lat, double.IsNaN(lon) ? 0 : lon, known);
        }

        private void RefreshStars() {
            lastStarRefresh = DateTime.UtcNow;
            try {
                var site = Site();
                var scope = ninaServices?.ScopeJ2000();
                string sort = selectedStarSort == StarPicker.SortNearScope && !scope.HasValue ? StarPicker.SortHighest : selectedStarSort;
                var ranked = StarPicker.Rank(DateTime.UtcNow, site.Lat, site.Lon, scope, starMinAlt, sort).Take(40).ToList();

                var old = StarRows.ToDictionary(r => r.Hip);
                var rows = new List<StarRow>();
                foreach (var k in ranked) {
                    if (!old.TryGetValue(k.Star.Hip, out var row)) row = new StarRow { Hip = k.Star.Hip };
                    row.Sky = k;
                    row.Title = StarPicker.Title(k);
                    row.Details = StarPicker.Details(k);
                    rows.Add(row);
                }
                refreshingStars = true;
                try { Sync(StarRows, rows); } finally { refreshingStars = false; }
                if (selectedStarRow != null && !rows.Contains(selectedStarRow)) SelectedStarRow = null;

                var info = new List<string> {
                    ranked.Count == 0 ? string.Format(Fr, "Aucune étoile de la liste au-dessus de {0:0}° en ce moment.", starMinAlt)
                                      : string.Format(Fr, "{0} étoile(s) au-dessus de {1:0}°{2}.", ranked.Count, starMinAlt, ranked.Count >= 40 ? " (les 40 premières)" : "")
                };
                if (!site.Known) info.Add("Lieu absent du profil NINA (Options › Général › Astrométrie) : hauteurs fausses.");
                if (selectedStarSort == StarPicker.SortNearScope && !scope.HasValue) info.Add("Monture non connectée : tri par hauteur.");
                StarListInfo = string.Join(" ", info);
            } catch (Exception ex) {
                Logger.Error(ex);
                StarListInfo = "Calcul de la liste impossible : " + ex.Message;
            }
        }

        /// <summary>Ligne d'état : l'étoile sur laquelle se trouve le télescope.</summary>
        private void UpdateStarNow() {
            lastStarNow = DateTime.UtcNow;
            try {
                var cur = CollimStarState.Current;
                var scope = ninaServices?.ScopeJ2000();
                if (!scope.HasValue) {
                    StarNowText = cur == null ? "Monture non connectée dans NINA."
                        : string.Format(Fr, "Monture non connectée. Dernière étoile pointée : {0} à {1:HH:mm} ({2}).", cur.Label, cur.Utc.ToLocalTime(), cur.Source);
                    return;
                }
                string on = ScopeStar(scope.Value, out bool isChosen);
                if (on == null) {
                    var n = StarPicker.Nearest(scope.Value.Ra, scope.Value.Dec, 180);
                    StarNowText = n.HasValue
                        ? string.Format(Fr, "Télescope sur aucune étoile de la liste (la plus proche : {0}, à {1:0}°).", StarPicker.Label(n.Value),
                                        StarPicker.Separation(scope.Value.Ra, scope.Value.Dec, n.Value.RaDeg, n.Value.DecDeg))
                        : "Télescope sur aucune étoile de la liste.";
                    return;
                }
                double? alt = ninaMount?.AltitudeDeg;
                StarNowText = string.Format(Fr, "Télescope sur {0}{1}{2}.", on, alt.HasValue ? string.Format(Fr, " · hauteur {0:0}°", alt.Value) : "",
                    isChosen && cur != null ? string.Format(Fr, " · {0} par {1} à {2:HH:mm}", cur.Centered ? "centrée" : "pointée", cur.Source, cur.Utc.ToLocalTime()) : "");
            } catch (Exception) {
                StarNowText = "";
            }
        }

        /// <summary>
        /// Étoile sur laquelle se trouve le télescope (à moins de 0,5°) : l'étoile choisie si c'est elle, sinon une étoile de la liste.
        /// </summary>
        private static string ScopeStar((double Ra, double Dec) scope, out bool isChosen) {
            isChosen = false;
            var cur = CollimStarState.Current;
            if (cur != null && StarPicker.Separation(scope.Ra, scope.Dec, cur.RaDeg, cur.DecDeg) <= OnStarDeg) { isChosen = true; return cur.Label; }
            var n = StarPicker.Nearest(scope.Ra, scope.Dec, OnStarDeg);
            return n.HasValue ? StarPicker.Label(n.Value) : null;
        }

        /// <summary>Étoile à noter dans une entrée du journal (null : inconnue ou télescope ailleurs).</summary>
        private string JournalStar() {
            try {
                var scope = ninaServices?.ScopeJ2000();
                if (scope.HasValue) return ScopeStar(scope.Value, out _);
                // sans monture connectée : la dernière étoile pointée, si c'était il y a moins de 3 h
                var cur = CollimStarState.Current;
                return cur != null && (DateTime.UtcNow - cur.Utc).TotalHours < 3 ? cur.Label : null;
            } catch (Exception) {
                return null;
            }
        }

        #endregion

        #region Pointage

        private async Task PointAsync(bool center) {
            var row = selectedStarRow;
            if (row?.Sky == null) { StarStatus = "Choisis d'abord une étoile dans la liste."; return; }
            if (pointCts != null) return;
            var star = row.Sky.Star;
            string label = StarPicker.Label(star);
            if (ninaServices == null || !ninaServices.MountConnected) { StarStatus = "Connecte d'abord la monture dans l'onglet Monture de NINA."; return; }
            if (ninaServices.MountParked) { StarStatus = "La monture est parquée : sors-la du parcage dans NINA, puis recommence."; return; }
            if (IsRecording) { StarStatus = "Arrête d'abord l'enregistrement."; return; }
            if (assistantRunning || actionRunning || guideRunning || measuring) { StarStatus = "Arrête d'abord l'assistant, la collimation guidée ou la mesure en cours."; return; }
            if (center && !ninaServices.CanCenter) { StarStatus = "Centrage indisponible (services de NINA absents) : utilise « Pointer seulement »."; return; }
            if (center && !NinaCamera.Describe(mediator).Connected) {
                StarStatus = "Le centrage par astrométrie se fait avec la caméra de l'onglet Caméra de NINA : connecte-la, ou utilise « Pointer seulement ».";
                return;
            }

            pointCts = new CancellationTokenSource();
            var token = pointCts.Token;
            Pointing = true;
            bool resume = false;
            reachedTarget = false;
            string trackingNote = "";
            try {
                // 0.10.7 : sans suivi, l'étoile quitte le petit champ en quelques secondes et l'astrométrie voit des traînées
                if (!ninaServices.TrackingEnabled) {
                    trackingNote = ninaServices.StartSiderealTracking() ? " Suivi sidéral activé (il était arrêté)."
                                                                        : " Attention : le suivi de la monture est arrêté (onglet Monture de NINA).";
                }
                if (center && IsRunning && !(engine is SimulatorEngine)) {
                    // NINA va poser avec la caméra : l'aperçu la lui rend, il repartira après le centrage
                    resume = true;
                    await StopAsync();
                }
                StarStatus = center ? string.Format(Fr, "Pointage et centrage sur {0}… (fenêtre d'astrométrie de NINA)", label)
                                    : string.Format(Fr, "Pointage vers {0}…", label);
                if (center) {
                    solveFailures = 0;
                    inNinaWait = false;
                    var progress = new Progress<ApplicationStatus>(s => {
                        string t = s?.Status;
                        if (pointCts == null) return;
                        // la monture a-t-elle atteint l'étoile ? (si le centrage échoue ensuite, l'étoile reste notée comme pointée)
                        if (!reachedTarget && IsNear(star, 1)) reachedTarget = true;
                        if (!string.IsNullOrWhiteSpace(t)) StarStatus = CenterStatus(label, t);
                    });
                    await ninaServices.CenterAsync(star.RaDeg, star.DecDeg, progress, token);
                } else {
                    if (!await ninaServices.SlewAsync(star.RaDeg, star.DecDeg, token)) throw new InvalidOperationException("la monture n'a pas accepté le pointage");
                }
                token.ThrowIfCancellationRequested();

                CollimStarState.Current = new ChosenStar {
                    Label = label, Hip = star.Hip, RaDeg = star.RaDeg, DecDeg = star.DecDeg, Mag = star.Mag,
                    Utc = DateTime.UtcNow, Source = "Pianeta", Centered = center
                };
                JournalStarPointed(label, star.Mag, "Pianeta", center);
                StarStatus = (center
                    ? string.Format(Fr, "{0} pointée et centrée ({1:HH:mm}). Démarre l'aperçu si besoin, puis l'assistant.", label, DateTime.Now)
                    : string.Format(Fr, "{0} pointée ({1:HH:mm}). Centre-la au chercheur si elle n'est pas dans le champ, puis « Centrer l'étoile » de l'assistant.", label, DateTime.Now))
                    + trackingNote;
                _ = PluginLink.PublishStarAsync(star.Name, star.Designation, star.Hip, star.RaDeg, star.DecDeg, star.Mag, center);
            } catch (OperationCanceledException) {
                bool there = center && RememberIfThere(star, label, "centrage annulé");
                StarStatus = (there ? string.Format(Fr, "Centrage annulé : le télescope est pointé sur {0}, sans astrométrie.", label) : "Pointage annulé.") + trackingNote;
            } catch (Exception ex) {
                Logger.Error(ex);
                bool there = center && RememberIfThere(star, label, "centrage par astrométrie échoué");
                StarStatus = center
                    ? string.Format(Fr, "Centrage sur {0} impossible : {1}.{2} Le petit champ de la caméra planétaire demande assez d'étoiles : allonge la pose d'astrométrie (Options › Astrométrie de NINA), retire la Barlow. Si l'étoile est déjà dans le champ (démarre l'aperçu), « Centrer l'étoile » de l'assistant la centre sans astrométrie.",
                                    label, ex.Message.TrimEnd('.'), there ? " Le télescope est pointé dessus." : "")
                    : string.Format(Fr, "Pointage vers {0} impossible : {1}.", label, ex.Message.TrimEnd('.'));
            } finally {
                pointCts?.Dispose();
                pointCts = null;
                Pointing = false;
                RefreshStars();
                UpdateStarNow();
            }
            if (resume) await ResumeAfterNinaAsync();
        }

        /// <summary>Après un centrage : on attend que NINA ait fini de poser, puis l'aperçu repart.</summary>
        private async Task ResumeAfterNinaAsync() {
            for (int i = 0; i < 40 && NinaCamera.NinaIsExposing(mediator); i++) await Task.Delay(500);
            if (IsRunning) return;
            try {
                await StartStopAsync();
            } catch (Exception ex) {
                Logger.Error(ex);
                StatusText = "Reprise de l'aperçu impossible : " + ex.Message;
            }
        }

        // 0.10.6 : NINA attend entre deux astrométries (« En attente 01:41 ») : on dit pourquoi
        private static readonly Regex NinaCountdown = new Regex(@"^\s*(En attente|Waiting)\b\D*(\d{1,2}(?::\d{2}){1,2})",
                                                                 RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private int solveFailures;
        private bool inNinaWait;

        private string CenterStatus(string label, string ninaText) {
            var m = NinaCountdown.Match(ninaText);
            if (!m.Success) { inNinaWait = false; return label + " : " + ninaText; }
            if (!inNinaWait) {
                // une attente courte est la stabilisation de la monture ; une attente longue suit une astrométrie manquée
                if (CountdownSeconds(m.Groups[2].Value) < 15) return label + " : " + ninaText;
                inNinaWait = true;
                solveFailures++;
            }
            int attempts = (int)Reflect.Num(Reflect.GetPath(profile, "ActiveProfile.PlateSolveSettings.NumberOfAttempts"), 0);
            string of = attempts > 1 ? string.Format(Fr, " (tentative {0} sur {1})", Math.Min(solveFailures + 1, attempts), attempts) : "";
            return string.Format(Fr, "{0} : l'astrométrie a échoué (pas assez d'étoiles dans le champ ?) ; NINA réessaie dans {1}{2}. « Annuler » arrête.",
                                 label, m.Groups[2].Value, of);
        }

        private static int CountdownSeconds(string t) {
            int total = 0;
            foreach (var part in t.Split(':')) total = total * 60 + (int.TryParse(part, out int v) ? v : 0);
            return total;
        }

        private bool reachedTarget;   // la monture a été à moins de 1° de l'étoile pendant le centrage

        private bool IsNear(CollimStarEntry star, double maxDeg) {
            var scope = ninaServices?.ScopeJ2000();
            return scope.HasValue && StarPicker.Separation(scope.Value.Ra, scope.Value.Dec, star.RaDeg, star.DecDeg) <= maxDeg;
        }

        /// <summary>
        /// Centrage annulé ou manqué : si la monture a atteint l'étoile pendant le centrage, ou y est encore (à moins de 1°),
        /// elle est notée comme pointée (0.10.7 : même si elle a dérivé depuis, suivi arrêté par exemple).
        /// </summary>
        private bool RememberIfThere(CollimStarEntry star, string label, string note) {
            try {
                if (!reachedTarget && !IsNear(star, 1)) return false;
                CollimStarState.Current = new ChosenStar {
                    Label = label, Hip = star.Hip, RaDeg = star.RaDeg, DecDeg = star.DecDeg, Mag = star.Mag,
                    Utc = DateTime.UtcNow, Source = "Pianeta", Centered = false
                };
                JournalStarPointed(label, star.Mag, "Pianeta", false, note);
                return true;
            } catch (Exception) {
                return false;
            }
        }

        private void JournalStarPointed(string label, double mag, string source, bool centered, string note = null) {
            try {
                var e = NewEntry(JournalKind.Star);
                // pointage réel de la monture, même si le simulateur tourne : ni caméra, ni pose, ni gain
                e.Sim = false;
                e.Camera = null;
                e.ExposureMs = null;
                e.Gain = null;
                e.Barlow = null;
                e.Context = null;
                e.AltitudeDeg = ninaMount != null && ninaMount.Available ? ninaMount.AltitudeDeg : null;
                e.Star = label;
                e.Text = string.Format(Fr, "{0}{1} : {2} par {3}{4}", label, double.IsNaN(mag) ? "" : string.Format(Fr, ", mag {0:0.0}", mag),
                                       centered ? "pointée et centrée" : "pointée", source, string.IsNullOrEmpty(note) ? "" : " (" + note + ")");
                AddEntry(e);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : journal ({ex.Message})");
            }
        }

        #endregion

        #region Planitario

        private async Task OnPlanitarioSlewStarted(PlanitarioSlew s) {
            if (s.UsesCamera && IsRunning && !(engine is SimulatorEngine) && !IsRecording && pointCts == null) {
                pausedForNina = true;
                await StopAsync();
                StarStatus = string.Format(Fr, "Planitario pointe et centre {0} : aperçu en pause, la caméra est à NINA pour l'astrométrie.", s.Label);
            } else {
                StarStatus = string.Format(Fr, "Planitario pointe {0}…", s.Label);
            }
        }

        private Task OnPlanitarioSlewEnded(PlanitarioSlew s) {
            PluginLink.Remember(s);
            if (s.Success && s.IsStar) JournalStarPointed(s.Label, s.Mag, "Planitario", s.UsesCamera);
            StarStatus = !s.Success ? string.Format(Fr, "Pointage de {0} par Planitario : échec ou annulé.", s.Label)
                       : s.IsStar ? string.Format(Fr, "{0} {1} par Planitario ({2:HH:mm}) : étoile de collimation du journal{3}.", s.Label,
                                                  s.UsesCamera ? "pointée et centrée" : "pointée", DateTime.Now,
                                                  s.IsCollimationStar ? "" : " (hors de la liste conseillée)")
                       : string.Format(Fr, "Planitario a pointé {0}.", s.Label);
            if (pausedForNina) {
                pausedForNina = false;
                _ = ResumeAfterNinaAsync();
            }
            RefreshStars();
            UpdateStarNow();
            return Task.CompletedTask;
        }

        #endregion
    }
}
