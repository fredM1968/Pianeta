# Pianeta — notes de développement (jusqu'à la version 1.0.0)

Journal des jalons, des choix techniques, des mesures de précision et des tests, du 19 au 23/11/2026. Le mode d'emploi
est dans `LISEZMOI.md` et dans le manuel utilisateur ; la compilation et la diffusion sont décrites à la fin.

Version 1.15.0 (05/12/2026), « voie rapide de la famille ToupTek » (à l'essai). Le possesseur du Newton qui testera la
collimation a une caméra Altair ; demande de Fred : voie rapide Altair, et si possible ToupTek. Écrite sans caméra (Fred
n'en a pas) : à valider par ce testeur.
Lecture de NINA.Equipment 3.2.0.9001 (métadonnées et code IL, désassemblés en Python faute d'outil .NET) :
- un seul pilote, ToupTekAlikeCamera, pour Altair, ToupTek, Omegon, RisingCam (Nncam), OGMA, MallinCam et des SVBony
  récentes ; chaque marque a son adaptateur (AltairSDKWrapper…) derrière l'interface publique IToupTekAlikeCameraSDK
  (put_Option, put_ExpoTime, put_ExpoAGain, put_ROI, put_Speed, PullImage(ushort[], bits, ref FrameInfo)…) ;
- CanShowLiveView renvoie toujours faux : la voie NINA de Pianeta enchaînait donc des poses ;
- connexion : OPTION_BITDEPTH = 1 (profondeur du capteur), OPTION_RAW = 1, pose automatique coupée, file de 2 images,
  OPTION_TRIGGER = 1 (déclenchement logiciel), StartPullModeWithCallback(rappel de NINA) ; chaque pose : put_ROI (lignes
  comptées depuis le bas : y = hauteur − y − h, tout pair, côtés ≥ 16), put_ExpoTime, Trigger(1) ; le rappel complète une
  tâche, PullImage lit dans un tableau taillé d'après la zone (roiInfo) et le binning de NINA, puis OPTION_FLUSH = 2 ;
  binning = OPTION_BINNING (n, ou 0x80 | n en moyenne) ; « Limite USB » = put_Speed (0 à MaxSpeed) ;
- l'adaptateur relit son champ privé toupTekAlikeCallback à chaque événement : on peut remplacer le destinataire sans
  arrêter le SDK ; une image annoncée alors que NINA n'attend rien est lue par NINA lui-même (tableau à sa taille) ;
- les options passent d'une énumération à l'autre par leur nom (Enum.Parse) : toutes celles utilisées existent chez
  les six marques.
Nouveaux Core/Toup :
- ToupCamera.cs : pilote retrouvé par réflexion (champ « sdk » de type IToupTekAlikeCameraSDK, au besoin derrière
  l'enveloppe de NINA qui mémorise les réglages), champ du rappel, champ roiInfo, nativeBitDepth ; marque (Category),
  version du SDK, gains, poses, vitesse maximale ; tout au journal.
- ToupVideoEngine.cs : rappel de NINA remplacé (gardé), OPTION_FRAMERATE 0, puis OPTION_TRIGGER = 0 (vidéo continue) ;
  chaque annonce d'image réveille la boucle, qui lit toutes les images en attente (8 au plus d'affilée ; un essai aussi
  après un délai dépassé) ; zone, binning et profondeur : vidéo arrêtée (déclenché + file vidée), réglés, relancée ;
  gain, pose et vitesse à chaud ; 8 bits = OPTION_BITDEPTH 0 si la caméra l'accepte (relu), sinon conversion par
  Pianeta ; 16 bits décalés vers les poids forts (cadrage vérifié sur la première image non noire : bits de poids
  faible tous nuls = déjà cadrés) ; capteur 8 bits en « 16 bits » : élargi pour le fichier ; images perdues =
  OPTION_NUMBER_DROP_FRAME depuis le début de la vidéo ; erreur et débranchement transmis aussi au rappel de NINA.
  Arrêt dans cet ordre : mode déclenché, attente de l'image en cours, file vidée (OPTION_FLUSH = 3 puis lectures),
  profondeur 16 bits, binning, zone de NINA (roiInfo), cadence, gain et vitesse rétablis, file vidée à nouveau, rappel de
  NINA remis. Sans cet ordre, une image de la vidéo lue par NINA dans un tableau plus petit écrirait hors du tableau.
Fenêtre Acquisition : la famille ToupTek est cherchée d'abord, par le pilote de NINA (les autres recherches se font dans
les SDK, où « la seule caméra ouverte » pourrait être une caméra de guidage) ; caméra de cette famille dont la voie reste
fermée : raison affichée, autres SDK non interrogés. « SDK Altair (famille ToupTek) en mode vidéo (à l'essai) · 12 bits » ;
case « Vitesse de lecture maximale (sinon celle de NINA) » ; pas de curseur USB ni de gamma. HasFastCamera remplace les
tests marque par marque. LISEZMOI, descriptions et AvantInstallation.txt citent la famille ToupTek.
Tests de Fred (06/12/2026, sans caméra de la famille ToupTek) : validés. 1 : compilation sans erreur ; 2 : ASI224MC,
« SDK ZWO en mode vidéo », vidéo comme avant ; 3 : SV605CC, « SDK SVBony », idem ; 4 : caméra simulée de NINA, voie
rapide « indisponible : caméra d'une marque sans voie rapide (…) » ; 5 : rapport « Pianeta 1.15.0 ».
Correction (13/12/2026, erreur de compilation CS0102 vue par Fred) : dans ToupCamera, la méthode qui cherche le champ
du rappel portait le même nom que le champ CallbackField ; renommée FindCallbackField.
Puis 17 erreurs « l'argument doit être passé avec le mot clé out » : les paramètres de sortie de
IToupTekAlikeCameraSDK (get_Option, get_Size, get_RawFormat, get_ExpoAGainRange, get_ExpTimeRange, get_ExpoAGain,
get_Speed, PullImage) sont des « out » (mon désassembleur les affichait comme des ref). Conséquence sur la logique : une
option relue après un échec n'est pas fiable ; la profondeur se déduit donc de la réponse de put_Option (refusée : la
précédente reste, 16 bits au départ comme NINA), et la fin remet toujours OPTION_TRIGGER = 1 et OPTION_BITDEPTH = 1
(réglages de NINA à la connexion), le binning lu seulement s'il est valable (sinon 1).
Tests à faire par le possesseur de l'Altair : aperçu (cadence affichée, voie rapide puis voie NINA pour comparer), zones
et binning, 8 et 16 bits (fichier SER relu dans l'empilement), gain et pose à chaud, enregistrement, puis une pose de NINA
après l'arrêt (la caméra doit répondre normalement), et le journal de NINA.

Version 1.14.0 (03/12/2026), « collimation des Newton (étape 1) » (à l'essai). Question de Fred : un mode Newton pour la
collimation. Tube de la personne qui testera : Sky-Watcher 200/1000 PDS (F/5, secondaire de 58 mm soit ε = 0,29,
araignée de 4 branches de 0,5 mm, primaire à 3 vis de collimation à ressort et 3 vis de blocage). Fred n'a pas de Newton :
développement sur le simulateur, validation par cette personne.
Physique retenue : basculer le primaire de δ déplace l'étoile de 2 δ f (2 δ sur le ciel) et l'axe optique de δ ; coma d'un
paraboloïde W131 = θ D / (32 N²) ; donc g = D / (64 N²) par radian de déplacement de l'étoile (200/1000 : 6,1e-4 µm/″, contre
0,0055 appris sur le SC-8), coma de champ deux fois plus forte par pixel que l'effet d'un déplacement (pixel / (32 N³)),
même règle que pour le SCT : on amène l'étoile vers le côté épais du donut puis on recentre. Tolérance pour 0,1 λ :
1,76 N³ µm d'écart de l'axe au foyer (0,22 mm à F/5).
- Réglages : CollimTube (SCT, Newton) ; ScrewCalibrationNewton, ScrewPositionsNewton et CollimGainNewton gardés à part
  (passer au Newton sur le simulateur ne touche pas à la calibration ni au gain du SC-8). Gain du Newton non appris :
  valeur de départ d'après D et N (simulateur, sinon focale et F/D du profil de NINA, sinon 200 mm à F/5). Borne basse
  du gain abaissée à 0,00005 µm/″.
- Rubrique « Télescope » (nouvelle, en tête de l'onglet Collimation) : type de tube et texte d'aide (prérequis du
  secondaire au laser ou au Cheshire, vis de blocage, tolérance, gain de départ).
- Collimation guidée : textes des vis (schéma vu de l'arrière), étape suivante conseillée (resserrer les blocages puis
  remesurer) ; avertissement si la coma augmente nettement après un déplacement (au-delà de 2 σ), pour les deux tubes.
- Assistant (Newton) : à l'étape Contrôles, rappel du secondaire et des vis de blocage à desserrer ; nouvelle étape
  « Blocage du primaire et vérification » (resserrer, recentrer, collimation guidée au seuil fin : mesure seule si le
  blocage n'a rien décalé) ; pas de contrôle au foyer.
- Simulateur : SimulatorSettings.ApplyTube (SCT : valeurs d'origine ; Newton : 200 mm F/5, ε 0,29, 4 × 0,5 mm) et
  UpdateNewtonModel (coma par pixel pixel / (64 N³), coma de champ pixel / (32 N³), 1/16 de tour ≈ 0,83 mm au foyer pour
  1000 mm, avance du miroir 1/3 mm par tour, moteur 5 µm par pas, impulsions de la monture à la même vitesse sur le
  ciel) ; araignée : points de la pupille retirés sous les branches (optique géométrique), transmission partielle des
  points de la pupille en optique ondulatoire (branches plus fines qu'un point) ; rubrique Source d'images : diamètre,
  nombre et largeur des branches quand le tube est un Newton.
- Au foyer (Barlow) et masque tri-Bahtinov : avertissement en mode Newton (pas encore calés avec l'araignée).
- Déplacement demandé à chaque itération borné à 40 % du petit côté de l'image (les deux tubes) : sur un Newton à F/5,
  0,6 λ de coma demanderait environ 560 px, la cible sortirait de l'image ; le reste est corrigé aux itérations suivantes.
Tests de Fred (04/12) : 1 à 5 bons ; banc d'essai en Newton : branches de 0,5 mm, décentrement simulé 4,03 %, mesuré
3,87 % (erreur réelle ± 0,37 % pour ± 0,31 % annoncés) ; branches de 2 mm : 3,90 % (± 0,30 % pour ± 0,32 %) : l'araignée
ne biaise pas la mesure (écart de la moyenne de l'ordre de son incertitude, 0,13). Test 6 : étoile impossible à amener
dans le cercle. Calibration obtenue : A 18 px, B 10 px, C 203 px, toutes vers 0,6–0,7 h (somme 231 px ≈ 1/16 de tour
de A ; vis A à +0,060 tour, C à 0) : vis A tournée peu à peu, cran enregistré dès la première pause (18 px), puis la
suite de A comptée pour B et C. Corrections (valables pour les deux tubes) :
- cran de calibration accepté seulement au-delà d'un déplacement minimal : vis B et C, 40 % de celui de A ; Newton,
  vis A, 30 % de l'effet calculé de 1/16 de tour (0,185 mm / D radian, environ 190″ pour 200 mm) ; message « continue :
  1/16 de tour devrait la pousser d'au moins … px » ; immobilité de 2,5 s au lieu de 1,5 s ;
- calibration refusée (l'ancienne est gardée) quand deux vis poussent l'étoile à moins de 70° l'une de l'autre
  (ScrewCalibration.SameDirection) ; avant, elle était gardée avec un avertissement aussitôt effacé par le recentrage ;
  le message (refus ou avertissement) reste maintenant affiché à la fin du recentrage ;
- consigne « d'un seul geste (simulateur : un clic sur la piste, côté droit) ».
Test 6 refait (0,3 λ) : collimation terminée en 3 itérations, 0,016 ± 0,013 λ ; effet mesuré 0,000584 µm/″ (calculé
0,000606 : −4 %, comme au banc d'essai), retenu 0,000565. À 0,8 λ : message « Déplacement limité » jamais vu (aussitôt
remplacé par « Encore … px »), vis B en butée de la glissière (+0,250 tour) avec encore 0,8 tour demandé, calibration de
A à 74 px (essai aux flèches du clavier que j'avais suggéré : au-delà du minimum de 66 px, une pause suffit), texte
« Télescope » figé à 0,00015 µm/″ (valeur de départ d'après le profil de Fred, 2000 mm à F/10, calculée à l'ouverture,
simulateur arrêté, jamais rafraîchie). Corrections : message de déplacement limité ajouté au détail de la consigne ;
glissières du simulateur à ± 1 tour pour le Newton (± 1/4 pour le SCT) ; texte « Télescope » rafraîchi quand le
simulateur est choisi ou quitté et quand l'effet est appris.
Test 6 à 0,8 λ (0,77 λ) : message « Déplacement limité à 390 px (sur 799) » affiché, collimation terminée en 5 itérations
à 0,073 ± 0,025 λ, effet retenu 0,000552, avertissement de calibration resté affiché. Calibration encore faible (A 75 px,
B 30 px, C 32 px, directions justes) : vis tournées de 0,021, 0,010 et 0,008 tour, pas de 1/16 : le style des glissières
de NINA place le curseur à l'endroit du clic au lieu d'avancer de LargeChange (1/16) comme le dit l'aide du simulateur ;
c'est sans doute aussi la cause du premier échec (et non les flèches du clavier). Correction : IsMoveToPointEnabled à
False sur les trois glissières des vis simulées.
Tests 7 à 10 bons (assistant : « Avant de commencer » puis « Resserre les vis de blocage », sans contrôle au foyer ;
avertissements jaunes ; retour au SCT avec calibration et effet du SC-8 intacts ; tube gardé au redémarrage). Terminé.
Remarque de Fred : l'aperçu clignotait avec le simulateur en Newton, étoile au point (fin de l'assistant) ; plus de
clignotement après un changement de tube (le simulateur repart sur un donut de 60 px). Cause : à F/5 sans Barlow
(λN/pixel = 0,7), l'étoile au point tient presque dans un pixel ; le blanc de l'étirement automatique suit au moins 90 %
du maximum de deux pixels voisins (pour ignorer un pixel chaud), et une image sur deux le voisin de droite était sombre :
le blanc retombait sur le fond, étiré jusqu'au blanc. Correction (FrameRenderer, aperçu) : voisin du dessous pris en
compte aussi, et mémoire du blanc entre les images (monte aussitôt, redescend avec une constante de temps d'une seconde,
remise à zéro si la taille de l'image change ; sans effet sur l'étirement fort du masque ni sans étirement automatique).
Test de la correction (05/12) : l'aperçu clignote encore. Simulation en Python (étoile gaussienne σ = 0,6 px, position
au hasard dans le pixel, scintillation ± 20 %, bruit, 300 images à 17 i/s) : blanc variant de 17 % en moyenne d'une image
à l'autre (95e centile 51 %) avec le plus faible de deux voisins ; mémoire livrée (montée immédiate, baisse en 1 s) :
6 % (95e centile 27 %, à cause des montées) — d'où le clignotement restant. Nouvelle correction : blanc tiré de la
moyenne du bloc de 2 × 2 pixels le plus brillant (deuxième pixel à au moins 15 % de l'écart du plus fort au plus faible,
pour ignorer un pixel chaud) et lissé sur une demi-seconde (StretchMemory : saut immédiat au-delà de × 1,5, repart de
l'image après un changement de taille ou 2 s sans image) : 1,1 % (95e centile 2,7 %) pour σ = 0,6 à 1,5 px ; planète :
même blanc qu'avant (3121 pour un maximum de 3135) ; pixel chaud seul : ignoré comme avant.
Tests de Fred (05/12) : étoile au point en Newton, plus de clignotement ; retour au donut de 60 px, luminosité normale en
une à deux secondes. Validé.
Étapes suivantes prévues : mesure au foyer recalée pour une pupille de Newton avec araignée (aigrettes masquées), puis
masque tri-Bahtinov à la taille du tube.
AssemblyInfo.cs : les trois BOM UTF-8 en tête ramenés à un seul (inoffensifs pour le compilateur, mais inutiles).

Version 1.13.0 (01/12/2026), « voie rapide Player One » (à l'essai). Tests de la 1.12.0 passés (1 à 9 : compilation,
panneau, petite fenêtre, quatre tuiles, fenêtre déjà ouverte, Échap et croix, position, démarrage, fermeture de NINA).
Question de Fred : compatibilité avec les caméras Player One. Elles marchaient déjà par la voie NINA (pilote Player One
natif de NINA, poses enchaînées) ; ajout d'une voie rapide sur le modèle de la voie SVBony, écrite sans caméra (Fred n'a
pas de Player One ; une autre personne testera). Nouveaux Core/Poa :
- PoaSdk.cs : déclarations reprises de PlayerOneCamera.h et du wrapper C# officiel (PlayerOneCameraDLL.cs) ; énumérations
  (erreurs 0–17, réglages 0–30 : pose en µs, gain, binning matériel, offset, limite de cadence, HQI, bande passante USB,
  binning en somme, binning monochrome…), POACameraProperties (nom 256, id 16, entiers, pixelSize double aligné sur 8,
  série 64, capteur 32, chemin 256, bins[8], formats[8], hardBin, pID, réservé 248), POAConfigValue (union de 8 octets :
  int, double, booléen), POAConfigAttributes (5 entiers puis trois unions alignées sur 8, nom 64, description 128,
  réservé 64). La DLL 64 bits s'appelle PlayerOneCamera.dll ou, dans les anciens SDK, PlayerOneCamera_x64.dll :
  NativeLibraries renvoie l'une vers l'autre (alias), pour toujours prendre celle que NINA a chargée.
- PoaCamera.cs : caméra ouverte par NINA = POAGetCameraState différent de « fermée » ; même nom que dans NINA (ou seule
  caméra Player One ouverte) ; réglages lus par POAGetConfigAttributes ; journal : modèle, capteur, USB, taille, bits,
  binnings, formats, version du SDK et de l'API, nom de la DLL.
- PoaVideoEngine.cs : POAStartExposure(id, faux) = vidéo continue, POAGetImageData(délai = 2 × pose + 500 ms) pour chaque
  image, POAGetDroppedImagesCount ; pose de NINA en cours arrêtée au départ ; état de NINA lu et noté au journal
  (binning, format, taille, position, pose, gain, bande passante, limite de cadence, binning en somme, binning
  monochrome), rétabli à la fin ; avant la vidéo : limite de cadence 0, binning en moyenne, binning gardé en Bayer ;
  zone : binning, format, origine (0 ; 0), taille, position (le binning change la zone) ; gain, pose (entier ou réel
  selon le SDK) et bande passante à chaud, et si le SDK répond « pose en cours » : arrêt, réglage, reprise.
Fenêtre Acquisition : recherche ZWO, puis SVBony, puis Player One ; raison donnée pour chaque SDK chargé quand aucune
voie rapide ne convient (NINA charge souvent plusieurs SDK) ; « SDK Player One en mode vidéo (à l'essai) » ; curseur USB
avec les bornes du SDK ; ni haute vitesse ni gamma de caméra (absents du SDK). La case « Voie rapide » existante sert
de repli (voie NINA). LISEZMOI, descriptions et AvantInstallation.txt citent Player One.

Version 1.12.0 (29/11/2026), « fenêtre de lancement ». Demande de Fred : dans le panneau de l'onglet Acquisition, ne
garder que la tuile « Ouvrir Pianeta » ; elle ouvre une petite fenêtre à quatre tuiles (Acquisition / Collimation,
Empilement, Dérotation, Traitement), et un clic sur l'une d'elles referme la petite fenêtre et ouvre la fenêtre
correspondante. Nouveau Ui/LauncherWindow.xaml(.cs) : une seule à la fois (ramenée au premier plan par un nouveau clic
sur la tuile du panneau), posée sous la tuile (le bouton est passé en paramètre de la commande), gardée dans la zone
de travail de l'écran où elle s'ouvre (passe au-dessus de la tuile si la place manque dessous), au centre de NINA si
la tuile n'est pas visible ; Échap la referme ; elle se ferme d'abord, puis ouvre la fenêtre choisie (qui passe
devant NINA). Boutons sans style à clé (style des boutons de NINA), icônes reprises du panneau, nouvelle icône pour
Acquisition / Collimation (étoile défocalisée). Panneau : commandes Empiler, Traiter et Dérotation retirées ;
« Lancer au démarrage » ouvre toujours la fenêtre Acquisition / Collimation directement. Titre de la fenêtre
principale : « Pianeta · Acquisition / Collimation », comme les trois autres. LISEZMOI et AvantInstallation.txt
suivent.

Version 1.11.5 (28/11/2026). Tests de la 1.11.4 passés (1 à 7 : compilation, « Traitement en cours », recadrage :
cadre, taille saisie, « Carré », glissé, image enregistrée recadrée, image suivante) ; 8 : dérotation et alignement
local, 28,9 s ; par rapport à l'alignement local seul de la 1.11.3, écart des zones 0,06 / 0,04 px (0,44 / 0,27 en
1.11.3) ; reste un décalage de rotation de 0,23 px au centre (la dérotation date l'image du milieu de la vidéo, le
recentrage seul de l'instant moyen des images gardées, environ 7 s plus loin) ; détail / global +3,5 % (+3,0 % en
1.11.3, +3,6 % pour l'alignement local seul).
Demande de Fred : l'alignement local n'est plus un essai, et il est coché par défaut (réglage gardé dans le profil
pour qui l'a déjà changé). Fred : « l'outil Pianeta est maintenant devenu très performant par rapport à ce qui existe
actuellement sur le marché ».
Installateur (J10d), même version : descriptions courte et longue, étiquettes et AssemblyDescription mises à jour
dans AssemblyInfo.cs (empilement, alignement local, dérotation, traitement, recadrage) ; Publier.ps1 lit désormais
ShortDescription, LongDescription et Tags dans AssemblyInfo.cs pour écrire manifest.json (plus de copie à tenir à
jour), avec un saut de paragraphe avant chaque section ; AvantInstallation.txt cite les boutons « Empiler »,
« Traiter » et « Dérotation » du panneau, et le manuel n'est copié que s'il est fourni.

Version 1.11.4 (28/11/2026). Tests de la 1.11.3 passés :
- Jupiter, alignement local seul : 123 zones, 2,8 px, 90 % ; empilement 27,9 s (×2,4 ; 32,0 s en 1.11.2, 41,0 s en
  1.11.0) ; empilement brut : détail / global +3,6 % (0,7–2 px), puissance ×1,22 / ×1,38 / ×1,22 (10–20, 7–10,
  5–7 px), au moins celui de la 1.11.0 ; géométrie / global : écart des zones 0,39 / 0,09 px, 0,84 au plus (0,71 /
  0,38 et 2,2 en 1.11.0) ;
- Jupiter, dérotation et alignement local : 29,9 s (13,8 s pour la dérotation seule) ; détail +3,0 % ; même instant que
  l'alignement local seul (aucune trace de rotation entre les deux : 0,02 px au centre), mais déformation fixe de
  0,44 px et décalage de 0,4 px en x : celle de la référence (50 meilleures images, souvent du même moment de bonne
  turbulence), le recentrage n'étant pas fait avec la dérotation ;
- Lune : 1 852 zones, 2,5 px, 95 % ; 9,1 s ; « résultat tout à fait satisfaisant après le traitement ».
Corrections et demandes de Fred :
- recentrage de l'alignement local aussi avec la dérotation (images de l'échantillon dérotées comme pour l'empilement) ;
- fenêtre Traitement, « Traitement en cours : déconvolution, ondelettes, bruit… » (ou « ondelettes, bruit », ou
  « finitions et niveaux ») sur l'image, avec une barre d'attente, quand un calcul dure plus de 0,3 s ; gardé tant que
  des calculs s'enchaînent ;
- fenêtre Traitement, rubrique « Recadrage » (`ProcessViewModel.Crop.cs`) : case « Recadrer l'image enregistrée »,
  largeur × hauteur saisies (Entrée), « Ajuster à l'objet » (pixels au-dessus de 15 % du niveau, bornes à 0,2 et
  99,8 % pour ignorer les satellites, marge de 12 % de chaque côté, 20 px au moins), « Centrer sur l'objet » (centre
  pondéré), « Carré » ; cadre en pointillé sur l'image, extérieur assombri, glissé à la souris (ailleurs, le glissé
  déplace toujours l'image zoomée) ; taille gardée dans le profil, cadre recentré sur l'objet à chaque image ; seule
  l'image enregistrée est recadrée (nom inchangé, taille rappelée sous « Enregistrer »).

Version 1.11.3 (28/11/2026). Tests de la 1.11.2 passés :
- compilation ; boutons du haut de la liste des vidéos lisibles et fonctionnels ;
- Jupiter, alignement local seul : 122 zones, 2,8 px, 90 % ; empilement 32,0 s (11,6 s sans, 41,0 s en 1.11.0) ;
  empilement brut comparé à celui de la 1.11.0 : géométrie plus proche de l'empilement global (écart des zones
  0,48 / 0,28 px au lieu de 0,71 / 0,38), mais gain un peu plus faible (puissance / global aux périodes 10–20, 7–10,
  5–7 px : ×1,20, ×1,32, ×1,14 au lieu de ×1,22, ×1,36, ×1,24 ; bruit au-delà de la coupure inchangé) : référence
  « meilleure image de chaque cinquantième » moins nette que les 50 meilleures ;
- Jupiter, dérotation et alignement local : 123 zones, 2,8 px, 90 % ; 34,0 s (13,8 s pour la dérotation seule) ; légende
  « déroté · alignement local », fichier « _derot_local » ; détails identiques à l'alignement local seul (vidéo de
  91 s) ; aucun défaut au bord ; géométrie à 0,3 px de l'empilement global ;
- Lune, alignement local : 1 852 zones, 2,5 px, 95 % ; 8,6 s (7,6 s en 1.11.0 : la zone utile couvre toute l'image) ;
  Fred trouve le traitement meilleur qu'avec la 1.11.0.
Corrections :
- référence : de nouveau les 50 meilleures images gardées ; planète sans dérotation : champ moyen de 100 images
  gardées réparties sur la vidéo (au plus le cinquième des images gardées), mesuré avant l'empilement, retiré du champ
  de chaque image : l'image empilée garde la géométrie moyenne des images gardées (milieu de la vidéo) avec la
  référence la plus nette ; environ 5 % de temps en plus sur Jupiter ; pas de recentrage avec la dérotation (elle
  ramène déjà chaque image au milieu) ni en mode surface ;
- décalage local appliqué pixel par pixel seulement dans la boîte où le champ n'est pas nul (nœuds touchés par une
  zone, plus une maille), réunie à celle de la dérotation ; ailleurs `AccumulateShiftedExcept` (simple décalage). La
  dérotation seule montrait le coût de la lecture pixel par pixel (+2,2 s pour la boîte du disque) ;
- texte d'aide : 2 à 3 fois plus long sur une planète, un peu plus sur la Lune.

Version 1.11.2 (28/11/2026). Tests de la 1.10.0 (aperçu fidèle) et de la 1.11.0 / 1.11.1 passés :
- 1.10.0 : « Ajusté, ×0,xx » et image plus nette ; zooms nets (peu pixelisé à ×3) ; avant / après immédiat ; curseur
  des images : netteté revenue presque tout de suite ; même comportement dans la fenêtre Dérotation ;
- 1.11.0, vidéo complète du 06/02 (7 353 images, 30 % gardées = 2 206) : 123 zones de 48 px, décalage local 2,8 px,
  90 % retenues ; empilement 11,6 s sans, 41,0 s avec (×3,5 ; analyse 146 à 154 s à part) ; images traitées par
  Fred : local / global +14 / +13 / +12 / +9 / +5 / +3 % (0,7–1,4 … 4–8 px), corrélation des détails 0,93 à 0,998,
  fond identique ; Fred juge le gain réel ;
- zones de 32, 48, 64 px (empilements bruts, même traitement refait en Python) : +11 / +10 / +9 / +7 / +4 %,
  +10 / +9 / +8 / +6 / +4 %, +8 / +8 / +6 / +5 / +3 % ; bruit au-delà de la coupure optique (périodes de 2 à 3 px)
  inchangé (0,94 à 1,0) pour les trois : 48 px gardé par défaut ;
- Lune (AVI 1 280 × 960, 300 images, 90 gardées) : 1 893 zones, décalage 2,5 px, 94 % retenues, 7,6 s ; traité :
  +15 / +13 / +10 / +8 / +5 / +3 %, corrélation 0,98 à 0,998 ;
- avec la dérotation : alignement local ignoré et signalé, comme prévu (empilement déroté 13,8 s).
Corrections et suites demandées :
- alignement local et dérotation ensemble : la référence et la mesure se font sur la luminance recalée et dérotée ; le
  décalage local s'ajoute à la position de lecture de la dérotation (`ImageMath.AccumulateField` reçoit la carte de la
  dérotation) ; la déformation de la dérotation entre p et p + d (moins d'un millième de pixel) est négligée ;
- référence : la meilleure image de chaque cinquantième de la vidéo (numéros d'image), complétée par les meilleures
  restantes ; avant, les 50 meilleures, qui peuvent être groupées dans le temps : la géométrie de l'image empilée
  était celle de leur instant moyen (jusqu'à ±45 s sur 91 s, 0,4° de méridien central). Python, vidéo découpée :
  instant moyen 215 et 229 au lieu de 210 et 227 (milieux 223 et 234), même gain (+10 / +6 / +3 / +2 %) ;
- mesure dans la même lecture que l'empilement (avant : une lecture de plus de chaque image), luminance recalée en
  bilinéaire et floutée seulement sur la zone utile (zones et marge de recherche) ;
- liste des vidéos : les quatre boutons d'icône du haut prennent le style des boutons de NINA (avant : style à clé
  sans BasedOn, donc bouton gris clair de Windows avec une icône claire, illisible).

Version 1.11.1 (28/11/2026). Tests de la 1.11.0 : 1 (compilation) et 2 (réglages) passés. Test 3 à refaire : les deux
images envoyées (« _derot_traite_1 » et « _2 ») venaient du même empilement déroté (détails identiques, corrélation 1,000,
luminosité +1 %) ; la dérotation était cochée, donc l'alignement local sauté.
Correction (signalée par Fred) : fenêtre Empilement, après un empilement, « Ouvrir une vidéo… » puis la même vidéo :
l'empilement restait affiché, analyse comprise, jusqu'à la fermeture de la fenêtre. La liste des vidéos ne rouvrait pas
la vidéo déjà ouverte (garde-fou de la 1.8.2, pour que l'ouverture de la liste, qui sélectionne la vidéo courante, ne
remette pas tout à zéro). Désormais un double-clic, Entrée ou « Ouvrir » sur cette vidéo la rouvre (image de la vidéo,
analyse et empilement remis à zéro, réglages gardés) ; un simple clic ne change toujours rien, et une vidéo ouverte par
un clic dans la liste n'est pas rouverte par le double-clic qui suit.

Version 1.11.0 (27/11/2026). Tests de la 1.10.0 pas encore faits (aperçu fidèle) ; ils restent à passer avec ceux-ci.
E2, alignement local (essai), à la demande de Fred après les mesures ci-dessous (version 1.10.0) :
- `LocalAlign` (nouveau) : référence = 50 meilleures images gardées (luminance, alignement global), floutée de 2,5 px ;
  zones de 48 px par défaut (32 à 128, réglage « Zones ») tous les demi-côtés, gardées si 75 % de la zone dépasse 30 %
  du niveau de l'objet (toute l'image en mode surface) et si elle est contrastée ; 2 500 zones au plus (pas élargi) ;
- décalage de chaque zone dans chaque image : corrélation normalisée en partant du décalage global arrondi, montée vers
  le meilleur des 8 voisins (± 6 px), parabole ; mesure écartée sous 0,5 ou au bord de la recherche ;
- champ lissé (gaussienne d'un demi-côté, coupée à 3 σ) sur une grille d'un quart de côté, ramené vers 0 là où les
  zones manquent (poids sous la moitié du maximum) ; `ImageMath.AccumulateField` : bicubique au décalage global plus
  local (interpolé en bilinéaire sur la grille), même règle de bord que `AccumulateShifted` ;
- ignoré avec la dérotation (note dans la barre d'état) ; nom du fichier et de l'image envoyée au Traitement avec
  « _local » ; bilan sous la case et dans la barre d'état (zones, décalage local moyen, part des mesures retenues) ;
- même algorithme refait en Python sur la vidéo découpée, deux moitiés indépendantes : zones de 48 px, 119 zones,
  décalage local 2,6 px en moyenne, 92 % des mesures retenues, détails +9 / +5 / +3 / +2 % (0,7–1,4 / 1–2 / 1,5–3 /
  2–4 px), bruit inchangé ; 32 px : +11 / +6 / +4 / +3 % mais bruit +4 à +8 % aux échelles moyennes ; 64 px :
  +6 / +4 / +2 / +2 %, 99 % retenues.

Version 1.10.0 (27/11/2026). Tests de la 1.9.0 passés (filtre de Wiener). Nouveau traitement de Fred avec Wiener
(PianetaEmpilement_traite.tif ; Richardson-Lucy 4 px, 10 itérations, 3σ ; Wiener flou 3,25 px, force 1,1 ; ondelettes
+160, +95, +100, +80, +30, 0 % ; bruit 3,75σ, 1σ, 0,5σ), recalé sur celui de Planet Engine (Wiener 5 px, force 1,12) :
- gain traité / brut aux échelles 0,7–1,4 / 1–2 / 1,5–3 / 2–4 / 3–6 / 4–8 / 6–12 px : Planet Engine ×5,1 ×3,4 ×2,6
  ×2,3 ×1,9 ×1,7 ×1,5 ; Pianeta 1.9.0 ×3,6 ×3,5 ×3,0 ×2,7 ×2,3 ×2,0 ×1,7 ; bruit du fond 0,00033 contre 0,00075 ;
  chrominance 4,0 % contre 4,4 % ; Planet Engine garde l'échelle de la coupure optique (contour plus net de la Tache
  rouge, grain) ;
- bord : plus d'anneau secondaire ; passe-haut au bord +4,2 / −4,2 % contre +3,9 / −3,7 % pour Planet Engine.
Bord de la planète (suite n° 2), essai abandonné : chaîne de Fred refaite en Python (corrélation 0,995 avec son image),
disque prolongé au-delà du bord (valeur du bord recopiée de proche en proche, raccord adouci) avant Richardson-Lucy,
Wiener et ondelettes, puis renforcement retiré dans la bande du bord. Le liseré disparaît, mais le bord devient un
halo flou (la chute naturelle du bord, 20 à 30 px sur Jupiter, n'est plus renforcée) avec un sillon sombre au raccord ;
un raccord franc fait pire (Wiener l'amplifie en ondulations de 8 à 10 px). Le bord de la 1.9.0 étant au niveau de
Planet Engine, rien n'est intégré.
Aperçu fidèle (suite n° 3), fenêtres Empilement, Traitement et Dérotation (`SharpPreview`) :
- WPF agrandissait en bilinéaire (détails près de la limite des pixels atténués de 20 à 40 %, selon la phase) et
  réduisait sans filtre (crénelage) ; le zoom était compté par rapport à l'image ajustée, pas en pixels ;
- grandissement réel m = pixels de l'écran par pixel de l'image (mise à l'échelle de Windows comprise) ; m < 3 : la
  partie visible est recalculée à la résolution de l'écran (Lanczos à 3 lobes, élargi de 1/m pour une réduction),
  posée par-dessus l'image pixel pour pixel ; m = 1 et m ≥ 3 : plus proche voisin ;
- dépassement de Lanczos sur un bord : 11 % pour un bord franc d'un pixel, moins de 0,5 % dès un flou de 0,7 px (les
  images planétaires n'ont pas de bord plus franc) ;
- recalcul tout de suite au zoom, au déplacement et au changement d'image ; images changées en rafale (curseur des
  images de la vidéo) : l'image de WPF suit, le calcul attend 120 ms de calme ;
- l'aide du zoom donne m (« Ajusté, ×0,87 », « ×1,6 », « ×3,1 (pixels) »).
E2 (alignement local), essais en Python sur la vidéo découpée par Fred (SER/Alignement, 2026-02-06-1957_7 passée par
PIPP : 400 images RVB 500 × 400, 5,2 s à 79 i/s, gain 387, 7,75 ms) :
- 115 points de 48 px tous les 24 px ; décalage de chaque point par corrélation (flou 2,5 px) sur l'empilement global ;
  champ lissé à 24 px, image recalée point par point (bicubique) ;
- mesure sur deux moitiés indépendantes (images paires / impaires, chacune avec sa propre référence) : signal = covariance
  des deux moitiés par échelle, bruit = écart des moitiés ;
- décalages locaux : signal +9 % de 0,7 à 1,4 px, +5 % de 1 à 2 px, +2 % de 1,5 à 4 px, rien au-delà ; bruit inchangé ;
  après le traitement de Fred : détails +2 à +4 %, à peine visibles ;
- sélection locale (meilleures 30 % zone par zone) : équivaut à l'empilement global de deux fois plus d'images (60 %),
  +1 à 2 % de signal à bruit égal ; les deux ensemble : idem ;
- pourquoi si peu : la déformation locale vaut environ 0,75 px par zone de 48 px, mais une image seule la mesure à
  2,5 px près en horizontal (les bandes ne fixent pas le décalage horizontal) et 1,25 px en vertical (simulation sur
  l'empilement, même bruit : 5,6 par pixel pour 126 sur le disque) ; deux images à 13 ms d'écart sont déjà
  indépendantes (corrélation 0,05 à 0,3), on ne peut donc pas moyenner dans le temps ;
- conforme à Planet Engine (+5 à 10 % sur les détails de 15 à 30 px de l'empilement brut) et à AutoStakkert
  (25/11/2026 : pas mieux que l'empilement global).

Version 1.9.0 (27/11/2026). Tests de la 1.8.2 passés (liste des vidéos). Comparaison de Fred avec Planet Engine 0.92.3
(même vidéo 2026-02-06-1957_7, 30 %), fichiers du dossier Comparatif :
- empilements bruts presque identiques (écart rms 0,4 %) ; Planet Engine (sélection locale) a 5 à 10 % de contraste de
  plus sur les détails de 15 à 30 px, rien de plus fin ;
- traités : sur les détails réels (3 à 12 px, au-dessus de la limite optique de 4,5 px à F/30), Pianeta renforce
  autant ou plus (×2,3 à ×4 contre ×1,7 à ×2,6) ; Planet Engine renforce l'échelle du pixel (×5,5, grain : bruit du fond
  ×6,2) et sature davantage les couleurs (+30 %) : d'où son aspect plus « piqué ». Avec la couche 1 px à +600 %, la
  couche 2 px à +285 % et la réduction du bruit de la couche 1 à 0,5σ, Fred obtient un rendu proche ;
- suites décidées avec Fred, dans l'ordre : filtre de Wiener, bord (anneaux de la déconvolution), aperçu plus fidèle,
  puis E2 (alignement local) sur une vidéo découpée.
Filtre de Wiener (rubrique Déconvolution, réorganisée : Optique commune, puis Richardson-Lucy, puis Wiener) :
- G = H / (H² + K) sur la luminance, une passe, après Richardson-Lucy s'il est actif ; H : transformée de la tache
  optique (Airy obstruée au F/D et aux pixels de la rubrique) élargie d'un flou gaussien « Flou » ; K = 10^−(1+force) ;
- essais sur l'empilement brut de Fred : un flou gaussien seul, à K constant, ne renforce que le pixel (flou 3,6 px)
  ou fait des « vers » (flou 8 à 10 px, K petit) ; un Wiener empirique (spectre mesuré, bruit pris au-delà de la
  coupure) échoue, le bruit n'étant pas blanc après dématriçage et recalage. Avec la tache optique, flou 3 à 5 px et
  K = 1e-3 (force 2) : détails de 1 à 3 px ×2 à ×4, sans texture ni anneau au bord ; K = 3e-4 : légère texture ;
  1e-4 : texture régulière près de la coupure optique. Départ : flou 4 px, force 2.

Version 1.8.2 (27/11/2026). Tests de la 1.8.1 passés : méridiens identiques à WinJUPOS le 06/02 et le 15/04/2026, sauf
le système I du 06/02 (151,4° contre 151,3° : 151,36° calculés ; l'origine du système I de l'UAI, 67,1°, n'est donnée
qu'au dixième, écart constant de 0,01° à 0,09° d'après les deux dates, laissé tel quel). Vidéos de Lune de Fred
(dossier AVI) : AVI RVB 24 bits 1280 × 960 non compressés, 15 i/s, 50 à 110 images : lisibles, mais trop courtes et
trop bruitées pour mesurer l'apport de E2 ; conseillé : SER brut 8 bits, 350 à 800 images, moins de 250 Mo.
Demande de Fred : « Ouvrir une vidéo… » de la fenêtre Empilement ouvre une liste au lieu de la boîte de dialogue :
- fenêtre « Choisir une vidéo » (`VideoBrowserWindow`), non modale, posée sur la colonne des réglages pour laisser
  l'aperçu visible ; dossier de la vidéo ouverte, sinon le dernier parcouru (gardé), la dernière vidéo, le dossier
  d'enregistrement ; chemin à saisir, dossier parent (aussi Retour arrière), relecture, choix d'un dossier, dossier des
  vidéos de Pianeta ;
- dossier parent, sous-dossiers (avec leur nombre de vidéos) puis vidéos SER et AVI rangées par nom ; pour chacune,
  lue en arrière-plan : format, taille, couleur et bits, nombre d'images, durée, date de début (UT) ou du fichier,
  poids ;
- un clic sur une vidéo l'affiche dans la fenêtre Empilement après 250 ms (le défilement au clavier n'ouvre pas chaque
  vidéo traversée) : première image, description, ligne de dérotation ; double-clic, Entrée ou « Ouvrir » la garde et
  ferme la liste ; Ctrl ou Maj pour en choisir plusieurs, puis « Ajouter à la série » ;
- refusé pendant un calcul ou une série de la fenêtre Empilement (message dans la liste).

Version 1.8.1 (26/11/2026). Tests de la 1.8.0 passés (série depuis l'acquisition, six vidéos du 06/02, annulation,
liste, dérotation de la série). Écart de 0,2° avec WinJUPOS sur les méridiens centraux (I 151,5°, II 108,6°, III 6,1°
contre 151,3°, 108,4°, 5,9° le 06/02/2026 à 20:01 UT) :
- l'écart ne venait presque pas des orbites : VSOP87 ne déplace ce méridien que de 0,02°. Il venait de la phase.
  WinJUPOS, comme l'Astronomical Almanac, donne le méridien central du disque éclairé : sur l'équateur, milieu entre le
  bord et le terminateur, soit une correction de −signe(δ)·asin(sin²(δ/2)), δ étant l'écart en longitude entre les
  points sous-terrestre et sous-solaire (−0,14° ce soir-là, phase 5,6° ; jusqu'à ±0,6° en quadrature pour Jupiter,
  plusieurs degrés pour Mars). Vérifié par un calcul direct sur l'équateur (arc visible et éclairé) : même valeur au
  millième de degré. Corrigés : I 151,36°, II 108,40°, III 5,91° pour 151,3°, 108,4°, 5,9° dans WinJUPOS ;
- la rubrique Planète affiche ces méridiens « comme WinJUPOS », avec le méridien géométrique et la correction ; la
  grille, les contours et la dérotation restent sur le centre géométrique (c'est lui qui est au centre de l'ellipse) ;
- positions de Jupiter et Saturne par VSOP87D tronqué (`Core/Processing/Vsop87.cs` : Jupiter 232 termes, Saturne 299),
  puis obliquité et précession de l'UAI 1976 vers l'équateur J2000. Séries recopiées depuis PyMeeus et vérifiées :
  Jupiter le JD 2232395 à 0,25″ de VSOP87D complet (exemple de la bibliothèque Rust vsop87), Saturne le JD 2305445 à
  0,36″ de ses éléments VSOP87 (même source), ce qui vérifie aussi la précession. La table 1 du JPL se trompait de
  2000 à 2050 jusqu'à 0,18° (Jupiter, vers 2047) et 0,22° (Saturne, vers 2000) sur le méridien central. La Terre et
  Mars gardent la table 1 (effet sur le méridien central de Jupiter : 0,001°).

Version 1.8.0 (26/11/2026, jalon E3 : série de vidéos). Tests de la 1.7.2 passés (récurrence, pause, filtre changé
pendant la pause, arrêts). Fenêtre Empilement, rubrique « Série de vidéos » :
- « Ajouter des vidéos… » (choix multiple) ou « Dernière série » (vidéos de la dernière récurrence de l'Acquisition,
  gardées dans le profil au fil de la série) ; liste rangée par nom, donc par heure ; ✕ retire une vidéo ;
- « Empiler la série » : pour chaque vidéo, ouverture, analyse, empilement et enregistrement avec les réglages de la
  fenêtre (couleur, lissage, part gardée, dérotation de la vidéo, format, normalisation, version retouchée), par le
  même code que pour une vidéo seule : l'affichage suit la série. État de chaque vidéo (▶ en cours, ✓ faite, ✗ en
  échec, – non faite) : images gardées, dérotation, durée, fichier écrit. Une vidéo en échec n'arrête pas les
  suivantes ; « Annuler » arrête la série. Les boutons restent bloqués pendant la série ;
- « Dérotation de la série… » : les images brutes enregistrées partent dans la fenêtre Dérotation (T4a), qui ajuste
  leurs contours comme pour un ajout à la main (`DerotationViewModel.AddFilesAsync`). FITS conseillé (heure exacte) ;
- onglet Acquisition : bouton « Empiler la dernière série », qui ouvre la fenêtre avec la série prête ;
- Lune : chaque panneau d'une mosaïque s'empile en mode surface (détecté vidéo par vidéo), sans dérotation.

Version 1.7.2 (26/11/2026). Tests de la 1.7.1 passés (satellites naturels, conseil de dérotation, en-tête FireCapture,
Lune sans effet). Demande de Fred avant E3 : rubrique Enregistrement de l'acquisition, ligne « Récurrence » (1 au
départ) pour enchaîner plusieurs vidéos :
- nombre de vidéos (1 à 999), gardé dans le profil NINA ; il faut une durée limitée (secondes ou images), sinon une
  seule vidéo (message sous la rubrique) ;
- chaque vidéo a son nom (heure de début, ou milieu pour WinJUPOS), son compte rendu .txt et sa ligne au journal ; la
  suivante démarre dès que la précédente est écrite (le tampon vidé : quelques dixièmes de seconde sans enregistrer) ;
- « ● REC 2/5 » dans la ligne d'enregistrement, « Enregistrement 2 / 5 : … » dans l'état ; à la fin « Série de 5 vidéos
  terminée » ;
- ■ arrête la vidéo en cours (gardée) et la série ; entre deux vidéos, il empêche la suivante. Arrêt de l'aperçu,
  caméra perdue, erreur d'écriture ou vidéo vide : la série s'arrête, avec la vidéo où elle en était ;
- pause entre deux vidéos (0 s au départ, jusqu'à 1 h), sur la même ligne : décompte « PAUSE avant la vidéo 3/5 : 12 s »
  dans la ligne d'enregistrement, ■ l'interrompt et arrête la série ; le filtre reste modifiable pendant la pause
  (changement de filtre à la main : la vidéo suivante prend le nouveau nom) ;
- pendant toute la série (entre deux vidéos aussi), Enregistrer, réglage automatique, choix du dossier, zone et
  format restent bloqués ; l'enregistrement de 10 s de la Collimation n'est pas concerné.

Version 1.7.1 (26/11/2026). Tests de la 1.7.0 passés sur la vidéo 2026-02-06-2001_4 (1 min 32 s, 7 286 images, 20 %) :
dérotation de −0,46° à +0,46° vers 20:01:24 UT (heure du nom FireCapture), contour 180,1 px, axe +0,1°, 9,1 s pour
1 457 images ; nom en « _derot », date relue dans Traitement ; AVI et Lune : note et empilement normal ; six vidéos
dérotées puis dérotation T4a : bon résultat. Mesures sur les deux FITS (avec et sans dérotation) : détails au centre
+0,1 %, écart de 0,07 % de la luminosité, mais réparti comme le prévoit le flou de rotation (corrélation 0,47 au centre,
0,26 vers le bord, rien hors du disque) : la dérotation est bien faite, simplement inutile ici. Le flou de rotation
(±1,4 px au centre) se perd dans celui de la turbulence (bord flouté de 8 px) et sous le pouvoir séparateur (0,57″,
4,5 px). Corrections :
- dérotation conseillée quand la rotation déplace le centre du disque de plus que le pouvoir séparateur du tube (Dawes,
  116″/D, Ø de la rubrique Planète) ; sinon « peu utile », avec la durée à partir de laquelle elle le devient (Jupiter,
  203 mm : 2 min 23 s, indépendant de l'échantillonnage) ;
- pixels estimés sur le petit côté de la boîte de la meilleure image, ramené à l'équateur (la boîte de 613 × 324 px
  englobait le satellite : 5 px annoncés au lieu de 2,8), puis sur le contour exact après un empilement déroté ;
- en-tête SER de FireCapture : il range ses réglages dans les champs texte (observateur « gamma=51 », instrument
  « ASI=ZWO ASI224MCtemp=16.5 », télescope « fps=80.00gain=387exp=7.75 »). Caméra « ZWO ASI224MC » et une ligne
  « Réglages FireCapture : gain 387 · pose 7,75 ms · 80 i/s demandées · gamma 51 · capteur 16,5 °C » ; le FITS
  empilé porte INSTRUME = ZWO ASI224MC et plus de faux TELESCOP. Champs coupés au premier octet nul (SER Player y
  laisse des octets quelconques) ;
- remarque de Fred sur les six vidéos dérotées et traitées : le satellite est trop contrasté. Avec sa déconvolution
  (turbulence 9 px, 45 itérations) et ses ondelettes (+500 %, +205 %, +30 %), le satellite de la vidéo 2001_4 passe de
  0,13 à 0,88 du haut du disque et de 12,8 à 5,5 px de largeur à mi-hauteur. Finitions, curseur « Satellites » (100 %
  au départ) : hors de la planète, l'image reprend sa version sans déconvolution ni renforcement
  (`ProcessEngine.ApplySoft` : couleurs, réduction du bruit des ondelettes, bruit coloré, saturation), en fondu de 3 %
  à 12 % du rayon au-delà de son bord. La planète est la plus grande tache au-dessus de 15 % (flou de 2 px), anneaux
  de Saturne compris : ni contour ni date nécessaires ; si elle touche le bord de l'image (Lune), rien n'est fait.
  Essai (portage Python) : satellite rendu à 0,13 et 12,9 px, comme l'empilement ; disque inchangé.

Version 1.7.0 (26/11/2026, jalon T4b : dérotation des vidéos). Tests de la 1.6.1 passés (niveaux automatiques plus
naturels, bord à 25 %). Une vidéo de plusieurs minutes peut être dérotée pendant l'empilement (fenêtre Empilement,
rubrique Empilement, case « Dérotation de la vidéo » et choix de la planète, devinée d'après le nom) :
- la fenêtre annonce la rotation pendant la vidéo et le déplacement au centre du disque (rayon pris sur la boîte de la
  meilleure image) : « conseillée » à partir de 2 px. Vitesses : Jupiter II 870,270°/j, Saturne III 810,794°/j, Mars
  350,892°/j ; à 180 px de rayon, Jupiter se déplace de 1,9 px par minute au centre ;
- heure de chaque image prise dans le SER ; milieu = milieu des images gardées (comme le DATE-OBS) ; sans horodatage
  (AVI), vidéo de surface (Lune) ou contour introuvable : empilement normal et une note dans l'état ;
- contour ajusté sur un empilement rapide des 40 meilleures images (bandes pour l'axe de Jupiter, modèle du bord sauf
  Saturne), dans le cadre de la référence ; axe ramené dans ]−90° ; 90°] ;
- `VideoDerotation` : chaque pixel du disque (boîte de 1,05 rayon + 4 px) devient un point de l'ellipsoïde
  (`PlanetView.InversePoint`) ; pour une image prise à ti, ce point tourne de δ = MC(milieu) − MC(ti) autour de l'axe
  des pôles et se reprojette (`PlanetView.ProjectPoint`) : c'est là qu'on lit l'image, avant son décalage
  d'alignement (`ImageMath.AccumulateMapped`, bicubique par pixel). Hors du disque, et en fondu sur μ < 0,1, simple
  décalage (`AccumulateShiftedExcept`). Pas de correction d'assombrissement : la rotation de quelques degrés ne le
  change pas ;
- essai (portage Python du C#) sur une vidéo synthétique de 4 min tirée de la dérotation des six vidéos du 06/02 :
  60 images de −120 à +120 s (±1,21°), décalages aléatoires de ±5 px, bruit ; contour retrouvé sur l'empilement rapide à
  0,4 px près (180,1 px, axe 0,0°). Une image à ±120 s, dérotée, retrouve la référence à 0,00008 près (rms sur le
  disque ; 0,0075 sans dérotation, 0,015 avec le signe inversé). Sur l'empilement : corrélation des détails fins
  (DoG 0,7–2,5 px) avec la référence 0,938 sans dérotation, 0,946 avec ; les détails de plus de 2 px changent peu,
  la référence (six empilements de turbulence moyenne) en ayant peu de plus fins.

Version 1.6.1 (26/11/2026). Tests de la 1.6.0 passés (bord mesuré sur l'image traitée : flou 3,6 px, k 1,17 ; contraste
local ; HDR à 32 px ; enregistrement). Remarque de Fred : avec « Niveaux automatiques », planète trop claire et moins
naturelle que sa version Photoshop. Mesuré sur le disque : moyenne 0,61 contre 0,52, bord (0,9 rayon) 0,47 contre 0,27,
0,7 % écrêtés contre 0 ; la version Photoshop garde les niveaux de l'image Pianeta d'avant les finitions. Deux causes :
le bord à 50 % aplatit le disque (il retire la moitié de l'assombrissement naturel), et le blanc automatique tout en
haut. Corrections : niveaux automatiques avec les 0,05 % les plus clairs à 94 % (plus rien d'écrêté), conseil de départ
« bord 25 % ». Essai : bord 25 % et marge de 6 % donnent moyenne 0,56, bord 0,37, rien d'écrêté.

Version 1.6.0 (26/11/2026, jalon T5 : finitions). Tests de la 1.5.1 passés (satellites nets, aide du zoom en bas).
Rubrique « Finitions » du Traitement, entre le traitement (ApplyCore) et les niveaux ; tout se fait sur la luminance et
l'écart est ajouté aux trois couleurs (un facteur par couleur amplifiait les franges colorées du bord) :
- bord du disque : facteur D′(ρ)/D(ρ), où D est le profil du bord mesuré sur l'image traitée (μ^k flouté par σ, au rayon
  du contour ; `LimbFit.EdgeShape`) et D′ le même avec un assombrissement réduit, μ^(k(1−s)) ; borné à 1–4, appliqué à la
  lumière au-dessus du fond. Sur la dérotation traitée de Fred : σ 1,65 px, k 1,35 (7,8 px et 1,18 sur l'empilement
  brut) : le bord était déjà net, c'est l'assombrissement qui le fondait dans le noir. Le contour est ajusté tout seul
  s'il manque ; pas pour Saturne. Profil partagé avec la dérotation (`LimbFit.ProfileTable`) ;
- compression HDR (comme HDRMultiscaleTransform) : luminance divisée par son résidu d'ondelettes au-delà de 2^n px, à la
  puissance s (bornes 0,5–3), sauf près du bord (le fond noir y entre et faisait un anneau clair) ;
- contraste local (comme LocalHistogramEqualization) : CLAHE par tuiles de 2 × rayon, 256 classes, limite de contraste,
  correspondances interpolées entre centres de tuiles, fond et bord protégés, mélange à la force choisie ;
- essai (portage Python du C#) sur la dérotation traitée par Fred, avec bord 50 %, contraste 40 % (64 px, 2,0) et HDR
  30 % (32 px) : contraste des détails de 1 à 6 px sur le disque 0,023 → 0,035 ; sa version Photoshop : 0,029.

Version 1.5.1 (26/11/2026). Tests de la 1.5.0 passés sur une vraie série : six vidéos complètes du 06/02/2026, de
19:57:47 à 20:12:19 UT, empilées à 20 % en FITS. Heures des FITS = milieu des images gardées ; FireCapture écrit l'heure
du milieu dans le nom, au dixième de minute (écarts de 0 à 6 s), sauf la vidéo 2012_8 coupée par Fred (fin noire) :
−28 s, normal. L'export de SER Player qui a donné mauvaise.ser avait bien changé les heures. Contours de 180,3 à 180,8 px,
axes de −0,2° à 0° (bandes) ; milieu 20:04:25 (MC II 110,6°), rotation de −4,0° à +4,8° ; cadre de 2005_6 ; recalages
inférieurs à 1 px, corrélations de 0,993 à 0,997 ; bruit fin ×0,68 (les empilements de 1 100 à 1 500 images sont déjà
très lisses au pixel près). Mêmes valeurs que le portage Python du C#. Remarques de Fred après traitement :
- le satellite laisse une traînée (il a bougé pendant 15 min) : option « Satellites nets », cochée par défaut. Au-delà de
  1,12 rayon (elliptique) du centre, seule l'image de référence compte, fondu depuis 1,03. Vérifié sur la série : le
  satellite redevient celui de la référence ;
- l'aide du zoom (« Molette : zoom… ») passe en bas à gauche dans les fenêtres Traitement et Dérotation : le nom de
  l'image, en haut à droite, la chevauchait ;
- le bord du disque paraît mou : mesuré sur la dérotation traitée, il n'est flou que de 1,9 px (7,8 px sur l'empilement
  brut) ; c'est l'assombrissement vers le bord qui le fond dans le noir, plus l'anneau sombre des ondelettes. À traiter
  au jalon T5 (finitions) : compensation de l'assombrissement par le profil mesuré, contraste local (comme
  LocalHistogramEqualization), compression HDR (comme HDRMultiscaleTransform).

Version 1.5.0 (26/11/2026, jalon T4a : dérotation d'images). Tests de la 1.4.1 passés (compilation, bord réel et axe
des bandes sur les deux empilements, F/30,4 sur les deux soirées, Ø du tube à la saisie, dates en désaccord). Ajouts :
- `Core/Processing/PlanetView.cs` : projection orthographique de l'ellipsoïde dans les deux sens. Le sens direct est
  celui de la grille de T3 (`PlanetGrid` s'en sert désormais) ; le sens inverse coupe la ligne de visée avec
  l'ellipsoïde (second degré), puis donne latitude planétographique, écart de longitude et cosinus d'émergence μ ;
- `Core/Processing/Derotation.cs` : pour chaque pixel du disque à l'heure choisie, latitude et longitude, puis position
  du même détail dans chaque image (son méridien central diffère), lue en bicubique (Catmull-Rom). Poids nul pour
  μ < 0,15, plein au-delà de 0,6 ; luminosités égalisées sur le disque (μ > 0,5) ; hors du disque, images
  superposées sur leurs contours, fondu jusqu'à μ = 0,35. Assombrissement du bord compensé par le profil mesuré par le
  modèle du bord (μ^k flouté) : avec μ^k seul, un anneau sombre restait près du bord. Recalage fin : chaque image
  dérotée seule est corrélée à la référence (détails de 1,5 à 6 px, μ > 0,6, ±4 px, sous-pixel par parabole),
  deux passes ;
- essais sur les vidéos de Fred du 24/02/2026, 20h45 (135 images, 20:45:02 à 20:45:14) et 21h21 (170 images),
  empilées à 50 % : 35,1 min d'écart, 21,8° de rotation en système II. Cartes en longitude des deux empilements, une
  fois la structure en bandes et l'assombrissement du bord retirés : leurs détails coïncident à 0,5° près, la rotation
  calculée est la bonne. Moyenne dérotée à 21:03:10 : bruit fin ×0,68 à 0,75 selon la mesure, recalage fin de
  (−2,5 à −3,5 ; +1,2) px pour l'image de 20h45 ; portage Python du C# conforme au prototype ;
- fenêtre « Pianeta · Dérotation » (`Ui/DerotationWindow`, `Ui/DerotationViewModel`) et quatrième tuile du panneau :
  liste des images (heure du FITS ou du nom, modifiable ; contour de T3 refait pour chacune), heure de la dérotation
  (milieu de la série par défaut), nord en bas et miroir (communs avec le Traitement), enregistrement avec un nom à la
  WinJUPOS (« 2026-02-24-2103_1-Jup_pianeta_derot2 », DATE-OBS en FITS), envoi au Traitement.

Version 1.4.1 (26/11/2026). Tests de la 1.4.0 passés (compilation, éphémérides, contour, date FITS, Grande Tache
rouge, options), avec une comparaison dans WinJUPOS 12.3.12 sur l'empilement de `mauvaise.ser` :
- méridiens centraux à 20:01:00 : WinJUPOS I 151,3°, II 108,4°, III 5,9° ; Pianeta 151,5°, 108,6°, 6,1°. Même écart
  de 0,2° sur les trois systèmes (orbites simplifiées du JPL), sans effet sur la dérotation. CLat de WinJUPOS +1,6° :
  latitude planétographique, soit De = +1,42° planétocentrique ;
- diamètre : contour automatique de WinJUPOS 358,3 px (0,1263″/px), Pianeta 1.4.0 336,8 px (0,134″/px, F/28,3).
  Le rayon à mi-hauteur tombe à l'intérieur du vrai bord : Jupiter s'assombrit vers le bord, la turbulence l'étale ;
- axe : contour +1,2°, bandes −0,8°, WinJUPOS 0,06°. L'aplatissement ne fait que 11 px : sur une image turbulente,
  l'inclinaison de l'ellipse est mal tenue ;
- date : `mauvaise.ser` (réécrit en RGB par SER Player, 100 images) porte 19:54:30 dans l'en-tête et dans les
  horodatages, alors que la vidéo d'origine s'appelait `2026-02-06-2001_4-L-Jup.ser` (6 min 54 s plus tard) ;
- le diamètre du tube n'était lu qu'en quittant la case, ce que ni Entrée ni un clic sur l'image ne font.
Corrections :
- `LimbFit.FitEdge` : profil moyen du bord (médiane par anneau elliptique de 0,5 px, de 0,7 à 1,4 fois le rayon à
  mi-hauteur) ajusté par fond + I0·μ^k flouté par une gaussienne σ (Levenberg-Marquardt borné, trois départs qui
  aboutissent au même minimum ; profil de vraisemblance du rayon net à ±1,5 px). Empilement de `mauvaise.ser` :
  180,8 px au lieu de 168,3 (σ 10 px, k 1,22) ; WinJUPOS : 179,2 px. Vidéo de 21h21 : 172,8 au lieu de 161,0. Les
  deux soirées donnent le même échantillonnage, 0,1252 et 0,1254″/px, soit une focale de 6 170 mm et F/30,4 avec la
  Barlow TeleVue ×3 de Fred. Sur une image renforcée (retouche), le flou du bord change : 177,9 px ; il vaut mieux
  ajuster le contour sur l'empilement brut. Pas de modèle pour Saturne (anneaux). Portage Python du C# identique ;
- Jupiter : axe pris sur les bandes (tenseur de structure) dès que leur cohérence atteint 0,3 (0,68 et 0,81 sur les
  deux empilements), centre et rayon réajustés à cet angle ; l'angle du seul contour reste affiché ;
- date du fichier et date du nom comparées : au-delà d'une minute d'écart, alerte et bouton pour prendre l'autre ;
- diamètre du tube lu à chaque frappe.

Version 1.4.0 (25/11/2026, jalon T3 : éphémérides, contour et grille, base de la dérotation T4). Ajouts :
- `Core/Processing/PlanetEphemeris.cs` : éléments képlériens du JPL (1800-2050), temps de lumière, ΔT de 69,2 s, pôle
  et méridiens de l'UAI (Jupiter I, II, III ; Saturne III ; Mars). Vérifié sur les exemples 42.a et 43.a de Meeus (De,
  Ds, P à 0,02° ; méridiens à 0,06° de sa méthode). Jupiter le 24/02/2026 à 21:21:11 UT : MC I 162,9°, II 342,2°,
  III 244,5° ; De +1,43° ; P 7,78° ; 43,35″ × 40,54″ ;
- `Core/Processing/LimbFit.cs` : bord trouvé le long de 360 rayons (dernier passage au-dessus de la moitié entre le
  ciel et le disque), puis ellipse d'aplatissement connu ; centre, rayon et angle ajustés (balayage de 0,25°, rejet
  des points aberrants, puis 0,05°). Sens des bandes par le tenseur de structure. Sur l'empilement de 21h21 (PNG) :
  301 points, écart 1,06 px, axe à −8,0°, bandes à −7,5°, attendu −7,8° (angle P, caméra dans l'axe nord-sud) ;
  rayon 161,0 px, soit 0,1346″/px, focale 5 745 mm, F/D 28,3 pour 203 mm. Portage Python du C# identique au
  prototype. Le rayon dépend du seuil (168 px à 30 %, 153 px à 70 %) : curseurs de retouche du rayon et de l'angle ;
- `Core/Processing/PlanetGrid.cs` : parallèles et méridiens tous les 15° (projection orthographique de l'ellipsoïde
  vu sous De), équateur et méridien central en jaune ; nord en bas et image inversée en option. Les longitudes plus
  grandes que le méridien central sont du côté de l'est céleste (à gauche, nord en haut) : la Grande Tache rouge de
  `mauvaise.ser` (06/02/2026, 19:54:30 UT, MC II 104,6°) est à environ 22° à droite du méridien central, soit
  L2 ≈ 82°, la longitude que donne JUPOS ;
- date et planète tirées du nom : FireCapture « 2026-02-24-2121_1 » (dixièmes de minute), WinJUPOS « 2026-02-24-2121.1 »,
  Pianeta « 2026-11-25_153339UT » ; la date d'un empilement de Pianeta (milieu de l'enregistrement) passe avant ;
- fenêtre Traitement : rubrique « Planète : éphémérides, contour, grille ». La grille n'est que dessinée à l'écran.

Version 1.3.1 (25/11/2026) : saturation de départ à 180 %. Tests de la 1.3.0 passés : compilation, déconvolution
en 0,8 s, réglages. Chaîne complète sur la vidéo de 21h21 (Pianeta, puis Traitement avec déconvolution, réglages de
Fred dans `pianeta3.tif`), comparée à AutoStakkert puis AstroSurface : détails de 2 à 4 px à ×1,84 contre ×1,64, pour
le même bruit fin (×0,17 contre ×0,16). Pour Fred, la version Pianeta est nettement meilleure. Couleurs : balance
automatique, puis saturation de 170 à 195 %. Le recalage automatique du bleu (+1,34 ; −0,44 px) retrouve la mesure
faite à la main le premier jour (+1,32 ; −0,45 px).

Version 1.3.0 (25/11/2026, jalon T2 : déconvolution). Avec les ondelettes seules, Pianeta 1.2.1 renforçait les détails
de 2 à 4 px de ×1,34, contre ×1,64 pour AstroSurface, pour un bruit fin comparable. Ajouts :
- `Core/Processing/Fft2D.cs` : FFT 2D radix 2 en flottants. Portage Python comparé à numpy : écart 1,7e-5 sur une
  valeur de 130, aller-retour à 1e-6 ;
- `Core/Processing/Deconvolution.cs` : tache de diffraction d'Airy avec obstruction (J1 de Numerical Recipes, écart
  4e-9 avec scipy ; suréchantillonnage ×5), élargie par une gaussienne de turbulence, et Richardson-Lucy. Le calcul
  porte sur la zone de l'objet (marge de 24 px, reflet de 48 px, FFT 512 × 512 pour Jupiter en 800 × 600). Portage
  Python identique au prototype ;
- chaîne : bruit retiré (seuils k, 2k/3, k/3, k/6), puis Richardson-Lucy sur la luminance, puis ondelettes. La
  première étape (couleurs recalées, balance, déconvolution) est gardée en cache : les curseurs d'ondelettes ne la
  refont pas ;
- essais sur les empilements de Fred (Airy F/30 ⊗ gaussienne 8 px, 30 à 50 itérations, puis ondelettes légères) :
  bord du disque plus net et détails de 2 à 4 px à ×1,6 ou ×1,7. Le TIFF d'AutoStakkert garde ses plaques de bruit
  (points d'alignement), que la déconvolution renforce aussi ;
- valeurs de départ : turbulence 6 px, 30 itérations, F/30, pixels de 3,75 µm, obstruction 34 %, bruit avant 3 σ ;
  ondelettes conseillées ensuite : +0, +50, +100, +80, +30, +0 %, seuils 1,5 ; 1 ; 0,5.

Version 1.2.1 (25/11/2026, après les tests de la 1.2.0, tous passés). Fred a comparé le même TIFF d'AutoStakkert
traité dans AstroSurface et dans Pianeta :
- les détails sont renforcés autant des deux côtés (×1,6 de 2 à 4 px, ×1,5 de 4 à 8 px) ;
- AstroSurface lisse davantage les plus petites tailles (×0,7 contre ×1,0 de 1 à 2 px) ;
- Pianeta montrait de petites taches et des couleurs pâles (neutre, saturation 2,4 fois plus faible).
Corrections :
- bruit mesuré couche par couche, sur l'objet, entre le bruit blanc et 4 fois celui-ci. Le bruit d'un empilement est
  2,4 à 2,6 fois plus fort en couche 2 que ne le prévoit la couche 1 ; les seuils étaient trop bas et laissaient passer
  les plaques de bruit ;
- saturation de départ à 130 %. « Valeurs de départ » remet aussi la luminance seule, le bruit coloré et la saturation ;
- « Comparer à une autre image… » : l'image est posée sur la traitée (centroïdes confondus, ce qui accepte la sortie
  d'AutoStakkert en 1032 × 784), en troisième vue et au clic droit maintenu.

Version 1.2.0 (25/11/2026, jalon T1 : traitement).

**Étape E2 mise en attente.** Avant de l'écrire, j'ai testé en Python des points d'alignement locaux (145 points de
48 px) et un choix des images zone par zone, sur `mauvaise.ser` (Jupiter le 06/02/2026, 100 images) et sur la vidéo
de 21h21. Le gain est nul. Le bruit d'une image est 3 fois le contraste des détails (4,2 contre 1,5), et le décalage
mesuré zone par zone se trompe de 2,4 px pour une déformation simulée de 1,2 px. Les bandes ne contraignent pas le
décalage horizontal. AutoStakkert, avec 406 points, ne fait pas mieux que l'empilement global : il a autant de détails,
mais deux fois plus de bruit fin. E2 reprendra sur une vidéo de la Lune, où le contraste est fort.

**Fenêtre Traitement** (`Ui/ProcessWindow`, `Ui/ProcessViewModel`), avec les calculs dans `Core/Processing` :
- lecture TIFF, PNG, JPEG et BMP par WPF (conversion en 16 bits), et FITS (BITPIX 8, 16, 32, −32 et −64, BZERO,
  ROWORDER) ;
- ondelettes à trous B3-spline à six couches. Pour chaque couche : seuillage doux à k écarts-types du bruit, puis
  gain (1 + g). Le bruit est mesuré sur la première couche, sur l'objet seulement, car le fond noir écrêté donnait un
  bruit cent fois trop faible ;
- ondelettes sur la luminance seule (par défaut), écart ajouté aux trois couleurs ;
- bruit coloré : écarts à la luminance floutés (1,5 px) ;
- saturation, balance automatique sur l'objet, rouge et bleu recalés sur le vert (corrélation, sous-pixel) ;
- niveaux (noir, blanc, gamma) séparés du calcul lourd, pour que les curseurs répondent tout de suite ; niveaux
  automatiques (0,5 % et 99,95 %) ;
- enregistrement TIFF, PNG, FITS 16 bits ou JPEG 8 bits ;
- valeurs de départ réglées sur les empilements de Fred à F/30 : gains +0, +150, +300, +200, +50, +0 % ; seuils
  3, 2, 1, 0,5, 0, 0 σ ; saturation 115 %.

Accès : bouton « Traiter l'empilement » de la fenêtre Empilement (empilement brut, blanc à 90 %) et tuile « Traiter »
du panneau. Les trois tuiles passent à la ligne si le panneau est étroit.

Version 1.1.2 (25/11/2026) : mode surface reconnu aussi quand l'objet couvre plus de 85 % de l'image en largeur et en
hauteur. Sur la vidéo de Copernic de Fred (AVI couleur 1280 × 960, 87 images), les mers grises restaient sous le seuil
face aux reflets des remparts, et l'analyse annonçait « planète de 1278 × 951 px ». L'alignement était juste quand même.
Tests de la 1.1.1 passés : boutons, temps de l'analyse et de l'empilement, Lune, paysage avec le dématriçage de Malvar.

Version 1.1.1 (25/11/2026, après les tests de la 1.1.0, tous passés) :
- décalage des images en bicubique (Catmull-Rom) au lieu du bilinéaire. Sur la vidéo de Jupiter de Fred, les détails
  de 0,5 à 1 px gagnent environ 20 %, sans perte aux échelles de 2 à 8 px ;
- dématriçage de Malvar, He et Cutler en mode surface. Sur une mire à bords francs, l'erreur passe de 34 à 23 (RMS).
  Sur un disque planétaire doux, le bilinéaire reste meilleur (erreur 1,17 contre 1,62 et bruit 0,76 contre 0,96) :
  on le garde pour les planètes ;
- le message final donne le temps de l'analyse et celui de l'empilement ;
- libellés et largeurs des boutons (« Dernière vidéo », « Analyser seulement », « Enregistrer »).
Comparaison avec AutoStakkert 4.0.13 (25 %, 454 points d'alignement) sur la même vidéo, à niveaux et renforcement
égaux : les détails des bandes sont comparables, et un peu plus contrastés chez Pianeta aux échelles de 2 à 8 px
(208 contre 191, puis 590 contre 515). L'image d'AutoStakkert est nettement plus bruitée, avec du bruit coloré et des
marques du quadrillage de ses points d'alignement.

Version 1.1.0 (25/11/2026, jalon E1 : empilement rapide). Fenêtre Empilement à part (`Ui/StackWindow`,
`Ui/StackViewModel`), ouverte par le bouton « Empiler » du panneau ou « Empiler la dernière vidéo » (rubrique
Enregistrement). Calculs dans `Core/Stacking` :
- lecture SER (mono, Bayer, RVB/BVR, 8 et 16 bits ; ordre des octets 16 bits deviné sur la régularité de l'image, le
  drapeau « LittleEndian » étant lu à l'envers selon les logiciels ; fichier tronqué accepté) et AVI non compressé
  (8 bits gris, 24/32 bits, segments AVIX ; matrice lue dans le compte rendu `.txt` de Pianeta) ;
- qualité : énergie du gradient sur l'objet (cœur érodé du disque), après un flou de 3 px par défaut. Sans flou, le
  bruit domine : sur la vidéo de Jupiter de Fred (24/02/2026, 170 images, gain 389), l'écart meilleure/moins bonne passe
  de 1,06 (sans flou) à 1,7 (flou 3 px) ;
- alignement global : centroïde puis corrélation normalisée sur la planète et sa marge (512 px au plus), en pyramide
  (÷ 8, ± 96 px, puis ± 2 px à chaque niveau), sommet de parabole pour le sous-pixel. Mode « surface » (objet qui
  déborde : Lune) : centre de l'image, sans centroïde. Référence : la meilleure image, puis la moyenne des 10 %
  meilleures recalées dessus. Images écartées si la corrélation est sous 0,6 ;
- empilement : dématriçage bilinéaire, décalage bilinéaire, moyenne ; mode « Monochrome (IR) » qui égalise les quatre
  cases de la matrice ;
- retouche de l'aperçu : équilibre des couleurs sur le disque, renforcement à quatre échelles (σ, 2σ, 4σ, 8σ ; gains
  1 ; 4 ; 2,5 ; 0,6) ;
- export 16 bits : TIFF et PNG par WPF, FITS écrit à la main (BZERO 32768, ROWORDER TOP-DOWN, plans R, V, B).
Prototype numpy validé avant le C# : sur la vidéo de Fred, décalages trouvés à 0,24 px près du centroïde (corrélation
médiane 0,998) ; version Bayer RGGB fabriquée à partir de la même vidéo : même empilement (rapport des moyennes 0,99) ;
surface synthétique décalée de ± 40 px : décalages retrouvés à 0,05 px près (0,12 au pire).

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
