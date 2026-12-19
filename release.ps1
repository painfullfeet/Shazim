<#
.SYNOPSIS  Builds the release installer: dist\Shazim-Setup-<version>.exe
.DESCRIPTION
    One self-contained, single-file executable (no .NET needed on the target PC).
    Not compressed: the window shows in ~1.5 s instead of ~2.5 s (measured), for a bigger file.
    Named Shazim-Setup*.exe it opens the installer; once installed it is Shazim itself.
    Also writes a SHA-256 checksum next to it.
.PARAMETER SignedExe
    An executable already signed (Authenticode) by the "Sign release" workflow: it is used as is instead of
    building a new one, then the portable .zip, SHA256SUMS.txt and its update signature are made from it.
#>
param([string]$SignedExe)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\scripts\common.ps1"

[xml]$proj = Get-Content $appProject
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
$dist = Join-Path $root 'dist'
$staging = Join-Path $env:TEMP "shazim-release-$PID"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }

New-Item -ItemType Directory -Force $dist | Out-Null
$setup = Join-Path $dist "Shazim-Setup-$version.exe"

if ($SignedExe) {
    # The checksums must describe the signed file: signing changes the bytes.
    $sig = Get-AuthenticodeSignature $SignedExe
    if ($sig.Status -ne 'Valid') { Write-Host "No valid signature on $SignedExe ($($sig.Status))." -ForegroundColor Red; exit 1 }
    $fileVersion = (Get-Item $SignedExe).VersionInfo.ProductVersion
    if ($fileVersion -notmatch "^$([regex]::Escape($version))(\+|$)") { Write-Host "$SignedExe is version $fileVersion, not $version." -ForegroundColor Red; exit 1 }
    Write-Host "Using the signed executable ($($sig.SignerCertificate.Subject))" -ForegroundColor Cyan
    Copy-Item $SignedExe $setup -Force
} else {
    Write-Host "Building Shazim $version (single file, win-x64)..." -ForegroundColor Cyan
    & $dotnet publish $appProject -c Release -r win-x64 --self-contained true -o $staging -nologo -v q `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=false `
        -p:PublishReadyToRun=true `
        -p:DebugType=none `
        -p:GenerateDocumentationFile=false
    if ($LASTEXITCODE -ne 0) { Write-Host "Publish failed." -ForegroundColor Red; exit $LASTEXITCODE }

    Copy-Item (Join-Path $staging 'Shazim.exe') $setup -Force
    Remove-Item $staging -Recurse -Force
}

# Portable .zip: the same exe named Shazim.exe, plus "portable.txt" that keeps every file
# (settings, library, cache, downloaded songs) inside the folder. See issue #7.
$portableDir = Join-Path $env:TEMP "shazim-portable-$PID"
if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force }
New-Item -ItemType Directory -Force $portableDir | Out-Null
Copy-Item $setup (Join-Path $portableDir 'Shazim.exe')
@"
Shazim $version - portable version / version portable

EN  Unzip anywhere (USB stick, D:\Apps\Shazim...) and run Shazim.exe.
    Settings, library, cache and downloaded songs stay in this folder ("Data" and "Music").
    Nothing is written to %LOCALAPPDATA%. Updates replace Shazim.exe in place.
    Delete this file to turn the portable mode off.

FR  Decompressez n'importe ou (cle USB, D:\Apps\Shazim...) et lancez Shazim.exe.
    Reglages, bibliotheque, cache et morceaux telecharges restent dans ce dossier ("Data" et "Music").
    Rien n'est ecrit dans %LOCALAPPDATA%. Les mises a jour remplacent Shazim.exe sur place.
    Supprimez ce fichier pour desactiver le mode portable.
"@ | Set-Content (Join-Path $portableDir 'portable.txt') -Encoding utf8
$zip = Join-Path $dist "Shazim-$version-portable-x64.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $portableDir '*') -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $portableDir -Recurse -Force

$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
@("$hash  $(Split-Path $setup -Leaf)", "$zipHash  $(Split-Path $zip -Leaf)") | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
Write-Host "OK  $zip  ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)" -ForegroundColor Green
$mb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "OK  $setup  ($mb MB)" -ForegroundColor Green
Write-Host "SHA-256  $hash"

# Sign the checksums with the release key. The app refuses updates without a valid signature.
# The private key lives outside the repository (back it up!); override with $env:SHAZIM_SIGNING_KEY.
$key = if ($env:SHAZIM_SIGNING_KEY) { $env:SHAZIM_SIGNING_KEY } else { Join-Path $env:APPDATA 'Shazim-Release\update-signing-key.pem' }
$sums = Join-Path $dist 'SHA256SUMS.txt'
Remove-Item "$sums.sig" -ErrorAction SilentlyContinue
if (Test-Path $key) {
    $signer = Join-Path $root 'tools\ReleaseSigner\ReleaseSigner.csproj'
    & $dotnet run --project $signer -c Release -- sign $key $sums | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host "Signing failed." -ForegroundColor Red; exit 1 }
    Write-Host "Signed   SHA256SUMS.txt.sig" -ForegroundColor Green
} elseif ($env:CI) {
    Write-Host "No signing key on CI: build only, not publishable." -ForegroundColor Yellow
} else {
    Write-Host "Signing key not found ($key): this build cannot be published as an update." -ForegroundColor Red
    exit 1
}
