using System.Reflection;
using System.Runtime.InteropServices;

// Identifiant unique du plugin : ne plus jamais le changer après la première diffusion
[assembly: Guid("f0cc28a3-1038-43b0-90fd-aff15f4836d9")]

[assembly: AssemblyTitle("Pianeta")]
[assembly: AssemblyDescription("Acquisition planétaire et collimation assistée des Schmidt-Cassegrain dans NINA.")]
[assembly: AssemblyCompany("Fred")]
[assembly: AssemblyProduct("Pianeta")]
[assembly: AssemblyCopyright("Copyright © 2026 Fred")]

[assembly: AssemblyVersion("1.0.1.0")]
[assembly: AssemblyFileVersion("1.0.1.0")]

[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.0")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/fredM1968/Pianeta")]
[assembly: AssemblyMetadata("Homepage", "https://github.com/fredM1968/Pianeta")]
[assembly: AssemblyMetadata("Tags", "Planétaire,Lunaire,Vidéo,SER,Collimation,Schmidt-Cassegrain")]
[assembly: AssemblyMetadata("ShortDescription", "Acquisition planétaire et lunaire, collimation assistée des Schmidt-Cassegrain.")]
[assembly: AssemblyMetadata("LongDescription", "Pianeta ajoute à NINA une fenêtre d'acquisition planétaire et lunaire, dans l'esprit de FireCapture, et une collimation assistée des Schmidt-Cassegrain. Acquisition : vidéo rapide des caméras ZWO et SVBony (SDK déjà chargé par NINA), voie NINA pour les autres ; zone (ROI), binning, 8 ou 16 bits, gain, pose ; enregistrement SER ou AVI avec compte rendu au format FireCapture (lu par AutoStakkert) ; histogramme et réglage automatique Planète ou Lune ; profils par objet ; netteté pour la mise au point avec le moteur de NINA ; aide au réglage de l'ADC ; mode IR ; suivi de planète par la monture. Collimation : coma mesurée avec sa marge d'erreur sur une étoile défocalisée, au foyer avec une Barlow ou au masque tri-Bahtinov ; collimation guidée (vis à tourner, cible sur l'image, bip et voix) ; recentrage par la monture, défocalisation et mise au point par le moteur ; assistant complet ; choix et pointage de l'étoile de collimation (lien avec Planitario) ; simulateur d'étoile pour s'entraîner de jour. Journal : mesures, collimations et vidéos, coma d'une nuit à l'autre, rapport HTML de la nuit, export CSV. Crédits : étoiles de collimation tirées de la base HYG v4.1 (David Nash, d'après Hipparcos, CC BY-SA 4.0).")]

[assembly: ComVisible(false)]
