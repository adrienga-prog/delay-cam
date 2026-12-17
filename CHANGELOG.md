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
