﻿# Pianeta 1.0.1

Plugin pour NINA 3.2 : acquisition planétaire et lunaire, dans l'esprit de FireCapture, et collimation assistée des
Schmidt-Cassegrain. Le mode d'emploi complet est dans le manuel (`Pianeta – Manuel utilisateur.pdf`, installé avec le
plugin).

## Ce que fait Pianeta

- **Acquisition** : vidéo de la caméra de NINA, rapide pour les ZWO et les SVBony ; zone (ROI), binning, 8 ou 16 bits,
  gain, pose ; enregistrement SER ou AVI avec un compte rendu au format de FireCapture (lu par AutoStakkert) ;
  histogramme et réglage automatique Planète ou Lune ; profils par objet ; netteté pour la mise au point avec le moteur
  de NINA ; aide au réglage de l'ADC ; mode IR ; suivi de la planète par la monture.
- **Collimation** : coma mesurée avec sa marge d'erreur sur une étoile défocalisée, au foyer avec une Barlow ou au masque
  tri-Bahtinov ; collimation guidée (vis à tourner, cible sur l'image, bip et voix) ; recentrage par la monture,
  défocalisation et mise au point par le moteur ; assistant complet ; choix et pointage de l'étoile de collimation ;
  simulateur d'étoile pour apprendre de jour.
- **Journal** : mesures, collimations et vidéos notées d'elles-mêmes ; onglet Historique ; coma d'une nuit à l'autre ;
  rapport de la nuit en HTML ; export CSV.

## Ce qu'il faut

- NINA 3.2 ou plus récent, sous Windows.
- Une caméra connectée dans NINA (Équipement › Caméra). Les ZWO et les SVBony passent par la **voie rapide** : Pianeta
  réutilise le pilote déjà chargé par NINA en mode vidéo (128 images/s en 640 × 480 avec une ASI224MC sur USB 3). Les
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
   sur le bouton **Ouvrir Pianeta** ; « Lancer au démarrage » l'ouvre à chaque démarrage de NINA.
3. **Démarrer l'aperçu**. La barre sous la vidéo donne la cadence de la caméra.
4. Onglet **Acquisition** : choisis l'objet (son profil s'applique), règle la luminosité avec **Auto**, fais la mise au
   point, puis enregistre avec le bouton rond rouge sous la vidéo (● ; pause et ■ stop à côté). Les rubriques s'ouvrent et se replient d'un clic sur leur titre.
5. Onglet **Collimation** : choisis une étoile (section « Étoile de collimation », **Pointer et centrer**), puis
   **Lancer l'assistant complet** ; il ne reste que les vis à tourner à la main.
6. Onglet **Historique** : la coma de la nuit, le rapport et l'export.

Pour apprendre sans ciel : onglet Collimation, **Simulateur d'étoile défocalisée** (à la place de la caméra), avec ses
vis, sa monture et son moteur simulés ; ses mesures sont marquées et masquées dans l'historique.

## Où sont les fichiers

| Quoi | Où |
|---|---|
| Vidéos SER ou AVI et leur compte rendu `.txt` | sous-dossier `Pianeta` du dossier des images de NINA (modifiable) |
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
- Pilotes des caméras ZWO (ASICamera2) et SVBony (SVBCameraSDK) : ceux que NINA installe et charge ; Pianeta n'en
  distribue aucun.
- Formats : SER (Grischa Hahn), AVI et AVI 2.0 OpenDML ; compte rendu compatible avec celui de FireCapture (Torsten
  Edelmann), pour AutoStakkert.

Les notes de développement (jalons, mesures de précision, tests) sont dans `NOTES_DEVELOPPEMENT.md`.
