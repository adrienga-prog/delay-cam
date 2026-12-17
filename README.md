# Delay Cam

Application Android (MAUI / .NET 10) d'**enregistrement vidéo à retardement** : le flux
de la caméra est mis en mémoire tampon puis affiché avec un décalage configurable,
et peut être enregistré en MP4 (ralenti possible selon le FPS choisi).

## Fonctionnement

- **Aperçu différé** : `Camera2` alimente un `ImageReader` (1280×720, NV21) ;
  les frames sont stockées dans un buffer circulaire et rejouées par un thread de
  rendu après le délai choisi (`DelayedCameraSurfaceView`).
- **Enregistrement** : `VideoRecordingService` encode les frames en H.264 via
  `MediaCodec` + `MediaMuxer` vers `DCIM/Camera/DelayCam_dd-MM-yy_HH-mm_{fps}fps.mp4`.
  Les timestamps sont espacés selon le FPS de lecture → effet ralenti.
- **UI** : Shell MAUI (`CameraPage`), titre centré via un `ShellRenderer` custom,
  sélecteur de FPS, overlays et `LogService` (fichier `Documents/DelayCam_Logs/`).

## Structure

| Chemin | Rôle |
|---|---|
| `Views/CameraPage.xaml(.cs)` | Page principale : Camera2, permissions, délai, enregistrement |
| `Controls/DelayedCameraView.cs` | Contrôle MAUI + handlers par plateforme |
| `Platforms/Android/DelayedCameraSurfaceView.cs` | Buffer circulaire + rendu différé |
| `Platforms/Android/VideoRecordingService.cs` | Encodage H.264 / MP4 |
| `Platforms/Android/CenteredTitle*` | Renderer Shell (titre centré) |
| `Services/LogService.cs` | Journalisation mémoire + fichier |
| `Directory.Build.props` | Sort les fichiers intermédiaires (`obj`) du dossier OneDrive |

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
