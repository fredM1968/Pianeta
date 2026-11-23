using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using Pianeta.Core.Collimation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;

namespace Pianeta.Core {

    /// <summary>Pointage annoncé par Planitario (messages « Planitario-SlewStarted » et « Planitario-SlewEnded »).</summary>
    internal sealed class PlanitarioSlew {
        public string Name = "", Designation = "", Mode = "Slew";
        public int Hip;
        public double RaDeg = double.NaN, DecDeg = double.NaN, Mag = double.NaN;
        /// <summary>Étoile de la liste de collimation (mêmes critères que dans Pianeta).</summary>
        public bool IsCollimationStar;
        /// <summary>Fin du pointage : réussi (pointage, et astrométrie s'il y en avait une).</summary>
        public bool Success;
        public DateTime Utc = DateTime.UtcNow;

        /// <summary>Centrage par astrométrie : NINA prend la caméra.</summary>
        public bool UsesCamera => Mode == "Center" || Mode == "CenterAndRotate";

        public bool IsStar => Hip > 0;

        public string Label =>
            string.IsNullOrEmpty(Designation) || Designation == Name ? Name
            : string.IsNullOrEmpty(Name) ? Designation : Name + " (" + Designation + ")";
    }

    /// <summary>
    /// Jalon 10c : messages entre plugins de NINA (IMessageBroker, NINA 3.1 et plus).
    /// Pianeta écoute Planitario : avant un « Pointer et centrer », l'aperçu se met en pause pour que NINA ait la caméra ;
    /// à la fin, l'aperçu repart et une étoile pointée devient l'étoile de collimation du journal.
    /// Pianeta annonce l'étoile qu'il pointe (« Pianeta-CollimationStar ») : Planitario la sélectionne sur sa carte.
    /// Les en-têtes sont de simples nombres, textes et booléens : aucun type partagé entre les deux plugins.
    /// </summary>
    internal static class PluginLink {

        public const string PlanitarioSlewStarted = "Planitario-SlewStarted";
        public const string PlanitarioSlewEnded = "Planitario-SlewEnded";
        public const string PianetaCollimationStar = "Pianeta-CollimationStar";

        private static IMessageBroker broker;
        private static Guid senderId;
        private static readonly Subscriber subscriber = new Subscriber();

        /// <summary>Gestionnaires de la fenêtre ouverte (fil de l'interface) ; Planitario attend la tâche avant de pointer.</summary>
        public static Func<PlanitarioSlew, Task> SlewStartedHandler;
        public static Func<PlanitarioSlew, Task> SlewEndedHandler;

        public static bool Available => broker != null;

        public static void Initialize(IMessageBroker messageBroker, Guid pluginId) {
            broker = messageBroker;
            senderId = pluginId;
            if (broker == null) { Logger.Info("Pianeta : messagerie entre plugins indisponible (lien avec Planitario inactif)"); return; }
            try {
                broker.Subscribe(PlanitarioSlewStarted, subscriber);
                broker.Subscribe(PlanitarioSlewEnded, subscriber);
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : abonnement aux messages de Planitario impossible ({ex.Message})");
            }
        }

        public static void Teardown() {
            try {
                broker?.Unsubscribe(PlanitarioSlewStarted, subscriber);
                broker?.Unsubscribe(PlanitarioSlewEnded, subscriber);
            } catch (Exception) { }
        }

        /// <summary>Annonce l'étoile que Pianeta vient de pointer (Planitario la sélectionne sur sa carte s'il est ouvert).</summary>
        public static async Task PublishStarAsync(string name, string designation, int hip, double raDeg, double decDeg, double mag, bool centered) {
            if (broker == null) return;
            var m = new LinkMessage(senderId, PianetaCollimationStar, name);
            m.CustomHeaders["Hip"] = hip;
            m.CustomHeaders["Designation"] = designation ?? "";
            m.CustomHeaders["RaDeg"] = raDeg;
            m.CustomHeaders["DecDeg"] = decDeg;
            m.CustomHeaders["Magnitude"] = mag;
            m.CustomHeaders["Centered"] = centered;
            try {
                var publish = broker.Publish(m);
                await Task.WhenAny(publish, Task.Delay(TimeSpan.FromSeconds(5)));
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : message à Planitario non envoyé ({ex.Message})");
            }
        }

