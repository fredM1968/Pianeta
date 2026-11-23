using Pianeta.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace Pianeta.Ui {

    /// <summary>
    /// 1.0.1 : rubriques repliables des onglets Acquisition et Collimation (comme les volets de FireCapture).
    /// Liaison XAML : IsExpanded="{Binding Folds[AcqGain]}". Les rubriques ouvertes sont gardées dans le profil NINA.
    /// </summary>
    public sealed class FoldStates : INotifyPropertyChanged {

        /// <summary>Rubriques ouvertes au premier lancement.</summary>
        private static readonly string[] Defaults = { "AcqGain", "AcqHisto", "AcqRecord", "AcqResolution", "ColSource", "ColStar", "ColAssistant" };

        private readonly HashSet<string> open;

        public FoldStates() {
            string saved = PianetaSettings.OpenSections;
            open = saved == null
                ? new HashSet<string>(Defaults)
                : new HashSet<string>(saved.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
        }

        public bool this[string key] {
            get => key != null && open.Contains(key);
            set {
                if (key == null) return;
                bool changed = value ? open.Add(key) : open.Remove(key);
                if (!changed) return;
                PianetaSettings.OpenSections = string.Join(",", open.OrderBy(s => s));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            }
        }

        /// <summary>Ouvre une rubrique (par exemple celle de « Étape suivante » quand une collimation guidée démarre).</summary>
        public void Open(params string[] keys) {
            foreach (var k in keys) this[k] = true;
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
