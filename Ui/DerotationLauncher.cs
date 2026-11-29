using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Pianeta.Ui {

    /// <summary>Fenêtre Dérotation (jalon T4a), une seule à la fois : ouverte depuis le panneau Pianeta de NINA.</summary>
    public static class DerotationLauncher {

        private static DerotationWindow window;

        /// <param name="files">Jalon E3 : empilements à ajouter tout de suite (série de la fenêtre Empilement), ou null.</param>
        public static void Open(IEnumerable<string> files = null) {
            try {
                if (window == null) {
                    window = new DerotationWindow(new DerotationViewModel());
                    var main = Application.Current?.MainWindow;
                    if (main != null && main != window && main.IsLoaded) window.Owner = main;
                    window.Closed += (s, e) => window = null;
                    window.Show();
                } else {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }
                var list = files?.ToList();
                if (list != null && list.Count > 0) _ = window.ViewModel.AddFilesAsync(list);
            } catch (Exception ex) {
                Logger.Error(ex);
                NINA.Core.Utility.Notification.Notification.ShowError($"Pianeta : ouverture de la fenêtre Dérotation impossible ({ex.Message}).");
            }
        }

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
