# GalliDelay Cam

[Version française](README.md)

Android camera app (MAUI / .NET 10) with **video delay**: the camera stream is
buffered, displayed with an adjustable delay, then recorded to MP4 (slow motion
depending on the capture rate).

## Features

- Delayed preview from 0 to ~15 s (preallocated ring buffer, OpenGL ES 2.0 render).
- H.264 recording to `DCIM/Camera/DelayCam_*.mp4`.
- Requested rates of 30 / 60 / 120 / 240 fps, capped by the device and displayed.
- Built-in diagnostic log (view / copy / share).

## Requirements

- .NET SDK **10.0.405** (`global.json`) + `maui` and `android` workloads
- Android SDK (API 36) and JDK 21
- Android 7.0+ device (arm64) — minimum required by Google Play

## Build

```powershell
dotnet build "Delay Cam.csproj" -f net10.0-android          # Debug
dotnet build "Delay Cam.csproj" -f net10.0-android -t:Run   # deploy
```

Or F5 in VS Code / Visual Studio (.NET MAUI extension).

## Publish to Google Play

```powershell
powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1   # once
powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1   # every release
```

See [`docs/PUBLICATION_GOOGLE_PLAY.md`](docs/PUBLICATION_GOOGLE_PLAY.md) (in French).

## Versioning

Pre-1.0 `0.MINOR.PATCH[-stage.N]`, defined only in `Directory.Build.props`;
`versionCode` = `Major*10000 + Minor*100 + Patch`. History: [`CHANGELOG.md`](CHANGELOG.md).

## Documentation

- [`docs/DEVELOPPEMENT.md`](docs/DEVELOPPEMENT.md) — architecture, performance, capture rates, logs, F5, Hot Reload, Windows mock-up (French).
- [`docs/PUBLICATION_GOOGLE_PLAY.md`](docs/PUBLICATION_GOOGLE_PLAY.md) — Play Store publishing (French).
- [`docs/privacy.html`](docs/privacy.html) — privacy policy (published page, French).
