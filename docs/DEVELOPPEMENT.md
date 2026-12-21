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

## Icône de l'application

Les sources sont les PNG **déjà détourés** `ico/Ico-Clair.png` et `ico/Ico-Sombre.png`
(anciens fichiers dans `ico/Old/`). Deux fichiers normalisés sont les seuls embarqués :

| Fichier | Rôle |
|---|---|
| `ico/appicon_clair.png` | icône du thème clair — `<MauiIcon>` de `Delay Cam.csproj` |
| `ico/appicon_sombre.png` | icône du thème sombre — source des `mipmap-night-*` |

Une seule commande régénère tout (mise à l'échelle + icônes de nuit) :

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Generate-Icons.ps1
```

La mise à l'échelle se fait sur le **bbox de la vignette** (pixels opaques), pas sur le
fichier : deux sources aux marges internes différentes donnent ainsi exactement la même
taille d'icône. Deux échelles distinctes :

| Réglage | Valeur | Pourquoi |
|---|---|---|
| `-SombreScale` | **0,94** | validée sur l'appareil (même occupation que l'icône de l'app tachymètre : 165 px dans une cellule de 176 px) |
| `-ClairScale` | **0,88** | la vignette blanche est très contrastée sur l'ardoise et paraissait plus grosse à géométrie égale (les deux étaient à 0,94) |

Le script écrit aussi `Platforms\Android\Resources\mipmap-night-<densité>\` (`appicon.png`,
`appicon_round.png`, `appicon_foreground.png`). Android choisit ces fichiers quand le
système est en thème sombre, et un contrôle final vérifie que leur échelle correspond bien
à `-SombreScale`.

La taille est donc portée par les **fichiers** : le `<MauiIcon>` de `Delay Cam.csproj` ne
porte plus de `ForegroundScale`.

```powershell
# ajuster une seule couche, sans toucher l'autre
powershell -ExecutionPolicy Bypass -File scripts\Generate-Icons.ps1 -ClairScale 0.84
```

Pour vérifier le rendu réel, mesurer sur une capture d'écran l'étendue du visuel dans la
cellule du lanceur : `adb shell screencap -p /sdcard/s.png`, puis analyse des pixels.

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

### Plafond réel : le piège du couple (taille, plage AE)

Une plage AE annoncée (`CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES`) ne prouve rien :
sur beaucoup de HAL constructeur, `[15-60]` n'est tenable qu'en 720p. Imposer
`[60,60]` à une taille qui ne le tient pas donne le pire des cas : la session est
**acceptée**, aucune erreur n'est remontée, et le HAL ne livre **aucune image**
(aperçu violet + « Aucune image reçue de la caméra »), jusqu'à ce que le chien de
garde relance cinq fois et déclare la caméra indisponible.

C'est exactement ce qui se passait en demandant 240 fps sur la caméra frontale du
Pura : le capteur annonce de la haute cadence, le chemin contraint échoue, on
retombe en session normale **en gardant 240 comme cadence demandée**, puis on
applique la plage AE la plus élevée annoncée. Seul le 30 fps fonctionnait.

Trois garde-fous, dans `CameraEngine` :

| Garde-fou | Rôle |
|---|---|
| `ReadMaxFrameRateForCaptureSize()` | plafonne la cadence à `1 / getOutputMinFrameDuration(YUV, taille retenue)` : c'est le débit **réel** de la taille choisie |
| `UpdateMaxSupportedFps()` | après un refus du HAL, la haute cadence n'est plus comptée comme « tenable » → `MaxSupportedFps` retombe à 30/60 et le sélecteur grise 60/120/240 |
| repli « sans plage AE » | si le flux reste muet avec une plage imposée, un seul nouvel essai **sans** la clé AE (le HAL choisit), au lieu de relancer à l'identique |

Ordre de lecture dans `camera.log` pour ce cas :

```
Débit de la taille 1920x1080 : 30 fps max (frame minimale 33333 µs)
240 fps demandés mais la session normale plafonne à 30 fps (…) → capture à 30 fps
```

### Haute cadence : ce que le HAL accepte vraiment (mesures HONOR VKJ-NX9)

| Constat mesuré | Valeur |
|---|---|
| Caméras exposées | **2** : `0` arrière, `1` frontale (aucun capteur physique annexe) |
| Objectifs commutables pendant le zoom | **aucun** : `PhysicalCameraIds` est vide, la dorsale est un capteur unique → le zoom est un recadrage numérique, l'app ne peut pas changer d'objectif |
| Plages AE normales | `[10-10] [15-15] [24-24] [10-30] [30-30]` → **30 fps max** hors session contrainte |
| Haute cadence annoncée | `1280x720` et `1920x1080`, plages `[30-120] [60-120] [120-120] [30-240] [60-240] [240-240]` |
| Session contrainte | acceptée, rafale de 1 requête, encodeur alimenté (~100-200 images/s) |
| Aperçu de la session contrainte | **très sombre** : ~200 images/s arrivent sur la SurfaceTexture, mesure 13-16/255 contre 128-130/255 pour la même scène en 30 fps (mode haute cadence moins sensible + exposition bornée par la durée de frame) |
| Zoom en session contrainte | plafonné à **2,0×** : le HAL ne change pas d'objectif dans une session contrainte, au-delà c'est du recadrage numérique flou |
| Retour en 30 fps | rendu réinitialisé ; sur ce modèle l'image peut rester noire jusqu'à un changement de caméra (état du HAL après session contrainte) |

Conséquence : sur ce modèle, 60/120/240 fps **fonctionnent** (encodage + aperçu), mais
l'image est beaucoup plus sombre qu'en 30 fps (mode haute cadence moins sensible) et le
zoom est plafonné à 2× pour éviter le recadrage numérique flou. Le message d'alerte
« aperçu noir » ne subsiste que pour les HAL qui livrent réellement du noir (mesure
multi-zones de 16×16 avec seuil 8/255). Pour la vraie commutation d'objectifs, il faut une
caméra logique (Pura et la plupart des flagships) — le HONOR n'en expose pas.

## Limites connues

- **La haute cadence annoncée n'est pas une garantie.** Certains HAL (frontale du Pura
  en 240 fps) déclarent une plage que la session contrainte ne sert pas : images noires
  ou absentes. L'application **vérifie donc à l'exécution** (images reçues + aperçu non
  noir) et mémorise le résultat **par caméra** :
  - un échec isolé ne retire rien (la cadence reste sélectionnable pour réessayer) ;
  - **2 échecs consécutifs sans succès** retirent la cadence du sélecteur pendant **24 h**
    (elle revient ensuite automatiquement) ;
  - **une cadence confirmée n'est jamais retirée** : la confirmation vient de l'aperçu
    (images + non noir) ou d'un **enregistrement réellement écrit** — une vidéo en 240 fps
    prouve que le matériel sait le faire ;
  - tout succès remet le compteur à zéro ;
  - seules l'**absence totale d'images** et un **refus de session** comptent : un aperçu
    noir peut venir d'une scène très sombre et ne condamne pas la cadence ;
  - le verdict est attribué à la caméra qui a **réellement exécuté** l'essai (pas à celle
    vers laquelle on vient de basculer) ;
  - menu Diagnostic → *Réinitialiser les cadences testées* pour lever un blocage
    immédiatement (firmware mis à jour, essai après changement de luminosité…).

- Le ralenti (120/240 fps) dépend du matériel : une session Camera2 « normale »
  plafonne autour de 30-60 fps. Le FPS de capture demandé est donc borné par le
  débit réel de la taille retenue (`CameraEngine.ReadMaxFrameRateForCaptureSize`)
  et journalisé ; au-delà, il faut une `ConstrainedHighSpeedCaptureSession`, que
  certains HAL constructeur refusent (voir ci-dessus).
- La matrice couleur du shader suppose du BT.601 « video range » (sortie Camera2
  standard). Sur un appareil qui fournit du full range, l'image paraîtrait délavée.
- L'aperçu n'est pas miroité pour la caméra frontale (cohérent avec le fichier
  enregistré). Voir `PreviewRenderer.Configure(..., mirror)` pour l'activer.
- Écriture directe dans `DCIM/Camera` : autorisée à partir d'Android 11. Sur
  Android 10 (API 29), passer par `MediaStore` (`VideoEncoder` /
  `HighSpeedSurfaceEncoder`).

## Diagnostic (journaux)

### Dossier de session, un fichier par domaine

Chaque lancement crée **un dossier** dans
`Android/data/<applicationId>/files/DelayCam/Logs/delaycam_AAAAMMJJ_HHMMSS/`
(visible en USB/MTP ; les 15 dernières sessions sont conservées), contenant un
fichier **par domaine** :

| Fichier | Contenu |
|---|---|
| `application.log` | **tout**, dans l'ordre chronologique (référence pour corréler deux domaines) |
| `camera.log` | Camera2 : objectif, session, requêtes, résultats du capteur, erreurs du HAL |
| `preview.log` | rendu OpenGL, SurfaceTexture, cadence d'affichage |
| `enregistrement.log` | MediaCodec / MediaMuxer |
| `stockage.log` | fichiers, MediaStore |
| `interface.log` | UI, cycle de vie, permissions |

Un fichier n'apparaît qu'à sa **première ligne** : si `preview.log` est absent,
c'est que le domaine n'a rien eu à dire pendant la session.

Le routage se fait par domaine explicite (`LogHub.Camera.Info(…)`) ou
automatiquement par catégorie historique (`AppLog.Info("Camera", …)` →
`camera.log`) : aucun appel existant n'a dû être modifié.

| Élément | Rôle |
|---|---|
| `Services/AppLog.cs` | moteur : file asynchrone, un flux par domaine, anneau mémoire, logcat |
| `Services/Logging/LogDomain.cs` | domaines, nom de fichier, routage par catégorie |
| `Services/Logging/LogHub.cs` | canaux `LogHub.Camera`, `.Preview`, `.Recording`, `.Storage`, `.Ui`, `.App` |
| `Platforms/Android/Camera/CameraDiagnostics.cs` | traduction des objets du HAL en lignes lisibles |

### Niveaux et contenu en production

**Aucun journal ne quitte l'appareil** : tout est écrit localement dans le dossier de
session (ci-dessus) et dans `logcat` (tag `DelayCam`). Rien n'est envoyé sur le réseau ;
le partage est **manuel** (appui sur la ligne de statut → *Partager le journal caméra*
ou *complet*).

| Niveau | Contenu | Debug | Release |
|---|---|---|---|
| `Trace` / `Debug` | diagnostic fin : dump **clé par clé** de la requête (~90 lignes), trace de rendu toutes les 2 s, débit d'encodage par seconde, statistiques du battement | écrit | **filtré** (non écrit, et non formaté quand c'est coûteux) |
| `Info` | jalons utiles : environnement, ouverture caméra, mode/taille retenus, session configurée, première frame exploitable, pulsation toutes les 10 s, actions utilisateur (zoom, bascule), cycle de vie, enregistrement et fichier écrit, changements d'état système | écrit | écrit |
| `Warn` / `Error` / `Critical` | anomalies : flux muet, réouverture, erreurs du HAL, exceptions | écrit | écrit |

Le niveau appliqué est écrit en tête de chaque session
(`Niveau minimum : Info (build Release : seul l'utile est écrit…)`). Pour une enquête
fine, installer une build **Debug** : le même scénario produit alors le détail complet.

### Récupérer les journaux

| Méthode | Comment |
|---|---|
| **Depuis l'app** | appui sur la ligne de statut → *Partager le journal caméra* / *Partager le journal complet* / *Afficher* / *Copier* |
| **Fichier** | `…/files/DelayCam/Logs/<session>/` (15 sessions conservées) |
| **logcat** | `adb logcat -s DelayCam:*` |

Format : horodatage, temps écoulé, gravité, catégorie, thread.

```
12:31:07.412 [+   812 ms] INFO  [Camera] (DelayCamCapture) Première frame exploitable : 1280x720, ts=812345678
12:31:09.415 [+  2815 ms] DEBUG [Heartbeat] (thr12) capture=60 stockées=60 copieKO=0 ring=60/455
```

Catégories : `Env`, `App`/`AppLog`, `Lifecycle`, `Pipeline`, `Camera`, `Capture`,
`HS`, `Heartbeat`, `GL`, `Encoder`, `Storage`, `UI`, `Crash`.

### Ce que contient `camera.log`

1. **Inventaire** (une fois par lancement) : caméras exposées, face, niveau
   matériel et capteurs physiques de chacune.
2. **Identité de l'objectif** à chaque ouverture : id, face, niveau (`FULL`,
   `LIMITED`, `LEGACY`…), orientation du capteur, taille active, focales et
   ouvertures, plage de zoom, puis la liste des **capteurs physiques** avec leurs
   focales. C'est ce qui explique quel objectif travaille réellement quand on zoome :

   ```
   ===== OBJECTIF — ouverture =====
   Caméra 0 · face arrière · niveau FULL
   Optique : focales [4.25, 2.36] mm, ouvertures [1.8, 2.4], mise au point mini 10 dioptries
   Caméra logique : 3 capteur(s) physique(s) → [2, 3, 4]
     capteur 2 : focales [1.8] mm …   ← ultra grand-angle
     capteur 3 : focales [4.25] mm …  ← grand-angle
     capteur 4 : focales [8.1] mm …   ← téléobjectif
   ```
3. **Réglages de la requête** juste après le démarrage de la capture : dump de
   **toutes les clés** envoyées au HAL (`Réglages de la requête d'aperçu : 86
   paramètres effectifs`). C'est la référence « APN de base » : mode AE/AF/AWB,
   plage `aeTargetFpsRange`, exposition, stabilisation, rotation, zoom.
   Le détail clé par clé (~90 lignes) n'est écrit qu'en **build Debug** ; en Release
   la ligne de synthèse reste, avec la mention explicite.
4. **Pulsation toutes les ~10 s**, au niveau Info donc présente en production :

   ```
   Pulsation : 29.9 i/s, buffer 455/455, frames 1820, mode normal ·
   écran allumé, verrouillage inactif, économie d'énergie inactive,
   thermique nominal (0) · AE convergé · AF verrouillé net · AWB convergé ·
   objectif stationnaire · ISO 320 · expo 16.6 ms · capteur actif 3
   ```

   C'est la piste principale pour un incident intermittent : la dernière ligne
   avant le plantage décrit l'état exact du capteur **et du système**.
5. **État système** (à chaque changement, catégorie `Camera`) :

   ```
   État système : écran allumé, verrouillage inactif, économie d'énergie
   inactive, thermique modéré (2)
   Écran éteint alors que la capture est censée tourner : maintien de l'écran
   actif inopérant → la caméra va être suspendue par le système
   Capteur étranglé (thermique modéré) : abandon de la session contrainte
   (240 fps) → retour en session normale
   ```

   La veille, le verrouillage, l'économie d'énergie et le niveau thermique
   (`PowerManager.getCurrentThermalStatus`, API 29+) sont mesurés au battement.
   C'est ce qui distingue « l'application a un bug » de « le système a coupé la
   caméra ».
6. **Changement d'objectif** : `Objectif physique actif : 4 (facteur demandé
   5.0×) — le HAL a changé d'objectif`, à chaque bascule décidée par le système.
