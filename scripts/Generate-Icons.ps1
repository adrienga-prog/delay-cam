<#
.SYNOPSIS
    Génère les icônes de lancement Android de Delay Cam, exactement comme le projet
    GalliTachymeter.

.DESCRIPTION
    Reprise à l'identique de la méthode du projet tachymètre : PAS d'icône adaptative
    (aucun mipmap-anydpi-v26), uniquement des bitmaps « legacy » référencés par
    android:icon="@mipmap/ic_launcher".

        Platforms\Android\Resources\mipmap-<densité>\ic_launcher.png        thème clair
        Platforms\Android\Resources\mipmap-night-<densité>\ic_launcher.png  thème sombre

    Densités : mdpi 48, hdpi 72, xhdpi 96, xxhdpi 144, xxxhdpi 192 px.
    Le visuel (bbox des pixels opaques de la source) remplit toute l'image, comme les
    ic_launcher.png du tachymètre : c'est le lanceur qui applique son gabarit, de la même
    façon pour les deux thèmes — d'où un rendu cohérent entre clair et sombre.

    Sources : ico\Ico-Clair.png et ico\Ico-Sombre.png (PNG carrés, fond transparent).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\Generate-Icons.ps1
#>
[CmdletBinding()]
param(
    # 1.0 = visuel plein cadre (méthode tachymètre). Une valeur < 1 laisse une marge
    # transparente autour, si un jour il faut désépaissir l'icône.
    [double]$ArtworkScale = 1.0,
    [string]$ResourcesDirectory = 'Platforms\Android\Resources'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$resourcesRoot = Join-Path $root $ResourcesDirectory

$densities = @(
    @{ Name = 'mdpi';    Size = 48 },
    @{ Name = 'hdpi';    Size = 72 },
    @{ Name = 'xhdpi';   Size = 96 },
    @{ Name = 'xxhdpi';  Size = 144 },
    @{ Name = 'xxxhdpi'; Size = 192 }
)

# Découpe la source sur le bbox de son visuel (pixels opaques).
function Get-Artwork([string]$path) {
    $bitmap = [System.Drawing.Bitmap]::FromFile($path)
    $minX = $bitmap.Width; $minY = $bitmap.Height; $maxX = -1; $maxY = -1
    for ($y = 0; $y -lt $bitmap.Height; $y++) {
        for ($x = 0; $x -lt $bitmap.Width; $x++) {
            if ($bitmap.GetPixel($x, $y).A -gt 8) {
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    if ($maxX -lt 0) { throw "Aucun visuel opaque dans $path" }

    $script:sourceRect = New-Object System.Drawing.Rectangle $minX, $minY, ($maxX - $minX + 1), ($maxY - $minY + 1)
    return $bitmap
}

function New-LauncherIcon($artwork, [System.Drawing.Rectangle]$sourceRect, [string]$destination, [int]$size, [double]$scale) {
    $canvas = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($canvas)
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.PixelOffsetMode = 'HighQuality'
    $graphics.SmoothingMode = 'AntiAlias'
    $inner = [int][math]::Round($size * $scale)
    $offset = [int][math]::Floor(($size - $inner) / 2)
    $target = New-Object System.Drawing.Rectangle $offset, $offset, $inner, $inner
    $graphics.DrawImage($artwork, $target, $sourceRect, [System.Drawing.GraphicsUnit]::Pixel)
    $graphics.Dispose()
    $canvas.Save($destination, [System.Drawing.Imaging.ImageFormat]::Png)
    $canvas.Dispose()
}

$themes = @(
    @{ Source = 'ico\Ico-Clair.png';  Folder = 'mipmap-';       Label = 'clair' },
    @{ Source = 'ico\Ico-Sombre.png'; Folder = 'mipmap-night-'; Label = 'sombre' }
)

foreach ($theme in $themes) {
    $sourcePath = Join-Path $root $theme.Source
    if (-not (Test-Path $sourcePath)) { throw "Source introuvable : $sourcePath" }

    Write-Host "Icône $($theme.Label) ($($theme.Source)) :" -ForegroundColor Cyan
    $artwork = Get-Artwork $sourcePath
    $rect = $script:sourceRect

    foreach ($density in $densities) {
        $folder = Join-Path $resourcesRoot ($theme.Folder + $density.Name)
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        $destination = Join-Path $folder 'ic_launcher.png'
        New-LauncherIcon $artwork $rect $destination $density.Size $ArtworkScale
        Write-Host "  $($theme.Folder)$($density.Name)\ic_launcher.png ($($density.Size) px)"
    }

    $artwork.Dispose()
}

# --- Contrôle : chaque bitmap doit contenir le visuel à l'échelle demandée ----------
$checkPath = Join-Path $resourcesRoot 'mipmap-xxxhdpi\ic_launcher.png'
$checkNightPath = Join-Path $resourcesRoot 'mipmap-night-xxxhdpi\ic_launcher.png'
foreach ($path in @($checkPath, $checkNightPath)) {
    if (-not (Test-Path $path)) { throw "Bitmap manquant : $path" }
    $bitmap = [System.Drawing.Bitmap]::FromFile($path)
    $minX = $bitmap.Width; $maxX = -1
    for ($y = 0; $y -lt $bitmap.Height; $y++) {
        for ($x = 0; $x -lt $bitmap.Width; $x++) {
            if ($bitmap.GetPixel($x, $y).A -gt 8) {
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
            }
        }
    }
    $ratio = [math]::Round(($maxX - $minX + 1) / $bitmap.Width, 3)
    $bitmap.Dispose()
    if ([math]::Abs($ratio - $ArtworkScale) -gt 0.02) {
        throw "Bitmap incohérent ($path) : visuel à $ratio au lieu de $ArtworkScale"
    }
    Write-Host ("  contrôle {0} : {1} du cadre" -f (Split-Path $path -Leaf), $ratio) -ForegroundColor Green
}

Write-Host ''
Write-Host "Terminé : ic_launcher.png clair et nuit, 5 densités, visuel à $([math]::Round($ArtworkScale * 100)) % du cadre." -ForegroundColor Green
