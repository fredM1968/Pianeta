using NINA.Core.Utility;
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pianeta.Ui {

    /// <summary>
    /// Bip de guidage (jalon 6) : plus aigu et plus rapide à l'approche de la cible, double bip quand elle est atteinte.
    /// Joué sur un fil à part (Beep de Windows bloque le temps du son).
    /// </summary>
    internal sealed class GuideSound : IDisposable {

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool Beep(uint frequency, uint duration);

        private readonly Thread thread;
        private volatile bool disposed;
        private volatile bool approaching;       // bips d'approche
        private volatile int reachedPending;     // double bip à jouer
        private double proximity;                // 0 : loin, 1 : sur la cible

        public volatile bool Enabled = true;

        public GuideSound() {
            thread = new Thread(Run) { IsBackground = true, Name = "Pianeta bip" };
            thread.Start();
        }

        /// <summary>Approche de la cible : proximité de 0 (loin) à 1 (atteinte).</summary>
        public void Approach(double p) {
            Volatile.Write(ref proximity, Math.Max(0, Math.Min(1, p)));
            approaching = true;
        }

        public void Reached() {
            approaching = false;
            reachedPending = 1;
        }

        public void Silence() {
            approaching = false;
            reachedPending = 0;
        }

        private void Run() {
            while (!disposed) {
                try {
                    if (!Enabled) { Thread.Sleep(100); continue; }
                    if (Interlocked.Exchange(ref reachedPending, 0) == 1) {
                        Beep(1300, 90);
                        Thread.Sleep(40);
                        Beep(1750, 160);
                        continue;
                    }
                    if (approaching) {
                        double p = Volatile.Read(ref proximity);
                        Beep((uint)(380 + 1100 * p), 55);
                        Thread.Sleep((int)(90 + 650 * (1 - p)));
                        continue;
                    }
                    Thread.Sleep(80);
                } catch (Exception ex) {
                    Logger.Error(ex);
                    Thread.Sleep(500);
                }
            }
        }

        public void Dispose() => disposed = true;
    }

    /// <summary>
    /// Voix de guidage : synthèse vocale de Windows (SAPI, voix française si elle est installée), sans bibliothèque à ajouter.
    /// Chaque phrase interrompt la précédente.
    /// </summary>
    internal sealed class GuideVoice {

        private object voice;
        private bool failed;

        public bool Enabled = true;

        public void Say(string text) {
            if (!Enabled || failed || string.IsNullOrWhiteSpace(text)) return;
            try {
                if (voice == null) {
                    var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                    if (type == null) { failed = true; return; }
                    voice = Activator.CreateInstance(type);
                    try {
                        dynamic voices = ((dynamic)voice).GetVoices("Language=40C", "");   // 40C : français (France)
                        if (voices.Count > 0) ((dynamic)voice).Voice = voices.Item(0);
                    } catch (Exception) { }
                }
                ((dynamic)voice).Speak(text, 1 | 2);   // asynchrone, en coupant la phrase en cours
            } catch (Exception ex) {
                failed = true;
                Logger.Warning($"Pianeta : synthèse vocale indisponible ({ex.Message}).");
            }
        }
    }
}
