# Pianeta — notes de développement (jusqu'à la version 1.0.0)

Journal des jalons, des choix techniques, des mesures de précision et des tests, du 19 au 23/11/2026. Le mode d'emploi
est dans `LISEZMOI.md` et dans le manuel utilisateur ; la compilation et la diffusion sont décrites à la fin.

Version 1.0.1 (23/11/2026, ergonomie demandée par Fred) : bouton du panneau comme celui de Planitario (icône et libellé,
« Lancer au démarrage ») ; rubriques repliables dans les onglets Acquisition et Collimation, comme les volets de FireCapture
(état gardé dans le profil NINA ; « Collimation guidée » s'ouvre d'elle-même quand une collimation guidée ou l'assistant
démarre, pour « Étape suivante ») ; « Démarrer l'aperçu » en tête des deux onglets ; Enregistrer, Pause et Stop sous la
vidéo avec l'onglet Acquisition, en icônes (● rouge, deux barres ou triangle de reprise, ■) ; « Gain et pose » puis « Histogramme et réglage automatique » en tête de l'onglet
Acquisition, « Caméra » vers la fin.

Version 1.0.0 (23/11/2026, jalon 10d) : installateur (`Installer\Pianeta.iss`, `Installer\Publier.ps1` pour le
manifeste du dépôt des plugins NINA), LISEZMOI pour l'utilisateur, manuel utilisateur ; ces notes reprennent l'ancien
LISEZMOI.

Jalon 4 complet (0.4.7). 4a : AVI, histogramme, réglage automatique Planète / Lune, gamma caméra, réticule.
4b : netteté avec les boutons du moteur de mise au point, aide au réglage de l'ADC, mode IR complet.
Jalon 5 (0.5.2, testé le 20/11/2026 sur le simulateur) : onglet Collimation, simulateur d'étoile défocalisée et mesure du
décentrement avec sa marge d'erreur.
Jalon 6 (0.6.0, testé le 20/11/2026 sur le simulateur) : collimation guidée (vis à tourner, cible sur l'image, recentrage,
nouvelle mesure jusqu'au seuil), calibration des vis, bip, voix, mode nuit ; vis simulées.
Jalon 7 (0.7.1, testé le 20/11/2026 sur le simulateur) : recentrage par la monture, défocalisation par le moteur
(courbe en V), assistant complet grossier puis fin, intra puis extra ; monture et moteur simulés.
Jalon 9a (0.9.1, testé le 21/11/2026 sur le simulateur) : profils par objet, suivi de planète par la monture, scène
« Jupiter » du simulateur.
Jalon 8 (0.8.3, testé le 20/11/2026 sur le simulateur) : contrôle au foyer avec une Barlow : mise au point fine, coma mesurée sur le premier anneau de
diffraction, point de coma en direct, collimation guidée au foyer, enregistrement SER de 10 s ; simulateur en optique
ondulatoire près du foyer.
Jalon 9b (0.9.2, testé le 21/11/2026 sur le simulateur ; corrections en 0.9.3, validées le même jour) : masque tri-Bahtinov de Fred (204 mm, imprimé en 3D) : coma et défocalisation mesurées sur
les 9 aigrettes, mise au point au masque par le moteur, collimation guidée au masque, scène « Étoile + masque
tri-Bahtinov » du simulateur et banc d'essai.
0.9.4 (testée le 21/11/2026, corrections en 0.9.5, validées le même jour) : voie rapide SVBony pour la SV605CC (vidéo du SDK SVBony, comme la voie
rapide ZWO).
Jalon 10a (0.10.0, testé le 22/11/2026 sur le simulateur ; corrections 0.10.1 à 0.10.4 validées le même jour : **jalon 10a validé**) : journal des mesures, des
collimations et des vidéos, onglet Historique, rapport de la nuit en HTML, export CSV, notes.
Jalon 10c (0.10.5, corrections en 0.10.6 et 0.10.7, **validé le 23/11/2026**) : choix de l'étoile de collimation (liste intégrée d'étoiles brillantes et isolées), pointer et
centrer par l'astrométrie de NINA, étoile notée dans le journal, lien avec Planitario 1.9 (messages entre plugins).

