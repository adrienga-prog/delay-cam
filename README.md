# GalliDelay Cam

Application Android (MAUI / .NET 10) d'**enregistrement vidéo à retardement** : le flux
de la caméra est mis en mémoire tampon puis affiché avec un décalage configurable,
et peut être enregistré en MP4 (ralenti possible selon le FPS choisi).

## Fonctionnement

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
| `Controls/DelayedCameraView.cs` | Contrôle MAUI + handler (pont vers le pipeline) |
| `Views/CameraPage.xaml(.cs)` | Page principale : délai, mode direct/différé, enregistrement |
| `Platforms/Android/CenteredTitle*` | Renderer Shell (titre centré) |
| `Services/LogService.cs` | Journalisation mémoire + fichier |
| `Directory.Build.props` | Sort les fichiers intermédiaires (`obj`) du dossier OneDrive |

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

## Limites connues

- Le ralenti (120/240 fps) dépend du matériel : une session Camera2 « normale »
  plafonne autour de 30-60 fps. Le FPS de capture demandé est donc borné
  (`CameraEngine.SetCaptureFps`) et journalisé ; la capture haut débit exigerait une
  `ConstrainedHighSpeedCaptureSession` (à ajouter si nécessaire).
- La matrice couleur du shader suppose du BT.601 « video range » (sortie Camera2
  standard). Sur un appareil qui fournit du full range, l'image paraîtrait délavée.
- L'aperçu n'est pas miroité pour la caméra frontale (cohérent avec le fichier
  enregistré). Voir `PreviewRenderer.Configure(..., mirror)` pour l'activer.

## Versions

Le projet est en **pré-1.0** : `0.MINOR.PATCH[-stage.N]` (SemVer 2.0), voir
[`CHANGELOG.md`](CHANGELOG.md).

- La version courante est définie **uniquement** dans `Directory.Build.props`
  (`AppVersionMajor/Minor/Patch`, `AppVersionStage`, `AppVersionStageNumber`).
- Le `versionCode` Android est calculé (`Majeure*10000 + Mineure*100 + Patch`) :
  `0.3.0` → `300`, jamais à incrémenter à la main.
- Cadence : `MINOR` pour une fonctionnalité ou un changement de comportement,
  `PATCH` pour un correctif. `alpha` tant que des fonctions ne marchent pas encore,
  `beta` quand tout est présent mais instable, `1.0.0` quand tout est stable.
- Chaque version livrée : entrée dans `CHANGELOG.md` + tag git
  `v<ApplicationDisplayVersion>` (ex. `v0.3.0-alpha.1`).
- La version installée est journalisée au démarrage (`App` dans les logs), donc
  un fichier de log permet toujours de savoir quel build l'a produit.

## Déboguer avec VS Code (F5)

