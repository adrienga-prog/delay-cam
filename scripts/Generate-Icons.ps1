<#
.SYNOPSIS
    Prépare toutes les icônes de l'application : sources détourées et mises à l'échelle,
    puis ressources Android de nuit (mipmap-night-*).

.DESCRIPTION
    Une seule commande, une seule échelle :

    1. Détourage — ico\clair.png et ico\sombre.png sont des PNG 24 bits dont le fond est
       noir opaque ; ce fond est rendu transparent (sinon les coins de la vignette
       apparaissent en noir sur le masque du lanceur).
    2. Mise à l'échelle — chaque vignette est inscrite dans le canevas à son échelle
       ($ClairScale / $SombreScale) : la vignette claire, lumineuse, remplit
       visuellement l'icône plus que la sombre et demande donc une valeur plus basse.
       La taille est donc portée par les fichiers : le <MauiIcon> de
       « Delay Cam.csproj » ne redimensionne plus rien.
    3. Icône de nuit — Platforms\Android\Resources\mipmap-night-<densité>\ (appicon.png,
       appicon_round.png, appicon_foreground.png) est généré depuis la variante sombre :
       Android choisit ces ressources quand le système est en thème sombre.

    Fichiers produits :
      ico\appicon_clair.png        icône du thème clair (entrée du <MauiIcon>)
      ico\appicon_sombre.png       icône du thème sombre (source des mipmap-night-*)
      Platforms\Android\Resources\mipmap-night-*\   icônes de nuit Android

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\Generate-Icons.ps1
#>
[CmdletBinding()]
param(
    # Échelle de la vignette CLAIRE (thème clair). Mesuré : les deux vignettes ont la
    # même géométrie (0,94), mais la blanche est très contrastée sur l'ardoise et
    # paraît plus grosse — d'où ces 6 % de moins pour un rendu identique à l'œil.
    [double]$ClairScale = 0.88,
    # Échelle de la vignette SOMBRE (thème sombre), validée sur l'appareil.
    [double]$SombreScale = 0.94,
    [string]$Background = '#455A64',
    [string]$ResourcesDirectory = 'Platforms\Android\Resources'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$canvasSize = 1254   # taille native des sources (clair.png / sombre.png)

# --- Détourage : fond noir -> transparent (remplissage depuis les bords) ---------
$cutoutCode = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class IconCutout
{
    public static int Run(string source, string destination, int threshold)
    {
        using (var original = new Bitmap(source))
        using (var work = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(work))
            {
                g.DrawImage(original, 0, 0, original.Width, original.Height);
            }

            int w = work.Width, h = work.Height;
            BitmapData data = work.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int stride = data.Stride;
            byte[] pixels = new byte[stride * h];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

            Func<int, int, int> maxChannel = (x, y) =>
            {
                int o = (y * stride) + (x * 4);
                return Math.Max(pixels[o + 2], Math.Max(pixels[o + 1], pixels[o]));
            };

            bool[] background = new bool[w * h];
            var queue = new Queue<int>();
            for (int x = 0; x < w; x++)
            {
                if (maxChannel(x, 0) <= threshold) { background[x] = true; queue.Enqueue(x); }
                int bottom = ((h - 1) * w) + x;
                if (maxChannel(x, h - 1) <= threshold) { background[bottom] = true; queue.Enqueue(bottom); }
            }
            for (int y = 0; y < h; y++)
            {
                int left = y * w;
                if (maxChannel(0, y) <= threshold) { background[left] = true; queue.Enqueue(left); }
                int right = (y * w) + (w - 1);
                if (maxChannel(w - 1, y) <= threshold) { background[right] = true; queue.Enqueue(right); }
            }

            int[] dx = { 1, -1, 0, 0 };
            int[] dy = { 0, 0, 1, -1 };
            while (queue.Count > 0)
            {
                int index = queue.Dequeue();
                int x = index % w, y = index / w;
                for (int k = 0; k < 4; k++)
                {
                    int nx = x + dx[k], ny = y + dy[k];
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int neighbour = (ny * w) + nx;
                    if (background[neighbour]) continue;
                    if (maxChannel(nx, ny) <= threshold) { background[neighbour] = true; queue.Enqueue(neighbour); }
                }
            }

            int removed = 0;
            for (int i = 0; i < w * h; i++)
            {
                if (!background[i]) continue;
                pixels[(i * 4) + 3] = 0;
                removed++;
            }

            // Lisière : alpha dégradé sur les pixels sombres collés au fond, pour éviter
            // un contour noir résiduel sur les bords arrondis de la vignette.
            int featherLimit = threshold + 70;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int index = (y * w) + x;
                    if (background[index]) continue;
                    bool touches = false;
                    for (int k = 0; k < 4 && !touches; k++)
                    {
                        int nx = x + dx[k], ny = y + dy[k];
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        if (background[(ny * w) + nx]) touches = true;
                    }
                    if (!touches) continue;
                    int value = maxChannel(x, y);
                    if (value >= featherLimit) continue;
                    int alpha = (int)(((value - threshold) * 255.0) / (featherLimit - threshold));
                    if (alpha < 0) alpha = 0;
                    if (alpha < pixels[(index * 4) + 3]) pixels[(index * 4) + 3] = (byte)alpha;
                }
            }

            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
            work.UnlockBits(data);
            work.Save(destination, ImageFormat.Png);
            return removed;
        }
    }
}
'@

