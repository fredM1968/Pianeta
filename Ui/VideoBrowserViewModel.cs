using NINA.Core.Utility;
using Pianeta.Core;
using Pianeta.Core.Stacking;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;

namespace Pianeta.Ui {

    /// <summary>Une ligne de la liste : dossier (ou dossier parent) ou vidéo, avec sa description lue en arrière-plan.</summary>
    public sealed class VideoEntry : INotifyPropertyChanged {

        private VideoEntry(string path, string name, bool isFolder, bool isParent, string info) {
            Path = path;
            Name = name;
            IsFolder = isFolder;
            IsParent = isParent;
            this.info = info;
        }

        public static VideoEntry Parent(string path) => new VideoEntry(path, "..", true, true, "Dossier parent");
        public static VideoEntry Folder(string path) => new VideoEntry(path, System.IO.Path.GetFileName(path), true, false, "");
        public static VideoEntry Video(string path) => new VideoEntry(path, System.IO.Path.GetFileName(path), false, false, "lecture de l'en-tête…");

        public string Path { get; }
        public string Name { get; }
        public bool IsFolder { get; }
        public bool IsParent { get; }

        /// <summary>Icône (police Segoe MDL2 Assets) : dossier parent, dossier ou vidéo.</summary>
        public string Glyph => IsParent ? "" : IsFolder ? "" : "";

        private string info;
        public string Info {
            get => info;
            set { if (info == value) return; info = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Info))); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>
    /// 1.8.2 : choix de la vidéo de la fenêtre Empilement dans une liste qui reste ouverte. Un clic sur une vidéo l'affiche
    /// dans la fenêtre Empilement (première image, format, durée…) ; double-clic ou « Ouvrir » la garde et ferme la liste ;
    /// plusieurs vidéos choisies (Ctrl, Maj) peuvent être ajoutées à la série.
    /// </summary>
    public sealed class VideoBrowserViewModel : INotifyPropertyChanged {

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly StackViewModel stack;
        private int generation;
        private IReadOnlyList<VideoEntry> selected = Array.Empty<VideoEntry>();

        public VideoBrowserViewModel(StackViewModel stack) {
            this.stack = stack;
            UpCommand = new PianetaCommand(_ => Up(), _ => !string.IsNullOrEmpty(folder) && Directory.GetParent(folder) != null);
            BrowseFolderCommand = new PianetaCommand(_ => BrowseFolder());
            RecordFolderCommand = new PianetaCommand(_ => Navigate(PianetaSettings.RecordFolder), _ => Directory.Exists(PianetaSettings.RecordFolder ?? ""));
            RefreshCommand = new PianetaCommand(_ => Navigate(folder), _ => !string.IsNullOrEmpty(folder));
            OpenCommand = new PianetaCommand(_ => OpenSelected(), _ => selected.Count == 1 && !selected[0].IsFolder);
            AddSeriesCommand = new PianetaCommand(_ => AddToSeries(), _ => selected.Any(v => !v.IsFolder) && stack.IsIdle);
            CloseCommand = new PianetaCommand(_ => CloseRequested?.Invoke());
            Navigate(StartFolder());
        }

        public ObservableCollection<VideoEntry> Entries { get; } = new ObservableCollection<VideoEntry>();

        public ICommand UpCommand { get; }
        public ICommand BrowseFolderCommand { get; }
        public ICommand RecordFolderCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand OpenCommand { get; }
        public ICommand AddSeriesCommand { get; }
        public ICommand CloseCommand { get; }

        /// <summary>La fenêtre se ferme (vidéo gardée, ou bouton Fermer).</summary>
        public event Action CloseRequested;

        private string folder = "";
        /// <summary>Dossier affiché ; une saisie suivie d'Entrée y va.</summary>
        public string Folder {
            get => folder;
            set => Navigate(value);
        }

        private string statusText = "";
        public string StatusText { get => statusText; private set => Set(ref statusText, value); }

