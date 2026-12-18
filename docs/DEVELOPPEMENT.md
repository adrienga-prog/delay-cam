# Développement — GalliDelay Cam

Notes techniques détaillées. Le [`README`](../README.md) est volontairement court et
renvoie ici.

## Architecture du pipeline

- **Capture** : `Camera2` alimente un `ImageReader` YUV_420_888 (1280×720) sur un
  `HandlerThread` dédié. Aucune frame ne transite par le thread UI.
- **Aperçu différé** : chaque frame est réduite en I420 640×360 (respect des
  `RowStride`/`PixelStride`) et stockée dans un **buffer circulaire préalloué**
  (`DelayFrameRing`). Le rendu (`PreviewRenderer`) lit la frame la plus proche de
  « maintenant − délai » par recherche binaire et l'affiche via **OpenGL ES 2.0**
  (3 textures LUMINANCE + shader YUV→RGB, rotation et cadrage « cover » gérés au
  niveau des vertices). Aucun JPEG, aucune allocation par frame.
- **Enregistrement** : `VideoEncoder` encode les frames 1280×720 en H.264 via
  `MediaCodec` (`COLOR_FormatYUV420Flexible` + `GetInputImage`, donc strides
  respectés) puis muxe en `DCIM/Camera/DelayCam_dd-MM-yy_HH-mm_{fps}fps.mp4`.
  Les timestamps sont espacés selon le FPS de lecture → effet ralenti.
- **UI** : Shell MAUI (`CameraPage`), titre centré via un `ShellRenderer` custom,
  sélecteur de FPS, overlays et `LogService` (fichier `Documents/DelayCam_Logs/`).

## Structure

| Chemin | Rôle |
|---|---|
| `Services/DelayCamSettings.cs` | Résolutions, cadences et budget mémoire du buffer |
| `Platforms/Android/Camera/CameraEngine.cs` | Camera2, ImageReader, alimentation buffer + encodeur |
| `Platforms/Android/Camera/DelayFrameRing.cs` | Buffer circulaire de frames I420 (mémoire bornée) |
| `Platforms/Android/Camera/YuvFrameCopy.cs` | Conversions YUV/JPEG-free (stride-aware) |
| `Platforms/Android/Camera/GlDelayPreviewView.cs` | `GLSurfaceView` d'aperçu |
| `Platforms/Android/Camera/PreviewRenderer.cs` | Shader YUV→RGB, rotation, cadrage |
| `Platforms/Android/Camera/VideoEncoder.cs` | Encodage H.264 / MP4 + galerie |
| `Platforms/Android/Camera/HighSpeedSurfaceEncoder.cs` | Chemin d'encodage par surface (haute cadence) |
| `Controls/DelayedCameraView.cs` | Contrôle MAUI + handler (pont vers le pipeline) |
| `Views/CameraPage.xaml(.cs)` | Page principale : délai, mode direct/différé, enregistrement |
| `Platforms/Android/CenteredTitle*` | Renderer Shell (titre centré) |
| `Services/LogService.cs` | Journalisation mémoire + fichier |
| `Directory.Build.props` | Version (source de vérité) + `obj` hors OneDrive |
| `scripts/Build-AndroidBundle.ps1` | Bundle AAB signé (voir `docs/PUBLICATION_GOOGLE_PLAY.md`) |

## Mémoire et performances

L'ancienne implémentation stockait des frames 720p **non bornées** (délai + 5 s) et
convertissait chaque image affichée en JPEG puis en `Bitmap` sur un canvas logiciel :
plusieurs centaines de Mo et 35-60 ms de CPU par frame, d'où le lag.

Désormais :

| Élément | Valeur |
|---|---|
| Frame d'aperçu | 640×360 I420 = 345 600 o |
| Buffer | 455 frames préallouées ≈ 150 Mo (mémoire fixe, zéro allocation ensuite) |
| Délai max | `(capacité − 1) / 30 fps` ≈ 15 s (le slider est borné automatiquement) |
| Coût par frame affichée | copie 345 Ko + 3 uploads de texture + 1 draw call |
| Coût par frame capturée | copie YUV (RowStride) + réduction 2× |