Add-Type -TypeDefinition $cutoutCode -ReferencedAssemblies System.Drawing

function New-Canvas([int]$size) {
    return New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
}

function Initialize-Graphics($graphics) {
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.PixelOffsetMode = 'HighQuality'
    $graphics.SmoothingMode = 'AntiAlias'
}

# Prépare une icône : récupère la vignette (détourage si le fond est opaque), puis
# l'inscrit dans un canevas carré à $scale — la mesure se fait sur la VIGNETTE
# elle-même (bbox des pixels opaques), pas sur le fichier : deux sources ayant des
# marges internes différentes donnent ainsi exactement la même taille d'icône.
function New-AppIcon([string]$source, [string]$destination, [int]$size, [double]$scale) {
    $artworkPath = $source
    $scratch = $null

    # Détourage uniquement si le fichier n'a pas de transparence (PNG 24 bits).
    $probe = [System.Drawing.Bitmap]::FromFile($source)
    $hasAlpha = $false
    for ($y = 0; $y -lt $probe.Height -and -not $hasAlpha; $y += 7) {
        for ($x = 0; $x -lt $probe.Width; $x += 7) {
            if ($probe.GetPixel($x, $y).A -lt 250) { $hasAlpha = $true; break }
        }
    }
    $probe.Dispose()

    if (-not $hasAlpha) {
        $scratch = Join-Path $env:TEMP ("gdcam-cutout-" + [System.IO.Path]::GetFileName($source))
        [IconCutout]::Run($source, $scratch, 60) | Out-Null
        $artworkPath = $scratch
    }

    # Bbox de la vignette (pixels opaques)
    $artwork = [System.Drawing.Bitmap]::FromFile($artworkPath)
    $minX = $artwork.Width; $minY = $artwork.Height; $maxX = -1; $maxY = -1
    for ($y = 0; $y -lt $artwork.Height; $y++) {
        for ($x = 0; $x -lt $artwork.Width; $x++) {
            if ($artwork.GetPixel($x, $y).A -gt 8) {
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    if ($maxX -lt 0) { throw "Vignette introuvable dans $source" }
    $sourceRect = New-Object System.Drawing.Rectangle $minX, $minY, ($maxX - $minX + 1), ($maxY - $minY + 1)

    $canvas = New-Canvas $size
    $graphics = [System.Drawing.Graphics]::FromImage($canvas)
    Initialize-Graphics $graphics
    $inner = [int][math]::Round($size * $scale)
    $offset = [int][math]::Floor(($size - $inner) / 2)
    $destinationRect = New-Object System.Drawing.Rectangle $offset, $offset, $inner, $inner
    $graphics.DrawImage($artwork, $destinationRect, $sourceRect, [System.Drawing.GraphicsUnit]::Pixel)
    $graphics.Dispose()
    $artwork.Dispose()

    $canvas.Save($destination, [System.Drawing.Imaging.ImageFormat]::Png)
    $canvas.Dispose()
    if ($scratch) { Remove-Item -LiteralPath $scratch -Force -ErrorAction SilentlyContinue }
    Write-Host "  $destination (vignette normalisée à $([math]::Round($scale * 100)) % du canevas)"
}

# --- 1 & 2 : icônes claire et sombre, taille portée par le fichier ---------------
Write-Host "Icônes de l'application :" -ForegroundColor Cyan
New-AppIcon (Join-Path $root 'ico\Ico-Clair.png')  (Join-Path $root 'ico\appicon_clair.png')  $canvasSize $ClairScale
New-AppIcon (Join-Path $root 'ico\Ico-Sombre.png') (Join-Path $root 'ico\appicon_sombre.png') $canvasSize $SombreScale


# --- 3 : ressources Android de nuit ---------------------------------------------
$darkIconPath = Join-Path $root 'ico\appicon_sombre.png'
$darkIcon = [System.Drawing.Image]::FromFile($darkIconPath)
$backgroundColor = [System.Drawing.ColorTranslator]::FromHtml($Background)
$brush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]$backgroundColor)
$resourcesRoot = Join-Path $root $ResourcesDirectory

$densities = @(
    @{ Name = 'mdpi';    Legacy = 48;  Layer = 108 },
    @{ Name = 'hdpi';    Legacy = 72;  Layer = 162 },
    @{ Name = 'xhdpi';   Legacy = 96;  Layer = 216 },
    @{ Name = 'xxhdpi';  Legacy = 144; Layer = 324 },
    @{ Name = 'xxxhdpi'; Legacy = 192; Layer = 432 }
)

Write-Host ''
Write-Host 'Icônes de nuit (ressources Android) :' -ForegroundColor Cyan

foreach ($density in $densities) {
    $folder = Join-Path $resourcesRoot ("mipmap-night-" + $density.Name)
    New-Item -ItemType Directory -Path $folder -Force | Out-Null

    # Couche avant de l'icône adaptative : 108 dp, fond transparent. Aucune échelle
    # supplémentaire : la vignette est déjà dimensionnée dans le fichier.
    $layer = New-Canvas $density.Layer
    $graphics = [System.Drawing.Graphics]::FromImage($layer)
    Initialize-Graphics $graphics
    $graphics.DrawImage($darkIcon, 0, 0, $density.Layer, $density.Layer)
    $graphics.Dispose()
    $layer.Save((Join-Path $folder 'appicon_foreground.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $layer.Dispose()

    # Icône « legacy » (Android 7) : fond plein + vignette
    $legacy = New-Canvas $density.Legacy
    $graphics = [System.Drawing.Graphics]::FromImage($legacy)
    Initialize-Graphics $graphics
    $graphics.FillRectangle($brush, 0, 0, $density.Legacy, $density.Legacy)
    $graphics.DrawImage($darkIcon, 0, 0, $density.Legacy, $density.Legacy)
    $graphics.Dispose()
    $legacy.Save((Join-Path $folder 'appicon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $legacy.Dispose()

    # Idem, découpé en cercle (android:roundIcon)
    $round = New-Canvas $density.Legacy
    $graphics = [System.Drawing.Graphics]::FromImage($round)
    Initialize-Graphics $graphics
    $clip = New-Object System.Drawing.Drawing2D.GraphicsPath
    $clip.AddEllipse(0, 0, $density.Legacy - 1, $density.Legacy - 1)
    $graphics.SetClip($clip)
    $graphics.FillRectangle($brush, 0, 0, $density.Legacy, $density.Legacy)
    $graphics.DrawImage($darkIcon, 0, 0, $density.Legacy, $density.Legacy)
    $graphics.Dispose()
    $clip.Dispose()
    $round.Save((Join-Path $folder 'appicon_round.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $round.Dispose()

    Write-Host "  mipmap-night-$($density.Name) : appicon.png ($($density.Legacy) px), appicon_round.png, appicon_foreground.png ($($density.Layer) px)"
}

$darkIcon.Dispose()
$brush.Dispose()

Write-Host ''
Write-Host "Terminé : vignette claire à $([math]::Round($ClairScale * 100)) %, vignette sombre à $([math]::Round($SombreScale * 100)) % du canevas (fond $Background)." -ForegroundColor Green


# --- Contrôle final : la couche de nuit doit avoir la même échelle que la claire ----
# (une régénération partielle a déjà laissé une icône de nuit à l'ancienne échelle)
$checkPath = Join-Path $resourcesRoot 'mipmap-night-xxxhdpi\appicon_foreground.png'
if (Test-Path $checkPath) {
    $check = [System.Drawing.Bitmap]::FromFile($checkPath)
    $checkMinX = $check.Width
    $checkMaxX = -1
    for ($y = 0; $y -lt $check.Height; $y++) {
        for ($x = 0; $x -lt $check.Width; $x++) {
            if ($check.GetPixel($x, $y).A -gt 8) {
                if ($x -lt $checkMinX) { $checkMinX = $x }
                if ($x -gt $checkMaxX) { $checkMaxX = $x }
            }
        }
    }
    $checkRatio = [math]::Round(($checkMaxX - $checkMinX + 1) / $check.Width, 3)
    $check.Dispose()
    if ([math]::Abs($checkRatio - $SombreScale) -gt 0.02) {
        throw "Icône de nuit incohérente : $checkRatio au lieu de $SombreScale — relancer le script (ressources non régénérées)."
    }
    Write-Host "Contrôle : icône de nuit à $([math]::Round($checkRatio * 100, 1)) % du canevas — cohérente avec $SombreScale attendu." -ForegroundColor Green
}