Jalon 10 (découpage du 21/11/2026) : 10a journal et historique ; ~~10b instructions du séquenceur avancé~~ (abandonné le
22/11/2026 : une séance planétaire, et encore moins une collimation, ne se programme pas à l'avance sans être devant le PC) ;
10c choix de l'étoile de collimation et lien Planitario ; 10d manuel et paquet d'installation.

## Jalon 10c : étoile de collimation (onglet Collimation, section « Étoile de collimation »)

- **Liste intégrée** de 104 étoiles (fichier `Core/Collimation/CollimationStars.cs`, produit par
  `Planitario/Data/build_collim_stars.py` à partir du catalogue Hipparcos de Planitario) : magnitude 3,0 au plus,
  déclinaison −35° au moins, sans voisine du catalogue à moins de 100″ plus brillante que sa magnitude + 5, et sans les
  doubles serrées que le catalogue ne sépare pas (Castor, Algieba, Izar, Antarès, Alnitak, Almach, Acrab, Mizar,
  Cor Caroli, Mintaka, δ Cyg, Porrima, ζ Her, θ Aur, Hatysa, Nihal, Sabik, Ascella, Albireo, Rasalgethi, ε Per) ni les
  grandes variables. À 2 m de focale, un donut de 230 px fait environ 90″ : une compagne dans ce rayon fausserait la mesure.
- **Tri** : *Près du télescope* (par défaut ; une étoile proche de la planète à imager garde le miroir du SC dans la même
  position), *Les plus hautes* (moins de turbulence et de dispersion), *Près du méridien* (pas de retournement pendant le
  réglage). **Hauteur min.** : 40° par défaut. Chaque ligne : magnitude, hauteur, direction, passage au méridien
  (« bientôt » à moins de 30 min), distance au télescope. Mise à jour toutes les 30 s ; lieu pris dans le profil NINA.
- **Pointer et centrer** : instruction *Centrer* du séquenceur de NINA (pointage, astrométrie avec la caméra de l'onglet
  Caméra, synchronisation, nouveau pointage jusqu'au seuil des options), avec sa fenêtre d'état. L'aperçu de Pianeta se met
  en pause pendant l'astrométrie puis repart. Réglages : *Options › Astrométrie* de NINA ; le champ de l'ASI224MC à 2 m
  (8′ × 6′) est petit : pose de 5 à 10 s, sans Barlow. **Pointer seulement** : pointage sans astrométrie (centrage ensuite
  au chercheur, puis « Centrer l'étoile » de l'assistant). **Annuler** arrête le pointage.
- **Journal** : chaque pointage ajoute une entrée « Étoile » (nom, magnitude, pointée ou centrée, par Pianeta ou
  Planitario, hauteur) ; chaque entrée qui suit (mesures, collimations, assistant, notes) porte le nom de l'étoile tant que
  le télescope est à moins de 0,5° d'elle ou d'une étoile de la liste (colonne Étoile du CSV, conditions du rapport). Sans
  monture connectée : la dernière étoile pointée, pendant 3 h. Pas d'étoile pour les mesures du simulateur.
- **Lien avec Planitario 1.9** (messagerie entre plugins de NINA 3.1 et plus) : Planitario annonce chacun de ses pointages
  (`Planitario-SlewStarted`, `Planitario-SlewEnded`). Avant un « Pointer et centrer » de Planitario, Pianeta met son aperçu
  en pause (Planitario attend sa réponse 10 s au plus) et le relance à la fin ; une étoile pointée par Planitario devient
  l'étoile du journal (un autre objet l'efface). Dans l'autre sens, l'étoile pointée par Pianeta
  (`Pianeta-CollimationStar`) est sélectionnée sur la carte de Planitario. Planitario a aussi son outil *Étoiles de
  collimation* (même liste, mêmes tris).

## Jalon 10a : journal et historique (onglet Historique)

Tout ce qui compte pour la collimation et les vidéos est noté dans un journal, sans rien à faire :

| Entrée | Quand | Contenu |
|---|---|---|
| Donut | chaque mesure sur donut (bouton, collimation guidée, assistant, contrôle extra-focal) | coma W131 ± σ et direction, décentrement, diamètre, défocalisation, image empilée avec les cercles |
| Au foyer | chaque mesure au foyer (pas le point de coma en direct) | coma, Strehl de l'empilement, λN/pixel, image avec l'anneau analysé |
| Masque | chaque mesure au masque (pas les mesures intermédiaires de la mise au point au masque) | coma, défocalisation, orientation du masque, image avec les aigrettes ajustées |
| Collimation guidée | à la fin (seuil atteint ou arrêt), s'il y a eu au moins une mesure | méthode, coma de départ → d'arrivée, itérations, seuil, issue |
| Assistant | à la fin | résultat et détail des étapes |
| Mise au point | « Préparer le foyer », « Mise au point fine », « Mise au point au masque » | résultat (position du foyer) ou cause de l'échec |
| Vidéo | à chaque fin d'enregistrement | fichier, objet, filtre, format, taille, pose, gain, cadence, durée, images perdues, taille du fichier |
| Note | bouton « Ajouter au journal » (ou Entrée) | texte libre : thermalisation, serrage des vis, turbulence, transport… |

Chaque entrée garde aussi le matériel et les conditions : profil NINA, télescope, caméra, Barlow, position et température
du moteur de mise au point (si la sonde existe), hauteur de l'étoile (monture connectée). Les mesures du simulateur sont
marquées et masquées par défaut.

- **Fichier** : `%LOCALAPPDATA%\NINA\Pianeta\Journal\journal.jsonl`, une entrée JSON par ligne, ajoutée à la fin (rien
  n'est perdu si NINA s'arrête) ; images des mesures dans `images\<nuit>\` (PNG de 256 px, 20 à 60 ko). Un PC = un journal
  (le PC principal et le mini PC ont chacun le leur).
- **Nuit** : de midi à midi ; une mesure à 2 h du matin compte pour la nuit de la veille.
- **Mesure sûre** : au masque, défocalisation sous 0,7 λ et aigrettes assez fines ; au foyer, Strehl de l'empilement d'au
  moins 0,3 ; sur donut, toujours. Les autres sont affichées en cercle vide et ne comptent pas dans l'historique.
- **Onglet Historique** : dernière mesure sûre ; choix de la nuit ; graphique de la coma au fil de la nuit (vert : donut,
  bleu : au foyer, jaune : masque ; barres ± 1 σ ; tirets : seuils ; traits violets : vidéos) ; liste des entrées (la plus
  récente en haut) ; image et détail de l'entrée choisie ; graphique « D'une nuit à l'autre » : première mesure sûre de
  chaque nuit (cercle vide : la collimation telle que le tube l'a gardée) et dernière (point plein : après réglage).
- **Rapport de la nuit** : page HTML autonome (images incluses, imprimable) dans `<dossier des vidéos>\Rapports\`,
  ouverte dans le navigateur : collimation à l'arrivée et au départ avec le Strehl dû à la coma, tableau des collimations
  guidées, graphique, chaque mesure avec son image et ses conditions, tableau des vidéos, mises au point et notes.
- **Exporter en CSV** : tout le journal affiché, point-virgule et virgule décimale (Excel en français), dans le même dossier.
- **Supprimer l'entrée**, **Effacer le simulateur** : le fichier est réécrit, avec une copie de secours `journal.jsonl.bak`.


### Tests de la 0.10.0 (22/11/2026, simulateur) : validés

Les 8 tests passent : mesures notées avec image et détail (point entouré sur le graphique), collimation guidée résumée
(0,624 → 0,048 λ en 4 itérations, avec la cause de l'arrêt), vidéo (trait violet), note, rapport HTML complet, CSV de
43 colonnes ouvert dans Excel, masquage et effacement du simulateur, journal relu à la réouverture. Mesure au masque au
foyer : 0,323 ± 0,019 λ pour 0,300 λ simulés.

Ce que les tests ont montré, hors journal :

- aperçu qui clignote dans la scène masque quand l'étoile est défocalisée (donut de 60 px, W020 = −5 λ) : le blanc de
  l'étirement fort tombait dans le bruit, autour du seuil de la 0.9.5 qui basculait à pleine échelle ;
- Barlow ×2,5 restée choisie pendant les mesures au masque : à F/25 les aigrettes vont jusqu'à 458 px du centre, la
  vignette faisait toute la hauteur de l'image et l'étoile devait être au pixel près au centre (34 images gardées sur 144,
  puis 17 sur 146 : arrêt « étoile trop près du bord ») ;
- avec si peu d'images, moins de 3 sous-paquets mesurables : incertitude inconnue affichée « ± 0,000 » et mesure fausse
  (0,108 λ pour 0,183 λ simulés) sur laquelle la collimation guidée a agi ;
- fin tardive : à 0,048 ± 0,017 λ la coma plus son incertitude dépassait le seuil ; les vis avaient déplacé le foyer
  de 0,5 λ, ce qui élargit l'incertitude ;
- mesure sur donut faite dans la scène masque (obstruction mesurée 0,575) : sans objet ; et un donut propre mesuré
  10,14 % pour 7,60 % simulés (à vérifier au banc d'essai) ;
- ligne choisie perdue à chaque nouvelle entrée ; note marquée « simulateur » ; « Note · Note », « Vidéo ·
  Enregistrement » ; « Mesure au masque impossible » répété ; « 1 entrées supprimées ».

### Corrections 0.10.1

- **Aperçu** : plage minimale entre noir et blanc qui varie sans saut (16 ADU, 24 en étirement fort) à la place de la
  bascule à pleine échelle ; une image toute saturée reste blanche.
- **Masque et Barlow** : quand l'image borne la vignette, l'étoile garde une marge de déplacement (12 % de la demi-image,
  58 px à F/25 sur 1304 × 976) ; message « étoile pas assez centrée … retire la Barlow : le masque n'en a pas besoin ».
- **Mesure au masque sans incertitude** (moins de 3 sous-paquets) : affichée « incertitude inconnue », peu sûre dans le
  journal ; dans la collimation guidée, refaite une fois, puis arrêt si elle reste peu sûre.
- **Fin de la collimation guidée au masque** : mise au point au masque refaite dès 0,3 λ de défocalisation quand la coma
  est sous deux fois le seuil (au lieu de 0,7 λ).
- **Historique** : listes mises à jour sans être vidées, la ligne et la nuit choisies le restent ; les notes ne sont
  jamais du simulateur ; plus de « Note · Note » ni de « Vidéo · Enregistrement ».
- Messages : « Mesure au masque impossible » une seule fois ; « 1 entrée du simulateur supprimée ».

### Corrections 0.10.2 (exceptions vues dans le débogueur de Visual Studio, 22/11/2026)

- **Fermeture de la fenêtre** : « Cannot … Close … while a Window is closing ». Quand l'arrêt de l'aperçu finissait tout
  de suite (simulateur), la fenêtre se refermait encore pendant son propre événement de fermeture : la fermeture est
  maintenant repoussée juste après ; un deuxième clic sur la croix pendant l'arrêt est ignoré.
- **Recherche de la caméra** sans caméra connectée dans NINA : la recherche de secours lisait par réflexion toutes les
  propriétés des objets de NINA ; celles d'une ZWO choisie mais fermée appelaient le SDK (ASI_ERROR_CAMERA_CLOSED, puis
  TargetInvocationException) et d'autres levaient une soixantaine d'ObjectDisposedException. Pianeta regarde d'abord si
  NINA annonce une caméra connectée et ne cherche rien sinon.

## Jalon 1 (validé le 19/11/2026)

- Panneau **Pianeta** dans l'onglet Imagerie, fenêtre vidéo + onglets Acquisition et Collimation.
- Aperçu par la « voie NINA » : poses courtes en boucle (le pilote ZWO de NINA n'a pas de mode vidéo).
- Mesure avec l'ASI224MC : 10,6 i/s en 640 × 480, 6,9 i/s en 1280 × 960, quelle que soit la pose :
  le temps est perdu entre deux poses, d'où la voie rapide.

## Voie rapide SVBony (0.9.4, SV605CC)

Par la voie NINA, la SV605CC plafonnait à 13 i/s (NINA fait des poses déclenchées une à une) ; FireCapture donne
environ 120 i/s en 640 × 480 et 20 i/s en plein capteur. La voie rapide SVBony fait comme la voie ZWO :

- Pianeta réutilise le SDK SVBony (SVBCameraSDK.dll) **déjà chargé par NINA** et la caméra **déjà ouverte** (même nom
  que dans l'onglet Caméra, « SVBONY SV605CC ») : pas de déconnexion, pas de seconde connexion.
- La caméra passe en vidéo libre (mode « normal » du SDK) ; NINA, lui, la laisse en déclenchement logiciel. À l'arrêt,
  Pianeta rétablit le mode, la zone, le format, le gain, la pose, le gamma et la vitesse de lecture, et relance le flux
  de NINA s'il tournait (Pianeta le vérifie au départ et l'écrit dans le journal de NINA : « Pianeta : voie rapide
  SVBony, état de NINA : mode …, flux … »).
- Réglages : 8 bits (RAW8) ou 16 bits (RAW16 : 14 bits utiles sur la SV605CC, valeurs multiples de 4) ; « Vitesse de
  lecture haute (sinon moyenne) » (réglage SVB_FRAME_SPEED_MODE) ; gain et pose changent pendant la vidéo, zone,
  binning, format et vitesse relancent la vidéo. Pas de réglage de bande passante USB dans ce SDK.
- Gamma de la caméra mis à 100 (données linéaires) pendant la vidéo. Binning : moyenne des pixels (comme NINA).
- Débits mesurés par d'autres sur la SV605CC en vidéo libre (SDK 1.13.4) : 116 i/s en 640 × 480, 20 i/s en plein
  capteur (limite du capteur, en 8 comme en 16 bits).
- Matrice de Bayer de la SV605CC : GRBG.

### Tests de la 0.9.4 (21/11/2026, SV605CC, SDK v1.13.4)

| | PC principal | Mini PC (4 cœurs, 8 Go) | Voie NINA (mini PC) |
|---|---|---|---|
| 640 × 480, 8 bits | 116 i/s, 0 perdue | 100 i/s | 13 i/s |
| Plein capteur, 8 bits | 19,9 i/s | 10 i/s | — |
| Plein capteur, 16 bits | 19,8 i/s | 13 i/s, 1 image perdue à l'enregistrement | 3,1 i/s |

- SER lus par AutoStakkert : 640 × 480 (1 162 images en 10 s), plein capteur 8 bits (199) et 16 bits (198, 3,34 Gio),
  en-tête SVBONY SV605CC, GRBG, pose, gain, température.
- État de NINA relevé au départ : « mode TrigSoft, flux en cours (Timeout) » : NINA laisse la caméra en déclenchement
  logiciel, flux en marche entre ses poses ; Pianeta le relance à l'arrêt, et la pose suivante de NINA (1 s) aboutit.
- Couleurs : histogramme à trois pics séparés (bleu bas, vert et rouge hauts), matrice GRBG juste.

Corrections 0.9.5 :
- Mini PC, plein capteur plus lent en 8 bits (10 i/s) qu'en 16 bits (13 i/s) : l'image d'affichage était convertie
  pixel par pixel dans le fil de lecture de la caméra (11 ms par image de 9 Mpx sur le PC principal, bien plus sur le
  mini PC). Le fil de lecture ne fait plus qu'une copie brute ; la conversion (vectorielle pour le 8 bits : 16 à 32
  pixels à la fois) et le traitement de l'image se font sur un autre fil, l'affichage sautant des images s'il est en
  retard. Voies rapides ZWO et SVBony. Le 16 bits à 13 i/s du mini PC (235 Mo/s) semble la limite de son USB 3.
- Journal : une seule ligne « … réutilisée depuis … » par DLL (une par fonction importée auparavant).
- Affichage : une image uniforme (toute saturée, toute noire) est montrée telle quelle ; une image toute saturée
  s'affichait noire.

## Jalon 2 : voie rapide ZWO (validé le 19/11/2026)

ASI224MC, 640 × 480 en 16 bits : 51 i/s avec l'USB à 40 %, 128 i/s à 100 %.

- Pianeta réutilise le SDK ZWO (ASICamera2.dll) **déjà chargé par NINA** et la caméra **déjà ouverte** :
  pas de déconnexion, pas de seconde connexion.
- Mode vidéo du SDK : toutes les images sont lues ; 30 par seconde au plus sont affichées.
- Réglages : format 8 bits (RAW8) ou 16 bits (RAW16), mode haute vitesse, bande passante USB.
  Gain, pose et bande passante changent pendant la vidéo ; zone, binning, format et haute vitesse relancent la vidéo.
- Barre d'état : FPS caméra, images perdues signalées par le SDK.
- À l'arrêt, la caméra retrouve la zone, le format, le gain, la pose et la bande passante d'avant.
- Si NINA lance une pose pendant la vidéo, Pianeta s'arrête et lui rend la caméra.
- La voie NINA reste disponible (case « Voie rapide » désactivée) et sert pour les autres marques.

## Jalon 3 : enregistrement SER (validé le 19/11/2026)

- Boutons **● Enregistrer**, **Pause / Reprendre**, **■ Stop**, juste sous « Démarrer l'aperçu ».
- Toutes les images de la caméra sont enregistrées (pas seulement celles affichées) : la capture les copie dans un
  tampon mémoire (1 Go par défaut) et un fil séparé les écrit sur le disque. Si le disque ne suit pas, les images
  refusées sont comptées (« perdues à l'écriture »).
- Format SER : 8 ou 16 bits, horodatage UTC de chaque image, matrice de Bayer dans l'en-tête
  (monochrome en mode IR), observateur, caméra et télescope dans l'en-tête.
- Durée : illimitée, en secondes ou en nombre d'images (Pause non comptée).
- Nom : « Objet_AAAA-MM-JJ_HHMMSSUT_Filtre », ou convention WinJUPOS (heure UT du milieu de la vidéo,
  dixième de minute arrondi au plus proche).
- Dossier : par défaut le sous-dossier « Pianeta » du dossier des images de NINA ; boutons « … » et « Ouvrir ».
- Un fichier .txt du même nom résume l'enregistrement. Sa première partie suit le format du journal de FireCapture
  (Camera=, Filter=, Profile=, Shutter=, Gain=, Duration=, Sensor temperature=…), lu par le navigateur
  d'AutoStakkert ; la seconde est le résumé en français (heures de début, de fin et du milieu, images, cadence,
  durée hors pauses, images perdues, zone, format, gain, pose, USB, température).
- Pendant l'enregistrement, zone, binning, format et couleur sont bloqués ; gain et pose restent réglables.
- Bandeau rouge « ● REC » sur la vidéo : durée, images, taille, débit disque, remplissage du tampon.

## Jalon 4a : AVI, histogramme, réglage automatique

- **Fichier SER ou AVI** (rubrique Enregistrement). L'AVI est non compressé, 8 bits (voie rapide en RAW8),
  palette de gris, une image brute par bloc : la matrice de Bayer est conservée mais n'est pas écrite dans le
  fichier (le .txt la rappelle). Au-delà de 1 Go, le fichier passe en AVI 2.0 (OpenDML, segments de 1 Go),
  comme FireCapture en « AVI étendu ». Le format a été vérifié avec FFmpeg et OpenCV (nombre d'images, cadence,
  pixels identiques, index OpenDML) sur des fichiers d'essai découpés en 60 segments.
- **Histogramme** en direct (échelle logarithmique, tous les pixels bruts) : pic au centile 99,97 % (trait jaune),
  cible (tirets bleus), nombre de pixels saturés (texte rouge s'il y en a).
- **Bouton Auto**, aperçu en cours et hors enregistrement :
  - mode **Planète** : la pose passe à la pose max de l'objet (retenue pour chaque objet : Jupiter 10 ms,
    Saturne 20 ms, Mars 6 ms, Lune 5 ms… modifiables), puis le gain monte ou descend jusqu'à la cible ;
  - mode **Lune** : gain au plus bas, la pose s'ajuste jusqu'à la cible ; le gain ne monte que si la pose max
    ne suffit pas ;
  - chaque mesure n'utilise que des images prises après la mise en place du réglage (6 images de stabilisation en
    vidéo ZWO), jusqu'à 3 images concordantes (médiane) ; un pic qui ne suit pas la correction faite est remesuré ;
    15 essais au plus ; le bouton devient « Arrêter » pendant le réglage ; chaque essai est noté dans la ligne d'état
    et dans le journal NINA (« Pianeta : auto, essai … »).
- **Gamma caméra** (voie rapide ZWO) : 50 = données linéaires (conseillé pour l'empilement) ; bouton « Linéaire ».
  Rétabli à l'arrêt comme les autres réglages, noté dans le .txt.
- **Réticule** au centre de l'image (rubrique Affichage), qui suit le zoom.

## Jalon 4b : mise au point, ADC, mode IR

Toutes les mesures se font sur les images affichées, par blocs 2 × 2 de la matrice de Bayer, sur l'objet seulement
(plus brillant que le fond + 20 % de l'écart fond-maximum), et sont moyennées contre la turbulence.

- **Mise au point** : netteté (énergie du gradient rapportée à celle du signal : indépendante de la luminosité),
  moyenne sur 0,5 s, meilleure valeur et position du moteur à ce moment, jauge, courbe des 60 dernières secondes.
  Boutons ◀◀ ◀ ▶ ▶▶ (petit et grand pas réglables) qui pilotent le moteur de l'onglet Équipement de NINA ;
  « Aller à la meilleure » arrive toujours par les positions croissantes (miroir mobile du SCT) ; « Repartir ».
  Le moteur ne bouge pas pendant un enregistrement.
- **Aide ADC** (caméra couleur, mode IR désactivé) : écart entre le centroïde rouge et le centroïde bleu, moyenné
  sur 1 s, en pixels et en secondes d'arc ; flèche de direction ; courbe des 60 dernières secondes ; minimum ;
  tendance (en baisse, en hausse, au minimum). Avec la monture connectée dans NINA : dispersion atmosphérique
  attendue à la hauteur de l'objet (formule d'Edlén, 450–650 nm ; 1,5″ à 30° de hauteur). Option « Couleurs
  renforcées à l'écran » pour voir les franges. Chaque couleur est mesurée avec son propre seuil : sur des planètes
  et des étoiles simulées, l'écart est retrouvé à 0,03 pixel près.
- **Barlow** (rubrique Résolution) : sans, Powermate ×2,5, TeleVue ×3, Powermate ×5 ; avec la focale du profil NINA
  et la taille des pixels, elle donne l'échelle en ″/pixel.
- **Mode IR** : choix du filtre (IR610 à CH4 889 nm) ; sa longueur d'onde sert au calcul du disque d'Airy (affiché
  en ″ et en pixels) et plus tard à la collimation ; le nom du filtre remplit la case « Filtre » si elle est vide.
  Équilibre des trois couleurs de la matrice mesuré sur l'objet, avec une alerte au-delà de 10 % d'écart (la grille
  de la matrice resterait visible en monochrome). Option « Égaliser les couleurs de la matrice à l'écran ».

### Correction 0.4.6 (remarque de Fred, 20/11/2026)

- **Zone de mesure** (rubrique Histogramme) : centre moitié du champ (par défaut), centre quart du champ, ou image
  entière. Histogramme, réglage automatique, netteté et ADC ne regardent que cette zone, dessinée en pointillés sur
  la vidéo : une lumière en bord de champ ne fausse plus le réglage automatique.
- En 8 bits, un bloc de quatre pixels saturés faisait croire à des données 16 bits : netteté et ADC affichaient
  « aucun objet ne se détache du fond ». Corrigé.

### Tests du jalon 4b (20/11/2026, ASI224MC et son petit objectif, simulateur de moteur de NINA)

- Zone de mesure : avec le quart central, le réglage automatique vise l'objet au centre (10 ms, gain 215, pic 68 %).
- Netteté : suit la bague du petit objectif (jauge et courbe).
- Boutons du moteur : conformes ; « Aller à la meilleure » revient à la position retenue.
- Liste des réglages du SDK de l'ASI224MC : pas de gamma (rubrique cachée, normal).
- ADC : à faire de nuit au télescope.

Corrections 0.4.7 :
- ADC : sur une scène qui remplit la zone de mesure, l'écart rouge-bleu mesurait les couleurs de la scène (47 px).
  Il n'est plus affiché si l'objet touche le bord de la zone : « objet non isolé, viser une planète ou une étoile ».
- Mode IR : fond mesuré séparément pour chaque couleur (sous une lampe jaune, le bleu passait en négatif et
  l'équilibre comme l'égalisation échouaient) ; message orange effacé quand la mesure échoue ; égalisation avec le
  fond de chaque couleur.
- Disque d'Airy : message clair quand le profil NINA n'a pas de rapport F/D (au lieu de « NaN »).

## Jalon 5 : simulateur d'étoile et mesure du décentrement

- **Simulateur d'étoile défocalisée** (onglet Collimation, case « Simulateur ») : remplace la caméra au démarrage
  de l'aperçu. Pupille annulaire du SC-8 (obstruction 0,37), défocalisation fixée par le diamètre du donut, coma de
  collimation réglable (W131 en λ et direction en heures), turbulence de Kolmogorov image par image (coma et
  astigmatisme aléatoires, agitation, flou ; r0 = 100 mm ≈ 1,1″), scintillation, bruit de photons et de lecture.
  Pose et gain règlent la luminosité ; histogramme, « Auto » et enregistrement SER marchent comme avec la caméra.
- **Mesure** (« Mesurer », 4 s par défaut) : fond et centroïde de chaque image, tri par netteté (70 % gardées),
  recalage au sous-pixel et empilement ; bord du donut et bord de l'ombre repérés à mi-hauteur sur 180 rayons ;
  deux cercles ajustés en écartant les points aberrants ; décentrement = distance des centres / rayon du donut.
  Incertitude : la mesure est refaite sur 5 paquets d'images (erreur type × 1,15 depuis la 0.6.0, facteur calé sur le
  simulateur ; × 1,4 avant, ce qui annonçait des marges 20 à 30 % trop larges).
  Les couleurs de la matrice sont égalisées sur l'étoile (caméra couleur, avec ou sans filtre IR).
- **Résultat** : décentrement en % ± incertitude, direction de l'ombre et du côté épais (en heures, 12 h en haut
  de l'image), « non significatif » en dessous de deux fois l'incertitude ; obstruction mesurée ; avec le F/D
  effectif (profil NINA × Barlow, modifiable) et la longueur d'onde (550 nm, ou celle du filtre IR) : défocalisation
  W020 = rayon × pixel / (4 N λ), coma **W131 = (2/3) d W020 / (1 − ε²)**, en λ RMS (W131 / 3√8) et Strehl de la
  coma seule. Image empilée avec les deux cercles et le décalage de l'ombre (agrandi 5 fois).
- **Banc d'essai** : 8 mesures de 120 images simulées avec les réglages du simulateur, comparées à la valeur
  simulée : biais, erreur réelle et incertitude annoncée. Ne demande ni caméra ni aperçu.

Corrections 0.5.1 (remarque de Fred) : une valeur tapée dans les cases de l'onglet Collimation n'était prise qu'en
quittant la case, pas avec Entrée (une coma de 0 semblait ignorée) ; Entrée valide maintenant. Un réglage du simulateur
s'applique à l'image suivante sans arrêter la vidéo (la barre d'état rappelle les valeurs en cours) ; une mesure
pendant laquelle le réglage change est refusée.
Correction 0.5.2 : la direction de la coma refusait 0 (seules les valeurs positives passaient) ; 0 et 12 désignent
maintenant tous deux le haut de l'image, et une valeur hors du cadran (15, −3) y est ramenée.

Relation vérifiée sur le simulateur : le centre du cercle ajusté sur un bord comatique est déplacé de 3 W131 (et non
2 W131, qui est le centre de gravité), d'où **d = 1,5 W131 (1 − ε²) / W020** ; l'ombre part à l'opposé de la coma,
du même côté en intra et en extra-focal.

Précision mesurée sur images simulées (120 images, 70 % gardées, SC-8 à F/10, pixels de 3,75 µm, 550 nm) :

| Donut | Turbulence | Erreur réelle sur d | Coma correspondante |
|---|---|---|---|
| 60 px (W020 ≈ 5 λ) | r0 = 100 mm (1,1″) | ± 0,65 à 0,8 % | ± 0,03 λ (W131) |
| 230 px (W020 ≈ 20 λ) | r0 = 100 mm (1,1″) | ± 0,19 % | ± 0,03 λ |
| 60 px | r0 = 60 mm (1,9″) | ± 1,3 % | ± 0,05 λ |
| 230 px | r0 = 60 mm (1,9″) | ± 0,26 à 0,29 % | ± 0,04 λ |

Sans biais quand la coma est présente. Sans coma, la mesure donne 0,7 à 1 % (un décalage mesuré est toujours
positif) : c'est pourquoi un décentrement inférieur à deux fois l'incertitude est déclaré non significatif et sa
direction n'est pas donnée. ± 0,03 λ de coma correspond à un Strehl de collimation supérieur à 0,999 : la mesure
est bien plus fine que ce qui se voit sur une planète.

### Tests du jalon 5 (20/11/2026, simulateur)

| Réglage | Mesure | Banc d'essai (8 mesures) |
|---|---|---|
| Donut 60 px, coma 0,3 λ vers 5 h, filtre CH4 889 nm | 11,36 % ± 0,84 % pour 12,28 %, ombre 11,1 h | moyenne 11,81 % ; erreur ± 0,81 % pour ± 1,13 % annoncés |
| Donut 60 px, coma 0,6 λ, 550 nm | 15,48 % ± 0,88 % pour 15,19 % ; coma 0,611 ± 0,035 λ | moyenne 15,08 % ; ± 0,50 % pour ± 0,58 % |
| Donut 200 px, coma 0,6 λ, 550 nm | 4,28 % ± 0,22 % pour 4,56 % ; coma 0,563 ± 0,029 λ | moyenne 4,40 % ; ± 0,17 % pour ± 0,18 % |

Le programme C# donne les mêmes chiffres que le prototype Python (11,75 % et ± 0,82 % dans le premier cas).
Corrections 0.5.1 et 0.5.2 : Entrée valide les cases de l'onglet ; la direction de la coma accepte 0 (= 12 h).

Contrôles faits ensuite sur le prototype (20 à 30 mesures par cas) :
- garder toutes les images au lieu des 70 % les plus nettes n'améliore rien en moyenne (biais un peu plus fort sur
  les petits donuts, à cause des images floues) : le tri est conservé ;
- la mesure sous-estime la coma de 0 à 4 % sous turbulence (0,01 à 0,02 λ), sans effet sur la collimation guidée,
  qui procède par itérations ;
- marge annoncée recalée (× 1,15 au lieu de × 1,4) ;
- en IR, la turbulence simulée était trop forte (r0 fixé à la longueur d'onde du filtre) : r0 est maintenant donné à
  550 nm et converti (r0 ∝ λ^1,2 ; 100 mm à 550 nm donnent 1,0″ à 889 nm au lieu de 1,8″) ; la coma du simulateur
  est aussi donnée en λ à 550 nm, si bien qu'activer le mode IR ne change plus la collimation simulée.

## Jalon 6 : collimation guidée

Règle de Starizona et de Celestron : en tournant une vis du secondaire, on amène l'étoile **vers le côté épais du
donut**, puis on la recentre avec la monture. Pianeta mesure, calcule de combien déplacer l'étoile, dit quelle vis
serrer, montre la cible sur la vidéo, attend que l'étoile y soit, fait recentrer, mesure à nouveau, jusqu'au seuil.

- **Calibration des vis** (« Calibrer les vis », une fois, à refaire si la caméra est tournée) : Pianeta demande de
  serrer A, puis B, puis C d'environ 1/16 de tour et note chaque fois de combien et dans quel sens l'étoile se déplace.
  Contrôle : les trois déplacements doivent être à peu près à 120° les uns des autres et se compenser (serrer les trois
  vis d'autant ne fait qu'avancer le secondaire). La calibration est gardée dans le profil NINA.
- **Correction** : coma W131 mesurée (vecteur vers le côté épais) → déplacement voulu de l'étoile = 80 % (réglable) de
  la coma divisée par l'effet d'un déplacement g (µm de coma par seconde d'arc ; 0,0055 au départ, soit 0,01 λ par
  seconde d'arc, valeur estimée pour un SC-8). Le déplacement est réparti sur deux vis voisines **en serrant**
  (« serrer B et C » plutôt que « desserrer A », comme le conseille Starizona) ; une seule vis si l'autre compte peu.
  Sans calibration : cible seule, à atteindre avec la vis qui pousse l'étoile vers le côté épais.
- **Cible en direct** : sur la vidéo, un cercle (la cible, de rayon égal à la tolérance), l'étoile suivie en direct
  (point) et un trait ; en grand, la consigne (« Vis A (12 h) : serrer ») et la distance restante. Cible atteinte quand
  l'étoile reste 1 s dans le cercle, immobile (la turbulence se moyenne).
- **Recentrage** : au centre de l'image (réticule), avec la raquette ; puis nouvelle mesure automatique. « Étape
  suivante » passe une cible ou mesure sur place.
- **Apprentissage** : après chaque itération, Pianeta compare la coma avant et après au déplacement réellement fait et
  corrige g (moyenne avec la valeur précédente, bornée à un facteur 3). g est gardé dans le profil NINA.
- **Fin** : quand la coma, marge d'erreur comprise, passe sous le seuil (0,10 λ par défaut, soit un Strehl de 0,995).
- **Bip** (plus aigu et plus rapide à l'approche, double bip à l'arrivée), **voix** (synthèse vocale de Windows, voix
  française si elle est installée : « Vis A, serrer », « Cible atteinte. Recentre l'étoile. »), **mode nuit** (consignes
  en rouge sur fond noir), **schéma du tube** vu de face avec la vis à tourner en couleur (positions des vis réglables,
  12 h, 4 h, 8 h par défaut).
- **Simulateur** : trois vis (glissières, à droite = serrer) qui déplacent l'étoile (environ 120 px pour 1/16 de tour,
  dans une direction qui dépend de la vis et de l'orientation de la caméra, des vis inégales), changent la coma
  (0,0025 µm par pixel, soit 0,0066 µm par seconde d'arc : 20 % de plus que la valeur de départ de Pianeta, pour
  vérifier l'apprentissage) et un peu la mise au point ; coma de champ quand l'étoile n'est pas centrée ; boutons
  « Recentrer (monture simulée) » et « Dérégler ».

Vérifié sur un modèle du simulateur : depuis 0,7 λ de coma, une itération ramène à 0,03 λ ; g appris passe de 0,0055 à
0,0061 µm/″.

### Tests du jalon 6 (20/11/2026, simulateur)

- Calibration des vis : A 119 px vers 0,7 h, B 100 px vers 4,7 h, C 139 px vers 8,7 h, pour 120, 102 et 138 px vers
  0,7 h, 4,7 h et 8,7 h simulés (vis inégales, caméra tournée de 20°).
- Collimation guidée depuis « Dérégler » : terminée en 2 itérations ; coma réelle restante 0,008 λ (affichée
  0,072 ± 0,022 λ : un décalage mesuré est toujours positif, la fin arrive donc un peu tard plutôt que trop tôt).
- Effet d'un déplacement appris : 0,0066 µm/″ mesuré (retenu 0,0065) pour 0,00656 simulé, depuis 0,0055.
- Bip, voix et mode nuit : conformes.

Corrections 0.7.0 : bouton « Démarrer la collimation guidée » seul sur sa ligne (texte coupé) ; étiquette
« r0 à 550 nm (mm) » ; diamètre du donut affiché au dixième.

## Jalon 7 : automatisation

- **Centrage par la monture** (« Centrer l'étoile », et automatiquement dans la collimation guidée si « Recentrage
  automatique » est coché) : impulsions de guidage de NINA (comme le guidage direct). Calibration automatique la
  première fois (« Calibrer la monture ») : impulsion vers l'Ouest, puis vers le Nord après rattrapage du jeu, durée
  doublée tant que l'étoile bouge de moins de 15 px ; contrôle que les deux axes sont à peu près perpendiculaires.
  Calibration gardée dans le profil NINA, inversée automatiquement après un retournement au méridien. Centrage :
  90 % du déplacement à chaque tour, jusqu'à 8 tours, au centre de l'image (réticule).
- **Défocalisation par le moteur** (« Donut grossier », « Donut fin ») : diamètre du donut mesuré en direct ; courbe en V
  construite au fil des mesures (deux positions suffisent loin du foyer, la pente est doublée si le donut change trop
  peu) ; position visée calculée, arrivée toujours par les positions croissantes (miroir mobile du SCT) ; jusqu'à
  4 essais pour être à 8 % du diamètre visé. Le sens du moteur se règle (« Intra-focal = positions basses »).
  « Retour au foyer » : foyer estimé par la courbe en V.
- **Assistant complet** (« Lancer l'assistant complet ») : contrôles (hauteur de l'étoile, 60° conseillés) ; centrage ;
  donut grossier intra-focal (230 px) ; collimation guidée jusqu'au seuil grossier (0,25 λ) ; contrôle extra-focal au
  même diamètre (mesure seule, comparée à l'intra-focale : un écart signale turbulence, tube pas en température ou
  astigmatisme) ; donut fin (60 px) ; collimation jusqu'au seuil fin (0,10 λ) ; contrôle extra-focal ; retour au foyer.
  Seules les vis restent à la main. Sans monture ou sans moteur connecté, l'étape est demandée et « Étape suivante »
  la valide.
- **Simulateur** : monture simulée (impulsions 4 fois plus rapides qu'en vrai, axes tournés comme la caméra, jeu de
  0,8 s en déclinaison) et moteur simulé (foyer à 25 000, 0,5 px de donut par pas, déplacé par le serrage des vis).

### Tests du jalon 7 (20/11/2026, simulateur)

- Calibration de la monture : 19,7 px/s en ascension droite et 18,2 px/s en déclinaison, axes à 90°, pour 20 et
  18 px/s simulés. Centrage : étoile ramenée au réticule.
- Courbe en V : foyer estimé à 25 025 pour 25 020 simulés (déplacé par le serrage des vis), 0,499 px par pas pour 0,5.
- Assistant complet depuis une coma de 0,73 λ : collimation grossière 0,198 ± 0,024 λ ; contrôle extra-focal
  0,158 ± 0,019 λ (écart 0,041 λ, cohérent) ; collimation fine 0,022 ± 0,030 λ ; contrôle extra-focal 0,018 ± 0,019 λ
  (cohérent) ; retour au foyer à 25 025 (foyer simulé 25 028). Coma réelle restante : 0,03 λ.

Corrections 0.7.1 :
- l'image clignotait avec l'étoile au point : l'étirement automatique calait son blanc sur un échantillon d'un pixel
  sur vingt, qui contenait ou non l'étoile ; le blanc est maintenant aussi calé sur le maximum de l'image (deux pixels
  voisins, pour ignorer les pixels chauds) ;
- « Étoile introuvable » s'affichait une à deux secondes après chaque déplacement (suivi remis à zéro) : l'alerte
  n'apparaît plus qu'après 1,5 s sans étoile, et s'efface dès qu'elle est retrouvée ; une étoile au point (6 pixels
  éclairés) est maintenant suivie ;
- la calibration de la monture se termine par un recentrage ; boutons de l'assistant sur deux colonnes ;
- jeu du moteur de mise au point (remarque de Fred : 2 500 pas sur le C8) : Pianeta lit le réglage de compensation du
  jeu du profil NINA (méthode, IN, OUT) et l'affiche ; si NINA compense (case « Laisser NINA compenser le jeu »,
  cochée par défaut), Pianeta demande directement la position ; sinon il repasse 1,5 fois le « Jeu du moteur » sous la
  cible puis remonte. Valable pour la courbe en V et pour « Aller à la meilleure » (jalon 4b). Avec le réglage de Fred
  (dépassement, OUT 2 500), chaque déplacement finit en descendant. Vérifié le 21/11/2026 sur le vrai moteur (mini
  PC, profil « Planétaire », 0.9.3) : NINA applique sa compensation aux déplacements demandés par Pianeta. Bouton ▶
  (petit pas de 10) depuis 102 316 : montée à 104 816, puis retour à 102 326, la cible, atteinte en descendant ;
  bouton ◀ : de 102 326 directement à 102 316, sans dépassement (IN 0). La case « Laisser NINA compenser le jeu »
  reste donc cochée.

## Jalon 9a : profils par objet et suivi de planète (onglet Acquisition)

- **Profils** : choisir un objet dans la liste « Objet » applique son profil : zone, binning, 8 ou 16 bits, pose, gain,
  mode et cible du réglage Auto, durée, format de fichier, filtre, mode IR, Barlow, suivi. Quitter l'objet (ou lancer
  un enregistrement) range les réglages du moment dans son profil : chaque objet retrouve ses derniers réglages.
  « Enregistrer le profil » le fait à la demande ; « Valeurs de départ » oublie le profil enregistré. Valeurs de départ
  (C8, petits pixels) : Jupiter 640 × 480, 8 ms, 90 s ; Saturne 640 × 480, 15 ms, 150 s ; Mars 320 × 240, 4 ms, 120 s ;
  Vénus 640 × 480, 1 ms, 60 s ; Mercure 320 × 240, 2 ms, 60 s ; Uranus et Neptune 320 × 240, 30 ms, 300 s ; Lune plein
  capteur, 16 bits, Auto Lune, 3 ms, 30 s, sans suivi ; Étoile 640 × 480, 10 ms, 30 s, sans suivi. Gain et Barlow ne
  sont pas imposés par les valeurs de départ. Un nom tapé à la main a lui aussi son profil (appliqué en quittant le champ).
  La pose max du bouton Auto reste propre à chaque objet, comme avant.
- **Suivi de planète** : chaque seconde, centre de la planète moyenné sur la dernière seconde (barycentre des pixels
  au-dessus du fond + 30 % de l'écart fond-sommet : ni les bandes ni le bord assombri ne le déplacent ; 0,02 px d'erreur
  sur Jupiter simulée) ; au-delà de la tolérance (8 px par défaut), impulsions à la monture qui corrigent 70 % de l'écart,
  2 s au plus par axe, avec la calibration de la monture de l'onglet Collimation (bouton « Calibrer la monture » ici
  aussi ; une planète convient). Les positions pendant une impulsion sont écartées. Le suivi continue pendant
  l'enregistrement (quelques pixels de décalage, qu'AutoStakkert recale) et se suspend pendant les actions de
  collimation. Graphique de l'écart sur deux minutes, avec la tolérance. Objet plus grand que la zone (Lune) : pas de
  correction.
- **Simulateur, scène « Jupiter »** (onglet Collimation, Simulateur) : Jupiter aplatie avec bandes, zones, Grande Tache
  rouge et bord assombri, floue de la diffraction et de la turbulence (r0 converti à la longueur d'onde), agitée image
  par image ; la monture simulée dérive (6″/min en ascension droite, un tiers en déclinaison, plus une erreur
  périodique de ± 10″ en 479 s) et reçoit les impulsions du suivi. Avec la Powermate ×2,5, Jupiter de 44″ fait 290 px.

### Tests du jalon 9a (21/11/2026, simulateur, scène Jupiter, sans caméra connectée)

- Profils : chaque objet retrouve ses derniers réglages (Jupiter : 10 ms, 10 s, Barlow ×2,5 ; Saturne : 15 ms, 150 s,
  sans Barlow, suivi) ; changer de Barlow avec le profil remet le simulateur et la calibration de la monture à
  l'échelle (19,9 px/s à F/10, 49,8 px/s à F/25).
- Dérive sans suivi : vers la droite, comme simulée (6″/min ≈ 40 px par minute à F/25).
- Calibration de la monture sur Jupiter : 51 et 45,7 px/s pour 50 et 45 simulés, axes à 84° (la monture simulée dérive
  pendant la calibration).
- Suivi à 6″/min : écart moyen 5,0 px (0,8″), maximal 8,6 px pour une tolérance de 8 px, une correction toutes les
  7 s environ. À 30″/min : écart moyen 8,6 px, maximal 13 px.
- Enregistrement de 30 s avec le suivi : 916 images en 29,96 s, lu par AutoStakkert.

Corrections 0.9.1 : sans caméra connectée, la zone, le binning et le gain déjà enregistrés dans un profil sont
conservés (la 0.9.0 rangeait « Plein capteur ») ; les statistiques du suivi sont effacées quand on l'arrête ou le
relance. Le profil Jupiter enregistré pendant les tests garde « Plein capteur » : « Valeurs de départ » une fois la
caméra branchée.

## Jalon 9b : masque tri-Bahtinov (section « Masque tri-Bahtinov » de l'onglet Collimation)

Le masque (photo de Fred, 204 mm) : trois secteurs de 120° ; dans chacun, une couronne intérieure (de 0,37 à 0,68 du
rayon, fentes parallèles à l'axe du secteur) et une couronne extérieure en deux moitiés (fentes à −50° et +50° de
l'axe), pas d'environ 10 mm. Chaque zone donne une aigrette perpendiculaire à ses fentes : 9 aigrettes, trois par
secteur, en « X » croisant une ligne centrale. Une zone de la pupille forme son image en κ × (pente moyenne du front
d'onde sur la zone), κ = 2 N λ / pixel : la défocalisation déplace les trois secteurs de la même façon, la coma les
déplace différemment.

- **Mesure** (« Mesurer au masque », 15 s par défaut) : chaque image recalée sur le cœur de l'étoile (il peut saturer,
  c'est même conseillé) et empilée ; orientation du masque trouvée sur le profil angulaire de l'empilement ; chaque
  aigrette ajustée (profils perpendiculaires moyens de chaque côté du centre, gaussienne et fond, position et angle
  affinés) ; dans chaque secteur, distance o du croisement du X à l'aigrette centrale, le long de l'axe :
  o = κ (1,49 W020 + 1,69 W131 cos(φ − φ_coma)). Défocalisation = moyenne des trois, coma = premier harmonique.
  Incertitude sur 5 sous-paquets. Les aigrettes sont mesurées de 68 à 156 λN/pixel du centre (de 100 à 229 px à F/10
  avec des pixels de 3,75 µm : zone de ± 245 px autour de l'étoile ; le 640 × 480 suffit de justesse, le plein capteur
  est préférable). Caméra couleur : moyenne 2 × 2 de la matrice.
- **Signe de la défocalisation** : la figure du masque au foyer ne change pas quand on le tourne de 60° (180° ≡ 60°
  pour trois secteurs), mais le signe de la défocalisation s'inverse ; la coma, elle, ne change pas. Pianeta garde
  l'orientation de la mesure précédente, et la mise au point au masque apprend le sens avec le moteur.
- **Mise au point au masque** : un déplacement d'essai (un demi-λ d'après la courbe en V si elle est connue, sinon le
  « pas d'essai », triplé tant que l'effet n'est pas net) apprend le sens et la pente ; ensuite chaque mesure donne le
  déplacement jusqu'au foyer, la pente se corrige à chaque fois ; arrêt à 0,1 λ.
- **Collimation guidée au masque** : la collimation guidée du jalon 6 avec des mesures au masque (seuil 0,05 λ par
  défaut). Si l'étoile s'éloigne de plus de 0,7 λ du foyer (le serrage des vis déplace le foyer), mise au point au
  masque par le moteur puis nouvelle mesure ; sans moteur, avertissement.
- **Simulateur, scène « Étoile + masque tri-Bahtinov »** : figure calculée en optique ondulatoire (pupille masquée,
  fentes comprises, 7 longueurs d'onde de 0,82 à 1,18 λ, grille de 512 points, 1 024 avec une Barlow) avec la
  défocalisation (« Diamètre du donut » : 0 au foyer) et la coma ; turbulence : à chaque image, les modes de Zernike 2
  à 11 donnent à chaque zone du masque sa propre inclinaison (c'est ce qui agite les aigrettes les unes par rapport aux
  autres). Étoile brillante : le cœur sature, les aigrettes ont quelques dizaines d'ADU à 10 ms. La première fois (et
  après un changement d'orientation du masque ou de F/D), le calcul des 63 figures des zones prend quelques secondes.
- **Banc d'essai** avec cette scène : 5 mesures de 300 images.

### Méthode et précision (prototype Python, 21/11/2026)

- Optique ondulatoire polychromatique sans turbulence : coma retrouvée à 0,93–0,99 fois sa valeur de 0,05 à 0,5 λ,
  direction à 1° près ; test du zéro exact (moins de 0,01 λ) ; défocalisation exacte (−4,34 px pour −4,37 attendus
  à −1 λ). Au-delà de 0,5 λ de défocalisation la coma est surestimée (×1,2 à ×1,4 à 1 λ) : le zéro reste juste,
  la collimation converge, mais la mesure est meilleure au foyer.
- Aigrettes voisines (10° d'écart) : mesurées dès 55 px, elles se mêlent quand la turbulence les élargit (coma ×1,7
  pour un flou de 4 px) ; à partir de 100 px (68 λN/pixel), l'effet reste sous 10 %.
- Turbulence de Kolmogorov (D/r0 = 2,9, écrans de phase complets) : pas de biais ; ± 0,025 λ par axe pour 60 images
  indépendantes, ± 0,01 λ pour 300.
- Code C# reproduit ligne à ligne en Python, sur le simulateur reproduit lui aussi (r0 = 100 mm, 150 images) : coma
  0,2 λ mesurée 0,187 ± 0,011 λ ; zéro : 0,004 à 0,030 λ (le bruit) ; défocalisation +0,5 λ : +0,55 λ ; ± 1 λ :
  ± 1,00 à 1,02 λ (coma ×1,15) ; ± 2 λ : ± 2,1 à 2,4 λ (passe large seulement, coma non fiable) ; au-delà de 2,5 λ :
  pas de mesure (« mets au point »). Banc 5 × 300 images, coma 0,3 λ vers 2 h : 0,273 λ vers 2,0 h en moyenne (0,291
  sans turbulence) ; erreur réelle ± 0,020 λ, dont un biais d'échelle de −9 %, pour ± 0,012 λ annoncés.

### Tests du jalon 9b (21/11/2026, simulateur, F/10 sans Barlow, r0 = 100 mm, masque orienté à 20°)

- Mesure au masque (15 s, 459 images, cœur saturé) : coma 0,281 ± 0,010 λ vers 2,1 h pour 0,300 λ vers 2 h simulés ;
  défocalisation −0,003 ± 0,009 λ pour 0 ; contraste des aigrettes 43 au moins.
- Mise au point au masque depuis environ +0,5 λ : moteur à 25 000, le foyer simulé ; mesure de contrôle +0,003 λ,
  coma 0,302 ± 0,011 λ vers 2,1 h.
- Collimation guidée au masque : terminée en 2 itérations, 0,025 ± 0,009 λ mesurés pour 0,045 λ restants simulés
  (sous le seuil de 0,05 λ) ; le serrage des vis a déplacé le foyer de −0,25 λ, sous la limite de nouvelle mise au point
  (0,7 λ).
- Banc d'essai à petite coma (0,044 λ vers 1,3 h, W020 = −0,25 λ) : 0,035 λ vers 0,7 h en moyenne, erreur réelle
  ± 0,014 λ pour ± 0,011 λ annoncés ; défocalisation −0,28 λ. À petite coma, l'erreur absolue (environ 0,015 λ) compte
  plus que le biais d'échelle : sans effet sur la collimation, trois fois sous le seuil. La défocalisation est
  surestimée de 10 à 20 % (sans effet sur la mise au point, qui itère jusqu'à 0,1 λ).
- Masque orienté à 75° : trouvé à 15° (même figure tournée de 60°), défocalisation +0,301 λ (signe inversé, comme
  prévu), coma inchangée (0,036 ± 0,010 λ vers 2 h).

Corrections 0.9.3 :
- Collimation guidée (tous les modes) : à partir de la deuxième vis d'un déplacement, la cible est le point de la
  ligne de cette vis le plus proche de l'arrivée prévue. L'écart laissé par la première vis (dans sa tolérance) et une
  direction de calibration un peu fausse pouvaient rendre la cible inaccessible (l'étoile passait à 8 px du cercle pour
  une tolérance de 5 px, au masque où les déplacements sont courts) ; l'écart restant est corrigé à l'itération
  suivante.
- Case « Aperçu étiré pour voir les aigrettes » (section Masque tri-Bahtinov, cochée d'office avec la scène masque du
  simulateur) : fond au noir, blanc à 99,5 % des pixels ; avec l'étirement habituel, calé sur le cœur saturé, les
  aigrettes restaient invisibles dans l'aperçu. Affichage seulement.

## Jalon 8 : contrôle au foyer (section « Au foyer (Barlow) » de l'onglet Collimation)

Au foyer, la coma se lit sur le premier anneau de diffraction : il est plus brillant du côté de l'aigrette. Il faut
assez de pixels sur la figure : λN/pixel ≥ 3, donc une Barlow ×2,5 au moins à F/10 avec des pixels de 3,75 µm
(λN/pixel = 3,7 à 550 nm, 4,6 avec l'IR685). La ligne sous la liste « Barlow » dit si c'est le cas.

- **Barlow** : la même liste que dans l'onglet Acquisition. La changer met à l'échelle les calibrations de la monture et
  des vis (l'étoile bouge 2,5 fois plus en pixels), oublie la courbe en V (pente et foyer changent) et recalcule le F/D
  effectif. Simulateur : la Barlow agrandit l'image et déplace le foyer de 1 500 pas par unité de grossissement ; le
  moteur simulé suit (mise au point grossière faite d'office).
- **Préparer le foyer** : étoile trouvée (sinon l'étape est demandée), centrée, courbe en V refaite sur un donut de
  3 λ de défocalisation (88 px avec la ×2,5), retour au foyer, mise au point fine, recentrage. Les points de la courbe
  en V sous 2 λ de défocalisation (16 λN/pixel) sont maintenant ignorés : la diffraction y déforme la figure.
- **Mise au point fine** : 7 positions sur ± 1 λ de défocalisation (pas tirés de la pente de la courbe en V : 1/3 λ,
  soit 8 pas avec la ×2,5 sur le simulateur), 2 s d'images à chacune, netteté = pic / flux, moyenne des 30 % les plus
  piquées ; le foyer est le sommet d'une parabole ajustée sur le logarithme de la netteté. Si le maximum tombe au
  bord, nouveau balayage centré sur lui. Courbe affichée sous les boutons.
- **Mesurer au foyer** (8 s par défaut, 200 images au moins) : chaque image recalée sur son pic (paires de pixels,
  sommet parabolique, interpolation bilinéaire), fond et couleurs de la matrice égalisés, TOUTES les images empilées ;
  dissymétrie = premier harmonique de l'intensité dans l'anneau de 1,02 à 2,39 λN ; Strehl S de l'empilement
  (pic / flux dans 4 λN, rapporté à une figure parfaite passée par la même chaîne) ; W131 = dissymétrie / (1,24 S^1,32).
  Incertitude par 5 sous-paquets. Image empilée (étirement logarithmique) avec l'anneau analysé et la flèche vers
  l'aigrette ; comparaison avec la dernière mesure sur donut ; écart à la coma simulée avec le simulateur.
- **Point de coma en direct** (comme MetaGuide) : mesure chaque seconde sur les 200 dernières images. Le point est du
  côté de l'aigrette, c'est-à-dire du côté épais du donut : amener l'étoile de ce côté avec les vis, puis recentrer ;
  le but est de mettre le point au centre (cercles à 0,05, 0,1 et 0,2 λ, tirets : seuil au foyer ; halo : 2 σ).
- **Collimation guidée au foyer** : la collimation guidée du jalon 6, avec des mesures au foyer, jusqu'au « Seuil au
  foyer » (0,05 λ par défaut).
- **Enregistrer 10 s (SER)** : vidéo nommée « Collimation » dans le dossier d'enregistrement, avec son compte rendu,
  sans toucher aux réglages de l'onglet Acquisition (format, durée, objet).
- **Assistant** : nouvelle dernière étape « Contrôle au foyer (Barlow) » (case « L'assistant finit par le contrôle au
  foyer ») : il demande la Barlow, prépare le foyer, mesure, compare au donut fin et lance la collimation au foyer si
  la coma dépasse le seuil.
- **Simulateur** : près du foyer (moins de 2 λ de défocalisation), l'étoile est calculée en optique ondulatoire :
  transformée de Fourier de la pupille annulaire avec défocalisation, coma, et turbulence tirée à chaque image (modes de
  Zernike 2 à 11, variances de Noll, r0 converti à la longueur d'onde). Le diamètre du donut se règle jusqu'à 0 (moteur
  au foyer). Le banc d'essai, étoile au foyer, chiffre la mesure au foyer (6 mesures de 200 images).

Corrections 0.8.1 (test 6 de Fred, 20/11/2026) :
- la calibration des vis au foyer attendait longtemps que l'étoile soit « immobile » : avec la Barlow, l'agitation due
  à la turbulence atteint 2 à 3 px par image, au-delà du seuil fixe de 2 px. Le seuil tient maintenant compte de
  l'agitation mesurée (2,5 fois l'écart attendu entre deux demi-secondes du seul fait de la turbulence) ; valable pour
  toutes les attentes d'immobilité (calibrations, cible, recentrage, courbe en V) ;
- serrer une vis avance le secondaire et déplace le foyer (sur le simulateur, W020 = −0,55 λ après la calibration de A
  et B) : la collimation guidée au foyer refait une mise au point fine avant chaque mesure si une vis a tourné (ou si la
  dernière date de plus de 5 min), quand le moteur est connecté et la courbe en V connue.

Corrections 0.8.2 (test 6 de Fred : la collimation au foyer s'éloignait du but, W020 = −1,2 λ) :
- hors foyer, la mesure au foyer se dégrade puis s'inverse (Python, coma de 0,5 λ : 0,34 λ mesuré à 0,55 λ de
  défocalisation, direction inversée à 0,8 λ) ; la mesure est refusée si le Strehl de l'empilement est sous 0,3
  (au foyer, il reste au-dessus de 0,45 même avec 0,9 λ de coma à r0 = 100 mm), avec le message « étoile
  probablement hors foyer » ;
- la collimation au foyer demande d'abord « Préparer le foyer » si le moteur est connecté mais la courbe en V inconnue
  (NINA relancé, Barlow changée) : sans elle, pas de mise au point fine avant chaque mesure.

Corrections 0.8.3 (affichage) : bouton « Collimation au foyer » raccourci (il était coupé) ; plus de blanc sous le
texte d'état de la section Au foyer (textes vides masqués) ; les deux schémas (image empilée, point de coma) se
partagent la largeur du panneau au lieu d'être coupés à droite ; texte du banc d'essai complété (étoile au foyer).

### Tests du jalon 8 (20/11/2026, simulateur, Powermate ×2,5, 550 nm, r0 = 100 mm)

- λN/pixel = 3,7 annoncé avec la ×2,5 : conforme.
- Préparer le foyer : courbe en V à 1,238 px par pas (1,25 simulé), foyer estimé à 27 256 ; la mise au point fine
  corrige à 27 250, pile sur le foyer simulé (W020 < 0,005 λ ; la courbe en V seule laissait 0,25 λ).
- Mesure au foyer : 0,211 ± 0,012 λ vers 2,1 h pour 0,200 λ vers 2 h simulés (écart 0,017 λ), Strehl de
  l'empilement 0,70 comme en Python.
- Banc d'essai au foyer (6 × 200 images, quelques secondes) : 0,204 λ vers 1,9 h pour 0,200 λ vers 2 h ; erreur
  réelle ± 0,015 λ pour ± 0,013 λ annoncés.
- Point de coma en direct : 0,154 ± 0,009 λ vers 2,5 h pour 0,15 λ vers 2,6 h ; le point suit la vis.
- Collimation guidée au foyer : en 0.8.0, la coma s'éloignait (le serrage des vis avait déplacé le foyer, W020 =
  −1,2 λ) ; en 0.8.2, avec la mise au point fine avant chaque mesure, coma simulée finale 0,022 λ en partant de
  0,30 λ, moteur pile au foyer.
- Assistant complet avec contrôle au foyer : collimation grossière 0,191 λ, contrôle extra 0,180 λ (cohérent),
  collimation fine 0,063 λ, contrôle extra 0,054 ± 0,014 λ (cohérent), retour au foyer, puis Barlow, préparation et
  mesure au foyer : 0,030 ± 0,014 λ pour 0,04 λ simulés, cohérent avec le donut fin (critère du jalon 8).
- Enregistrer 10 s (SER) : « Collimation_2026-11-20_184516UT.ser », 305 images en 9,97 s, profil « Collimation »
  lu par AutoStakkert.

### Méthode et précision (calage en Python sur images simulées, 20/11/2026)

- Garder seulement les images les plus piquées (« lucky imaging ») biaise fortement la mesure vers zéro : la sélection
  favorise les instants où la turbulence compense la coma. Toutes les images sont donc empilées, et le Strehl de
  l'empilement corrige l'étalement de l'anneau par la turbulence.
- Mesure au foyer avec la chaîne du plugin (portage ligne à ligne du code C#, Barlow ×2,5, 550 nm, 200 images, 6
  vidéos par cas) : sans biais ; erreur ± 0,014 λ par axe à r0 = 100 mm (1,1″) et ± 0,024 λ à r0 = 60 mm (1,9″),
  égale à l'incertitude annoncée. Linéaire au moins jusqu'à 0,9 λ (0,888 mesuré pour 0,9).
- Mise au point résiduelle : ± 0,15 λ de défocalisation est sans effet ; ± 0,3 λ sous-estime la coma d'environ 10 %.
  La mise au point fine atteint ± 0,02 λ (r0 = 200 mm) à ± 0,04 λ (r0 = 60 mm).
- Comparé au donut fin (± 0,03 λ à r0 = 100 mm), le foyer est environ deux fois plus précis, et ne dépend ni de
  l'obstruction mesurée ni de la conversion diamètre → défocalisation.

## Compilation

1. Ouvrir `Pianeta.slnx` dans Visual Studio 2026.
2. Générer en Debug : la DLL est copiée dans `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Pianeta`.
3. Relancer NINA.

## Diffusion (jalon 10d)

1. Mettre la version dans `Properties\AssemblyInfo.cs` et `Core\PianetaVersion.cs` (les deux pareilles).
2. Générer en **Release** (la DLL est aussi copiée dans le dossier des plugins de NINA).
3. Exporter le manuel utilisateur en PDF sous `Installer\Sortie\Pianeta – Manuel utilisateur.pdf` (il est joint à
   l'installateur s'il est là).
4. Dans `Installer`, lancer `powershell -ExecutionPolicy Bypass -File .\Publier.ps1` : installateur
   `Sortie\Pianeta-<version>-setup.exe` (Inno Setup 6) et `Sortie\manifest.json` pour le dépôt des manifestes NINA
   (somme SHA256 de la DLL).
5. Sur GitHub (fredM1968/Pianeta) : release `v<version>` avec `Pianeta.dll` et l'installateur ; le manifeste pointe
   vers la DLL de cette release.

L'installateur copie la DLL, `LISEZMOI.md`, `LICENSE.txt` et le manuel PDF dans
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\Pianeta`, sans droits administrateur, et attend que NINA soit fermé. Le journal
(`%LOCALAPPDATA%\NINA\Pianeta`) et les réglages (profil NINA) ne sont jamais touchés.

La liste des étoiles de collimation (`Core\Collimation\CollimationStars.cs`) se régénère avec
`Planitario\Data\build_collim_stars.py` (voir le LISEZMOI de Planitario).

## Premiers essais du jalon 4a (20/11/2026, ASI224MC et son petit objectif)

- Histogramme : conforme.
- Auto Planète depuis une image sombre : pose 10 ms, gain 260, pic 64 % pour 67 % visés : conforme.
- Auto Planète sur un ruban de LED déjà bien exposé (1,7 ms, pic 68 %) : fin annoncée à 0,101 ms avec un pic de 65 %,
  mais l'image est noire à ce réglage. Les mesures portaient sur des images encore exposées avec l'ancien réglage
  (ou sur une LED qui scintille). Correction 0.4.1 : images de stabilisation, mesures concordantes, contrôle de
  cohérence, journal de chaque essai.

## Tests du jalon 4a (20/11/2026, ASI224MC et son petit objectif, voie rapide, USB 100 %)

- Histogramme : conforme.
- Auto Planète depuis une image très surexposée (10 ms, gain 260, 53 % de pixels saturés) : gain 0, pose 0,1 ms,
  pic 67 % pour 67 % visés. Depuis une image presque noire : pose 10 ms, gain 183, pic 65 %.
- Auto Lune : lampe allumée, gain 0 et pose 0,098 ms, pic 67 % ; pièce sombre, pose max atteinte puis gain 183.
- SER 16 bits : 640 × 480, 1 277 images en 10 s (127,7 i/s, aucune perte) ; plein capteur, 1 277 images en 20 s
  (63,9 i/s, 1 perdue par la caméra). Colonnes d'AutoStakkert remplies, « °C » correct.
- AVI 8 bits : 640 × 480, 2 991 images en 10 s (299 i/s, 1 perdue) ; plein capteur, 2 978 images en 20 s
  (149 i/s, 22 perdues par la caméra à sa vitesse maximale, aucune à l'écriture), fichier de 3,53 Go en AVI 2.0
  lu par AutoStakkert avec le bon nombre d'images et l'image à l'endroit. AutoStakkert devine la matrice d'un AVI
  (« bggr (ai) ») et s'est trompé : forcer RGGB au dématriçage (le SER, lui, porte la matrice).
- Réticule : conforme. Gamma caméra : non proposé par le SDK pour l'ASI224MC (la rubrique reste cachée).

Corrections 0.4.2 : choisir l'AVI passe la capture en 8 bits (et choisir 16 bits repasse en SER), avec un message
sous les boutons d'enregistrement ; séparateur de milliers lisible dans le .txt (« 1 277 » au lieu de « 1?277 ») ;
liste des réglages proposés par le SDK de la caméra dans le journal NINA et dans « Copier les mesures ».

## Tests de la 0.10.2 (22/11/2026, simulateur) : validés

0. Plus d'arrêt du débogueur (fermeture pendant le simulateur, caméra non connectée). La série de 60 ObjectDisposedException
   vient du démarrage de NINA (avant l'ouverture de Pianeta, juste après le chargement de Windows Forms) ; « Object
   contains references » vient de Horizon Studio ; « ButtonSelectBrush » est un avertissement de style sans effet.
1. Aperçu de la scène masque défocalisée : stable (fond de bruit, étoile étalée blanche).
2. Masque avec Barlow ×2,5 : 144 images gardées sur 144 (contre 34 et 17), vignette jusqu'à 400 px, 0,300 ± 0,022 λ
   pour 0,300 λ simulés.
3. Collimation guidée au masque après « Dérégler » : avec la pose de 0,73 ms laissée par « Auto » (cœur à 55 %), incertitude
   de ± 0,025 à 0,048 λ et 8 itérations, les vis tournées sur du bruit ; avec 10 ms (cœur saturé), ± 0,006 à 0,012 λ et
   **4 itérations** (0,587 → 0,313 → 0,110 → 0,015 λ, mise au point refaite automatiquement à −0,57 λ, fin à
   0,026 ± 0,006 λ au foyer).
4. Historique : ligne choisie gardée à l'arrivée d'une note ; note sans « simulateur », gardée par « Effacer le simulateur ».
5. Banc d'essai donut (60 px, 0,3 λ vers 2 h, r0 100 mm) : 7,39 % mesurés en moyenne pour 7,60 % simulés, erreur
   réelle ± 0,57 % pour ± 0,50 % annoncés : pas de biais (l'écart du 21/11 à 10:10 venait des conditions de la mesure).

### Corrections 0.10.3

- **Collimation guidée, coma non significative** (au-dessus du seuil mais sous deux fois son incertitude) : les vis ne
  sont plus réglées sur du bruit ; la mesure est refaite et moyennée avec la précédente (poids 1/σ², trois mesures au
  plus), puis les vis sont réglées sur la moyenne si la coma reste au-dessus du seuil. Toutes les méthodes (donut, foyer,
  masque). Le journal note « itération n (mesure 2, moyennée) ».
- **Masque, pose** : « cœur non saturé : allonge la pose (5 à 10 fois) » quand aucune image n'a le cœur saturé (« Auto »
  vise 65 % et ne convient pas au masque) ; « pose trop longue » quand trop peu d'images arrivent (2 s de pose : 8 images
  en 15 s).
- **Journal** : pose et gain de chaque entrée (colonnes du CSV, conditions du rapport).
- **Simulateur** : bouton « Vis à zéro » (les trois vis simulées reviennent à zéro).

## Tests de la 0.10.3 (22/11/2026, simulateur) : validés

1. Conseil de pose : « Cœur non saturé : allonge la pose » affiché sur l'étoile défocalisée ou à pose courte ; au foyer
   avec 10 ms (460 images au cœur saturé, contraste 44), plus de conseil et 0,286 ± 0,007 λ pour 0,300 λ simulés.
2. Moyenne des mesures non significatives : lignes « itération n (mesure 2, moyennée) » et « (mesure 3, moyennée) », vis
   non tournées. Mais avec un seuil abaissé à 0,02 λ et ± 0,03 λ par mesure (0,75 ms), la collimation ne finissait jamais
   (le seuil est sous la précision atteignable). À 0,5 ms, aigrettes trop faibles : « Loin du foyer : défocalisation 0 λ »
   (message trompeur) et mise au point inutile.
3. Colonnes Pose et Gain remplies.
4. « Vis à zéro » : les trois vis à 0 tour.

### Corrections 0.10.4

- **Limite de précision** : si la coma reste non significative après la moyenne de trois mesures, la collimation guidée
  s'arrête sur « … terminée (limite de précision) » avec la précision atteinte et le conseil d'allonger la pose ou la
  durée de mesure ; issue notée au journal ; l'assistant continue.
- **Aigrettes trop faibles** (passe fine impossible près du foyer, cœur non saturé) : « Aigrettes trop faibles pour la
  mesure fine : allonge la pose » au lieu de « Loin du foyer » (mesure, journal) ; dans la collimation guidée, mesure
  refaite une fois, puis arrêt avec ce conseil (plus de mise au point inutile).
- **Simulateur** : passer à la scène « Étoile + masque » met l'étoile au foyer (diamètre du donut 0) ; modifiable ensuite.

## Tests du jalon 10c (22/11/2026)

- Test 3 (« Pointer et centrer » sur γ Cas, caméra réelle à l'intérieur) : ASTAP « Not enough stars », puis Pianeta affiche
  seulement « En attente 01:41 » : c'est l'attente de NINA avant une nouvelle astrométrie (Options › Astrométrie : nombre
  de tentatives, délai), peu claire. Corrigé en 0.10.6.
- Tests 1, 2, 4 et 5 (liste, pointer seulement, lien depuis et vers Planitario) : réussis (23/11/2026).
- Test 3 en 0.10.7 (23/11/2026) : suivi sidéral activé avant le pointage, « Centrage annulé : le télescope est pointé
  sur … » et entrée « Étoile … (centrage annulé) » après « Annuler », caméra reconnue sans « Actualiser » : **validé,
  jalon 10c terminé**.
- Test 3 en 0.10.6 (23/11, 10 h 30, Schedar, monture simulée) : le nouveau message d'attente s'affiche ; après « Annuler »,
  « Pointage annulé. » sans entrée « Étoile » : la monture simulée avait le suivi arrêté et avait dérivé de 2° pendant les
  minutes d'attente de NINA (Déclinaison inchangée, AD +11 min), au-delà du 1° prévu. Corrigé en 0.10.7.

### Corrections 0.10.6

- Pendant l'attente de NINA entre deux astrométries : « l'astrométrie a échoué (pas assez d'étoiles dans le champ ?) ;
  NINA réessaie dans 01:41 (tentative 2 sur 3). « Annuler » arrête. » (une attente de moins de 15 s, la stabilisation de la
  monture, reste affichée telle quelle).
- Centrage manqué ou annulé alors que la monture est sur l'étoile (à moins de 1°) : l'étoile est notée comme pointée
  (entrée « Étoile » du journal avec « centrage par astrométrie échoué » ou « centrage annulé ») ; le message d'échec
  conseille « Centrer l'étoile » de l'assistant si l'étoile est déjà dans le champ.
- Caméra connectée ou déconnectée dans NINA pendant que l'aperçu est arrêté : prise en compte en 2 s, sans « Actualiser »
  (le message « Aucune caméra connectée » ne reste plus affiché).

### Corrections 0.10.7

- Avant « Pointer et centrer » ou « Pointer seulement », si le suivi de la monture est arrêté, Pianeta le met en suivi
  sidéral (une étoile non suivie quitte le champ de 8′ en une demi-minute et l'astrométrie voit des traînées) et le signale.
- Pendant le centrage, Pianeta note si la monture a atteint l'étoile (à moins de 1°) : un centrage annulé ou manqué
  l'enregistre alors comme pointée, même si la monture a dérivé depuis.

## Test demandé pour le jalon 10c (0.10.5 et Planitario 1.9, de jour)

Matériel : monture simulée ASCOM (*Telescope Simulator for .NET*) connectée dans NINA, lieu renseigné dans le profil ;
Planitario 1.9 et Pianeta 0.10.5 compilés tous les deux.

1. **Liste** : onglet Collimation, section « Étoile de collimation » : la liste montre des étoiles au-dessus de 40°, triées
   près du télescope, avec « le télescope y est » pour celle où pointe la monture. Essayer les trois tris et une hauteur
   minimale de 60° ; déconnecter la monture : « Monture non connectée : tri par hauteur ».
2. **Pointer seulement** : choisir une étoile, « Pointer seulement » : la monture simulée y va, la ligne jaune devient
   « Télescope sur … · pointée par Pianeta », l'Historique a une ligne « Étoile ». Ajouter une note : la colonne Étoile du CSV
   porte le nom. Pointer ensuite ailleurs à la main (raquette de NINA, plus de 0,5°) puis ajouter une note : plus d'étoile.
3. **Pointer et centrer** (facultatif de jour) : avec la caméra simulée de NINA en mode *Sky Survey* (ou la caméra réelle,
   qui échouera faute d'étoiles) : la fenêtre d'astrométrie de NINA s'ouvre ; en cas d'échec, message clair dans Pianeta,
   et l'aperçu (s'il tournait) repart.
4. **Planitario** : Outils › Étoiles de collimation (ou l'icône étoile en bas) : même liste ; clic : l'étoile est
   sélectionnée sur la carte ; « Pointer » : Pianeta (ouvert) affiche « … pointée par Planitario » et ajoute la ligne
   « Étoile » au journal. Avec l'aperçu Pianeta en marche (caméra réelle), « Pointer et centrer » depuis Planitario : l'aperçu
   se met en pause, puis repart après l'astrométrie (réussie ou non).
5. **Dans l'autre sens** : Planitario ouvert, « Pointer seulement » dans Pianeta : l'étoile est sélectionnée et centrée sur
   la carte de Planitario, avec « Pianeta : … pointée » dans sa barre d'état.

## Tests de la 0.10.4 (22/11/2026, simulateur) : validés — jalon 10a terminé

1. Passage à la scène masque : étoile mise au foyer (diamètre 0, moteur 25 000).
2. Pose de 0,5 ms : « Aigrettes trop faibles (cœur non saturé) » ; dans la collimation guidée, mesure refaite une fois
   puis arrêt avec le conseil, sans mise au point. Une mesure seule réussie de justesse s'affiche « incertitude inconnue ».
3. Pose de 0,75 ms, seuil 0,02 λ : moyenne de deux puis trois mesures (dont une refaite pour aigrettes faibles), réglage
   des vis sur la moyenne significative, puis arrêt en 2 itérations sur « limite de précision (coma non significative,
   ± 0,015 λ) », noté au journal.

## Test demandé pour la 0.10.4 (de jour, avec le simulateur) — fait

1. **Scène masque** : scène Étoile, donut 60 px, puis passer à « Étoile + masque » : diamètre 0, moteur simulé à 25 000.
2. **Aigrettes faibles** : pose 0,5 ms, « Mesurer au masque » : « Aigrettes trop faibles pour la mesure fine : allonge la
   pose ». « Collimation au masque » : « nouvelle mesure », puis arrêt avec le conseil (pas de mise au point).
3. **Limite de précision** : pose 0,75 ms, seuil au masque 0,02, « Vis à zéro », coma 0,05, « Collimation au masque » :
   fin sur « Collimation au masque terminée (limite de précision) » avec la précision atteinte ; dans l'Historique, issue
   « limite de précision ». Remettre ensuite le seuil à 0,05 et la pose à 10 ms.

## Test demandé pour la 0.10.3 (de jour, avec le simulateur) — fait

1. **Conseil de pose** : scène masque au foyer (diamètre 0), pose « Auto » (cœur vers 65 %) : « Mesurer au masque »
   doit afficher « Cœur non saturé : allonge la pose… ». Pose de 10 ms : plus de conseil.
2. **Coma non significative** : pose de 0,7 ms (« Auto »), « Vis à zéro », coma 0,05 λ, « Collimation au masque » : quand
   la coma mesurée est sous deux fois son incertitude, le bandeau doit dire « non significative : pas de réglage des vis
   sur du bruit ; mesure refaite et moyennée » et la vis ne doit pas être demandée ; la fin indique « moyenne de n
   mesures ». Dans l'Historique : « itération n (mesure 2, moyennée) ».
3. **Journal** : « Exporter en CSV » : colonnes Pose et Gain remplies pour les mesures.
4. **Vis à zéro** : tourner une vis simulée, puis « Vis à zéro » : les trois vis affichent 0 tour.

## Test demandé pour la 0.10.2 (de jour, avec le simulateur) — fait

Compiler, copier la DLL, redémarrer NINA (sous le débogueur si possible). Onglet Historique : « Montrer les mesures du
simulateur » coché.

0. **Exceptions** : sans caméra connectée dans NINA, ouvrir Pianeta, démarrer puis arrêter le simulateur, fermer la
   fenêtre pendant que le simulateur tourne, la rouvrir : le débogueur ne doit plus s'arrêter, et la sortie ne doit plus
   montrer d'ASICameraException ni de série d'ObjectDisposedException.

1. **Aperçu** : scène « Étoile + masque tri-Bahtinov », diamètre du donut 60 px : l'aperçu ne clignote plus (fond de
   bruit gris et étoile étalée, stables). Remettre le diamètre à 0.
2. **Masque avec Barlow** : choisir la Barlow ×2,5, « Mesurer au masque » : la plupart des images doivent être gardées
   (plus de 100 sur 145 environ) même si l'étoile n'est pas parfaitement au centre. Puis revenir à « sans Barlow ».
3. **Collimation guidée au masque** (sans Barlow) après « Dérégler » : elle doit finir sur « Collimation au masque
   terminée » ; si l'étoile s'est éloignée du foyer vers la fin, une « Mise au point au masque… » s'intercale. Dans
   l'Historique, la ligne « Collimation guidée » finit par « seuil atteint ».
4. **Historique** : choisir une ligne, puis ajouter une note : la ligne reste choisie (son détail reste affiché). La note
   s'affiche « Note — … » sans « (simulateur) ». « Effacer le simulateur » ne la supprime pas.
5. **Banc d'essai donut** (vérification) : scène Étoile, donut 60 px, coma 0,3 λ vers 2 h, r0 100 mm, obstruction 0,37,
   sans Barlow : « Lancer le banc d'essai » (section Banc d'essai de l'onglet Collimation) ; m'envoyer le résultat
   (biais, erreur réelle, incertitude annoncée).

## Test fait pour le jalon 10a (22/11/2026, simulateur) : validé (voir « Tests de la 0.10.0 »)

Compiler, copier la DLL, redémarrer NINA. Coche « Montrer les mesures du simulateur » dans l'onglet Historique.

1. **Mesures** : simulateur, scène Étoile, donut de 120 px avec une coma : « Mesurer » deux fois. Puis scène « Étoile + masque
   tri-Bahtinov » : « Mesurer au masque ». Onglet Historique : la nuit du jour, 3 points (2 verts, 1 jaune), 3 lignes ;
   cliquer une ligne entoure son point et montre l'image empilée avec ses repères et le détail.
2. **Collimation guidée** : « Collimation guidée au masque » jusqu'au bout. Une ligne « Collimation guidée » doit résumer la
   coma de départ → d'arrivée et le nombre d'itérations ; les mesures des itérations ont pour origine « Collimation guidée
   au masque, itération n ». La « Mise au point au masque » seule donne une ligne « Mise au point » et pas de mesure.
3. **Vidéo** : enregistrer 5 s du simulateur : une ligne « Vidéo » (fichier, images, cadence, taille) et un trait violet en
   bas du graphique.
4. **Note** : écrire une note, Entrée : elle apparaît en haut de la liste.
5. **Rapport de la nuit** : la page s'ouvre dans le navigateur ; vérifier les cartes (arrivée, départ, Strehl), le tableau
   des collimations, le graphique, les images, les vidéos et la note. M'envoyer une capture (ou le fichier HTML).
6. **Exporter en CSV** : l'ouvrir dans Excel ; les colonnes doivent être séparées et les nombres avec une virgule.
7. **Masquage et effacement** : décocher « Montrer les mesures du simulateur » : la liste se vide (ou ne garde que les
   entrées réelles) et le compte des entrées masquées s'affiche ; recocher ; « Effacer le simulateur » demande confirmation
   puis vide le journal du simulateur.
8. **Redémarrage** : fermer et rouvrir la fenêtre Pianeta : l'historique est relu (refaire une mesure avant l'étape 7 si
   besoin). Optionnel : ouvrir `journal.jsonl` dans le Bloc-notes (une ligne par entrée).

## Test fait pour la 0.9.5 (21/11/2026) : validé

1. Plein capteur 8 bits, pose courte : vers 20 i/s (10 en 0.9.4) ; noter « lecture » et « copie » dans la barre d'état.
   Fait le 21/11/2026 : 14,3 i/s (10 en 0.9.4), copie 2,5 ms, lecture 68,8 ms (attente du SDK). FireCapture obtient les
   mêmes débits sur le mini PC, en 8 comme en 16 bits : limite du matériel (USB du mini PC, environ 250 Mo/s si la
   caméra transmet en 16 bits dans les deux formats), pas de Pianeta. Débit jugé suffisant par Fred.
2. Plein capteur 16 bits : 13 i/s ou plus ; 640 × 480 : 100 i/s ou plus.
3. Enregistrement SER de 10 s en plein capteur 8 bits : images perdues (compte rendu).
4. Lumière forte saturant toute l'image : l'image s'affiche blanche (et non plus noire). Fait : 100 % saturés, image
   blanche ; 9,6 i/s ce jour-là en plein capteur 8 bits (lecture 95,7 ms : le SDK partage les 4 cœurs du mini PC avec
   l'affichage et les analyses de 9 Mpx ; possible plus tard : limiter l'affichage en plein capteur).
5. ASI224MC sur le PC principal (voie rapide ZWO) : toujours 128 i/s en 640 × 480. Fait : 127,7 i/s en RAW16 haute
   vitesse, USB 100 %, 0 perdue, copie 0,1 ms.
   (Le test 3, enregistrement plein capteur 8 bits sur le mini PC, est reporté à une séance lunaire.)

## Test fait pour la 0.9.4 (SV605CC, 21/11/2026) : validé (voir « Tests de la 0.9.4 »)

1. NINA : connecter la SV605CC dans l'onglet Caméra. Pianeta, onglet Acquisition, « Actualiser » : ligne « Voie
   rapide » = « SDK SVBony en mode vidéo · caméra n° … · USB… · SDK … », case cochée.
2. Zone 640 × 480, 8 bits, vitesse haute, pose de 1 ms : barre d'état « vidéo SDK SVBony RAW8 vitesse haute »,
   FPS caméra vers 110 à 120, images perdues.
3. Plein capteur (3008 × 3008) en 8 puis 16 bits : vers 20 i/s.
4. Enregistrement SER de 10 s : lu par AutoStakkert.
5. Arrêter l'aperçu, puis une pose de 1 s dans NINA (onglet Imagerie) : elle doit aboutir normalement. Dans le journal
   de NINA (%LOCALAPPDATA%\NINA\Logs), la ligne « Pianeta : voie rapide SVBony, état de NINA : … ».
6. Case « Voie rapide » décochée : la voie NINA fonctionne comme avant (13 i/s).

## Test fait pour la 0.9.3 (21/11/2026, simulateur) : validé

1. Scène « Étoile + masque tri-Bahtinov » : la case « Aperçu étiré pour voir les aigrettes » se coche, les 9
   aigrettes et leurs ordres de diffraction se voient dans l'aperçu (fond granuleux, sans gêne pour cadrer).
2. « Dérégler », puis « Collimation au masque » : terminée en 2 itérations, chaque étape à deux vis atteinte sans
   « Étape suivante » ; dernière mesure 0,014 ± 0,010 λ (non significative) pour 0,012 λ simulés, défocalisation
   −0,19 λ pour −0,16 λ.

## Test fait pour le jalon 9b (de jour, avec le simulateur)

1. Onglet Collimation, Simulateur : scène « Étoile + masque tri-Bahtinov », diamètre du donut 0, coma 0,3 λ vers 2 h,
   r0 = 100 mm, sans Barlow. Démarrer l'aperçu (quelques secondes de préparation la première fois). Pose réglée à la
   main (10 à 20 ms) : 9 aigrettes, le cœur saturé.
2. « Mesurer au masque » (15 s) : coma vers 2 h, 0,27 à 0,30 λ attendus, défocalisation proche de 0 ; image avec les
   aigrettes ajustées (jaune : centrales, bleu : X) et la flèche vers 2 h ; détails avec la valeur simulée.
3. Défocalisation : diamètre du donut à 6 px (extra-focal, W020 ≈ +0,5 λ) : la mesure donne environ +0,5 λ et la même
   coma. Puis « Mise au point au masque » : déplacement d'essai, puis foyer à 0,1 λ près.
4. « Collimation au masque » (calibrations des vis et de la monture déjà faites) : tourner les vis simulées comme
   demandé jusqu'à « Collimation au masque terminée ».
5. « Lancer le banc d'essai » (scène masque) : coma mesurée environ 9 % sous la coma simulée, direction juste.
6. Orientation du masque à 75° : la mesure le trouve à 15° (même figure tournée de 60° : seul le signe de la
   défocalisation s'inverse, la coma ne change pas).

## Test demandé pour la 0.9.1

1. Caméra branchée dans NINA : objet « Jupiter », « Valeurs de départ » : zone 640 × 480.
2. Suivi : l'arrêter puis le relancer efface les statistiques.

## Test fait pour le jalon 9a (de jour, avec le simulateur)

1. Profils : choisir « Saturne » : profil appliqué (ligne verte sous l'enregistrement). Mettre la pose à 12 ms, choisir
   « Jupiter » (8 ms, 90 s), revenir à « Saturne » : 12 ms retrouvés. « Lune » : plein capteur, 16 bits, Auto Lune,
   sans suivi. « Valeurs de départ » sur Saturne : 15 ms.
2. Onglet Collimation, Simulateur : scène « Jupiter (suivi de planète) », Barlow ×2,5 ; démarrer l'aperçu. Sans suivi,
   regarder la planète dériver une minute.
3. Section « Suivi de planète » : « Calibrer la monture » (sur la planète), puis cocher « Garder la planète au centre ».
   Les corrections ramènent la planète dans la tolérance ; graphique et statistiques sur deux minutes.
4. Monter la dérive du simulateur à 30″/min : le suivi doit tenir.
5. Enregistrer 30 s avec le suivi : vidéo lue par AutoStakkert.

## Test demandé pour la 0.8.3

1. Section « Au foyer » : bouton « Collimation au foyer » lisible, pas de blanc sous le texte d'état avant la
   première mesure ; après « Mesurer au foyer », les deux schémas en entier côte à côte.
2. Sur le ciel, quand la météo le permettra : contrôle au foyer avec la Barlow ×2,5 sur une étoile haute.

## Test fait pour le jalon 8 (de jour, avec le simulateur)

1. Simulateur activé, aperçu démarré, coma du simulateur à 0,2 λ. Section « Au foyer » : Barlow « Powermate ×2,5 » ;
   la ligne dessous doit annoncer λN/pixel = 3,7 et « mesure au foyer possible ».
2. « Préparer le foyer » : centrage, donut de 88 px, retour au foyer, balayage de 7 positions (courbe affichée).
   Lire « Foyer fin à … » et, dans la section Simulateur, la défocalisation W020 (quelques centièmes de λ).
3. « Mesurer au foyer » : coma mesurée face à la coma simulée (ligne « Simulateur : … »), image empilée avec ses
   anneaux. Copie d'écran.
4. « Lancer le banc d'essai » (étoile au foyer) : erreur réelle face à l'incertitude annoncée.
5. « Point de coma en direct », puis bouger une glissière de vis : le point doit suivre en quelques secondes.
   « Recentrer (monture simulée) », puis arrêter.
6. « Dérégler », « Calibrer les vis » (au foyer), puis « Collimation guidée au foyer » jusqu'au seuil : chaque
   itération commence par une mise au point fine (environ 17 s) ; W020 doit rester sous 0,05 λ à chaque mesure.
7. Assistant complet, case « L'assistant finit par le contrôle au foyer » cochée, en partant sans Barlow : à l'étape
   « Mets la Barlow », choisir la ×2,5 puis « Étape suivante ». Copie d'écran des étapes.
8. « Enregistrer 10 s (SER) » : le fichier « Collimation… » et son .txt dans le dossier d'enregistrement.

## Test demandé pour la 0.7.1

1. Simulateur, « Retour au foyer » : l'étoile au point ne clignote plus.
2. « Calibrer la monture » : recentrage à la fin ; plus d'« Étoile introuvable » passager.
3. Ligne « Jeu du moteur… » : elle doit indiquer le réglage de NINA (dépassement, IN 0 / OUT 2 500 pas).
4. Sur le C8 (ce week-end) : bouton ▶ de la mise au point, et position du moteur dans NINA. Fait le 21/11/2026 :
   102 316 → 104 816 → 102 326, NINA compense le jeu des déplacements de Pianeta.

## Test demandé pour le jalon 7 (de jour, avec le simulateur)

1. Simulateur activé, aperçu démarré. « Calibrer la monture » : lire la ligne « Monture calibrée… » (axes à 90°).
2. Glissière d'une vis bougée pour décentrer l'étoile, puis « Centrer l'étoile » : retour au centre en 2 ou 3 tours.
3. « Donut grossier » puis « Donut fin » : diamètres atteints, ligne « Courbe en V… » (foyer vers 25 000, 0,5 px par
   pas) ; « Retour au foyer ».
4. « Dérégler », puis « Lancer l'assistant complet » : ne toucher qu'aux glissières des vis quand il le demande.
   Copie d'écran de la liste des étapes à la fin.
5. Avec le vrai matériel, sans ciel : moteur de mise au point connecté dans NINA, vérifier qu'il bouge dans le bon
   sens avec « Donut grossier » (sur une source lumineuse lointaine, si possible).

## Test fait pour le jalon 6 (de jour, avec le simulateur)

1. Onglet Collimation : simulateur activé, aperçu démarré, réticule affiché (onglet Acquisition) si tu veux voir le
   centre. Donut de 60 px et turbulence de 100 mm conseillés pour commencer.
2. **Calibrer les vis** : suivre les consignes (glissière A d'environ +1/16, soit +0,0625 tour : un clic sur la piste à
   droite du curseur ; puis B, puis C). Lire la ligne « Calibration… » sous les boutons : trois directions à peu près à
   120°. Puis « Recentrer (monture simulée) ».
3. **Dérégler**, puis **Démarrer la collimation guidée** : mesure ; consigne « Vis … : serrer » ; amener l'étoile dans
   le cercle avec la glissière indiquée (flèches du clavier pour finir, un millième de tour par appui) ; deuxième vis
   s'il y en a une ; « Recentrer (monture simulée) » ; nouvelle mesure… jusqu'à « Collimation terminée ».
   Noter le nombre d'itérations et la ligne « Effet mesuré du déplacement ».
4. Bip et voix (si une voix française est installée dans Windows), mode nuit.
5. Recommencer avec un donut de 200 px (« Dérégler » puis « Démarrer ») : la calibration et l'effet appris restent
   valables, quelle que soit la taille du donut.
6. Copies d'écran ou textes affichés à chaque étape qui surprend.

## Test fait pour le jalon 5 (de jour, avec le simulateur)

1. **Simulateur** : onglet Collimation, cocher « Simulateur d'étoile défocalisée », « Démarrer l'aperçu ». Un donut
   de 60 px s'affiche au centre, qui tremble (turbulence) ; l'ombre est décalée vers 8 h (coma réglée vers 2 h).
   Le texte sous les réglages annonce le décentrement attendu (7,6 % avec les réglages par défaut).
2. **Mesurer** : résultat proche de 7,6 % ± 0,6 % environ, ombre vers 8 h, image empilée avec les cercles vert et
   orange et la flèche ; la ligne « Simulateur » donne l'écart à la valeur simulée.
3. Changer la direction (par exemple 5 h) puis mesurer : ombre vers 11 h. Coma 0 : « non significatif ».
   Donut de 200 px : incertitude plus faible. Turbulence 60 mm : incertitude plus forte.
4. **Banc d'essai** avec les réglages par défaut, puis avec un donut de 200 px (compter 10 s à 1 min) :
   copier les lignes de résultat dans la conversation.
5. Facultatif : « Auto » et un court enregistrement SER du simulateur.
6. Si le ciel le permet : étoile brillante au télescope, défocalisée (donut de 50 à 250 px), « Mesurer » plusieurs
   fois de suite : les résultats doivent rester dans leur marge d'erreur.

## Test demandé pour le jalon 4b

Le moteur de mise au point et la monture doivent être connectés dans NINA pour les parties qui les utilisent.

1. **Netteté** : viser un objet net (texte, prise électrique, au loin si possible), puis dérégler à la main ou avec
   les boutons : la netteté et la jauge baissent, la courbe descend ; revenir : elles remontent.
2. **Boutons du moteur** (si le moteur est connecté) : petit et grand pas dans les deux sens, position affichée ;
   puis « Aller à la meilleure ». Les boutons sont grisés pendant un enregistrement.
3. **ADC** : sur une petite source blanche (LED, reflet de soleil sur une bille), l'écart rouge-bleu doit être
   faible et stable ; avec l'ADC, écarter les leviers et regarder l'écart et la flèche changer.
   « Couleurs renforcées » à l'écran.
4. **Mode IR** : activer, choisir le filtre ; lire l'équilibre des canaux (avec et sans filtre IR si possible) ;
   activer et désactiver « Égaliser les couleurs » : la grille de la matrice doit disparaître de l'image.
5. Copier les mesures (« Copier les mesures ») une fois, pour la liste des réglages du SDK.

## Test demandé pour le jalon 4a (ASI224MC, voie rapide)

1. **Histogramme** : en plein jour, viser une lampe ou un objet éclairé ; le pic et le nombre de pixels saturés
   suivent la pose et le gain.
2. **Auto, mode Planète** (objet Jupiter, pose max 10 ms, cible 70 %) : la pose passe à 10 ms, le gain s'ajuste,
   la ligne d'état donne pose, gain et pic obtenus. Essayer depuis un réglage très surexposé et très sombre.
3. **Auto, mode Lune** : le gain part au minimum, seule la pose bouge.
4. **AVI** : 8 bits, 640 × 480, 10 s ; puis plein capteur 8 bits, 20 s (le fichier dépasse 1 Go : AVI 2.0).
   Ouvrir les deux dans AutoStakkert (nombre d'images, image à l'endroit, couleurs après dématriçage RGGB).
5. **Gamma caméra** à 30 puis « Linéaire » : l'image change, puis revient.
6. **Réticule** : centré, et il suit le zoom à la molette.

## Résultats du jalon 3 (ASI224MC, voie rapide, USB 100 %)

- 640 × 480, 16 bits : 1 274 images en 10 s (127,5 i/s), 0 perdue à l'écriture.
- Plein capteur 1304 × 976, 16 bits : 1 280 images en 20 s (64 i/s), tampon à 0 %, 0 perdue à l'écriture.
- Vidéos lues par AutoStakkert (taille, nombre d'images, Bayer RGGB ; « mono » en mode IR, comme prévu).
- Pause / Reprendre et nom WinJUPOS : conformes.

Corrections 0.3.1 : durée du compte rendu mesurée de la première à la dernière image, pauses exclues ;
dixième de minute WinJUPOS arrondi ; .txt au format FireCapture pour AutoStakkert ; zone (ROI) affichée
dès l'ouverture de la fenêtre.

## Vérification rapide de la 0.3.1

1. Ouvrir Pianeta : « Zone (ROI) » et « Binning » affichent leur valeur.
2. Enregistrer 10 s avec une pause au milieu : le .txt indique « durée : 10,0 s (hors pauses : 1 pause, … s) ».
3. Dans le navigateur d'AutoStakkert : les colonnes caméra, filtre, pose, gain, durée et température se remplissent.

Vérifié le 19/11/2026 : les trois points sont conformes. Le .txt est ensuite passé en ANSI (Windows-1252),
comme celui de FireCapture, pour que « °C » s'affiche correctement dans AutoStakkert.

## En cas de problème

Le journal NINA (`%LOCALAPPDATA%\NINA\Logs`) contient les lignes préfixées « Pianeta : »
(dont la ligne « ASICamera2.dll réutilisée depuis … » et la caméra trouvée).