Pour allonger le délai, augmenter `RingMemoryBudgetBytes` dans `DelayCamSettings`
(compenser éventuellement avec une résolution d'aperçu plus basse).

## Cadences d'enregistrement (30 / 60 / 120 / 240 fps)

Deux mécanismes distincts, à ne pas confondre :

1. **Écriture du fichier** : n'importe quelle cadence est possible côté encodeur
   (les timestamps sont espacés à la lecture). Le facteur de ralenti vaut
   `cadence de capture ÷ 30`.
2. **Capture réelle** : au-delà de 30 fps il faut une
   `ConstrainedHighSpeedCaptureSession`, et seulement si le capteur l'expose.

### Matériel de test (HONOR VKJ-NX9, Android 17)

| Caméra | Face | Haute cadence (sessions contraintes) | Plages AE normales |
|---|---|---|---|
| 0 | arrière | 1280×720 et 1920×1080 : [30-120] [60-120] [120-120] [30-240] [60-240] [240-240] | max **30 fps** |
| 1 | frontale | **aucune** | max **30 fps** |
| 2 | arrière | aucune | max 30 fps |
| 3 | arrière | haute cadence disponible | max **30 fps** |

Conséquences :

- **30 fps** : OK (vérifié).
- **60/120/240 fps** : le capteur arrière sait les produire, mais le HAL du
  constructeur refuse la session contrainte demandée par l'API publique
  (`supportBatchmodeScene is invalid` → `Request list size is: 0` →
  `High speed request list must not be empty`). Le mode normal, lui, plafonne à
  30 fps. Sur cet appareil, l'application bascule automatiquement en 30 fps et
  l'indique dans la ligne de statut et le journal.

Le sélecteur de FPS reste un choix « demandé » ; la cadence **réellement** obtenue
est visible dans le heartbeat (`capture=60` par battement de 2 s = 30 fps).

## Limites connues

- Le ralenti (120/240 fps) dépend du matériel : une session Camera2 « normale »
  plafonne autour de 30-60 fps. Le FPS de capture demandé est donc borné
  (`CameraEngine.SetCaptureFps`) et journalisé ; la capture haut débit exigerait une
  `ConstrainedHighSpeedCaptureSession` (à ajouter si nécessaire).
- La matrice couleur du shader suppose du BT.601 « video range » (sortie Camera2
  standard). Sur un appareil qui fournit du full range, l'image paraîtrait délavée.
- L'aperçu n'est pas miroité pour la caméra frontale (cohérent avec le fichier
  enregistré). Voir `PreviewRenderer.Configure(..., mirror)` pour l'activer.
- Écriture directe dans `DCIM/Camera` : autorisée à partir d'Android 11. Sur
  Android 10 (API 29), passer par `MediaStore` (`VideoEncoder` /
  `HighSpeedSurfaceEncoder`).

## Diagnostic (journaux)

Trois façons de récupérer le journal :

| Méthode | Comment |
|---|---|
| **Depuis l'app** | appui sur la ligne de statut → *Afficher* / *Copier* / **Partager le fichier de log** |
| **Fichier** | `Android/data/<applicationId>/files/DelayCam/Logs/delaycam_AAAAMMJJ_HHMMSS.log` (visible en USB/MTP, ~20 dernières sessions) |
| **logcat** | `adb logcat -s DelayCam:*` |

Format : horodatage, temps écoulé, gravité, catégorie, thread.

```
12:31:07.412 [+   812 ms] INFO  [Camera] (DelayCamCapture) Première frame exploitable : 1280x720, ts=812345678
12:31:09.415 [+  2815 ms] DEBUG [Heartbeat] (thr12) capture=60 stockées=60 copieKO=0 ring=60/455 | GL ok ... | encodées=0 drops=0
```

Catégories : `Env`, `App`/`AppLog`, `Pipeline`, `Camera`, `Capture`, `GL`,
`Encoder`, `Heartbeat`, `Crash`, `UI`.

### Écran noir : ordre de lecture

1. `Camera … Plage AE retenue` et `Capture continue démarrée` présents ?
2. `première frame exploitable` puis `Heartbeat` `capture=30 stockées=30` → la
   capture fonctionne, le problème est au rendu.
3. `capture=0` → chercher `Configuration de la session refusée`, `NON supporté`,
   `Erreur caméra` ou une ligne `Crash`.
4. `copieKO>0` → la ligne `Capture` donne les `rowStride`/`pixelStride` réels.
5. `Attribut de shader introuvable` / `Erreur OpenGL` → shader ou contexte.
6. `sansFrame>0` avec `ring>0` → sélection de frame / délai incohérent.

### La caméra ne repart pas au retour d'arrière-plan

Android **révoque l'accès à la caméra** dès que l'application n'est plus visible :
le moteur libère la caméra sur `OnStop` et la rouvre sur `OnResume`. Séquence
attendue dans le journal :

```
[Lifecycle] OnStop (application en arrière-plan)
[Camera]    Fermeture de la caméra (mise en arrière-plan) — intention conservée : True
[Lifecycle] OnResume (application au premier plan)
[Camera]    Caméra ouverte → création de la session de capture
[Camera]    Première frame exploitable : …
```

| Ligne | Signification |
|---|---|
| `Perte caméra (…) : pas de réouverture (aperçu non demandé)` | l'app avait été arrêtée volontairement (bouton) |
| `Réouverture dans … ms (tentative n/5, cause : …)` | reprise en cours après incident |
| `Réouverture abandonnée après 5 tentatives` | caméra occupée par une autre app / matériel indisponible |
| `Aucune frame depuis … ms … → récupération` | flux muet détecté par le watchdog |

## Déboguer avec VS Code (F5)

Le débogage utilise l'extension **.NET MAUI** pour VS Code (`ms-dotnettools.dotnet-maui`,
avec `ms-dotnettools.csharp` et `ms-dotnettools.csdevkit`), pas le débogueur `coreclr` :
le type `maui` compile, déploie via `adb` puis attache le débogueur au processus Android.

