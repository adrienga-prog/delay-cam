# GalliDelay Cam

[English version](README.en.md)

Caméra Android (MAUI / .NET 10) à **retard vidéo** : le flux est mis en mémoire
tampon, affiché avec un délai réglable, puis enregistré en MP4 (ralenti possible
selon la cadence).

## Fonctions

- Aperçu différé de 0 à ~15 s (buffer circulaire préalloué, rendu OpenGL ES 2.0).
- Enregistrement H.264 dans `DCIM/Camera/DelayCam_*.mp4`.
- Cadences 30 / 60 / 120 / 240 fps demandées, bornées par le matériel et affichées.
- Journal de diagnostic intégré (afficher / copier / partager).

## Prérequis

- .NET SDK **10.0.405** (`global.json`) + workloads `maui` et `android`
- Android SDK (API 36) et JDK 21
- Appareil Android 7.0+ (arm64) — minimum imposé par Google Play

## Build

```powershell
dotnet build "Delay Cam.csproj" -f net10.0-android          # Debug
dotnet build "Delay Cam.csproj" -f net10.0-android -t:Run   # déploiement
```

Ou F5 dans VS Code / Visual Studio (extension .NET MAUI).

## Publier sur Google Play

```powershell
powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1   # une fois
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1   # à chaque version
```

Voir [`docs/PUBLICATION_GOOGLE_PLAY.md`](docs/PUBLICATION_GOOGLE_PLAY.md).

## Version

Pré-1.0 `0.MINOR.PATCH[-stage.N]`, définie uniquement dans `Directory.Build.props` ;
`versionCode` = `Majeure*10000 + Mineure*100 + Patch`. Historique : [`CHANGELOG.md`](CHANGELOG.md).

## Documentation

- [`docs/DEVELOPPEMENT.md`](docs/DEVELOPPEMENT.md) — architecture, performances, cadences, journaux, F5, Hot Reload, maquette Windows.
- [`docs/PUBLICATION_GOOGLE_PLAY.md`](docs/PUBLICATION_GOOGLE_PLAY.md) — publication Play Store.
- [`docs/privacy.html`](docs/privacy.html) — politique de confidentialité (page publiée).
