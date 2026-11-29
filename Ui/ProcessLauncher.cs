using NINA.Core.Utility;
using Pianeta.Core.Processing;
using System;
using System.Windows;

namespace Pianeta.Ui {

    /// <summary>
    /// Fenêtre Traitement (jalon T1), une seule à la fois : ouverte depuis le panneau Pianeta de NINA ou par
    /// « Traiter l'empilement » dans la fenêtre Empilement.
    /// </summary>
    public static class ProcessLauncher {

        private static ProcessWindow window;

        public static void Open() => Open(null);

        /// <param name="image">Image à charger tout de suite (empilement), ou null.</param>
        internal static void Open(FloatImage image) {
            try {
                if (window == null) {
                    window = new ProcessWindow(new ProcessViewModel());
                    var main = Application.Current?.MainWindow;
                    if (main != null && main != window && main.IsLoaded) window.Owner = main;
                    window.Closed += (s, e) => window = null;
                    window.Show();
                } else {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }
                if (image != null) window.ViewModel.Load(image);
            } catch (Exception ex) {
                Logger.Error(ex);
                NINA.Core.Utility.Notification.Notification.ShowError($"Pianeta : ouverture de la fenêtre Traitement impossible ({ex.Message}).");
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