| Fichier | Rôle |
|---|---|
| `.vscode/launch.json` | configuration `.NET MAUI — Android (Debug)` → F5 démarre directement |
| `.vscode/tasks.json` | builds Android Debug/Release, bundle Play, `adb: list devices`, `adb: logcat DelayCam` |
| `.vscode/settings.json` | chemins du SDK Android et du JDK 21 + `useLaunchJsonConfigurations` |

1. Ouvrir le dossier du projet dans VS Code (attendre le chargement C#).
2. Brancher l'appareil (débloqué, débogage USB autorisé), vérifier avec
   *adb: list devices*.
3. **F5** : build → déploiement → lancement → attachement.
4. Pour figer la cible : `"device": "<numéro de série>"` dans `launch.json`.

Pièges :

- fermer la session de debug de Visual Studio avant F5 dans VS Code (sinon
  `XALNS7024 … file is locked`) ;
- si l'erreur `Error processing launch options at field: program` apparaît, c'est
  une entrée `C#: Launch …` qui est sélectionnée : choisir
  `.NET MAUI — Android (Debug)` dans *Exécuter et déboguer* ;
- poser les points d'arrêt dans du code exécuté après le lancement
  (`MauiProgram.CreateMauiApp` est atteint très tôt).

## Hot Reload (itérer sur l'UI sans redéployer)

Configuration déjà en place :

| Élément | Valeur | Pourquoi |
|---|---|---|
| `Delay Cam.csproj` | `MauiXamlInflator=Runtime` en Debug | seul mode qui réinjecte le XAML à chaud ; Release garde `SourceGen` |
| `.vscode/settings.json` | `dotnet.debug.hotReloadXAML`, `csharp.experimental.debug.hotReload` | active XAML et C# |
| tous les `.cs` | **UTF-8 avec BOM** | sans BOM, le Hot Reload échoue silencieusement |

Contraintes : **Debug** + **débogueur attaché**.

- XAML : modifier puis `Ctrl+S` → mise à jour immédiate.
- C# : enregistrer, puis icône 🔥 (« Exécuter le rechargement à chaud »).
- Visual Studio : actif par défaut ; **Alt+F10** recharge la page entière.

Ne passent pas à chaud (relancer F5) : ajout de fichier/paquet NuGet, nouveau
gestionnaire d'événements référencé dans le XAML, changement de racine de page, et
modification d'un `ResourceDictionary` (toutes les pages sont rechargées).

Spécifique à l'app caméra :

- un Hot Reload XAML ne recrée pas le handler natif, l'aperçu continue ;
  Alt+F10 ou une modification du code-behind reconstruit la page → caméra
  réouverte, écran noir de ~200 ms normal ;
- ne pas poser de point d'arrêt dans le thread de capture (`PreviewThread`,
  `OnImageAvailable`) : le flux se fige et le HAL peut bloquer la session ;
- l'anneau de délai n'est pas vidé : une image du passé à l'écran est normale.

Si rien ne se passe : vérifier Debug + débogueur attaché, fichier enregistré, `.cs`
en UTF-8 BOM, et l'absence d'erreur `XHR…` dans la sortie.

## Maquette Windows (UI sans téléphone)

Il n'existe pas d'éditeur visuel glisser-déposer pour .NET MAUI (demande close par
Microsoft, nov. 2025) : la direction officielle est XAML Live Preview + Hot Reload.

Le projet contient donc une **cible Windows de maquette** : même XAML, mêmes
styles, fenêtre aux proportions d'un téléphone (412 × 915), avec un substitut
visuel à la place de l'aperçu caméra (pipeline Android-only).