7. **Erreurs** — jamais silencieuses :
   - `Requête de capture rejetée (#n) : raison …, séquence …, image …` ;
   - `Image perdue côté HAL (#n, image …) : aucun buffer disponible` ;
   - `Séquence de capture n avortée par le HAL` ;
   - `Erreur caméra : … (code …) — cause probable : …` ;
   - `Aucune frame depuis N ms … → récupération` (chien de garde) ;
   - `Configuration de la session refusée` / `Exception pendant le traitement
     d'une frame` (avec pile complète) ;
   - `Haute cadence N fps inutilisable sur la caméra X (aperçu noir …)` : le HAL
     déclarait la cadence mais ne la sert pas — verdict mémorisé, cadence retirée du
     sélecteur ;
   - `Capacité haute cadence mémorisée : caméra X, N fps → utilisable / INUTILISABLE`.

   Le chien de garde se réarme uniquement après publication d'une frame exploitable
   dans le buffer (ou après progression de l'encodeur en haute cadence). Une image
   reçue mais impossible à convertir ne masque donc plus un aperçu figé.

### Écran noir : ordre de lecture

1. `camera.log` : `Réglages de la requête d'aperçu` présent ? Sinon la capture n'a
   jamais démarré (voir la fin du fichier : erreur de session ou d'ouverture).
2. `Capture continue démarrée` puis `Première frame exploitable` → la capture
   fonctionne, le problème est au rendu (ouvrir `preview.log`).
3. `Pulsation : … buffer 0/…, frames 0` → chercher `Configuration de la session
   refusée`, `NON supporté`, `Erreur caméra`, `Requête de capture rejetée`.
4. La pulsation montre `ISO 0` ou `AE inactif` en continu → le HAL ne contrôle
   rien (mode manuel forcé, capteur occupé) : comparer avec `Réglages de la requête`.
5. `Image perdue côté HAL` qui se répète → thread caméra saturé (copie d'image
   trop lente, encodage lourd). `capture>0` avec buffer qui n'avance plus → vérifier
   les erreurs de copie ; le watchdog relance maintenant le pipeline si aucune frame
   exploitable n'est publiée.
6. `copieKO>0` (journal `application.log`) → la ligne `Capture` donne les
   `rowStride`/`pixelStride` réels.
7. `preview.log` : `Attribut de shader introuvable` / `Erreur OpenGL` → shader ou
   contexte ; `sansFrame>0` avec `ring>0` → sélection de frame / délai incohérent.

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
| `Réouverture dans … ms (tentative n, cause : …)` | reprise en cours après incident |
| `Caméra toujours indisponible après 5 tentatives` | caméra occupée / matériel indisponible : les tentatives **continuent** toutes les 10 s (aucun abandon, l'aperçu ne reste pas figé) |
| `Haute cadence abandonnée après n échecs de réouverture` | retour définitif en session normale (≤ 60 fps) |
| `Aucune frame depuis … ms … → récupération` | flux muet détecté par le watchdog |
| `Récupération demandée (…) — état système : …` | cause de la perte **avec** veille/thermique au même instant |
| `Ouverture différée (écran verrouillé/éteint) : … ouverture au déverrouillage` | Android interdit la caméra derrière le verrouillage : ouverture reportée, aucun cycle d'échecs |
| `Aucune nouvelle image affichée depuis … ms … : gel du rendu` | la capture avance mais l'affichage est figé (thread GL, surface) |

### Aperçu figé au bout d'un moment (veille, thermique, rendu)

> **Cause historique, corrigée en 0.10.3** : `DelayFrameRing` renvoyait un **index
> logique** là où le rendu attendait une **case physique** du tableau. Tant que le
> buffer se remplissait, les deux coïncidaient ; une fois plein (≈15 s), la case lue
> ne changeait plus et le rendu recevait toujours le même horodatage → image figée
> jusqu'au redémarrage du pipeline. Vérifié hors application (test du buffer :
> l'ancien code renvoie un horodatage figé, le nouveau suit chaque publication).
> Le garde-fou décrit ci-dessous reste en filet de sécurité.

Vérification immédiate sur le téléphone : appui sur la ligne de statut → *État
système (veille, thermique)*.

Trois causes possibles, distinguées par `camera.log` / `preview.log` :

1. **Veille de l'écran.** `MainActivity` pose `FLAG_KEEP_SCREEN_ON` et le réapplique
   à chaque `OnResume` (certaines surcouches constructeur l'écrasent) ;
   `CameraPage` maintient en plus l'écran allumé via `DeviceDisplay.KeepScreenOn`
   pendant l'aperçu. Si malgré cela l'écran s'éteint, le journal le dit :
   `Écran éteint alors que la capture est censée tourner`. Android met alors
   l'activité en arrière-plan et **révoque l'accès à la caméra** : c'est le
   cycle `OnStop` → libération → `OnResume` → réouverture décrit ci-dessus.
   Écran **verrouillé** : Android refuse aussi la caméra (`CameraDisabled`) ; le
   moteur suspend la capture (`Écran verrouillé : caméra suspendue…`) et la rouvre
   au déverrouillage (`Écran déverrouillé : réouverture de la caméra`).
2. **Étranglement thermique.** Une session contrainte (60/120/240 fps) fait
   chauffer le capteur ; au niveau `modéré` (2) le moteur abandonne la session
   contrainte et repasse en session normale, sans interrompre un enregistrement.
   Chercher `État système : … thermique modéré` et `Capteur étranglé`.
3. **Gel du rendu.** Les frames arrivent (`Pulsation` avec `frames` qui monte,
   buffer qui tourne) mais l'image ne change plus : `preview.log` contient
   `gel du rendu, pas de la capture`. Le moteur réinitialise d'abord l'état
   d'affichage (`Aperçu figé : réinitialisation du rendu`), puis recrée le
   pipeline si le rendu ne repart pas.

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

