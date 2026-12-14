using System.Reflection;
using System.Runtime.InteropServices;

// Identifiant unique du plugin : ne plus jamais le changer après la première diffusion
[assembly: Guid("f0cc28a3-1038-43b0-90fd-aff15f4836d9")]

[assembly: AssemblyTitle("Pianeta")]
[assembly: AssemblyDescription("Acquisition planétaire, empilement, traitement, dérotation et collimation assistée des Schmidt-Cassegrain dans NINA.")]
[assembly: AssemblyCompany("Fred")]
[assembly: AssemblyProduct("Pianeta")]
[assembly: AssemblyCopyright("Copyright © 2026 Fred")]

[assembly: AssemblyVersion("1.15.0.0")]
[assembly: AssemblyFileVersion("1.15.0.0")]

[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.0")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/fredM1968/Pianeta")]
[assembly: AssemblyMetadata("Homepage", "https://github.com/fredM1968/Pianeta")]
[assembly: AssemblyMetadata("Tags", "Planétaire,Lunaire,Vidéo,SER,Empilement,Alignement local,Dérotation,Ondelettes,Déconvolution,WinJUPOS,Collimation,Schmidt-Cassegrain,Newton")]
[assembly: AssemblyMetadata("ShortDescription", "Acquisition planétaire et lunaire, empilement avec alignement local et dérotation, traitement (déconvolution, ondelettes, méridien central comme WinJUPOS), collimation assistée des Schmidt-Cassegrain.")]
[assembly: AssemblyMetadata("LongDescription", "Pianeta ajoute à NINA la chaîne planétaire complète : acquisition, empilement, traitement et dérotation, plus une collimation assistée des Schmidt-Cassegrain. Acquisition, dans l'esprit de FireCapture : vidéo rapide des caméras ZWO, SVBony, Player One et de la famille ToupTek : Altair, ToupTek, Omegon, RisingCam, OGMA, MallinCam (SDK déjà chargé par NINA ; Player One et famille ToupTek à l'essai), voie NINA pour les autres ; zone (ROI), binning, 8 ou 16 bits, gain, pose ; enregistrement SER ou AVI avec compte rendu au format FireCapture (lu par AutoStakkert) et plusieurs vidéos d'affilée ; histogramme et réglage automatique Planète ou Lune ; profils par objet ; netteté pour la mise au point avec le moteur de NINA ; aide au réglage de l'ADC ; mode IR ; suivi de planète par la monture. Empilement, sans caméra, pour les vidéos SER et AVI (brutes Bayer, monochromes ou en couleur) : liste des vidéos du dossier avec aperçu, qualité de chaque image et courbe de qualité, alignement global puis alignement local zone par zone, dérotation de la vidéo (Jupiter, Saturne, Mars), série de vidéos empilées d'un coup, retouche rapide, enregistrement TIFF, PNG ou FITS 16 bits. Traitement : déconvolution de Richardson-Lucy et filtre de Wiener (tache de diffraction du télescope et flou de turbulence), ondelettes à six couches (renforcement et réduction du bruit par couche), rouge et bleu recalés sur le vert, balance, saturation, finitions (bord du disque, contraste local, satellites), niveaux, comparaison avant / après et avec une autre image, recadrage, enregistrement 16 bits ou JPEG ; éphémérides de Jupiter, Saturne et Mars, méridiens centraux comme WinJUPOS, contour du disque et grille. Dérotation d'images, comme WinJUPOS : plusieurs empilements de la soirée ramenés à une même heure puis moyennés. Collimation des Schmidt-Cassegrain (vis du secondaire) et des Newton (vis du primaire, à l'essai) : coma mesurée avec sa marge d'erreur sur une étoile défocalisée, au foyer avec une Barlow ou au masque tri-Bahtinov ; collimation guidée (vis à tourner, cible sur l'image, bip et voix) ; recentrage par la monture, défocalisation et mise au point par le moteur ; assistant complet ; choix et pointage de l'étoile de collimation (lien avec Planitario) ; simulateur d'étoile pour s'entraîner de jour. Journal : mesures, collimations et vidéos, coma d'une nuit à l'autre, rapport HTML de la nuit, export CSV. Crédits : étoiles de collimation tirées de la base HYG v4.1 (David Nash, d'après Hipparcos, CC BY-SA 4.0) ; positions de Jupiter et Saturne par VSOP87 (Bretagnon et Francou).")]

[assembly: ComVisible(false)]