        private static PlanitarioSlew Parse(IMessage m) {
            var h = m.CustomHeaders ?? new Dictionary<string, object>();
            object Get(string k) => h.TryGetValue(k, out var v) ? v : null;
            string S(string k) => Get(k) is object v ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
            double D(string k) { try { return Get(k) is object v ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : double.NaN; } catch (Exception) { return double.NaN; } }
            int I(string k) { try { return Get(k) is object v ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : 0; } catch (Exception) { return 0; } }
            bool B(string k) { try { return Get(k) is object v && Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch (Exception) { return false; } }
            return new PlanitarioSlew {
                Name = m.Content as string ?? "",
                Designation = S("Designation"),
                Mode = S("Mode"),
                Hip = I("Hip"),
                RaDeg = D("RaDeg"),
                DecDeg = D("DecDeg"),
                Mag = D("Magnitude"),
                IsCollimationStar = B("CollimationStar"),
                Success = B("Success"),
                Utc = DateTime.UtcNow
            };
        }

        private static async Task Handle(string topic, PlanitarioSlew s) {
            try {
                bool ended = topic == PlanitarioSlewEnded;
                Logger.Info($"Pianeta : message de Planitario {topic} ({s.Label}, {s.Mode}{(ended ? (s.Success ? ", réussi" : ", échec") : "")})");
                var h = ended ? SlewEndedHandler : SlewStartedHandler;
                if (h != null) await h(s);
                else if (ended && s.Success) Remember(s);   // fenêtre fermée : l'étoile sera reprise à l'ouverture
            } catch (Exception ex) {
                Logger.Error(ex);
            }
        }

        /// <summary>Pointage réussi par Planitario : une étoile devient l'étoile de collimation, un autre objet l'efface.</summary>
        public static void Remember(PlanitarioSlew s) {
            if (!s.Success) return;
            CollimStarState.Current = s.IsStar && !double.IsNaN(s.RaDeg) && !double.IsNaN(s.DecDeg)
                ? new ChosenStar {
                    Label = s.Label, Hip = s.Hip, RaDeg = s.RaDeg, DecDeg = s.DecDeg, Mag = s.Mag,
                    Utc = s.Utc, Source = "Planitario", Centered = s.UsesCamera
                }
                : null;
        }

        private sealed class Subscriber : ISubscriber {
            public Task OnMessageReceived(IMessage message) {
                PlanitarioSlew s;
                try { s = Parse(message); } catch (Exception ex) { Logger.Warning($"Pianeta : message illisible ({ex.Message})"); return Task.CompletedTask; }
                string topic = message.Topic;
                var d = Application.Current?.Dispatcher;
                if (d == null) return Task.CompletedTask;
                return d.InvokeAsync(() => Handle(topic, s)).Task.Unwrap();
            }
        }

        private sealed class LinkMessage : IMessage {
            public LinkMessage(Guid sender, string topic, object content) { SenderId = sender; Topic = topic; Content = content; }
            public Guid SenderId { get; }
            public string Sender => "Pianeta";
            public DateTimeOffset SentAt { get; } = DateTimeOffset.UtcNow;
            public Guid MessageId { get; } = Guid.NewGuid();
            public DateTimeOffset? Expiration { get; } = DateTimeOffset.UtcNow.AddMinutes(5);
            public Guid? CorrelationId => null;
            public int Version => 1;
            public IDictionary<string, object> CustomHeaders { get; } = new Dictionary<string, object>();
            public string Topic { get; }
            public object Content { get; }
        }
    }
}
