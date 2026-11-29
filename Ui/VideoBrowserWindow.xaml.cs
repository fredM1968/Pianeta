using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pianeta.Ui {

    /// <summary>
    /// 1.8.2 : liste des vidéos d'un dossier, ouverte par « Ouvrir une vidéo… » de la fenêtre Empilement et posée sur ses
    /// réglages (l'aperçu reste visible). Le clic affiche la vidéo après un court délai, pour qu'un défilement au clavier
    /// n'ouvre pas chaque vidéo traversée.
    /// </summary>
    public partial class VideoBrowserWindow : Window {

        private readonly VideoBrowserViewModel viewModel;
        private readonly DispatcherTimer previewTimer;

        public VideoBrowserWindow(VideoBrowserViewModel viewModel) {
            InitializeComponent();
            WindowTheme.Apply(this);
            this.viewModel = viewModel;
            DataContext = viewModel;
            previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            previewTimer.Tick += (s, e) => {
                previewTimer.Stop();
                if (List.SelectedItems.Count == 1 && List.SelectedItem is VideoEntry v && !v.IsFolder) viewModel.Preview(v);
            };
            viewModel.CloseRequested += Close;
            Closed += (s, e) => {
                previewTimer.Stop();
                viewModel.CloseRequested -= Close;
                viewModel.Dispose();
            };
            Loaded += (s, e) => List.Focus();
        }

        private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            viewModel.SetSelection(List.SelectedItems.OfType<VideoEntry>().ToList());
            previewTimer.Stop();
            if (List.SelectedItems.Count == 1 && List.SelectedItem is VideoEntry v && !v.IsFolder) previewTimer.Start();
        }

        private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) {
            if (ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is ListBoxItem item && item.DataContext is VideoEntry v) {
                previewTimer.Stop();
                viewModel.Activate(v);
                e.Handled = true;
            }
        }

        private void List_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter && List.SelectedItems.Count == 1 && List.SelectedItem is VideoEntry v) {
                previewTimer.Stop();
                viewModel.Activate(v);
                e.Handled = true;
            } else if (e.Key == Key.Back) {
                if (viewModel.UpCommand.CanExecute(null)) viewModel.UpCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void FolderBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Enter) return;
            viewModel.Navigate(FolderBox.Text);
            FolderBox.Text = viewModel.Folder;
            List.Focus();
            e.Handled = true;
        }
    }
}