| Besoin | Outil |
|---|---|
| lancer la maquette | F5 sur `GalliDelay Cam — Windows (maquette)`, ou tâche `Lancer la maquette Windows` |
| ligne de commande | `dotnet build "Delay Cam.csproj" -f net10.0-windows10.0.19041.0` puis `bin\Debug\net10.0-windows10.0.19041.0\win-x64\Delay Cam.exe` |
| itérer sur l'UI | Hot Reload (Debug), XAML Live Preview, arbre visuel en direct (VS) |
| designer visuel | extension tierce « MAUI Designer » (beta, Visual Studio uniquement) |

Limites : aucun aperçu vidéo ni enregistrement sur PC ; rendu légèrement différent
d'Android ; les blocs `#if ANDROID` (rotation, permissions, logcat) ne s'exécutent
pas. Le substitut se règle dans `Controls/DelayedCameraView.cs`, bloc `#elif WINDOWS`.

La fenêtre qui « disparaît » est une fermeture normale (fin de la tâche de debug,
ou rebuild réécrivant l'exécutable) : la relancer par la tâche ou F5.

## Adaptativité — règles de code pour des milliers de modèles

Aucun constructeur n'expose les mêmes capteurs, les mêmes tailles ni les mêmes cadences.
Tout ce qui dépend du matériel doit être **négocié**, jamais supposé. Règles appliquées :

| Élément | Règle | Repli si absent |
|---|---|---|
| Résolution de capture | `getOutputSizes(YUV_420_888)` : dimensions paires, surface ≤ 1080p, **plus petite taille ≥ 720p** (`ChooseCaptureSize`) | plus grande taille exposée, puis 1280×720 |
| Haute cadence | `getHighSpeedVideoSizes` + `getHighSpeedVideoFpsRangesFor(taille)` ; la SessionTexture d'aperçu **et** la surface d'encodage prennent cette taille | mode normal + message explicite (`FallbackFromHighSpeed`) |
| Taille d'encodage | interrogation `MediaCodec` (types réellement exposés, `GetSupportedFrameRatesFor`) | 1280×720, puis 640×360 |
| Plage AE / cadence | `CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES` de la caméra active | cadence par défaut, ajustée et signalée |
| Zoom | `CONTROL_ZOOM_RATIO` (API 30+) sinon `SCALER_CROP_REGION` ; plage lue par capteur | curseur grisé |
| Caméra | bascule par **face** (`LensFacing`), caméra **logique** privilégiée côté arrière (`PhysicalCameraIds`) | première caméra de la face |
| Orientation | `SENSOR_ORIENTATION` + rotation d'écran, correction par capteur persistée (Diagnostic) | 0° |
| Stockage | `MediaStore` (`relative_path = DCIM/Camera`, `is_pending`) | — (aucune écriture en chemin direct) |
| Insets / barre système | `WindowInsetsCompat` → marge basse du panneau | 20 dp |
| Largeur d'écran | boutons en `FlexLayout` `Fill` + `SpaceEvenly`, popups en `MaximumWidthRequest` | — |

### Ce qui reste volontairement fixe
- 640×360 pour le buffer de délai (mémoire maîtrisée : ~150 Mo pour 15 s) ;
- 30 fps de cadence de lecture du fichier (ralenti obtenu par répétition d'images) ;
- portrait verrouillé (l'interface est dessinée pour une fenêtre haute) ;
- 1280×720 comme **cible** de capture : c'est un objectif, pas une exigence.

### Vérifier sur un nouvel appareil
Au démarrage, le journal (`Diagnostic` → partager) contient tout ce qui a été négocié :

```
Taille de capture retenue : 1280x720 (cible 1280x720, 33 tailles YUV disponibles)
Zoom : plage 1,0-8,0× (zoomRatio, caméra logique)
Haute cadence : 1280x720 [30-240] fps
Mode capture HAUTE CADENCE : 1920x1080, plage [240-240]
```

Si une ligne manque ou affiche un repli, c'est la première chose à regarder avant de
soupçonner l'application.

## Notes d'environnement

- Le projet vit dans un dossier synchronisé **OneDrive** : `obj` est redirigé vers
  `%LOCALAPPDATA%\DelayCam\obj\` par `Directory.Build.props`. Sinon OneDrive
  transforme les dossiers vides en placeholders « cloud-only » que le SDK Android
  ne peut pas supprimer → `error XARDF7024: Access to the path ... is denied` lors
  d'un Rebuild/Clean.
- `bin/`, `obj/`, `.vs/`, `*.csproj.user`, `Signing.props`, `secrets/` et
  `artifacts/` sont ignorés par Git.

