using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Windows;

namespace Pianeta.Ui {

    /// <summary>
    /// Fenêtre Empilement (jalon E1), une seule à la fois : ouverte depuis le panneau Pianeta de NINA ou depuis la rubrique
    /// Enregistrement de l'onglet Acquisition. Elle n'utilise pas la caméra : on peut empiler pendant ou après une soirée.
    /// </summary>
    public static class StackLauncher {

        private static StackWindow window;

        /// <param name="video">Vidéo à ouvrir tout de suite (null : la fenêtre seulement).</param>
        public static void Open(string video = null) => Open(video, null);

        /// <summary>Jalon E3 : la fenêtre avec une série de vidéos à empiler (dernière série de l'onglet Acquisition).</summary>
        public static void OpenSeries(IEnumerable<string> videos) => Open(null, videos);

        private static void Open(string video, IEnumerable<string> series) {
            try {
                if (window == null) {
                    window = new StackWindow(new StackViewModel());
                    var main = Application.Current?.MainWindow;
                    if (main != null && main != window && main.IsLoaded) window.Owner = main;
                    window.Closed += (s, e) => window = null;
                    window.Show();
                } else {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }
                if (!string.IsNullOrWhiteSpace(video)) window.ViewModel.Load(video);
                if (series != null) window.ViewModel.SetSeries(series, false);
            } catch (Exception ex) {
                Logger.Error(ex);
                NINA.Core.Utility.Notification.Notification.ShowError($"Pianeta : ouverture de la fenêtre Empilement impossible ({ex.Message}).");
            }
        }

        /// <summary>Fermeture de NINA : arrête les calculs en cours et libère la vidéo.</summary>
        internal static void Close() {
            try {
                void close() => window?.Close();
                var d = Application.Current?.Dispatcher;
                if (d == null || d.CheckAccess()) close();
                else d.Invoke(new Action(close));
            } catch (Exception) { }
        }
    }
}
