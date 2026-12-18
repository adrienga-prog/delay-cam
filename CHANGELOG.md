# Journal des versions

Format : [Keep a Changelog](https://keepachangelog.com/fr/1.1.0/) ·
Versionnement : [SemVer 2.0](https://semver.org/lang/fr/) en pré-1.0.

La version courante vit **uniquement** dans `Directory.Build.props`
(`AppVersionMajor` / `AppVersionMinor` / `AppVersionPatch` / `AppVersionStage` / `AppVersionStageNumber`).
Le `versionCode` Android est dérivé automatiquement (`Majeure*10000 + Mineure*100 + Patch`).

| Segment | Quand |
|---|---|
| `0.MINOR.0` | nouvelle fonctionnalité ou changement de comportement |
| `0.x.PATCH` | correction de bug uniquement |
| `-alpha.N` | des fonctionnalités manquent ou n'ont jamais fonctionné |
| `-beta.N` | fonctionnalités présentes, stabilité insuffisante |
| `-rc.N` | candidat à la 1.0 |
| `1.0.0` | jeu de fonctionnalités complet et stable |

---

## [Non publié]

### À faire — jamais fonctionnel à ce jour
- **Capture haut débit 120/240 fps** : une session Camera2 « normale » la plafonne à
  30-60 fps. Il faut une `ConstrainedHighSpeedCaptureSession` (le sélecteur de FPS
  reste donc borné et l'effet ralenti dépend du rapport capture/lecture).
- **Miroir de l'aperçu frontal** : l'aperçu n'est pas miroité (cohérent avec le MP4
  enregistré). Option `mirror` disponible mais désactivée.
- **Écriture des logs** : `LogService` écrit le fichier en synchrone (pas de hitch
  visible à 0,5 Hz, mais à passer en file asynchrone).

### À valider sur appareil (réécriture non encore testée en conditions réelles)
- Sens de l'image (rotation capteur + rotation écran).
- Rendu couleur (matrice BT.601 « video range »).
- Fluidité de l'aperçu direct et des délais élevés.
- Lecture/orientation des MP4 enregistrés.

## [0.7.8-alpha.1] - 2026-12-18

### Modifié — l'application s'appelle **GalliDelay Cam**
- Nom affiché partout où l'utilisateur le voit : libellé du lanceur Android
  (`ApplicationTitle`), titre de la fenêtre/du Shell, titre de la page caméra, boîte
  « Infos version », titre du partage de journal, nom dans le journal de démarrage.
- Documentation (README) et configuration de débogage VS Code
  (`GalliDelay Cam — Windows (maquette)`) alignées.

### Conservé volontairement (identifiants techniques)
- `ApplicationId` = `com.companyname.delaycam` : le changer ferait de l'app une
  **nouvelle application** (désinstallation de l'ancienne, perte des réglages et de la
  rotation mémorisée).
- Fichiers de projet `Delay Cam.csproj` / `Delay Cam.slnx`, assembly et espaces de noms
  `Delay_Cam` : les renommer casserait les chemins de `launch.json`, `tasks.json` et
  l'historique git sans aucun bénéfice visible.
- Préfixe des vidéos `DelayCam_…` (convention de nommage des fichiers enregistrés).

## [0.7.7-alpha.1] - 2026-12-18

### Modifié — cadence non prise en charge : message **et** bascule réelle
- Quand la cadence choisie dépasse ce que la caméra tient, l'application :
  1. **affiche le message** (« 240 fps non pris en charge par cette caméra → cadence
     appliquée : 30 fps ») dans le bandeau rouge ;
  2. **bascule réellement la sélection** sur la cadence tenable : le sélecteur FPS et
     l'étiquette du bouton passent à 30 fps (plus de libellé ambigu « 240→30 »).
- Le moteur aligne son intention (`DesiredCaptureFps`) sur la cadence appliquée : sur une
  caméra qui ne sait pas faire de haute cadence, l'app enregistre en temps réel au lieu
  de produire un ralenti artificiel. Sur la dorsale, 240 fps reste accepté → vrai
  ralenti ×8.
- Vérifié sur appareil (frontale, 240 demandés) :
  `240 fps demandés : bascule automatique sur 30 fps` puis `FPS sélectionné: 30` et
  `Cadence : 240 fps souhaités, 30 fps captés`.

## [0.7.6-alpha.1] - 2026-12-18

### Modifié
- **Icône de l'application réduite** : le logo (`Resources/AppIcon/icon.png`) est mis à
  l'échelle **88 %** avec une marge transparente (l'original est conservé dans
  `_backup_icon_original.png`). Le fond bleu de l'icône adaptative reste inchangé.
- **Bouton de bascule caméra déplacé en haut à droite** de la zone d'aperçu (marge
  18 dp), au lieu du bas à droite.
- **Effet verre** sur ce bouton : fond blanc translucide (`#4DFFFFFF`), liseré clair
  1 px (`#80FFFFFF`), ombre portée douce (rayon 16, opacité 0,55) et picto assombri
  pour rester lisible sur fond clair.
  Remarque : il s'agit d'un verre *simulé* (transparence + liseré + ombre). Le flou de
  ce qui est derrière n'est pas réalisable sur une vue unique en MAUI/Android (le flou
  système ne s'applique qu'à une fenêtre entière) ; le rendu est très proche des
  pastilles « glass » d'iOS/Android moderne.

