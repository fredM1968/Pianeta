# Pianeta 1.15.0

Plugin pour NINA 3.2 : acquisition planétaire et lunaire, dans l'esprit de FireCapture, empilement et traitement des
vidéos, collimation assistée des Schmidt-Cassegrain. Le mode d'emploi complet est dans le manuel (`Pianeta – Manuel utilisateur.pdf`, installé avec le
plugin).

## Ce que fait Pianeta

- **Acquisition** : vidéo de la caméra de NINA, rapide pour les ZWO, les SVBony, les Player One et la famille ToupTek (Altair…) ; zone (ROI), binning, 8 ou 16 bits,
  gain, pose ; enregistrement SER ou AVI avec un compte rendu au format de FireCapture (lu par AutoStakkert), et
  plusieurs vidéos à la suite, avec une pause entre deux si besoin (« Récurrence », nouveau en 1.7.2) ;
  histogramme et réglage automatique Planète ou Lune ; profils par objet ; netteté pour la mise au point avec le moteur
  de NINA ; aide au réglage de l'ADC ; mode IR ; suivi de la planète par la monture.
- **Empilement** (nouveau en 1.1.0) : fenêtre à part, sans caméra, pour les vidéos SER et AVI (brutes Bayer,
  monochromes ou déjà en couleur) ; qualité de chaque image et courbe de qualité ; alignement global ; moyenne des
  meilleures images ; retouche rapide pour juger le résultat (couleurs équilibrées, renforcement) ; enregistrement TIFF,
  PNG ou FITS 16 bits à côté de la vidéo. Nouveau en 1.8.0 : une série de vidéos (la dernière série de l'onglet
  Acquisition, ou des vidéos choisies) s'empile d'un coup, chaque image enregistrée à côté de sa vidéo, puis part si
  besoin dans la fenêtre Dérotation. En 1.8.2, « Ouvrir une vidéo… » ouvre la liste des vidéos du dossier : un clic
  affiche la vidéo dans la fenêtre Empilement, un double-clic la garde. « Alignement local » (depuis la 1.11.0, coché
  par défaut depuis la 1.11.5) : chaque image recalée zone par zone pour corriger les déformations dues à la turbulence
  (essais de Fred : +10 % sur les détails fins de Jupiter et de la Lune, bruit inchangé ; empilement 2 à 3 fois plus
  long ; le nom de l'image finit alors par « _local »). Il se combine avec la dérotation, et l'image reste celle du
  milieu de la vidéo.
- **Traitement** (nouveau en 1.2.0) : fenêtre à part pour une image empilée (de Pianeta, d'AutoStakkert ou autre ;
  TIFF, PNG, FITS) : déconvolution de Richardson-Lucy (nouveau en 1.3.0 : tache de diffraction du télescope et flou
  de turbulence ; filtre de Wiener en 1.9.0), ondelettes à six couches (renforcement et réduction du bruit par couche), bruit coloré, rouge et
  bleu recalés sur le vert, balance, saturation, niveaux ; avant / après (clic droit maintenu) ; comparaison avec une
  image traitée ailleurs (AstroSurface, RegiStax…) ; enregistrement 16 bits ou JPEG pour partager. Nouveau en 1.4.0 :
  éphémérides physiques de Jupiter, Saturne et Mars (diamètre, phase, De, P, méridiens centraux I, II et III du disque
  éclairé, comme WinJUPOS ; VSOP87 pour Jupiter et Saturne depuis la 1.8.1), date
  lue dans le fichier ou dans son nom, contour du disque ajusté automatiquement, grille de 15° comme dans WinJUPOS,
  échantillonnage et F/D mesurés sur le disque. En 1.4.1 : bord réel trouvé par un modèle du profil (disque assombri et
  flouté), axe de Jupiter pris sur les bandes, alerte quand la date du fichier et celle du nom ne concordent pas.
- **Dérotation** (nouveau en 1.5.0) : fenêtre à part, comme « De-rotation of images » de WinJUPOS. Plusieurs
  empilements de la même soirée, chacun avec son contour et son heure, sont ramenés à une même heure puis moyennés :
  moins de bruit, sans le flou de la rotation de la planète. Recalage fin sur les détails, assombrissement du bord
  compensé ; le résultat s'enregistre avec un nom à la WinJUPOS ou part dans la fenêtre Traitement. En 1.5.1, les
  satellites restent nets (loin du disque, seule l'image de référence compte). Nouveau en 1.7.0 : une vidéo SER de
  plusieurs minutes peut être dérotée pendant l'empilement (case « Dérotation de la vidéo » de la fenêtre Empilement) :
  chaque image est ramenée à l'heure du milieu, sans le flou de la rotation ; le nom de l'image empilée finit alors par
  « _derot ». La fenêtre dit si la dérotation vaut la peine : il faut que la rotation déplace le centre du disque de
  plus que le pouvoir séparateur du tube (avec 203 mm, sur Jupiter : vidéos de plus de 2 min 20 s environ).
- **Finitions** (nouveau en 1.6.0), dans la fenêtre Traitement, après les ondelettes et avant les niveaux : bord du
  disque (assombrissement vers le bord compensé, pour un bord franc), contraste local (comme LocalHistogramEqualization
  de PixInsight) et compression des grandes échelles (comme HDRMultiscaleTransform). En 1.7.1, « Satellites » : hors
  de la planète, satellites et fond du ciel gardent l'aspect de l'empilement (sans les points blancs que font la
  déconvolution et les ondelettes).
- **Recadrage** (nouveau en 1.11.4), fenêtre Traitement, rubrique « Recadrage » : cadre de la taille voulue (ou ajusté
  à l'objet), centré sur la planète, glissé à la souris sur l'image ; seule l'image enregistrée est recadrée. Un calcul
  qui dure plus de 0,3 s (déconvolution) affiche « Traitement en cours… » sur l'image.
- **Collimation des Newton** (nouveau en 1.14.0, à l'essai) : rubrique « Télescope » de l'onglet Collimation, type de
  tube Schmidt-Cassegrain ou Newton. Sur un Newton, Pianeta guide le réglage fin du primaire par ses trois vis de
  collimation, à l'arrière, avec la même méthode (donut, vis à tourner, recentrage par la monture) ; le secondaire se
  règle avant, au laser ou au Cheshire. L'assistant commence par rappeler de desserrer les vis de blocage et finit par
  les faire resserrer, puis vérifie la collimation. Calibration des vis et effet appris sont gardés pour chaque tube ;
  effet de départ calculé d'après le diamètre et le F/D. Simulateur : Newton 200/1000 PDS (obstruction 0,29, araignée
  de 4 branches de 0,5 mm). La mesure au foyer et le masque tri-Bahtinov restent calés pour un SCT.
- **Voie rapide de la famille ToupTek** (nouveau en 1.15.0, à l'essai) : Altair, ToupTek, Omegon, RisingCam, OGMA,
  MallinCam et les SVBony récentes que NINA pilote avec le même SDK. NINA n'a pas de vue en direct pour ces caméras :
  la voie NINA enchaîne des poses. Pianeta reprend l'objet SDK que NINA a ouvert (sans rouvrir la caméra), le passe
  en vidéo continue, puis rend tout à NINA à l'arrêt (mode déclenché, profondeur, binning, zone, gain, vitesse).
  Gain, pose et vitesse de lecture à chaud (case « Vitesse de lecture maximale », sinon celle réglée dans NINA) ;
  zone, binning et 8 ou 16 bits. Écrite sans caméra sous la main : en cas de souci, décocher « Voie rapide » et
  envoyer le journal de NINA (lignes « Pianeta : … »).
- **Voie rapide Player One** (nouveau en 1.13.0, à l'essai) : les caméras Player One connectées avec le pilote Player One
  de NINA (pas en ASCOM) sont lues en vidéo par leur SDK, comme les ZWO et les SVBony : gain, pose et bande passante USB à
  chaud, zone, binning et 8 ou 16 bits. Écrite sans caméra sous la main : en cas de souci, décocher « Voie rapide » dans
  la rubrique Voie de capture (retour à la voie NINA) et envoyer le journal de NINA.
- **Fenêtre de lancement** (nouveau en 1.12.0) : le panneau Pianeta de NINA n'a plus qu'une tuile, « Ouvrir
  Pianeta ». Elle ouvre, juste dessous, une petite fenêtre à quatre tuiles : Acquisition / Collimation, Empilement,
  Dérotation et Traitement. Un clic sur l'une d'elles referme la petite fenêtre et ouvre la fenêtre choisie (ou la
  ramène au premier plan si elle est déjà ouverte) ; Échap la referme sans rien ouvrir.
- **Aperçu fidèle** (nouveau en 1.10.0), dans les fenêtres Empilement, Traitement et Dérotation : entre « Ajusté » et
  ×3, l'image est recalculée à la résolution de l'écran (noyau de Lanczos) au lieu d'être adoucie par l'interpolation
  bilinéaire de Windows, ou crénelée quand elle est réduite ; à partir de ×3, on voit les pixels. Le grandissement
  affiché en bas à gauche est le vrai : pixels de l'écran par pixel de l'image, mise à l'échelle de Windows comprise.
- **Collimation** des Schmidt-Cassegrain et (à l'essai) des Newton : coma mesurée avec sa marge d'erreur sur une étoile défocalisée, au foyer avec une Barlow ou au masque
  tri-Bahtinov ; collimation guidée (vis à tourner, cible sur l'image, bip et voix) ; recentrage par la monture,
  défocalisation et mise au point par le moteur ; assistant complet ; choix et pointage de l'étoile de collimation ;
  simulateur d'étoile pour apprendre de jour.
- **Journal** : mesures, collimations et vidéos notées d'elles-mêmes ; onglet Historique ; coma d'une nuit à l'autre ;
  rapport de la nuit en HTML ; export CSV.

## Ce qu'il faut

- NINA 3.2 ou plus récent, sous Windows.
- Une caméra connectée dans NINA (Équipement › Caméra). Les ZWO, les SVBony, les Player One (à l'essai) et la famille
  ToupTek (Altair, ToupTek, Omegon, RisingCam, OGMA, MallinCam ; à l'essai) passent par la **voie rapide** : Pianeta réutilise le pilote déjà chargé par NINA en mode vidéo (128 images/s en 640 × 480 avec une ASI224MC sur USB 3). Les
  autres marques passent par la voie NINA, en poses enchaînées, nettement plus lente (une dizaine d'images/s).
- Facultatif, mais utile :
  - **monture** connectée dans NINA : centrage de l'étoile, suivi de la planète, pointage des étoiles de collimation ;
  - **moteur de mise au point** : netteté, défocalisation, mise au point fine et au masque ;
  - **Barlow** ×2,5 ou plus pour le contrôle au foyer (à F/10 avec des pixels de 3,75 µm) ;
  - **masque tri-Bahtinov** ;
  - **Planitario** 1.9 ou plus récent pour choisir l'étoile de collimation sur la carte du ciel.
- Pianeta est réglé pour un Schmidt-Cassegrain de 200 mm à F/10 (C8, LX, LXD55) ; le F/D effectif se modifie dans
  l'onglet Collimation.

## Installation

Avec l'installateur : ferme NINA, lance `Pianeta-<version>-setup.exe`. Le plugin va dans
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\Pianeta`, sans droits administrateur.

À la main : ferme NINA, copie `Pianeta.dll` dans ce même dossier (crée-le s'il n'existe pas).

Désinstallation : Paramètres Windows › Applications › Pianeta (plugin NINA), NINA fermé. Le journal et les réglages
restent.

## Premiers pas

1. Lance NINA et connecte la caméra (et la monture, le moteur de mise au point si tu les as).
2. Dans l'onglet Acquisition de NINA, affiche le panneau **Pianeta** (planète à anneau dans la barre du haut) et clique
   sur la tuile **Ouvrir Pianeta**, puis sur **Acquisition / Collimation** dans la petite fenêtre qui s'ouvre ;
   « Lancer au démarrage » ouvre la fenêtre Acquisition / Collimation à chaque démarrage de NINA.
3. **Démarrer l'aperçu**. La barre sous la vidéo donne la cadence de la caméra.
4. Onglet **Acquisition** : choisis l'objet (son profil s'applique), règle la luminosité avec **Auto**, fais la mise au
   point, puis enregistre avec le bouton rond rouge sous la vidéo (● ; pause et ■ stop à côté). Les rubriques s'ouvrent et se replient d'un clic sur leur titre.
5. **Empiler** : bouton **Empiler la dernière vidéo** dans la rubrique Enregistrement, ou tuile **Empilement** de la
   petite fenêtre « Ouvrir Pianeta » pour n'importe quelle vidéo. Clique sur **Analyser et empiler** : la courbe montre la qualité de
   chaque image, l'empilement s'affiche retouché. Ajuste la part gardée (25 % au départ), le renforcement, puis
   **Enregistrer** (à côté de la vidéo, nom suivi de « _pianeta_P25 »), ou **Traiter l'empilement** pour passer à la
   fenêtre Traitement (tuile **Traitement** de la petite fenêtre pour une image déjà enregistrée).
6. Onglet **Collimation** : choisis une étoile (section « Étoile de collimation », **Pointer et centrer**), puis
   **Lancer l'assistant complet** ; il ne reste que les vis à tourner à la main.
7. Onglet **Historique** : la coma de la nuit, le rapport et l'export.

Pour apprendre sans ciel : onglet Collimation, **Simulateur d'étoile défocalisée** (à la place de la caméra), avec ses
vis, sa monture et son moteur simulés ; ses mesures sont marquées et masquées dans l'historique.

## Où sont les fichiers

| Quoi | Où |
|---|---|
| Vidéos SER ou AVI et leur compte rendu `.txt` | sous-dossier `Pianeta` du dossier des images de NINA (modifiable) |
| Images empilées (TIFF, PNG ou FITS 16 bits) | à côté de la vidéo, nom suivi de `_pianeta_P25` (et `_retouche`) |
| Images traitées (TIFF, PNG, FITS 16 bits ou JPEG) | à côté de l'image d'origine (ou de la vidéo), nom suivi de `_traite` |
| Rapports de nuit et export CSV | `Rapports` dans le dossier des vidéos |
| Journal (mesures, images des mesures) | `%LOCALAPPDATA%\NINA\Pianeta\Journal` |
| Réglages, profils par objet, calibrations des vis et de la monture | profil NINA (options du plugin) |

## En cas de problème

Le journal de NINA (`%LOCALAPPDATA%\NINA\Logs`) contient les lignes de Pianeta, qui commencent par « Pianeta : »
(caméra trouvée, voie rapide, réglage automatique, mesures, messages avec Planitario). Joins-le à tout rapport de
problème, avec la version de Pianeta (Options › Plugins). Le manuel a un tableau des problèmes fréquents.

## Licence et crédits

- Pianeta : © 2026 Fred, licence MPL-2.0 (`LICENSE.txt`). Sources : github.com/fredM1968/Pianeta.
- Étoiles de collimation : liste tirée de la base HYG v4.1 de David Nash (astronexus/HYG-Database), d'après le catalogue
  Hipparcos de l'ESA, licence CC BY-SA 4.0 ; la liste dérivée (`Core/Collimation/CollimationStars.cs`) est sous la même
  licence.
- Pilotes des caméras ZWO (ASICamera2), SVBony (SVBCameraSDK), Player One (PlayerOneCamera) et de la famille ToupTek
  (altaircam, toupcam…) : ceux que NINA installe et charge ; Pianeta n'en distribue aucun.
- Formats : SER (Grischa Hahn), AVI et AVI 2.0 OpenDML ; compte rendu compatible avec celui de FireCapture (Torsten
  Edelmann), pour AutoStakkert.

Les notes de développement (jalons, mesures de précision, tests) sont dans `NOTES_DEVELOPPEMENT.md`.
