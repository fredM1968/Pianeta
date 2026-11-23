using System;
using System.Threading.Tasks;

namespace Pianeta.Core {

    /// <summary>Source d'images de la fenêtre : voie NINA (PreviewEngine) ou voie rapide d'un fabricant (ZwoVideoEngine…).</summary>
    internal interface IPreviewEngine {

        bool IsRunning { get; }

        /// <summary>Nouvelle image à afficher (appelé sur le fil de capture, 30 fois par seconde au plus pour la voie rapide).</summary>
        event Action<Frame> FrameReady;

        /// <summary>Fin de la capture, avec la raison (null pour un arrêt demandé).</summary>
        event Action<string> Ended;

        /// <summary>Message d'information pour la barre d'état.</summary>
        event Action<string> Info;

        void Start(CaptureSettings settings);

        /// <summary>Nouveaux réglages, pris en compte avant l'image suivante.</summary>
        void Update(CaptureSettings settings);

        Task StopAsync();

        /// <summary>Arrêt synchrone (fermeture de NINA).</summary>
        void StopNow();

        EngineStats GetStats();

        /// <summary>Enregistreur branché sur la capture (null : pas d'enregistrement). Reçoit toutes les images.</summary>
        IFrameRecorder Recorder { get; set; }
    }

    /// <summary>Reçoit chaque image brute de la capture (8 bits, ou 16 bits petit-boutiste).</summary>
    internal interface IFrameRecorder {
        bool Push(ReadOnlySpan<byte> data, DateTime utc);
    }
}
