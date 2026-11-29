using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile;
using NINA.Profile.Interfaces;
using Pianeta.Core;
using System;
using System.ComponentModel.Composition;
using System.Threading.Tasks;

namespace Pianeta {

    /// <summary>
    /// Point d'entrée du plugin, découvert par NINA via MEF. Il prépare les réglages (enregistrés dans le profil NINA) ;
    /// le panneau de l'onglet Imagerie est PianetaDockableVM, la fenêtre est PianetaWindow.
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class PianetaPlugin : PluginBase {

        [ImportingConstructor]
        public PianetaPlugin(IProfileService profileService, IMessageBroker messageBroker) {
            PianetaSettings.Initialize(new PluginOptionsAccessor(profileService, Guid.Parse(Identifier)));
            // les SDK des fabricants seront pris dans NINA (DLL déjà chargées), pas rechargés une seconde fois
            NativeLibraries.Register();
            // 0.10.5 (jalon 10c) : messages de Planitario (pointage d'une étoile de collimation), dès le démarrage de NINA
            PluginLink.Initialize(messageBroker, Guid.Parse(Identifier));
        }

        public override Task Teardown() {
            PluginLink.Teardown();
            // la fenêtre se ferme avec NINA (fenêtre propriétaire) ; on s'assure seulement que la caméra est rendue
            Ui.LauncherWindow.CloseCurrent();   // 1.12.0
            Dockables.PianetaDockableVM.CloseWindow();
            Ui.StackLauncher.Close();   // jalon E1
            Ui.ProcessLauncher.Close();   // jalon T1
            Ui.DerotationLauncher.Close();   // jalon T4a
            return base.Teardown();
        }
    }
}
