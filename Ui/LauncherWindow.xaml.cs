using NINA.Core.Utility;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace Pianeta.Ui {

    /// <summary>
    /// 1.12.0 : petite fenêtre de lancement, ouverte par la tuile « Ouvrir Pianeta » du panneau de NINA, sous la tuile :
    /// Acquisition / Collimation, Empilement, Dérotation et Traitement. Un clic sur une tuile referme cette fenêtre et ouvre
    /// la fenêtre choisie (ou la ramène au premier plan si elle est déjà ouverte). Une seule à la fois ; Échap la referme.
    /// </summary>
    public partial class LauncherWindow : Window {

        private static LauncherWindow current;

        private readonly Action openAcquisition;
        private double anchorTop = double.NaN;   // haut de la tuile du panneau (DIP) : au-dessus d'elle si la place manque dessous
        private bool launching;

        private LauncherWindow(Action openAcquisition) {
            InitializeComponent();
            WindowTheme.Apply(this);
            this.openAcquisition = openAcquisition;
            Loaded += (s, e) => {
                KeepOnScreen();
                AcqTile.Focus();
            };
        }

        /// <summary>Ouvre la fenêtre de lancement sous <paramref name="anchor"/> (la tuile du panneau), ou la ramène au premier plan.</summary>
        /// <param name="openAcquisition">Ouverture de la fenêtre Acquisition / Collimation (elle a besoin des services de NINA du panneau).</param>
        internal static void ShowNear(FrameworkElement anchor, Action openAcquisition) {
            try {
                if (current != null) {
                    if (current.WindowState == WindowState.Minimized) current.WindowState = WindowState.Normal;
                    current.Activate();
                    return;
                }
                var w = new LauncherWindow(openAcquisition);
                var main = Application.Current?.MainWindow;
                if (main != null && main != w && main.IsLoaded) w.Owner = main;
                if (!w.PlaceUnder(anchor)) {
                    w.WindowStartupLocation = w.Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
                }
                w.Closed += (s, e) => { if (current == w) current = null; };
                current = w;
                w.Show();
            } catch (Exception ex) {
                Logger.Error(ex);
                current = null;
                NINA.Core.Utility.Notification.Notification.ShowError($"Pianeta : ouverture impossible ({ex.Message}).");
            }
        }

        /// <summary>Fermeture de NINA.</summary>
        internal static void CloseCurrent() {
            try {
                void close() => current?.Close();
                var d = Application.Current?.Dispatcher;
                if (d == null || d.CheckAccess()) close();
                else d.Invoke(new Action(close));
            } catch (Exception) { }
        }

        private void Acquisition_Click(object sender, RoutedEventArgs e) => Launch(openAcquisition);

        private void Stack_Click(object sender, RoutedEventArgs e) => Launch(() => StackLauncher.Open());

        private void Derotation_Click(object sender, RoutedEventArgs e) => Launch(() => DerotationLauncher.Open());

        private void Process_Click(object sender, RoutedEventArgs e) => Launch(() => ProcessLauncher.Open());

        /// <summary>Referme d'abord cette fenêtre (NINA reprend la main), puis ouvre la fenêtre choisie, qui passe devant.</summary>
        private void Launch(Action open) {
            if (launching) return;
            launching = true;
            Close();
            open?.Invoke();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Escape) {
                Close();
                e.Handled = true;
            }
        }

        // --- Position : sous la tuile du panneau, sans déborder de l'écran ---

        private bool PlaceUnder(FrameworkElement anchor) {
            try {
                if (anchor == null || !anchor.IsVisible) return false;
                var source = PresentationSource.FromVisual(anchor);
                if (source?.CompositionTarget == null) return false;
                var fromDevice = source.CompositionTarget.TransformFromDevice;
                Point top = fromDevice.Transform(anchor.PointToScreen(new Point(0, 0)));
                Point bottom = fromDevice.Transform(anchor.PointToScreen(new Point(0, anchor.ActualHeight)));
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = top.X;
                Top = bottom.Y + 4;
                anchorTop = top.Y;
                return true;
            } catch (Exception) {
                return false;
            }
        }

        private void KeepOnScreen() {
            try {
                if (WindowStartupLocation != WindowStartupLocation.Manual) return;
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget == null) return;
                var toDevice = source.CompositionTarget.TransformToDevice;
                var fromDevice = source.CompositionTarget.TransformFromDevice;
                Point c = toDevice.Transform(new Point(Left + ActualWidth / 2, Top));
                IntPtr monitor = MonitorFromPoint(new NativePoint { X = (int)c.X, Y = (int)c.Y }, MonitorDefaultToNearest);
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return;
                Point a = fromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
                Point b = fromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
                double top = Top;
                if (top + ActualHeight > b.Y && !double.IsNaN(anchorTop) && anchorTop - 4 - ActualHeight >= a.Y) {
                    top = anchorTop - 4 - ActualHeight;
                }
                Left = Math.Max(a.X, Math.Min(Left, b.X - ActualWidth));
                Top = Math.Max(a.Y, Math.Min(top, b.Y - ActualHeight));
            } catch (Exception) {
                // position gardée telle quelle
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        private const uint MonitorDefaultToNearest = 2;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    }
}