## [0.7.5-alpha.1] - 2026-12-18

### Corrigé / diagnostiqué — saccades dans les ralentis haute cadence
- **Encodeur haute cadence configuré pour sa cadence réelle** : `operating-rate` = cadence
  captée, `priority = 0` (temps réel) et débit porté à **40 Mbit/s** (20 Mbit/s pour
  240 fps était trop juste). Sans ces clés, le codec s'alloue pour un débit vidéo
  classique et laisse tomber des images.
- **Horodatage** : le PTS n'est plus fabriqué à pas fixe quand le codec fournit
  l'horodatage réel de la frame (temps capteur) — il est alors remis à l'échelle du
  ralenti, ce qui transforme une image perdue en micro-pause correcte au lieu d'un saut
  de mouvement. Repli automatique sur l'horodatage synthétique si le codec met 0
  (constaté sur `c2.qti.avc.encoder`).
- **Instrumentation** : journalisation du débit réellement encodé et des interruptions
  (nombre + plus long écart), plus les **capacités du codec** à la taille utilisée
  (`GetSupportedFrameRatesFor`, plage de débit).

### Mesuré (HONOR VKJ-NX9, 1280×720, 240 fps demandés)
- Débit réellement encodé : **≈196 images/s** (393 images / 2 s) → environ **18 % des
  images manquantes**, ce qui correspond aux saccades constatées.
