<#
.SYNOPSIS
    Crée la clé d'upload Android (Google Play) et le fichier Signing.props associé.

.DESCRIPTION
    Génère un magasin de clés PKCS12 (RSA 4096, validité 30 ans) puis écrit
    Signing.props à la racine du projet : Delay Cam.csproj l'importe
    automatiquement pour signer les builds Android Release.

    À exécuter UNE SEULE FOIS. Le magasin de clés et les mots de passe doivent
    être sauvegardés hors du dépôt et hors OneDrive : sans eux, plus aucune mise
    à jour ne peut être publiée (une réinitialisation de la clé d'upload reste
    possible dans la Play Console, mais elle est lente).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1

.EXAMPLE
    # Non interactif (CI ou script) : mots de passe passés en paramètres.
    powershell -ExecutionPolicy Bypass -File scripts\New-AndroidKeystore.ps1 `
        -StorePass 'monMotDePasse' -KeyPass 'monMotDePasse'
#>
[CmdletBinding()]
param(
    [string]$Alias = 'gallidelay-upload',
    [string]$KeyStore = 'secrets\upload.keystore',
    [int]$ValidityDays = 10950,   # 30 ans (Google recommande > 25 ans)
    [string]$DName = 'CN=GalliDelay Cam, OU=Android, O=Galli, C=FR',
    [string]$StorePass,
    [string]$KeyPass,
    [string]$KeyTool,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot

function Resolve-ProjectPath([string]$path) {
    if ([System.IO.Path]::IsPathRooted($path)) { return $path }
    return (Join-Path $root $path)
}

function Find-KeyTool {
    $candidates = New-Object System.Collections.Generic.List[string]

    if ($env:JAVA_HOME) {
        $candidates.Add((Join-Path $env:JAVA_HOME 'bin\keytool.exe'))
    }

    $searchRoots = @(
        'C:\Program Files\Android',
        'C:\Program Files\Java',
        'C:\Program Files\Eclipse Adoptium',
        'C:\Program Files\Microsoft',
        (Join-Path $env:LOCALAPPDATA 'Programs')
    )
    foreach ($searchRoot in $searchRoots) {
        if (Test-Path $searchRoot) {
            Get-ChildItem $searchRoot -Recurse -Filter 'keytool.exe' -ErrorAction SilentlyContinue |
                ForEach-Object { $candidates.Add($_.FullName) }
        }
    }

    $onPath = Get-Command 'keytool.exe' -ErrorAction SilentlyContinue
    if ($onPath) { $candidates.Add($onPath.Source) }

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) { return $candidate }
    }

    throw "keytool.exe introuvable. Installez un JDK 21 (Android Studio ou le JDK du SDK Android) puis relancez, ou indiquez le chemin avec -KeyTool."
}

function Read-Password([string]$prompt) {
    $secure = Read-Host -AsSecureString $prompt
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try {
        return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    }
    finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
    }
}

# keytool écrit ses messages sur la sortie d'erreur. Selon la façon dont le script
# est appelé (sortie redirigée ou non), PowerShell 5.1 peut les convertir en erreurs
# (NativeCommandError) alors que le code de sortie vaut 0 : on les isole ici.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $exe @arguments 2>&1
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    foreach ($line in $output) { Write-Host $line }
    return $exitCode
}

$keyStorePath = Resolve-ProjectPath $KeyStore

if (Test-Path $keyStorePath) {
    if (-not $Force) {
        throw "Le magasin de clés existe déjà : $keyStorePath`nUtilisez -Force pour le régénérer (les mises à jour Play existantes deviendraient alors impossibles avec l'ancienne clé)."
    }

    # keytool refuse de regénérer un alias déjà présent : on repart d'un fichier neuf.
    Remove-Item -LiteralPath $keyStorePath -Force
    Write-Host "Ancien magasin de clés supprimé (regénération demandée)."
}

if ($KeyTool) {
    if (-not (Test-Path $KeyTool)) { throw "keytool.exe introuvable : $KeyTool" }
}
else {
    $KeyTool = Find-KeyTool
}
Write-Host "keytool : $KeyTool"

