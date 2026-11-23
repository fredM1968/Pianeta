using NINA.Astrometry;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Core.Utility.WindowService;
using NINA.Equipment.Interfaces;
using NINA.Equipment.Interfaces.Mediator;
using NINA.PlateSolving.Interfaces;
using NINA.Profile.Interfaces;
using NINA.Sequencer.SequenceItem.Platesolving;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pianeta.Core {

    /// <summary>
    /// Jalon 10c : services de NINA pour pointer une étoile. « Pointer et centrer » exécute l'instruction Centrer du séquenceur
    /// de NINA (pointage, astrométrie avec la caméra de l'onglet Caméra, synchronisation, nouveau pointage jusqu'au seuil des options
    /// d'astrométrie), avec sa fenêtre d'état. Les réglages viennent du profil : Options › Astrométrie (pose, gain, filtre, seuil).
    /// </summary>
    public sealed class NinaServices {

        public IProfileService Profile;
        public ITelescopeMediator Telescope;
        public IImagingMediator Imaging;
        public IFilterWheelMediator FilterWheel;
        public IGuiderMediator Guider;
        public IDomeMediator Dome;
        public IDomeFollower DomeFollower;
        public IPlateSolverFactory PlateSolver;
        public IWindowServiceFactory Windows;

        public bool CanCenter => Profile != null && Telescope != null && Imaging != null && FilterWheel != null && Guider != null
                                 && Dome != null && DomeFollower != null && PlateSolver != null && Windows != null;

        public bool MountConnected {
            get { try { return Telescope?.GetInfo()?.Connected == true; } catch (Exception) { return false; } }
        }

        public bool MountParked {
            get { try { return Telescope?.GetInfo()?.AtPark == true; } catch (Exception) { return false; } }
        }

        /// <summary>Suivi en marche (vrai aussi si l'état est illisible : on ne touche alors à rien).</summary>
        public bool TrackingEnabled {
            get { try { var i = Telescope?.GetInfo(); return i == null || !i.Connected || i.TrackingEnabled; } catch (Exception) { return true; } }
        }

        /// <summary>Met la monture en suivi sidéral (0.10.7 : une étoile de collimation doit être suivie).</summary>
        public bool StartSiderealTracking() {
            try {
                bool ok = Telescope.SetTrackingMode(TrackingMode.Sidereal);
                Logger.Info($"Pianeta : suivi sidéral {(ok ? "activé" : "refusé par la monture")} avant le pointage d'une étoile de collimation");
                return ok;
            } catch (Exception ex) {
                Logger.Warning($"Pianeta : activation du suivi impossible ({ex.Message})");
                return false;
            }
        }

        /// <summary>Position du télescope en J2000 (degrés), null si la monture n'est pas connectée.</summary>
        public (double Ra, double Dec)? ScopeJ2000() {
            try {
                if (!MountConnected) return null;
                var c = Telescope.GetCurrentPosition();
                if (c == null) return null;
                var j = c.Transform(Epoch.J2000);
                return (j.RADegrees, j.Dec);
            } catch (Exception) {
                return null;
            }
        }

        private static Coordinates J2000(double raDeg, double decDeg) => new Coordinates(raDeg, decDeg, Epoch.J2000, Coordinates.RAType.Degrees);

        /// <summary>Pointage seul (sans astrométrie).</summary>
        public Task<bool> SlewAsync(double raDeg, double decDeg, CancellationToken token) =>
            Telescope.SlewToCoordinatesAsync(J2000(raDeg, decDeg), token);

        /// <summary>Pointer et centrer par l'instruction Centrer de NINA ; lève une exception si l'astrométrie échoue.</summary>
        public async Task CenterAsync(double raDeg, double decDeg, IProgress<ApplicationStatus> progress, CancellationToken token) {
            var item = new Center(Profile, Telescope, Imaging, FilterWheel, Guider, Dome, DomeFollower, PlateSolver, Windows) {
                Coordinates = new InputCoordinates { Coordinates = J2000(raDeg, decDeg) }
            };
            Logger.Info($"Pianeta : pointer et centrer (AD {raDeg:0.0000}°, Déc {decDeg:0.0000}°, J2000)");
            await item.Execute(progress, token);
        }
    }
}
