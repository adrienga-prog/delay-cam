<#
.SYNOPSIS
    Produit le bundle Android (.aab) signé, prêt à être déposé sur Google Play.

.DESCRIPTION
    Prérequis : Signing.props + magasin de clés (voir scripts\New-AndroidKeystore.ps1).

    Le script :
      1. vérifie que la configuration de signature est présente et cohérente ;
      2. lit la version dans Directory.Build.props (source de vérité) et calcule
         le versionCode attendu (Majeure*10000 + Mineure*100 + Patch) ;
      3. lance « dotnet publish -f net10.0-android -c Release » (bundle AAB) ;
      4. copie le .aab dans artifacts\ sous un nom explicite ;
      5. affiche versionName / versionCode / targetSdk lus dans le manifeste généré.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1

.EXAMPLE
    # Mise a jour d'une app deja publiee dont le versionCode est plus eleve
    # (le nouveau code doit etre superieur au dernier envoye a Play).
    powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1 -VersionCode 1024
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$OutputDirectory = 'artifacts',
    [string]$VersionCode
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'Delay Cam.csproj'
$signingProps = Join-Path $root 'Signing.props'

if (-not (Test-Path $project)) { throw "Projet introuvable : $project" }

if (-not (Test-Path $signingProps)) {
    throw "Signing.props est absent : le bundle serait signé avec la clé de débogage et refusé par Google Play.`nLancez d'abord : powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1"
}

[xml]$signing = Get-Content -Path $signingProps -Raw
$keyStorePath = $null
foreach ($group in $signing.Project.PropertyGroup) {
    if ($group.AndroidSigningKeyStore) { $keyStorePath = $group.AndroidSigningKeyStore; break }
}
if (-not $keyStorePath) { throw "Signing.props ne définit pas AndroidSigningKeyStore." }
if (-not (Test-Path $keyStorePath)) { throw "Magasin de clés introuvable : $keyStorePath (voir Signing.props)." }

# --- Version : source de vérité = Directory.Build.props -----------------------
$buildProps = Get-Content -Path (Join-Path $root 'Directory.Build.props') -Raw

function Get-BuildProperty([string]$name) {
    if ($buildProps -match "<$name>\s*([^<]+?)\s*</$name>") { return $matches[1] }
    return $null
}

$major = [int](Get-BuildProperty 'AppVersionMajor')
$minor = [int](Get-BuildProperty 'AppVersionMinor')
$patch = [int](Get-BuildProperty 'AppVersionPatch')
$stage = Get-BuildProperty 'AppVersionStage'
$stageNumber = Get-BuildProperty 'AppVersionStageNumber'

$versionName = "$major.$minor.$patch"
if ($stage) { $versionName = "$versionName-$stage.$stageNumber" }
$buildVersionCode = ($major * 10000) + ($minor * 100) + $patch
$publishArguments = @(
    $project,
    '-f', 'net10.0-android',
    '-c', $Configuration,
    '-p:AndroidPackageFormat=aab'
)

# Attention : PowerShell ne distingue pas la casse, la variable calculée ne doit donc
# pas s'appeler $versionCode (elle écraserait le paramètre $VersionCode).
if ($VersionCode) {
    $forced = 0
    if (-not [int]::TryParse($VersionCode, [ref]$forced) -or $forced -le 0) {
        throw "-VersionCode doit être un entier positif (reçu : '$VersionCode')."
    }

    $buildVersionCode = $forced
    $publishArguments += "-p:AppVersionCodeOverride=$forced"
    Write-Warning "versionCode forcé à $forced (AppVersionCodeOverride). Il doit être strictement supérieur à celui déjà publié sur Google Play."
}

Write-Host "Version : $versionName (versionCode $buildVersionCode)" -ForegroundColor Cyan

# --- Invalidation du manifeste ------------------------------------------------
# Le SDK Android ne régénère pas le manifeste fusionné — donc ni versionCode ni
# versionName — si aucun fichier déclaré en entrée du build ne change. Sans cette
# ligne, un bundle peut être produit avec la version de la build précédente (Play
# refuse alors le versionCode comme « déjà utilisé »). Rafraîchir l'horodatage du
# manifeste source force la régénération : le contenu du fichier reste identique.
$manifestSource = Join-Path $root 'Platforms\Android\AndroidManifest.xml'
if (Test-Path $manifestSource) {
    (Get-Item -LiteralPath $manifestSource).LastWriteTime = Get-Date
}

# --- Build du bundle ----------------------------------------------------------
& dotnet publish @publishArguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish a échoué (code $LASTEXITCODE)." }

# --- Récupération du bundle produit ------------------------------------------
$searchDirectories = @(
    (Join-Path $root "bin\$Configuration\net10.0-android\publish"),
    (Join-Path $root "bin\$Configuration\net10.0-android")
)

$bundle = $null
foreach ($directory in $searchDirectories) {
    if (-not (Test-Path $directory)) { continue }
    $candidate = Get-ChildItem $directory -Filter '*.aab' -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($candidate) { $bundle = $candidate; break }
}

if (-not $bundle) { throw "Aucun .aab produit : vérifiez la sortie de dotnet publish." }

$outputRoot = $OutputDirectory
if (-not [System.IO.Path]::IsPathRooted($outputRoot)) { $outputRoot = Join-Path $root $outputRoot }
if (-not (Test-Path $outputRoot)) { New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null }

$packageName = 'GalliDelayCam'
$outputPath = Join-Path $outputRoot "$packageName-$versionName-vc$buildVersionCode.aab"
Copy-Item -Path $bundle.FullName -Destination $outputPath -Force