        /// <summary>Dossier de la vidéo ouverte, sinon le dernier parcouru, la dernière vidéo, le dossier d'enregistrement.</summary>
        private string StartFolder() {
            var candidates = new List<string>();
            try {
                if (!string.IsNullOrEmpty(stack.VideoPath)) candidates.Add(System.IO.Path.GetDirectoryName(stack.VideoPath));
                candidates.Add(PianetaSettings.StackBrowseFolder);
                if (!string.IsNullOrEmpty(PianetaSettings.LastVideo)) candidates.Add(System.IO.Path.GetDirectoryName(PianetaSettings.LastVideo));
                candidates.Add(PianetaSettings.RecordFolder);
            } catch (Exception) { }
            candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            foreach (string c in candidates)
                if (!string.IsNullOrWhiteSpace(c) && Directory.Exists(c)) return c;
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        /// <summary>Affiche un dossier : dossier parent, sous-dossiers, puis vidéos SER et AVI rangées par nom (donc par heure).</summary>
        public void Navigate(string dir) {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string full;
            try {
                full = System.IO.Path.GetFullPath(dir.Trim().Trim('"'));
            } catch (Exception) {
                StatusText = "Chemin incorrect : " + dir;
                Raise(nameof(Folder));
                return;
            }
            if (!Directory.Exists(full)) {
                StatusText = "Dossier introuvable : " + full;
                Raise(nameof(Folder));
                return;
            }
            int gen = ++generation;
            folder = full;
            Raise(nameof(Folder));
            PianetaSettings.StackBrowseFolder = full;
            Entries.Clear();
            var parent = Directory.GetParent(full);
            if (parent != null) Entries.Add(VideoEntry.Parent(parent.FullName));
            var folders = new List<VideoEntry>();
            var videos = new List<VideoEntry>();
            try {
                foreach (string d in Directory.EnumerateDirectories(full).OrderBy(d => System.IO.Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) {
                    try {
                        var a = File.GetAttributes(d);
                        if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    } catch (Exception) { continue; }
                    folders.Add(VideoEntry.Folder(d));
                }
                foreach (string f in Directory.EnumerateFiles(full).Where(IsVideo).OrderBy(f => System.IO.Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                    videos.Add(VideoEntry.Video(f));
            } catch (Exception ex) {
                StatusText = "Lecture du dossier impossible : " + ex.Message;
            }
            foreach (var e in folders) Entries.Add(e);
            foreach (var v in videos) Entries.Add(v);
            StatusText = videos.Count == 0
                ? "Aucune vidéo SER ou AVI dans ce dossier."
                : string.Format(Fr, "{0} vidéo{1}. Un clic l'affiche dans la fenêtre Empilement.", videos.Count, videos.Count > 1 ? "s" : "");
            CommandManager.InvalidateRequerySuggested();
            _ = DescribeAllAsync(folders, videos, gen);
        }

        private static bool IsVideo(string path) {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext == ".ser" || ext == ".avi";
        }

        /// <summary>Descriptions lues une à une en arrière-plan ; abandonnées si l'on change de dossier.</summary>
        private async Task DescribeAllAsync(List<VideoEntry> folders, List<VideoEntry> videos, int gen) {
            try {
                foreach (var v in videos) {
                    if (gen != generation) return;
                    string text = await Task.Run(() => Describe(v.Path));
                    if (gen != generation) return;
                    v.Info = text;
                }
                foreach (var d in folders) {
                    if (gen != generation) return;
                    string text = await Task.Run(() => DescribeFolder(d.Path));
                    if (gen != generation) return;
                    d.Info = text;
                }
            } catch (Exception ex) {
                Logger.Error(ex);
            }
        }

        private static string DescribeFolder(string dir) {
            try {
                int n = Directory.EnumerateFiles(dir).Count(IsVideo);
                return n == 0 ? "" : string.Format(Fr, "{0} vidéo{1}", n, n > 1 ? "s" : "");
            } catch (Exception) {
                return "accès refusé";
            }
        }

        /// <summary>Format, taille d'image, couleur, nombre d'images, durée, date et poids du fichier.</summary>
        private static string Describe(string path) {
            long bytes = 0;
            DateTime written = DateTime.MinValue;
            try {
                var fi = new FileInfo(path);
                bytes = fi.Length;
                written = fi.LastWriteTime;
            } catch (Exception) { }
            try {
                using (var s = VideoSource.Open(path)) {
                    string color = s.Layout switch {
                        VideoLayout.Rgb => "couleur",
                        VideoLayout.Bgr => "couleur",
                        VideoLayout.Bayer => "Bayer " + s.Bayer,
                        _ => "mono"
                    };
                    var parts = new List<string> {
                        string.Format(Fr, "{0} · {1} × {2} · {3} {4} bits · {5:N0} images", s.Format, s.Width, s.Height, color, s.BitDepth, s.FrameCount)
                    };
                    double sec = double.NaN;
                    if (s.TimesUtc != null && s.FrameCount > 1) sec = (s.TimesUtc[s.FrameCount - 1] - s.TimesUtc[0]).TotalSeconds;
                    else if (!double.IsNaN(s.Fps) && s.Fps > 0 && s.FrameCount > 1) sec = (s.FrameCount - 1) / s.Fps;
                    if (!double.IsNaN(sec) && sec > 0) parts.Add(Duration(sec));
                    parts.Add(s.StartUtc > DateTime.MinValue ? s.StartUtc.ToString("dd/MM/yyyy HH:mm", Fr) + " UT"
                              : written > DateTime.MinValue ? "fichier du " + written.ToString("dd/MM/yyyy HH:mm", Fr) : "");
                    parts.Add(Size(bytes));
                    return string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
                }
            } catch (Exception ex) {
                return "illisible : " + ex.Message + " · " + Size(bytes);
            }
        }

        private static string Duration(double sec) {
            if (sec < 60) return string.Format(Fr, "{0:0.#} s", sec);
            int s = (int)Math.Round(sec);
            return s < 3600 ? string.Format(Fr, "{0} min {1:00} s", s / 60, s % 60) : string.Format(Fr, "{0} h {1:00} min", s / 3600, s / 60 % 60);
        }

        private static string Size(long bytes) {
            if (bytes >= 1L << 30) return string.Format(Fr, "{0:0.0} Go", bytes / (double)(1L << 30));
            if (bytes >= 1L << 20) return string.Format(Fr, "{0:0} Mo", bytes / (double)(1L << 20));
            return string.Format(Fr, "{0:0} ko", bytes / 1024.0);
        }

        private void Up() {
            try {
                var parent = Directory.GetParent(folder);
                if (parent != null) Navigate(parent.FullName);
            } catch (Exception) { }
        }

        private void BrowseFolder() {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier des vidéos" };
            try { if (Directory.Exists(folder)) dlg.InitialDirectory = folder; } catch (Exception) { }
            if (dlg.ShowDialog() == true) Navigate(dlg.FolderName);
        }

        /// <summary>Choix courant de la liste (fenêtre : SelectionChanged).</summary>
        public void SetSelection(IReadOnlyList<VideoEntry> items) {
            selected = items ?? Array.Empty<VideoEntry>();
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>Un clic sur une vidéo : elle s'affiche dans la fenêtre Empilement.</summary>
        public void Preview(VideoEntry v) {
            if (v == null || v.IsFolder) return;
            if (string.Equals(stack.VideoPath, v.Path, StringComparison.OrdinalIgnoreCase)) return;
            if (!stack.IsIdle) { StatusText = "Un calcul est en cours dans la fenêtre Empilement : attends la fin ou annule-le."; return; }
            stack.Load(v.Path);
            bool ok = string.Equals(stack.VideoPath, v.Path, StringComparison.OrdinalIgnoreCase);
            if (ok) previewed = v.Path;
            StatusText = ok
                ? v.Name + " est affichée dans la fenêtre Empilement. Double-clic ou « Ouvrir » pour la garder."
                : "Ouverture impossible : voir l'état de la fenêtre Empilement.";
        }

        /// <summary>Dernière vidéo ouverte par un clic dans cette liste.</summary>
        private string previewed;

        /// <summary>Double-clic ou Entrée : un dossier s'ouvre ; une vidéo est gardée et la liste se ferme.</summary>
        public void Activate(VideoEntry v) {
            if (v == null) return;
            if (v.IsFolder) { Navigate(v.Path); return; }
            // 1.11.1 : la vidéo déjà ouverte dans la fenêtre Empilement (souvent déjà empilée) est rouverte : image de la
            // vidéo, analyse et empilement remis à zéro ; avant, rien ne changeait et l'empilement restait affiché
            if (string.Equals(stack.VideoPath, v.Path, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(previewed, v.Path, StringComparison.OrdinalIgnoreCase)) {
                if (!stack.IsIdle) { StatusText = "Un calcul est en cours dans la fenêtre Empilement : attends la fin ou annule-le."; return; }
                stack.Load(v.Path);
                previewed = v.Path;
            } else {
                Preview(v);
            }
            if (string.Equals(stack.VideoPath, v.Path, StringComparison.OrdinalIgnoreCase)) CloseRequested?.Invoke();
        }

        private void OpenSelected() {
            if (selected.Count == 1) Activate(selected[0]);
        }

        private void AddToSeries() {
            var paths = selected.Where(v => !v.IsFolder).Select(v => v.Path).ToList();
            if (paths.Count == 0) return;
            stack.SetSeries(paths, true);
            StatusText = string.Format(Fr, "{0} vidéo{1} ajoutée{1} à la série (rubrique « Série de vidéos » de la fenêtre Empilement).",
                                       paths.Count, paths.Count > 1 ? "s" : "");
        }

        /// <summary>La fenêtre se ferme : les descriptions en cours sont abandonnées.</summary>
        public void Dispose() => generation++;

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private bool Set<T>(ref T field, T value, [CallerMemberName] string name = null) {
            if (Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }
}
