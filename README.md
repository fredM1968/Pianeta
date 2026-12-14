Présentation

Pianeta ajoute à NINA 3.2 toute la chaîne planétaire et lunaire : acquisition dans l'esprit de FireCapture, empilement, traitement et dérotation, plus une collimation assistée des Schmidt-Cassegrain (et, à l'essai, des Newton) qui mesure la coma au lieu de l'estimer à l'œil.
Il a quatre fenêtres. Acquisition / Collimation a trois onglets : Acquisition (vidéo, enregistrement SER ou AVI, mise au point, ADC), Collimation (mesures, collimation guidée, assistant) et Historique (journal) ; elle utilise la caméra, la monture et le moteur de mise au point connectés dans NINA : rien n'est à régler deux fois. Empilement, Dérotation et Traitement travaillent sur des fichiers, sans caméra.
Ce manuel décrit la version 1.15.0. Les noms des menus de NINA sont donnés en français. Pianeta est réglé pour un Schmidt-Cassegrain de 200 mm à F/10 (C8, LXD55) ; ce qui dépend du tube se modifie (type de tube, F/D, positions des vis, Barlow).
Matériel

La dernière version 1.15.0 est téléchargeable avec le lien suivant :
https://drive.google.com/file/d/1eTd7H-x6YELu8KCi9B_E8ns_sNGxVmBm/view?usp=sharing

Installation

Pianeta s'installe dans le dossier des plugins de NINA, sans droits administrateur ; NINA doit être fermé.
Avec l'installateur (recommandé)
1.  Ferme NINA.
2.  Lance Pianeta-<version>-setup.exe et suis les étapes. L'installateur te prévient si NINA est encore ouvert.
3.  Le plugin, ce manuel en PDF, le LISEZMOI et la licence sont copiés dans %LOCALAPPDATA%\NINA\Plugins\3.0.0\Pianeta.

Liste des fonctionnalités

Intégration à NINA
- Panneau dans l'onglet Acquisition et petite fenêtre de lancement à quatre tuiles : fenêtre Acquisition / Collimation à trois onglets, fenêtres Empilement, Dérotation et Traitement.
- Caméra, monture, moteur de mise au point et astrométrie de NINA, sans seconde connexion.
- Caméra rendue à NINA dès qu'il pose, réglages de la caméra rétablis à l'arrêt.
- Réglages, profils d'objets et calibrations gardés dans le profil NINA.
- Lien avec Planitario par la messagerie entre plugins.

Acquisition
- Voie rapide ZWO, SVBony, Player One et famille ToupTek (ces deux dernières à l'essai) en mode vidéo (128 images/s en 640 × 480 avec une ASI224MC), voie NINA pour les autres caméras.
- Zone (ROI) centrée au double-clic, binning, 8 ou 16 bits, haute vitesse, bande passante USB, gamma linéaire.
- Enregistrement SER (horodatage UTC, matrice de Bayer) ou AVI 8 bits (AVI 2.0 au-delà de 1 Go), sans perte d'image grâce à un tampon de 1 Go.
- Durée illimitée, en secondes ou en images ; pause ; nom standard ou WinJUPOS.
- Récurrence : plusieurs vidéos à la suite, avec une pause entre deux ; empilement de la dernière vidéo ou de la dernière série d'un clic.
- Compte rendu .txt au format de FireCapture, lu par AutoStakkert, et résumé en français.
- Histogramme logarithmique, réglage automatique Planète ou Lune.
- Profils par objet avec valeurs de départ pour un C8.
- Netteté en direct et boutons du moteur de mise au point.
- Aide au réglage de l'ADC, avec la dispersion attendue à la hauteur de l'objet.
- Mode IR : filtre, disque d'Airy, équilibre de la matrice.
- Suivi de planète par la monture, pendant l'enregistrement aussi.
- Réticule, étirement et gamma d'affichage, zoom et déplacement de l'image.

Empilement
- Vidéos SER et AVI brutes Bayer, monochromes ou en couleur ; liste des vidéos du dossier avec aperçu.
- Qualité de chaque image et courbe de qualité ; alignement global, mode surface pour la Lune.
- Alignement local zone par zone, dérotation de la vidéo, l'un et l'autre combinables.
- Série de vidéos empilée d'un coup, puis envoyée à la dérotation.
- Retouche rapide ; enregistrement TIFF, PNG ou FITS 16 bits avec l'heure du milieu.

Traitement
- Déconvolution de Richardson-Lucy et filtre de Wiener, d'après la tache de diffraction du télescope et la turbulence.
- Ondelettes à six couches, réduction du bruit par couche, bruit coloré.
- Rouge et bleu recalés sur le vert, balance, saturation, niveaux.
- Finitions : bord du disque, contraste local, compression HDR, satellites préservés.
- Éphémérides de Jupiter, Saturne et Mars, méridiens centraux comme WinJUPOS, contour ajusté et grille de 15°.
- Avant / après, comparaison avec une autre image, recadrage, enregistrement 16 bits ou JPEG.
- Dérotation
- Plusieurs empilements de la soirée ramenés à une même heure puis moyennés, comme WinJUPOS.
- Recalage fin, satellites nets, assombrissement du bord compensé ; nom à la WinJUPOS.

Aperçu
- Aperçu fidèle dans les fenêtres Empilement, Traitement et Dérotation, avec le vrai grandissement.
- Collimation
- Mesure de la coma sur donut, au foyer avec une Barlow et au masque tri-Bahtinov, avec sa marge d'erreur.
- Collimation guidée : vis à serrer, cible sur la vidéo, schéma du tube, bip, voix française, mode nuit.
- Calibration des vis, effet des vis appris au fil des tours, arrêt à la limite de précision.
- Centrage de l'étoile par la monture, avec calibration automatique.
- Défocalisation au diamètre voulu, courbe en V, retour au foyer, mise au point fine et au masque par le moteur.
- Assistant complet : grossier puis fin, intra puis extra-focal, jusqu'au contrôle au foyer.
- Point de coma en direct au foyer, enregistrement de 10 s pour contrôle.
- Liste de 104 étoiles de collimation brillantes et isolées, triées pour le moment ; pointer et centrer par l'astrométrie de NINA.
- Collimation des Newton par les vis du primaire (à l'essai) : blocage du primaire guidé, calibration et effet appris gardés pour chaque tube.
