<#
.SYNOPSIS
    Génère les icônes Android « nuit » (mipmap-night-*) à partir de la variante sombre.

.DESCRIPTION
    Android résout les ressources avec le qualificatif `night` quand le système est en
    thème sombre. En fournissant :

        mipmap-night-<densité>\appicon.png            icône « legacy » (Android 7)
        mipmap-night-<densité>\appicon_round.png      idem, découpée en cercle
        mipmap-night-<densité>\appicon_foreground.png couche avant de l'icône adaptative

    le lanceur affiche automatiquement l'icône sombre en mode sombre, et l'icône claire
    sinon — sans changer d'ApplicationId ni de versionCode.

    Les fichiers reproduisent exactement ce que fabrique Resizetizer pour la variante
    claire (voir le <MauiIcon> de « Delay Cam.csproj » : ForegroundScale 0,55 et
    Color #455A64) :
      - appicon.png / appicon_round.png : 48 / 72 / 96 / 144 / 192 px, fond uni,
        vignette à 55 % ;
      - appicon_foreground.png : 108 / 162 / 216 / 324 / 432 px (108 dp),
        fond transparent, vignette à 55 % centrée.

    ATTENTION : $ForegroundScale doit rester identique au ForegroundScale du
    <MauiIcon> de « Delay Cam.csproj », sinon les icônes claire et sombre n'ont pas la
    même taille à l'écran.

    Relancer le script après toute modification de ico\appicon_sombre.png,
    de ForegroundScale ou de la couleur de fond.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\Generate-NightIcons.ps1
#>
[CmdletBinding()]
param(
    [string]$Source = 'ico\appicon_sombre.png',
    [double]$ForegroundScale = 0.55,
    [string]$Background = '#455A64',
    [string]$ResourcesDirectory = 'Platforms\Android\Resources'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$sourcePath = if ([System.IO.Path]::IsPathRooted($Source)) { $Source } else { Join-Path $root $Source }
if (-not (Test-Path $sourcePath)) { throw "Source introuvable : $sourcePath" }

$resourcesRoot = if ([System.IO.Path]::IsPathRooted($ResourcesDirectory)) { $ResourcesDirectory } else { Join-Path $root $ResourcesDirectory }

$densities = @(
    @{ Name = 'mdpi';    Legacy = 48;  Layer = 108 },
    @{ Name = 'hdpi';    Legacy = 72;  Layer = 162 },
    @{ Name = 'xhdpi';   Legacy = 96;  Layer = 216 },
    @{ Name = 'xxhdpi';  Legacy = 144; Layer = 324 },
    @{ Name = 'xxxhdpi'; Legacy = 192; Layer = 432 }
)

$image = [System.Drawing.Image]::FromFile($sourcePath)
# Attention : PowerShell ne distingue pas la casse — cette variable ne peut pas
# s'appeler $background (elle écraserait le paramètre [string]$Background).
$backgroundColor = [System.Drawing.ColorTranslator]::FromHtml($Background)
$brush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]$backgroundColor)

function New-Canvas([int]$size) {
    return New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
}

function Initialize-Graphics($graphics) {
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.PixelOffsetMode = 'HighQuality'
    $graphics.SmoothingMode = 'AntiAlias'
}

function Draw-Artwork($graphics, [int]$size, [double]$scale) {
    $inner = [int][math]::Round($size * $scale)
    $offset = [int][math]::Floor(($size - $inner) / 2)
    $graphics.DrawImage($image, $offset, $offset, $inner, $inner)
}

foreach ($density in $densities) {
    $folder = Join-Path $resourcesRoot ("mipmap-night-" + $density.Name)
    New-Item -ItemType Directory -Path $folder -Force | Out-Null

    # --- Couche avant de l'icône adaptative (108 dp, fond transparent) ---------
    $layer = New-Canvas $density.Layer
    $graphics = [System.Drawing.Graphics]::FromImage($layer)
    Initialize-Graphics $graphics
    Draw-Artwork $graphics $density.Layer $ForegroundScale
    $graphics.Dispose()
    $layer.Save((Join-Path $folder 'appicon_foreground.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $layer.Dispose()

    # --- Icône « legacy » (Android 7) ------------------------------------------
    $legacy = New-Canvas $density.Legacy
    $graphics = [System.Drawing.Graphics]::FromImage($legacy)
    Initialize-Graphics $graphics
    $graphics.FillRectangle($brush, 0, 0, $density.Legacy, $density.Legacy)
    Draw-Artwork $graphics $density.Legacy $ForegroundScale
    $graphics.Dispose()
    $legacy.Save((Join-Path $folder 'appicon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $legacy.Dispose()

    # --- Idem, découpé en cercle (android:roundIcon) ---------------------------
    $round = New-Canvas $density.Legacy
    $graphics = [System.Drawing.Graphics]::FromImage($round)
    Initialize-Graphics $graphics
    $clip = New-Object System.Drawing.Drawing2D.GraphicsPath
    $clip.AddEllipse(0, 0, $density.Legacy - 1, $density.Legacy - 1)
    $graphics.SetClip($clip)
    $graphics.FillRectangle($brush, 0, 0, $density.Legacy, $density.Legacy)
    Draw-Artwork $graphics $density.Legacy $ForegroundScale
    $graphics.Dispose()
    $clip.Dispose()
    $round.Save((Join-Path $folder 'appicon_round.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $round.Dispose()

    Write-Host "  mipmap-night-$($density.Name) : appicon.png ($($density.Legacy) px), appicon_round.png, appicon_foreground.png ($($density.Layer) px)"
}

$image.Dispose()
$brush.Dispose()

Write-Host ''
Write-Host "Icônes de nuit générées depuis $sourcePath" -ForegroundColor Green
Write-Host "  vignette à $([math]::Round($ForegroundScale * 100)) %, fond $Background"