- Le codec met à zéro l'horodatage des frames d'entrée Surface : la compensation
  temporelle exacte est donc impossible sur cet appareil (d'où le repli).
- Conclusion : la perte n'est pas un bug de tampon de l'application mais une limite du
  pipeline matériel à cette cadence/résolution. **120 fps** (×4) reste sous le plafond
  mesuré (196 fps) et doit être parfaitement fluide.

## [0.7.4-alpha.1] - 2026-12-18

### Modifié
- Espacement picto → libellé **réduit de 10 %** (marge haute des libellés : 10 dp → **8 dp**).
  Mesuré sur l'appareil : écart passé de **63 px à 56 px**.

## [0.7.3-alpha.1] - 2026-12-18

### Modifié
- **Espacement des libellés sous les boutons ronds** doublé : marge haute de 10 dp
  ajoutée sur les trois libellés (« Démarrer », « Enregistrer », « 30 fps »).
  Mesuré sur l'appareil : écart picto → texte passé de **29 px à 63 px**.

## [0.7.2-alpha.1] - 2026-12-18

### Corrigé — barres système à la couleur de l'application
- **Barre de navigation Android** (et barre d'état) en **bleu #455A64**, icônes blanches.
  Deux causes empêchaient la couleur du thème de s'appliquer :
  1. le thème défini dans `values/styles.xml` s'appelait `MainTheme` alors que MAUI
     applique **`Maui.MainTheme`** après l'écran de démarrage → les couleurs n'étaient
     jamais prises en compte (sauf sur Android 15+ via `values-v35`) ;
  2. Android 15/16 ajoute un **voile de contraste** (~40 % de noir) par-dessus la
     couleur demandée (`#999999` mesuré au lieu du bleu), voire un assombrissement en
     affichage edge-to-edge.
- Corrections : `Maui.MainTheme` défini dans `values/styles.xml` (`navigationBarColor`,
  `statusBarColor`, `windowLightNavigationBar=false`, `enforceNavigationBarContrast=false`),
  couleurs posées aussi à l'exécution (`Window.SetNavigationBarColor`), et appel par
  réflexion Java de `setNavigationBarContrastEnforced(false)` (absent du binding .NET).
- Vérifié par mesure de pixels sur l'appareil : barre de navigation **#495963** (le bleu
  de l'app tel que capturé) au lieu de `#999999`.

## [0.7.1-alpha.1] - 2026-12-18

### Modifié — états des deux boutons principaux
- Bouton **Démarrer** : en marche, le picto devient **PlaySTOP** (`play_stop.png`) et le
  libellé affiche « Arrêter » ; au repos, retour à `play.png` / « Démarrer ».
- Bouton **Enregistrer** : pendant l'enregistrement, le picto devient **RecSTOP**
  (`rec_stop.png`) et le libellé affiche « **Arrêter** » ; au repos, `rec.png` /
  « Enregistrer ».
- Les deux pictos fournis (`playSTOP.png`, `recSTOP.png`) ont été renommés
  `play_stop.png` / `rec_stop.png` (Resizetizer refuse les majuscules et les rendait
  invisibles à la build) et sont désormais référencés dans `CameraPage.xaml` ;
  `stop.png` n'est plus utilisé.

## [0.7.0-alpha.1] - 2026-12-18

**Capture haute cadence native (120/240 fps réels)** — plus aucun ralenti simulé.

### Ajouté
- **Aperçu en texture externe OpenGL** : la `SurfaceTexture` exigée par le HAL est
  consommée par le rendu (`samplerExternalOES` + `updateTexImage()` sur le thread GL).
  Sans ce consommateur, une SurfaceTexture cesse de recevoir des images.
- Session contrainte haute cadence réellement utilisée : cibles
  **SurfaceTexture + surface d'entrée MediaCodec** (la seule combinaison acceptée par
  le HAL de cet appareil ; un ImageReader, même PRIVATE, renvoie 0 requête).
- Le moteur fournit à la session la `SurfaceTexture` du renderer
  (`HighSpeedSurfaceProvider`), et retente la cadence **souhaitée** après une bascule
  de caméra (la frontale avait ramené la demande à 30 fps).

### Corrigé
- **Muxer de l'encodeur haute cadence** : il ne démarrait jamais, car
  `OutputFormatChanged` n'arrive qu'une fois — avant que l'utilisateur ne lance
  l'enregistrement. Démarrage explicite au moment de l'enregistrement
  (`StartMuxerIfPossible`, idempotent et verrouillé).

### Mesuré sur appareil (HONOR VKJ-NX9, caméra dorsale)
```
[Camera] Création d'une session CONTRAINTE haute cadence (1280x720)
[Camera] Surfaces de la session contrainte : 2 (aperçu + encodeur)
[Probe]  createHighSpeedRequestList → 1 requête(s) (surface encodeur : oui)
[Camera] Capture HAUTE CADENCE démarrée : 1280x720, AE [240-240], 1 requête(s) par rafale
[HS]     +392 images / 2 s  ≈ 196 fps réellement captés
[HS]     Muxer démarré : {frame-rate=240, width=1280, height=720}
[HS]     Ralenti enregistré : …_240fps_ralenti.mp4 (2630 images, ×8)
```
Fichier : **82,5 s de vidéo à 30 fps** pour ~14 s de capture réelle, soit un ralenti
**×6-8 fluide** avec ~200 images uniques par seconde (contre 15 avant).

### Connu
- **Aperçu en mode haute cadence** : rendu par texture externe, à confirmer sur
  appareil (un quad plein écran dédié vient d'être ajouté ; sans lui l'aperçu restait
  noir). La rotation/le cadrage « cover » de ce mode restent à affiner.
- Le mode haute cadence n'a pas de buffer de délai (le flux va directement à
  l'encodeur) : le curseur Délai ne s'applique qu'au mode normal.

## [0.6.2-alpha.1] - 2026-12-18

### Corrigé — le ralenti était perdu, et le fichier est maintenant fluide
- La cadence **souhaitée** (ex. 240) est conservée même quand la capture est ramenée à
  30 fps : c'est elle qui détermine le facteur de ralenti (`DesiredCaptureFps`).
  Auparavant l'UI renvoyait au moteur la valeur recadrée (30), ce qui écrasait
  l'intention → **les vidéos étaient enregistrées à vitesse réelle**.
- Le fichier n'est plus produit à 3-5 fps (saccadé) : il reste à **30 fps** et chaque
  image est écrite **N fois** dans le MP4 (répétition d'échantillons déjà compressés,
  aucun coût d'encodage). Mesuré sur appareil : 240 fps demandés → fichier 30 fps,
  images ×8, **20,5 s de vidéo pour ~5 s captées** (`mvhd` vérifié).
- Étiquette FPS : `240→30 fps` quand la demande est recadrée, et le bandeau rouge
  précise « ralenti ×8 conservé ».
- Nom du fichier : garde la cadence souhaitée (`…_240fps.mp4`) pour être reconnaissable.

### Connu (prochaine étape)
- Le ralenti effectif dépend du débit de traitement (~15 images/s traitées) : ×8 sur
  les images captées ≈ ×4 en temps réel. Un vrai ×8 **fluide** exige des images
  réellement captées à 240 fps (session haute cadence + surface d'entrée d'encodeur).

## [0.6.1-alpha.1] - 2026-12-18

### Modifié — cadences : on bascule au lieu de mentir
- **Bascule automatique** : si la cadence demandée dépasse ce que la caméra retenue
  sait réellement tenir, le moteur la **ramène à la cadence maximale tenable** (30 fps
  pour l'instant, la session haute cadence restant désactivée) et prévient l'UI
  (`CaptureFpsAdjusted`) : l'étiquette FPS et la sélection sont mises à jour en
  conséquence. Journal : `240 fps non tenables : bascule sur 30 fps`.
- La cadence demandée **ne pilote plus le choix de la caméra** : demander 240 fps
  faisait basculer sur la frontale (« Aucune caméra n'expose 240 fps → repli sur la
  caméra frontale »), ce qui surprenait. La caméra choisie (ou la dernière utilisée)
  est conservée, seule la cadence est ajustée.
- **Un seul message pour ce cas** : le bandeau rouge (« 240 fps non pris en compte →
  bascule sur 30 fps ») remplace le message blanc sur l'aperçu, qui n'est plus émis
  pour les limitations de cadence (il reste utilisé pour les autres statuts).
- Le bandeau se masque automatiquement après 6 s.

### Corrigé
- **Copie d'aperçu** (`DownscaleToI420`) : même traitement que la copie d'encodage —
  lecture d'un plan entier en un seul accès JNI puis échantillonnage managé, au lieu
  d'un accès par ligne (verrou de buffer graphique).
- Fichiers `fps - Copie.png`, `play - Copie.png`, `rec - Copie.png`, `stop - Copie.png`
  retirés de `Resources/Images` : leurs noms invalides (majuscules, espaces) faisaient
  échouer la build Windows (Resizetizer). Copies conservées dans
  `%TEMP%\DelayCam_quarantaine`.

### Connu (prochaine étape)
- Débit d'enregistrement réel ~14-25 images/s alors que la capture est à 30 fps : la
  copie pleine résolution (26-38 ms) et la copie d'aperçu saturent le thread de
  capture. Le vrai 240 fps — et un enregistrement à 30 fps sans perte — passent par la
  **session haute cadence + surface d'entrée d'encodeur** (le HAL l'accepte, mesuré),
  qui supprime toute copie CPU.

## [0.6.0-alpha.1] - 2026-12-18

**L'enregistrement fonctionne enfin**, l'aperçu ne se fige plus, et la cadence non
tenue est signalée.

### Corrigé — cause racine de « l'enregistrement ne marche pas »
- **La copie pleine résolution de l'image caméra coûtait ~700 ms par frame 720p**
  (`copie encodage 1280x720 : 775 ms` mesuré sur l'appareil). Elle s'exécutait sur le
  thread de capture : le HAL cessait de livrer des frames (capture mesurée à
  2-5 fps), l'aperçu se figeait dès le début de l'enregistrement et l'encodeur ne
  recevait qu'une frame toutes les 0,7 s (MP4 de 4 images, illisible).
  → `YuvFrameCopy.CopyToI420` lit désormais **chaque plan en un seul accès JNI**
  (au lieu d'un accès par ligne, chaque accès verrouillant le buffer graphique) et
  réarrange en mémoire managée : **26-38 ms par frame**.
  Résultat mesuré : capture **maintenue à 30 fps** pendant l'enregistrement,
  **77 frames encodées, 0 droppée**, MP4 de **1,39 Mo** valide (`ftyp` + `moov`).
- Encodeur : entrée écrite dans le **tampon brut I420** quand sa capacité correspond
  exactement à la frame (cas Qualcomm) ; `getInputImage()` n'est plus utilisé que si
  un padding de ligne l'exige (il perturbait le codec : 4-6 frames acceptées puis
  plus aucune sortie).
- Taille déclarée à `queueInputBuffer` = taille réelle du tampon (plus de
  `offset and size goes beyond the capacity`).
- **Plus d'attente active** dans la boucle d'encodage (`DequeueInputBuffer` avec
  10 ms de délai, frame abandonnée après 500 ms si le codec n'accepte rien) : le
  thread d'encodage ne prend plus 100 % d'un cœur.
- Le libellé transitoire « … en cours d'ouverture » est effacé dès que le flux
  démarre (y compris après une bascule de caméra).
- Diagnostic : codec retenu + formats couleur supportés, état de la boucle
  d'encodage chaque seconde (frames/drops/file/pool), coût de la copie d'encodage.

### Modifié
- **Orientation de la caméra dorsale** : la correction de 180° ajoutée
  précédemment retournait l'image (la formule Camera2 capteur ± écran donnait déjà
  le bon sens). Les deux caméras partent maintenant de **0°**, et le menu
  Diagnostic propose des valeurs **explicites 0/90/180/270°**, **persistées** entre
  deux lancements (le montage du capteur varie d'un modèle à l'autre).
- L'indication d'orientation du MP4 suit la correction d'aperçu (vidéo et aperçu
  orientés pareil).

### Ajouté
- **Avertissement de cadence non tenue** : le moteur relève la cadence maximale
  réellement exposée par le capteur actif (`MaxSupportedFps` : 240 fps en dorsale,
  30 fps en frontale sur le HONOR VKJ-NX9) et le journalise
  (`Cadence maximale de cette caméra : 30 fps (haute cadence 0 fps, plages AE 30 fps)`).
  Si l'utilisateur demande plus, un bandeau rouge apparaît sur l'aperçu
  (« 240 fps non pris en charge : cette caméra plafonne à 30 fps ») et le message
  est aussi remonté par le moteur. La valeur est recalculée à chaque bascule de
  caméra.

## [0.5.2-alpha.1] - 2026-12-18

Documentation du designer visuel, après une confusion prévisible.

### Corrigé
- README : la procédure « MAUI Designer » est désormais sans ambiguïté —
  l'extension est **Visual Studio uniquement** (aucun designer XAML n'existe dans
  VS Code : « Ouvrir avec… » n'y proposera jamais que *Text Editor*), il faut
  ouvrir le **`.xaml`** et non son code-behind **`.xaml.cs`** (le designer n'est
  enregistré que pour l'extension `.xaml`), et la **solution** (`Delay Cam.slnx`)
  doit être ouverte dans Visual Studio.
- Ajout de la marche à suivre en cas d'absence de l'entrée dans *Ouvrir avec…*
  (vérifier l'activation dans *Gérer les extensions*, redémarrer VS, essayer une
  solution `.sln` classique si le format `.slnx` pose problème).

## [0.5.1-alpha.1] - 2026-12-18

Outillage de l'interface.

### Ajouté
- Extension **MAUI Designer** (GMPrakhar, beta gratuite) installée dans
  **Visual Studio 2026 Community** : designer WYSIWYG du XAML (glisser-déposer,
  poignées de redimensionnement, panneau de propriétés) qui **réécrit le fichier
  XAML**. Ouverture par clic droit sur un `.xaml` → *Ouvrir avec… → MAUI Designer*.
- Tâche VS Code **`Lancer la maquette Windows`** : rouvre la fenêtre de maquette en
  un clic, sans débogueur.
- README : pourquoi une fenêtre de maquette « disparaît » (application Windows
  normale : fermeture, arrêt du debug, build qui réécrit l'exécutable — rien à voir
  avec un plantage) et mode d'emploi du designer.

## [0.5.0-alpha.1] - 2026-12-18

Travailler l'interface **sur PC**, sans téléphone branché.

### Ajouté
- **Cible Windows de maquette** (`net10.0-windows10.0.19041.0`) : le même XAML,
  dans une fenêtre aux proportions du téléphone (412 × 915). L'aperçu caméra y est
  remplacé par un substitut visuel (`DelayedCameraViewHandler`, bloc `#elif WINDOWS`),
  le pipeline Camera2/MediaCodec/GL restant Android-only.
  → Hot Reload XAML instantané sur PC, XAML Live Preview et
  Arbre visuel/propriétés en direct dans Visual Studio.
- Configuration de débogage VS Code **`Delay Cam — Windows (maquette)`** (débogueur
  `coreclr`) + tâche `dotnet: build windows (Debug)`.
- **README § maquette Windows** : lancement, apports, limites, et le point de
  vérité sur l'absence d'éditeur visuel pour MAUI (demande close « out of scope »
  par Microsoft ; alternatives : XAML Live Preview, arbre visuel, extension tierce
  MAUI Designer en beta).

### Corrigé
- **Défaut de conception corrigé** : hors Android, `DelayedCameraView` typait son
  handler en `object`, donc **aucun appel ne compilait** sur iOS/MacCatalyst/Windows
  (le projet ne pouvait pas être compilé pour une autre cible qu'Android). Un
  contrat commun `IDelayedCameraHandler` remplace ce cast ; Android l'implémente
  réellement, Windows/iOS/autres fournissent des implémentations neutres.
- Version Windows : `ApplicationDisplayVersion` reçoit la forme numérique nue
  (`0.5.0`), WinUI refusant un suffixe pré-version dans l'identité du paquet.

## [0.4.4-alpha.1] - 2026-12-18

Outillage : itérer sur l'interface **pendant que l'app tourne**, sans redéploiement.

### Ajouté
- **Hot Reload XAML et C#** opérationnel sur l'appareil, dans VS Code comme dans
  Visual Studio :
  - `MauiXamlInflator` devient conditionnel (`Delay Cam.csproj`) : `Runtime` en
    Debug (seul mode où le XAML peut être réinjecté à chaud — `XamlC` l'interdit),
    `SourceGen` conservé en Release.
  - `.vscode/settings.json` : `dotnet.debug.hotReloadXAML`,
    `csharp.experimental.debug.hotReload` (désactivé par défaut dans l'extension
    C#) et `csharp.debug.hotReloadOnSave` activés.
- **README § Hot Reload** : procédure pas à pas (VS Code, Visual Studio), ce qui ne
  passe pas à chaud, et les pièges propres à une app caméra (handler natif,
  points d'arrêt dans le thread de capture, anneau de délai non vidé).

### Corrigé
- Les 16 fichiers `.cs` sont désormais en **UTF-8 avec BOM**. Sans BOM, le Hot
  Reload XAML échoue sans le moindre message d'erreur.
- Le libellé transitoire « Caméra frontale/arrière en cours d'ouverture (N fps) »
  restait affiché **en permanence** par-dessus l'aperçu une fois le flux démarré.
  Il est maintenant effacé à la réception de `PreviewReady` (donc aussi après une
  bascule de caméra).

## [0.4.3-alpha.1] - 2026-12-18

Enregistrement enfin exploitable + percée sur la haute cadence.

### Corrigé (critique)
- **Format de couleur de l'encodeur** : `0x7F000789` était utilisé en croyant que
  c'était `COLOR_FormatYUV420Flexible`, alors que cette valeur est
  **`COLOR_FormatSurface`** (0x7F000789) — la vraie valeur flexible est
  **0x7F420888**. L'`Image` d'entrée de l'encodeur était donc inexploitable et les
  fichiers produits étaient illisibles. C'est la cause réelle du « MP4 illisible ».

### Percée (haute cadence)
Sessions contraintes testées sur l'appareil, résultats mesurés :

| Cibles de la session | Rafale (`createHighSpeedRequestList`) |
|---|---|
| `ImageReader` YUV_420_888 | ❌ 0 requête |
| `SurfaceTexture` seule | ❌ 0 requête |
| `SurfaceTexture` + **surface d'encodeur MediaCodec** | ✅ **1 requête** → « Capture HAUTE CADENCE démarrée : 1280×720, AE [240-240] » |
| `ImageReader` PRIVATE + surface d'encodeur | ❌ 0 requête |

⇒ Le HAL Honor n'accepte la rafale que si la cible inclut une **surface d'encodeur
MediaCodec** (`createInputSurface`) **et** une `SurfaceTexture`.

### Ajouté
- `HighSpeedSurfaceEncoder` : encodeur H.264 alimenté par la caméra via sa Surface,
  avec **ré-estampillage** des échantillons (1/playbackFps) pour produire un vrai
  ralenti (240 → 30 fps = ×8) et finalisation MP4 propre.
- Journalisation du résultat de `createHighSpeedRequestList` (nombre de requêtes).

### Limite restante (étape suivante)
Une `SurfaceTexture` non consommée cesse de recevoir des images : il faut
`updateTexImage()` **sur un contexte OpenGL** (texture externe `samplerExternalOES`).
La haute cadence est donc laissée **désactivée** (`EnableHighSpeedCapture = false`)
en attendant l'aperçu en texture externe, qui débloquera le vrai 120/240 fps —
et supprimera au passage la latence d'aperçu actuelle (~150 ms).

## [0.4.2-alpha.1] - 2026-12-18

Stabilisation : plus de tentative haute cadence, ralenti par timestamps uniquement.

### Corrigé
- **60 fps : aucune image**, **120/240 fps : aperçu sacadé**, **vidéo 240 illisible** —
  même cause : la session contrainte haute cadence, refusée par le HAL Honor,
  provoquait des redémarrages en boucle du pipeline, et l'enregistrement pouvait
  démarrer pendant un redémarrage (aucune frame écrite → MP4 sans piste lisible).
  La haute cadence est maintenant **désactivée** (`EnableHighSpeedCapture = false`) :
  capture en mode normal (30 fps, fluide), ralenti obtenu à l'encodage.
- Changement de cadence : **plus aucun redémarrage** du pipeline (seule la cadence
  de lecture du fichier change) → plus d'à-coups en passant 30 → 60 → 120 → 240.
- Enregistrement : si **aucune image** n'a été encodée, le fichier est supprimé et
  une erreur claire est remontée (fini les fichiers illisibles).
- Plancher de cadence de lecture abaissé à 5 fps : à partir de 30 fps captés,
  240 demandés donnent un ralenti ×6 lisible.

### Ajouté
- **Réglage de l'orientation de l'aperçu** : appui sur la ligne de statut →
  *Diagnostic* → **« Rotation de l'aperçu (+90°) »**. Chaque appui tourne de 90° et
  journalise la valeur (`Correction d'orientation (arrière) = N°`), à me communiquer
  pour la figer par défaut. La dorsale démarre à 180°, la frontale à 0°.

### Note
- Le vrai 240 fps reste inaccessible sur cet appareil (HAL) : la capture plafonne à
  30 fps et le ralenti est un ralenti « par timestamps » (mouvement non plus fluide,
  mais rendu ralenti).

## [0.4.1-alpha.1] - 2026-12-18

Sélection manuelle de la caméra + orientation dorsale + ralenti garanti.

### Ajouté
- **Bouton de bascule caméra** (bas-droite de la zone de capture, pastille blanche
  semi-transparente `#66FFFFFF`, glyphe deux flèches). Chaque appui passe à la
  caméra suivante exposée par le système ; le pipeline est recréé et le rendu se
  réoriente automatiquement. Le choix manuel reste prioritaire sur la sélection
  automatique (sauf s'il ne sait pas produire la cadence demandée).
- `CameraChanged` (moteur → handler) pour répercuter orientation/face au rendu.

### Corrigé
- **Caméra dorsale affichée à l'envers** : ajout d'une correction de 180° appliquée
  au rendu quand la caméra n'est pas frontale (`PreviewRotationOffset`), journalisée.
- **Ralenti garanti même sans haute cadence** : la cadence de lecture du fichier est
  calculée à partir de la cadence **mesurée** et du facteur demandé, avec un plancher
  de 10 fps. Exemple mesuré 30 fps + demande ×8 → fichier lu à 10 fps (ralenti ×3)
  au lieu d'une vidéo à vitesse normale.
- `_measuredFps` remis à zéro à chaque arrêt (plus de valeur périmée au démarrage
  d'un enregistrement).

## [0.4.0-alpha.1] - 2026-12-18

Haute cadence 120/240 fps : capacités matérielles réelles, sélection de caméra,
session contrainte — et blocage constructeur documenté.

### Constat matériel mesuré (HONOR VKJ-NX9, Android 17 / API 37)
| Caméra | Face | Niveau | Haute cadence |
|---|---|---|---|
| 0 | arrière | FULL | 1280×720 et 1920×1080 : [30-120] [60-120] [120-120] [30-240] [60-240] [240-240] |
| 1 | **frontale** (utilisée jusqu'ici) | FULL | **aucune** |
| 2 | arrière | FULL | aucune |
| 3 | arrière | FULL | haute cadence disponible |

Conclusion : **120/240 fps est physiquement possible sur les caméras arrière**, pas
sur la frontale. Le chemin Camera2 standard reste néanmoins refusé par le HAL de ce
modèle (voir « Bloquant »).

### Ajouté
- Détection + journalisation des configurations haute cadence par caméra
  (`getHighSpeedVideoSizes` / `getHighSpeedVideoFpsRangesFor`).
- **Sélection de caméra selon la cadence** : frontale en priorité à ≤ 30 fps, sinon
  caméra capable de la cadence demandée (donc arrière sur ce téléphone).
- Session contrainte (`createConstrainedHighSpeedCaptureSession`) + rafale
  (`createHighSpeedRequestList` / `setRepeatingBurst`), template RECORD,
  stabilisation vidéo désactivée.
- Interrogation des capacités de l'encodeur H.264 (`MediaCodecList` +
  `VideoCapabilities.GetSupportedFrameRatesFor`) pour choisir une taille d'encodage
  tenant la cadence (repli 1×, 2×, puis 640×360).
- Chemin de copie YUV en bloc (ligne par ligne) — indispensable à 240 fps.
- Repli de la plage AE sur la plage maximale quand la cadence demandée n'existe pas
  (auparavant la clé restait vide → le matériel tombait à ~15 fps).

### Bloquant constaté (limitation constructeur)
- Session contrainte + `ImageReader` YUV_420_888 → **0 frame** (format non accepté).
- Session contrainte + `SurfaceTexture` → session acceptée, puis :
  ```
  CameraConstrainedHighSpeedCaptureSessionImpl: supportBatchmodeScene is invalid.
  CameraConstrainedHighSpeedCaptureSessionImpl: Request list size is: 0 … FpsRange is: [240, 240]
  IllegalArgumentException: High speed request list must not be empty
  ```
  Le HAL HONOR refuse la construction de la rafale : 120/240 fps **non exploitables**
  via Camera2 sur cet appareil.
- Repli automatique en mode normal (une seule fois, pas de boucle de redémarrage)
  avec message explicite dans l'UI et le journal.

### Pistes non implémentées
- Surface `MediaCodec.createInputSurface()` dans la session contrainte (certains HAL
  n'acceptent que les surfaces d'encodage, jamais les SurfaceTexture).
- Chemin constructeur « superbuffer » / profil caméscope haute vitesse
  (`CamcorderProfile`), qui est celui utilisé par l'application photo native.
- Vérifier 60 fps en mode normal sur la caméra arrière (plages AE à contrôler).

## [0.3.3-alpha.1] - 2026-12-18

Caméra qui ne repartait pas après un passage en arrière-plan.

### Corrigé
- **Aperçu noir au retour d'arrière-plan** : Android révoque l'accès caméra des
  applications non visibles. Le moteur recevait `OnDisconnected`, fermait le device
  et ne rouvrait jamais : il fallait tuer l'app pour retrouver la caméra.
  Désormais la caméra est **libérée explicitement sur `OnStop`** et **rouverte sur
  `OnResume`** (cycle de vie Android relié via `ConfigureLifecycleEvents`).
- `OnDisconnected` / `OnError` / exception de démarrage déclenchent une
  **récupération automatique** : jusqu'à 5 tentatives avec backoff
  (400/1200/2500/4000 ms), compteur remis à zéro dès qu'une frame arrive.

### Ajouté
- Séparation **intention / état** : `Start()`/`Stop()` pilotent `_shouldBeRunning`,
  `StopCore(reason)` ferme le matériel sans perdre l'intention de l'utilisateur.
- **Watchdog** dans le heartbeat : aucune frame pendant > 3 s alors que la caméra
  est censée tourner → `ERROR` dans le journal + récupération (couvre les appareils
  qui n'émettent pas de callback de déconnexion).
- Aucune tentative de réouverture tant que l'application est en arrière-plan
  (`_appInBackground`) : la réouverture est différée au retour, pas de boucle d'échecs.
- Journalisation du **cycle de vie** (`[Lifecycle]`) : OnStart / OnResume / OnPause /
  OnStop / OnDestroy, suspension et reprise du moteur, avec l'état interne
  (intention, running, device).

### État de la vérification
- Compilation : 0 erreur, 0 avertissement ✅
- **Test arrière-plan → retour non terminé** : le téléphone s'est déconnecté du port
  USB pendant la manipulation (`adb: protocol fault … connection reset`). À rejouer :
  lancer l'app (F5), attendre l'aperçu, touche Accueil, attendre ≥ 30 s (écran
  verrouillé de préférence), revenir dans l'app, puis vérifier dans le journal la
  séquence `[Lifecycle] OnStop` → `Fermeture de la caméra (mise en arrière-plan)` →
  `[Lifecycle] OnResume` → `Retour au premier plan : réouverture` →
  `Première frame exploitable`.

## [0.3.2-alpha.1] - 2026-12-18

Correctif de l'écran noir + outillage de débogage VS Code.

### Corrigé
- **Écran noir au démarrage (cause identifiée par les journaux)** : `OnAppearing`
  appelait `DelayedCameraView.Start()` **avant** que MAUI n'attache le handler
  (`+850 ms` contre `+1190 ms`). `Handler` était donc `null`, l'appel ne faisait rien
  et la caméra n'était jamais ouverte (aucune ligne `[Camera]`, GL tournait sur un
  buffer vide). La demande de démarrage est désormais mémorisée
  (`StartRequested`) et rejouée depuis `ConnectHandler`.
- `YuvFrameCopy.Describe` est capturé **avant** la lecture des plans (sinon le
  `remaining` journalisé reflétait la position laissée par la copie précédente).

### Ajouté
- Débogage **F5 dans VS Code** : `.vscode/launch.json` (débogueur `maui`),
  `.vscode/tasks.json` (build Android Debug/Release + adb) et
  `.vscode/settings.json` (chemins réels du SDK Android et du JDK 21).
- Message d'erreur explicite si `Start()` est appelé sans handler, et si le moteur
  caméra est indisponible au moment du démarrage.

### Vérifié sur appareil (HONOR VKJ-NX9, Android 17 / API 37)
- `1280x720` supporté en YUV_420_888, plages AE `[10-10] [15-15] [24-24] [10-30] [30-30]`,
  plage `[30-30]` retenue.
- Capture réelle 29-30 fps, `copieKO=0`, buffer se remplit (126/455 en 10 s),
  GL : 120 draws / 30 uploads par 2 s, `sansFrame=0`, première frame affichée à +643 ms.

## [0.3.1-alpha.1] - 2026-12-18

Environnement de diagnostic complet + durcissement du réglage de cadence.

### Ajouté
- **`AppLog`** : journalisation asynchrone (file + thread dédié, flush 200 ms) avec
  horodatage, temps écoulé, gravité, catégorie et **nom du thread**. Sortie triple :
  fichier de session, `logcat` (tag `DelayCam`) et `Debug`.
- **Capture de crash** : `AppDomain`, `TaskScheduler` et
  `AndroidEnvironment.UnhandledExceptionRaiser` → la trace est écrite et vidée sur
  disque avant la mort du processus.
- **Contexte d'exécution** journalisé au démarrage (version, appareil, API, écran, runtime).
- **Heartbeat** toutes les 2 s : compteurs et jauges du pipeline
  (`capture / stockées / copieKO / ring / GL draws / uploads / sansFrame / delta / encodage`),
  plus le temps d'apparition de la 1re frame et du 1er draw. Une seule ligne permet de
  savoir si le problème est en capture, dans le buffer, en OpenGL ou à l'encodage.
- **Instrumentation détaillée** : capacités caméra (tailles YUV supportées, plages AE
  disponibles, orientation capteur), création de session, démarrage de la capture
  continue, contexte OpenGL (vendor/renderer/version), programme GL et **localisations
  d'attributs/uniformes**, taille de surface, transformations, première frame affichée,
  écarts de délai, encodage (format de sortie, EOS, frames droppées).
- **Diagnostic embarqué** : appui sur la ligne de statut → afficher / copier les logs,
  partager le fichier de log, voir la version. Permet de récupérer un rapport sans câble.
- `PipelineStats` (compteurs thread-safe partagés entre capture et rendu).
- `YuvFrameCopy.Describe(image)` : dimensions + `rowStride`/`pixelStride` par plan,
  utilisé pour diagnostiquer une image inexploitable.

### Modifié
- **Plage de FPS AE** : elle est désormais choisie parmi les plages réellement
  exposées par le capteur. Si aucune ne contient la cadence demandée, le réglage est
  **ignoré** (au lieu de forcer une plage inexistante, ce qui pouvait figer le flux).
- La ligne de statut de l'UI n'est plus rafraîchie toutes les 2 s par les statistiques
  (elles vont dans le journal).
- `LogService` devient une façade sur `AppLog` (même API pour les appelants).

### Corrigé
- Les erreurs OpenGL et l'absence de frames sont maintenant remontées à l'utilisateur
  (ligne de statut + journal) au lieu d'un écran noir silencieux.

## [0.3.0-alpha.1] - 2026-12-18

Réécriture profonde du pipeline image. L'interface graphique et la structure MAUI
sont conservées.

### Modifié
- **Capture** : `CameraEngine` (Camera2 + `ImageReader` YUV_420_888 1280×720) sur un
  `HandlerThread` dédié. Les frames ne transitent plus par le thread UI.
- **Buffer de délai** : `DelayFrameRing`, buffer circulaire à capacité fixe, frames
  I420 640×360 préallouées (≈ 150 Mo, ~15 s de délai à 30 fps). Sélection de la frame
  par recherche binaire sur horodatages monotones, aucune allocation par frame.
- **Rendu** : `GlDelayPreviewView` + `PreviewRenderer` (OpenGL ES 2.0, 3 textures
  LUMINANCE, shader YUV→RGB, rotation et cadrage « cover » côté vertices). Suppression
  du chemin `YuvImage` → JPEG → `BitmapFactory` → `Canvas.LockCanvas`.
- **Enregistrement** : `VideoEncoder` (MediaCodec `COLOR_FormatYUV420Flexible` +
  `GetInputImage`), pool de buffers borné + back-pressure, EOS propre, hint
  d'orientation issu du capteur.
- **UI** : `CameraPage` ne gère plus l'image ; le slider de délai est borné à la
  capacité réelle du buffer ; « Arrêter » revient à l'aperçu direct sans fermer la
  caméra.
- **Versionnement** : version unique dans `Directory.Build.props`, `versionCode`
  dérivé, ce journal.

### Corrigé
- Lag de l'aperçu (35-60 ms de CPU par image affichée → quelques ms de GPU).
- Consommation mémoire non bornée du buffer (396 Mo à 5 s, ~8 Go à 240 fps).
- Couleurs faussées à l'enregistrement (NV21 fourni à un encodeur NV12).
- Image inclinée sur les appareils à `RowStride` ≠ largeur.
- Rotation 270° codée en dur (aperçu et MP4).
- FPS de capture forcé à `[fps,fps]` sans vérification du matériel.
- Double souscription à `StatusChanged` (XAML + code).

### Supprimé
- `Platforms/Android/DelayedCameraSurfaceView.cs` (ancien buffer + rendu canvas).
- `Platforms/Android/VideoRecordingService.cs` (ancien encodeur).
- `Delay_Cam/Platforms/Android/Graphics.cs` (stub inutilisé).

### Connu
- L'aperçu 640×360 est volontairement plus doux qu'un flux 720p : compromis mémoire
  pour tenir ~15 s de délai.

## [0.1.0] - 2026-12-17

### Ajouté
- Version initiale du dépôt : pipeline `ImageReader` NV21 → buffer `ConcurrentQueue`
  → JPEG → `Bitmap` → `SurfaceView` (canvas logiciel), encodage MediaCodec,
  page MAUI complète (délai, FPS, overlays, logs).