if (-not $StorePass) {
    $StorePass = Read-Password 'Mot de passe du magasin de clés (6 caractères minimum)'
}
if (-not $KeyPass) {
    $KeyPass = Read-Password 'Mot de passe de la clé (Entrée = identique au magasin)'
    if (-not $KeyPass) { $KeyPass = $StorePass }
}

if ($StorePass.Length -lt 6) { throw 'Le mot de passe du magasin doit contenir au moins 6 caractères (exigence keytool).' }
if ($KeyPass.Length -lt 6) { throw 'Le mot de passe de la clé doit contenir au moins 6 caractères (exigence keytool).' }

$keyStoreDirectory = Split-Path -Parent $keyStorePath
if ($keyStoreDirectory -and -not (Test-Path $keyStoreDirectory)) {
    New-Item -ItemType Directory -Path $keyStoreDirectory -Force | Out-Null
}

Write-Host "Création du magasin de clés : $keyStorePath"
$keytoolExit = Invoke-Native $KeyTool @(
    '-genkeypair', '-v',
    '-storetype', 'PKCS12',
    '-keystore', $keyStorePath,
    '-alias', $Alias,
    '-keyalg', 'RSA',
    '-keysize', '4096',
    '-validity', "$ValidityDays",
    '-storepass', $StorePass,
    '-keypass', $KeyPass,
    '-dname', $DName
)

if ($keytoolExit -ne 0) {
    throw "keytool a échoué (code $keytoolExit)."
}

# Vérification : la clé doit être lisible et l'alias présent.
$verifyExit = Invoke-Native $KeyTool @('-list', '-keystore', $keyStorePath, '-storepass', $StorePass, '-alias', $Alias)
if ($verifyExit -ne 0) {
    throw "La vérification du magasin de clés a échoué (code $verifyExit)."
}

# --- Génération de Signing.props (lu par Delay Cam.csproj) -------------------
$propsPath = Join-Path $root 'Signing.props'
$escapedStorePass = [System.Security.SecurityElement]::Escape($StorePass)
$escapedKeyPass = [System.Security.SecurityElement]::Escape($KeyPass)
$escapedAlias = [System.Security.SecurityElement]::Escape($Alias)
$escapedKeyStore = [System.Security.SecurityElement]::Escape($keyStorePath)

$propsTemplate = @'
<Project>

    <!--
        GÉNÉRÉ par scripts\New-AndroidKeystore.ps1 le {0}.
        Contient les mots de passe de la clé d'upload : fichier ignoré par Git.
        Ne jamais committer, ne jamais copier dans un dossier partagé.
    -->
    <PropertyGroup Condition="$(TargetFramework.Contains('-android')) And '$(Configuration)' == 'Release'">
        <AndroidKeyStore>true</AndroidKeyStore>
        <AndroidSigningKeyStore>{1}</AndroidSigningKeyStore>
        <AndroidSigningKeyAlias>{2}</AndroidSigningKeyAlias>
        <AndroidSigningStorePass>{3}</AndroidSigningStorePass>
        <AndroidSigningKeyPass>{4}</AndroidSigningKeyPass>
    </PropertyGroup>

</Project>
'@

$generatedAt = Get-Date -Format 'yyyy-MM-dd HH:mm'
$propsContent = $propsTemplate -f $generatedAt, $escapedKeyStore, $escapedAlias, $escapedStorePass, $escapedKeyPass
Set-Content -Path $propsPath -Value $propsContent -Encoding UTF8

Write-Host ''
Write-Host 'Terminé.' -ForegroundColor Green
Write-Host "  Magasin de clés : $keyStorePath"
Write-Host "  Alias           : $Alias"
Write-Host "  Configuration   : $propsPath"
Write-Host ''
Write-Host 'À FAIRE MAINTENANT (sinon les prochaines publications seront impossibles) :' -ForegroundColor Yellow
Write-Host '  1. sauvegarder le fichier .keystore ET les deux mots de passe'
Write-Host '     (gestionnaire de mots de passe + copie hors du PC) ;'
Write-Host '  2. noter l''alias (redemandé pour chaque mise à jour) ;'
Write-Host '  3. construire le bundle :'
Write-Host '     powershell -ExecutionPolicy Bypass -File scripts\Build-AndroidBundle.ps1'

