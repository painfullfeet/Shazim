<#
.SYNOPSIS  Writes the winget manifests of a published release: dist\winget\<version>\*.yaml
.DESCRIPTION
    Run it after the GitHub release is online: the download address, SHA-256 and date come from it.
    Nothing is sent. To publish, open a pull request on microsoft/winget-pkgs with these files in
    manifests\p\Painfullfeet\Shazim\<version>\
.EXAMPLE   ./winget.ps1                  # latest release
.EXAMPLE   ./winget.ps1 -Version 3.4.0
#>
param([string]$Version)
$ErrorActionPreference = 'Stop'

$id = 'Painfullfeet.Shazim'
$repo = 'https://github.com/painfullfeet/Shazim'
$which = if ($Version) { "tags/v$Version" } else { 'latest' }
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
$release = Invoke-RestMethod "https://api.github.com/repos/painfullfeet/Shazim/releases/$which"
$Version = $release.tag_name.TrimStart('v')

# "--silent" does not exist before 3.3.3: winget would wait forever on the installer window.
if ([version]$Version -lt [version]'3.3.3') { Write-Host "Shazim $Version has no silent install: winget needs 3.3.3 or later." -ForegroundColor Red; exit 1 }

$setup = $release.assets | Where-Object { $_.name -eq "Shazim-Setup-$Version.exe" }
if (-not $setup -or $setup.digest -notmatch '^sha256:[0-9a-f]{64}$') { Write-Host "Shazim-Setup-$Version.exe or its SHA-256 is missing from the release." -ForegroundColor Red; exit 1 }
$sha = $setup.digest.Substring(7).ToUpperInvariant()
$date = ([datetime]$release.published_at).ToString('yyyy-MM-dd')

$out = Join-Path $PSScriptRoot "dist\winget\$Version"
New-Item -ItemType Directory -Force $out | Out-Null

function Write-Manifest([string]$Name, [string]$Type, [string]$Body) {
    $text = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.$Type.1.10.0.schema.json

PackageIdentifier: $id
PackageVersion: $Version
$Body
ManifestType: $Type
ManifestVersion: 1.10.0

"@
    [IO.File]::WriteAllText((Join-Path $out $Name), $text) # UTF-8 without BOM
}

Write-Manifest "$id.yaml" 'version' 'DefaultLocale: en-US'

Write-Manifest "$id.installer.yaml" 'installer' @"
Platform:
- Windows.Desktop
MinimumOSVersion: 10.0.19041.0
InstallerType: exe
Scope: user
InstallModes:
- interactive
- silent
InstallerSwitches:
  Silent: --setup --silent
  SilentWithProgress: --setup --silent
  Interactive: --setup
UpgradeBehavior: install
ProductCode: Shazim
ReleaseDate: $date
Dependencies:
  PackageDependencies:
  - PackageIdentifier: Microsoft.EdgeWebView2Runtime
Installers:
- Architecture: x64
  InstallerUrl: $($setup.browser_download_url)
  InstallerSha256: $sha
"@

Write-Manifest "$id.locale.en-US.yaml" 'defaultLocale' @"
PackageLocale: en-US
Publisher: Painfullfeet
PublisherUrl: https://github.com/painfullfeet
PublisherSupportUrl: $repo/issues
PackageName: Shazim
PackageUrl: $repo
License: GPL-3.0
LicenseUrl: $repo/blob/v$Version/LICENSE
ShortDescription: Free and open-source song recognizer and music player for Windows
Description: Shazim identifies the music playing on your PC or around you, plays the full song, and shows synced lyrics. It also has a library, playlists and radio. Available in English, French, Spanish and German.
Moniker: shazim
Tags:
- lyrics
- music
- music-player
- music-recognition
- open-source
- song-recognition
ReleaseNotesUrl: $($release.html_url)
"@

Write-Host "OK  $out" -ForegroundColor Green
if (Get-Command winget -ErrorAction SilentlyContinue) {
    winget validate --manifest $out
    exit $LASTEXITCODE
}