Le projet se débogue avec l'extension **.NET MAUI** pour VS Code
(`ms-dotnettools.dotnet-maui`), qui s'appuie sur `ms-dotnettools.csharp` et
`ms-dotnettools.csdevkit`. Ce n'est **pas** le débogueur `coreclr` (réservé aux
applications de bureau) : le type `maui` compile, déploie sur l'appareil via `adb`
puis attache le débogueur au processus Android (points d'arrêt, variables, pas à pas).

Tout est déjà configuré dans `.vscode/` :

| Fichier | Rôle |
|---|---|
| `launch.json` | une seule configuration `.NET MAUI — Android (Debug)` → **F5 démarre directement**, sans choix de débogueur |
| `tasks.json` | `dotnet: build android (Debug)` (utilisée avant le lancement), `Release`, `adb: list devices`, `adb: logcat DelayCam` |
| `settings.json` | chemins réels du SDK Android (`C:\Program Files (x86)\Android\android-sdk`) et du JDK 21 (`C:\Program Files\Android\openjdk\jdk-21.0.13.1`) + `useLaunchJsonConfigurations` |

Procédure :

1. Ouvrir le dossier du projet dans VS Code (attendre la fin du chargement C#).
2. Brancher l'appareil (débloqué, débogage USB autorisé). Vérifier avec
   *Terminal > Exécuter la tâche… > adb: list devices*.
3. **F5**. La séquence est : build → déploiement → lancement → attachement.
4. La première fois, l'extension peut demander la **cible** (appareil/émulateur) :
   elle est ensuite mémorisée par projet. Pour la figer explicitement, ajouter
   `"device": "A5RUUT6313004722"` dans `launch.json` (ou un nom d'AVD).

Remarques :

- **Fermer la session de debug de Visual Studio** avant de lancer F5 dans VS Code :
  les deux IDE verrouillent les mêmes fichiers (`obj`/`bin`) et le build échoue
  avec `XALNS7024 … file is locked`.
- **Erreur `Error processing launch options at field: program`** : ce n'est pas la
  configuration `.NET MAUI` qui est lancée mais une entrée **`C#: Launch …`**
  (débogueur `coreclr`, inadapté à Android) restée sélectionnée dans l'onglet
  *Exécuter et déboguer*. Correctif : ouvrir cet onglet (`Ctrl+Shift+D`), choisir
  **`.NET MAUI — Android (Debug)`** dans la liste déroulante, puis F5. Le choix est
  mémorisé pour le dossier de travail.
- Les journaux applicatifs s'affichent dans *adb: logcat DelayCam* (ou dans le
  fichier décrit ci-dessus).
- Le point d'arrêt doit être posé dans du code C# exécuté après le lancement
  (les points posés dans `MauiProgram.CreateMauiApp` sont atteints très tôt).

## Hot Reload (itérer sur l'UI sans redéployer)

Objectif : modifier l'apparence **pendant que l'app tourne sur le téléphone**, sans
rebuild ni réinstallation (≈ 1 s au lieu de ≈ 40 s).

### Configuration (déjà en place)

| Élément | Valeur | Pourquoi |
|---|---|---|
| `Delay Cam.csproj` | `MauiXamlInflator=Runtime` **en Debug** | seul inflateur qui permet de réinjecter le XAML à chaud (`XamlC` l'interdit). En Release, `SourceGen` est conservé (XAML compilé en C#). |
| `.vscode/settings.json` | `dotnet.debug.hotReloadXAML: true` | Hot Reload XAML dans VS Code |
| `.vscode/settings.json` | `csharp.experimental.debug.hotReload: true` | Hot Reload C# (désactivé par défaut dans l'extension C#) |
| tous les `.cs` | **UTF-8 avec BOM** | sans BOM, le Hot Reload échoue *silencieusement* |

Contraintes : configuration **Debug** + **débogueur attaché**. Rien ne fonctionne
hors session de debug.

### Utilisation dans VS Code

1. **F5** (comme d'habitude), attendre l'attachement.
2. Modifier `Views/CameraPage.xaml` (couleur, marge, texte, taille, propriété…)
   puis **enregistrer** (`Ctrl+S`) → l'app se met à jour immédiatement.
3. Pour du **C#** (`CameraPage.xaml.cs`) : enregistrer, puis cliquer sur l'icône
   **🔥** de la barre d'outils de débogage (« Exécuter le rechargement à chaud »).
4. Suivi : commande **`Hot Reload: Afficher la sortie Rechargement à chaud`**.

### Utilisation dans Visual Studio

XAML Hot Reload est actif par défaut : F5, puis modifier le XAML — la mise à jour
se fait **à la frappe**. Utile aussi :

- *Déboguer > Options > XAML Hot Reload* → cocher « appliquer à l'enregistrement ».
- **Alt+F10** = rechargement complet de la page (quand une couleur ou une ressource
  ne se met pas à jour).
- *Déboguer > Fenêtres > Arbre visuel en direct* / *Explorateur de propriétés en
  direct* : inspection et modification en direct des contrôles.

### Ce qui ne passe pas à chaud (relancer F5)

- Ajouter un **fichier** ou un **paquet NuGet**.
- Ajouter un **gestionnaire d'événements** C# et le référencer dans le XAML avant
  que le code ne soit rechargé ; idem pour un nouvel `x:Name` utilisé en code.
- Remplacer la **racine** d'une page ou changer sa structure profonde (essayer
  Alt+F10, sinon F5).
- Modifier un `ResourceDictionary` recharge **toutes** les pages (état d'UI perdu).

### Spécifique à cette application (caméra)

- Un Hot Reload de XAML **ne recrée pas** le handler natif : l'aperçu continue de
  tourner. En revanche un rechargement complet de page (Alt+F10) ou une
  modification de `CameraPage.xaml.cs` reconstruit la page → la caméra est
  réouverte (`StartRequested`) : un **écran noir de ~200 ms** est normal.
- Ne pas poser de point d'arrêt dans le thread de capture (`PreviewThread`,
  `OnImageAvailable`) en testant le Hot Reload : le flux se fige et le HAL peut
  considérer la session comme bloquée.
- L'anneau de délai (≈ 150 Mo, ≈ 15 s) **n'est pas vidé** par un Hot Reload : si
  l'aperçu montre une image du passé, c'est le buffer de délai, pas un bug.

### Si rien ne se passe

1. L'app tourne bien en **Debug** avec le débogueur **attaché**.
2. Fichier **enregistré** ; `.cs` en **UTF-8 avec BOM**.
3. Panneau de sortie Hot Reload / *Liste d'erreurs* : une erreur `XHR…` bloque
   l'application des changements tant qu'elle existe.
4. Diagnostic verbeux : `$env:HOTRELOAD_XAML_LOG_MESSAGES = "1"` avant le lancement,
   et `$env:Microsoft_CodeAnalysis_EditAndContinue_LogDir = "$env:TEMP\HotReloadLog"`
   pour le C#.


## Voir et modifier l'interface sans téléphone (maquette Windows)

**Il n'existe pas d'éditeur visuel (glisser-déposer) pour .NET MAUI.** Microsoft a
clos la demande correspondante (« out of scope », nov. 2025) : la direction
officielle est **XAML Live Preview + Hot Reload**. Et Hot Reload ne dessine rien :
il applique à l'application en cours d'exécution les modifications **tapées dans le
XAML**.

Le projet possède donc une **cible Windows de maquette** : même XAML, mêmes styles,
mêmes contrôles, dans une fenêtre aux proportions du téléphone (**412 × 915**), avec
un substitut visuel à la place de l'aperçu caméra (`Camera2`/`MediaCodec` = Android
uniquement).

### Lancer la maquette

- **VS Code** : onglet *Exécuter et déboguer* → choisir
  **`GalliDelay Cam — Windows (maquette)`** → F5 (tâche de build incluse).
- **VS Code, sans débogueur** : `Terminal > Exécuter la tâche… >`
  **`Lancer la maquette Windows`** (la fenêtre reste ouverte tant que la tâche
  tourne ; `Ctrl+C` dans le terminal la ferme).
- **Ligne de commande** :
  `dotnet build "Delay Cam.csproj" -f net10.0-windows10.0.19041.0`
  puis `.\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Delay Cam.exe`.
- **Visual Studio** : sélectionner la cible de build `net10.0-windows…` puis F5.

### Ce que ça change dans le travail sur l'UI

| Besoin | Outil |
|---|---|
| changer une couleur, une marge, un texte, une taille | éditer `Views/CameraPage.xaml` + `Ctrl+S` → **Hot Reload** (≈ 1 s) |
| voir le résultat sans session de debug | **XAML Live Preview** (VS : *Déboguer > Fenêtres > XAML Live Preview*) |
| cliquer sur un contrôle et changer ses propriétés à la souris | **Arbre visuel en direct** + *Explorateur de propriétés en direct* (VS, pendant le debug) |
| glisser-déposer avec écriture dans le XAML | extension tierce **MAUI Designer** (beta, gratuite) — rendu Windows |

### Limites de la maquette

- **Aucun aperçu vidéo ni enregistrement** : le pipeline est Android-only, donc
  *Démarrer* / *Enregistrer* ne produisent rien sur PC (attendu).
- Rendu légèrement différent d'Android (police, barre de titre Shell, arrondis).
- Les blocs `#if ANDROID` (rotation d'aperçu, permissions, journaux logcat) ne
  s'exécutent pas : valider ces points sur le téléphone.
- Le texte/les couleurs du substitut se règlent dans `Controls/DelayedCameraView.cs`,
  bloc `#elif WINDOWS`.

### « La fenêtre de maquette a disparu »

C'est une **application Windows normale** : elle se ferme si on la ferme, si la
tâche/le debug est arrêté, ou si un `dotnet build` doit réécrire l'exécutable
(fichier verrouillé). Ce n'est pas un plantage. Pour la rouvrir :

- `Terminal > Exécuter la tâche… > Lancer la maquette Windows`, ou
- F5 sur `GalliDelay Cam — Windows (maquette)`.

Si elle se ferme **immédiatement** au lancement, c'est un vrai crash : lancer
l'exécutable depuis un terminal pour lire la sortie, ou consulter le journal
applicatif (même mécanisme que sur Android, `AppLog`).

### Éditeur visuel : extension « MAUI Designer » (Visual Studio uniquement)

Une extension tierce (**beta, gratuite**, de GMPrakhar) apporte un vrai designer
WYSIWYG : glisser-déposer, poignées de redimensionnement, panneau de propriétés,
et **écriture des changements dans le fichier XAML**.

> **Elle n'existe pas pour VS Code.** Aucun designer XAML n'existe dans VS Code,
> tous outils confondus. « Ouvrir avec… » dans VS Code ne proposera donc jamais que
> *Text Editor*. Le designer s'utilise dans **Visual Studio 2026**.

Procédure exacte :

1. Démarrer **Visual Studio 2026 Community** (l'extension se charge au démarrage).
2. Ouvrir **`Delay Cam.slnx`** (ou *Fichier > Ouvrir > Projet/Solution*).
3. Dans l'*Explorateur de solutions*, repérer le nœud **`Views/CameraPage.xaml`**.
   ⚠️ C'est le `.xaml` (le `.xaml.cs` est un **enfant** dépliable en dessous) : le
   designer est enregistré pour l'extension `.xaml` uniquement, pas pour le
   code-behind C#.
4. Clic droit sur `CameraPage.xaml` → **Ouvrir avec…** → **MAUI Designer**.
   « Définir par défaut » permet de l'ouvrir ainsi systématiquement.

Prérequis techniques (déjà remplis) :

- le projet doit posséder une cible **Windows** : c'est le cas depuis la 0.5.0
  (`net10.0-windows10.0.19041.0`) — le designer rend du MAUI natif sous Windows ;
- l'extension est installée dans
  `%LOCALAPPDATA%\Microsoft\VisualStudio\18.0_09211cbc\Extensions\…` (VSIX 1.0.0.10,
  cible `[17.0, 19.0)`).

Si l'entrée **MAUI Designer** est absente d'*Ouvrir avec…* :

1. *Extensions > Gérer les extensions > Installées* : vérifier que « MAUI Designer »
   est présent **et activé** ;
2. redémarrer Visual Studio (les extensions ne se chargent pas à chaud) ;
3. si la solution est au format **`.slnx`**, essayer une solution classique :
   `dotnet new sln -n "Delay Cam" --format sln` puis
   `dotnet sln "Delay Cam.sln" add "Delay Cam.csproj"`, et ouvrir le `.sln` ;
4. lire la sortie de la fenêtre *Affichage > Sortie* (extension) en cas d'échec de
   chargement.

Précautions d'usage (beta) :

- après une session de designer, relire `git diff` : c'est le seul contrôle de ce
  qu'il a réécrit. Travailler par petites touches.
- Rendu **Windows** : à l'emplacement de la caméra on voit le substitut
  « Aperçu caméra », et le rendu diffère légèrement d'Android (police, barre Shell).
- L'onglet standard reste accessible via *Ouvrir avec… > Éditeur XAML*, et le Hot
  Reload continue de fonctionner sur le XAML tapé à la main.

## Cadences d'enregistrement (30 / 60 / 120 / 240 fps)

Deux mécanismes distincts, à ne pas confondre :

1. **Écriture du fichier** : n'importe quelle cadence est possible côté encodeur
   (les timestamps sont espacés à la lecture). Le facteur de ralenti vaut
   `cadence de capture ÷ 30`.
2. **Capture réelle** : au-delà de 30 fps il faut une
   `ConstrainedHighSpeedCaptureSession`, et seulement si le capteur l'expose.

### Ce que le matériel de test (HONOR VKJ-NX9, Android 17) expose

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
  `High speed request list must not be empty`). Le mode normal, lui, plafonne à 30 fps.
  → Sur cet appareil, l'application bascule automatiquement en 30 fps et l'indique
  dans la ligne de statut et le journal.

Le sélecteur de FPS reste donc un choix « demandé » ; la cadence **réellement**
obtenue est visible dans le heartbeat (`capture=60` par battement de 2 s = 30 fps).

## Diagnostic (journaux)

Un écran noir doit toujours laisser une trace exploitable. Trois façons de récupérer
le journal :

| Méthode | Comment |
|---|---|
| **Depuis l'app** | appui sur la ligne de statut → *Afficher* / *Copier* / **Partager le fichier de log** (mail, Drive, WhatsApp…) |
| **Fichier** | `Android/data/com.companyname.delaycam/files/DelayCam/Logs/delaycam_AAAAMMJJ_HHMMSS.log` (visible en USB/MTP, ~20 dernières sessions conservées) |
| **logcat** | `adb logcat -s DelayCam:*` (toutes les lignes sont aussi émises avec le tag `DelayCam`) |

Format d'une ligne (horodatage, temps écoulé depuis le démarrage, gravité, catégorie, thread) :

```
12:31:07.412 [+   812 ms] INFO     [Camera] (DelayCamCapture) Première frame exploitable : 1280x720, ts=812345678
12:31:09.415 [+  2815 ms] DEBUG    [Heartbeat] (thr12) capture=60 stockées=60 copieKO=0 ring=60/455 | GL ok 1080x2160 surfCréées=1 surfChangées=1 draws=120 uploads=60 sansFrame=0 delta=12ms | encodées=0 drops=0 | 1reFrame=+812ms 1erDraw=+840ms
```

Catégories : `Env` (contexte), `App`/`AppLog`, `Pipeline` (pont MAUI), `Camera`
(ouverture, session, capacités, plages AE), `Capture` (conversion des frames),
`GL` (contexte, shaders, surfaces, rendu), `Encoder` (H.264/MP4), `Heartbeat`
(compteurs), `Crash` (exceptions fatales), `UI`.

Lecture rapide d'un écran noir, dans l'ordre :

1. `Camera … Plage AE retenue` / `Capture continue démarrée` présents ?
2. `première frame exploitable` alors `Heartbeat` `capture=30 stockées=30` → la capture va bien,
   le problème est au rendu.
3. `capture=0` → `Camera` : chercher `Configuration de la session refusée`,
   `NON supporté`, `Erreur caméra` ou une ligne `Crash`.
4. `copieKO>0` → la ligne `Capture` associée donne les `rowStride`/`pixelStride` réels.
5. `GL … Attibut de shader introuvable` ou `Erreur OpenGL` → problème de shader/contexte.
6. `sansFrame>0` alors que `ring>0` → sélection de frame/délai incohérent.

### La caméra ne repart pas au retour d'arrière-plan

Android **révoque l'accès à la caméra** dès que l'application n'est plus visible.
Le moteur libère donc la caméra sur `OnStop` et la rouvre sur `OnResume`. Dans le
journal, la séquence attendue est :

```
[Lifecycle] OnStop (application en arrière-plan)
[Camera]    Fermeture de la caméra (mise en arrière-plan) — intention conservée : True
[Lifecycle] OnResume (application au premier plan)
[Lifecycle] Retour au premier plan : réouverture de la caméra
[Camera]    Caméra ouverte → création de la session de capture
[Camera]    Première frame exploitable : …
```

Si la réouverture échoue, le journal donne la raison exacte :

| Ligne | Signification |
|---|---|
| `Perte caméra (…) : pas de réouverture (aperçu non demandé)` | l'app avait été arrêtée volontairement (bouton) |
| `Réouverture dans … ms (tentative n/5, cause : …)` | reprise en cours après incident |
| `Réouverture abandonnée après 5 tentatives` | caméra occupée par une autre app / matériel indisponible |
| `Aucune frame depuis … ms … → récupération` | flux muet détecté par le watchdog |


## Prérequis

- .NET SDK **10.0.405** (voir `global.json`) + workload `maui` / `android`
- Android SDK (API 36) et JDK 21
- Appareil Android API 21+ (arm64)

## Build / déploiement

```powershell
# Build Android (Debug)
dotnet build "Delay Cam.csproj" -f net10.0-android -p:Configuration=Debug

# Déploiement direct sur un appareil connecté
dotnet build "Delay Cam.csproj" -f net10.0-android -t:Run
```

Ou depuis Visual Studio / VS Code (extension .NET MAUI) : F5 sur l'appareil cible.

## Notes

- Le projet vit dans un dossier synchronisé **OneDrive** : `obj` est redirigé vers
  `%LOCALAPPDATA%\DelayCam\obj\` par `Directory.Build.props`. Sans cela, OneDrive
  transforme les dossiers vides en placeholders « cloud-only » que le SDK Android
  ne peut plus supprimer → `error XARDF7024: Access to the path ... is denied`
  lors d'un Rebuild/Clean.
- `bin/`, `obj/`, `.vs/` et `*.csproj.user` sont ignorés par Git.