# --- Contrôles lisibles dans le manifeste généré ------------------------------
$manifestCandidates = @(
    (Join-Path $env:LOCALAPPDATA "DelayCam\obj\Delay Cam\$Configuration\net10.0-android\android\manifest\AndroidManifest.xml"),
    (Join-Path $root "obj\$Configuration\net10.0-android\android\manifest\AndroidManifest.xml")
)
$manifest = $manifestCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

Write-Host ''
Write-Host 'Bundle prêt :' -ForegroundColor Green
Write-Host "  $outputPath"
Write-Host ("  {0:N1} Mo" -f ($bundle.Length / 1MB))
Write-Host "  versionName $versionName / versionCode $buildVersionCode"

if ($manifest) {
    $manifestText = Get-Content -Path $manifest -Raw
    $targetSdk = if ($manifestText -match 'targetSdkVersion="(\d+)"') { $matches[1] } else { '?' }
    $minSdk = if ($manifestText -match 'minSdkVersion="(\d+)"') { $matches[1] } else { '?' }
    $builtCode = if ($manifestText -match 'versionCode="(\d+)"') { $matches[1] } else { '?' }
    $builtName = if ($manifestText -match 'versionName="([^"]+)"') { $matches[1] } else { '?' }

    Write-Host "  manifeste : versionCode=$builtCode, versionName=$builtName, minSdk=$minSdk, targetSdk=$targetSdk"

    if ($builtCode -ne [string]$buildVersionCode) {
        throw "Le bundle contient le versionCode $builtCode au lieu de $buildVersionCode : il serait refusé par Google Play (ou remplacerait la mauvaise version).`nRelancez après un nettoyage : dotnet clean `"$project`" -f net10.0-android -c $Configuration"
    }
}
else {
    Write-Warning 'Manifeste généré introuvable : contrôles de version ignorés.'
}

# --- Symboles natifs pour Google Play -----------------------------------------
# Sans ce zip, Play affiche à chaque envoi : « Cet App Bundle contient du code natif,
# et vous n'avez pas importé de symboles de débogage ». On rassemble les .so NON
# strippés produits par le build, dans l'arborescence attendue par Play :
#   <abi>/libaot-<Assembly>.dll.so   (android-<abi>\aot\*.dll.so)
#   <abi>/libassembly-store.so, libxamarin-app.so, libxamarin-app.dbg.so…
#                                     (app_shared_libraries\<abi>\*.so)
# Les bibliothèques du runtime (libmonodroid.so, libmonosgen-2.0.so, libSystem.*.Native)
# viennent des packs .NET déjà strippés : Play associe ce qu'il peut, le zip partiel
# reste accepté.
$objRoot = Join-Path $env:LOCALAPPDATA "DelayCam\obj\Delay Cam\$Configuration\net10.0-android"
$abiMap = [ordered]@{ 'arm64-v8a' = 'android-arm64'; 'x86_64' = 'android-x64' }

$symbolsZip = Join-Path $outputRoot "$packageName-$versionName-vc$buildVersionCode-native-symbols.zip"
if (Test-Path $symbolsZip) { Remove-Item -LiteralPath $symbolsZip -Force }

$symbolsStage = Join-Path $env:TEMP "delaycam-symbols-$buildVersionCode"
if (Test-Path $symbolsStage) { Remove-Item -LiteralPath $symbolsStage -Recurse -Force }
New-Item -ItemType Directory -Path $symbolsStage | Out-Null

$symbolCount = 0
foreach ($abi in $abiMap.Keys) {
    $abiTarget = Join-Path $symbolsStage $abi
    New-Item -ItemType Directory -Path $abiTarget -Force | Out-Null

    $aotDir = Join-Path (Join-Path $objRoot $abiMap[$abi]) 'aot'
    if (Test-Path $aotDir) {
        Get-ChildItem $aotDir -Filter '*.so' -File | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $abiTarget ("libaot-" + $_.Name)) -Force
            $symbolCount++
        }
    }

    $sharedDir = Join-Path $objRoot "app_shared_libraries\$abi"
    if (Test-Path $sharedDir) {
        Get-ChildItem $sharedDir -Filter '*.so' -File | ForEach-Object {
            # Play associe les symboles aux bibliothèques livrées : le nom doit garder le
            # préfixe « lib » (ex. assembly-store.so → libassembly-store.so).
            $targetName = if ($_.Name.StartsWith('lib')) { $_.Name } else { 'lib' + $_.Name }
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $abiTarget $targetName) -Force
            $symbolCount++
        }
    }
}

if ($symbolCount -gt 0) {
    Compress-Archive -Path (Join-Path $symbolsStage '*') -DestinationPath $symbolsZip -CompressionLevel Optimal
    Write-Host ''
    Write-Host 'Symboles natifs prêts :' -ForegroundColor Green
    Write-Host "  $symbolsZip"
    Write-Host ("  {0} fichiers .so, {1:N1} Mo" -f $symbolCount, ((Get-Item $symbolsZip).Length / 1MB))
}
else {
    Write-Warning "Aucun symbole natif trouvé ($objRoot) : rien à importer sur Play."
}

Remove-Item -LiteralPath $symbolsStage -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
Write-Host 'Dépôt sur Google Play :' -ForegroundColor Yellow
Write-Host '  Play Console > votre application > Tests > Test interne (ou Production)'
Write-Host '  > Créer une release > Importer le .aab ci-dessus > Notes de version > Déployer.'
Write-Host ''
Write-Host 'Sur la même page de release, en bas :'
Write-Host '  - « Symboles de débogage natif »  : importer le .zip ci-dessus'
Write-Host '  - « Fichier de désobscurcissement » : sans objet (R8 n''obfusque pas le code .NET)'
Write-Host ''
Write-Host 'Le versionCode ci-dessus doit être strictement supérieur à celui déjà publié.'
Write-Host 'Détails : docs\PUBLICATION_GOOGLE_PLAY.md'
