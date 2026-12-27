# Builds the signed APK of Kelzik into dist/. Needs a .NET SDK with the "android" workload, the Android SDK, a JDK,
# and the signing key: none of them is in the repository. Losing the key means no update can be installed over the app.
param([string]$Tools = "$PSScriptRoot\..\..\..\..\..\android", [string]$Jdk = $env:JAVA_HOME)
$ErrorActionPreference = 'Stop'
$Tools = (Resolve-Path $Tools).Path
$env:DOTNET_ROOT = "$Tools\dotnet"; $env:DOTNET_MULTILEVEL_LOOKUP = '0'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:KELZIK_KEY = (Get-Content "$Tools\kelzik-signing-key.txt" -Raw).Trim()
& "$Tools\dotnet\dotnet.exe" build "$PSScriptRoot\Phone.csproj" -c Release -nologo -v q "-p:AndroidSdkDirectory=$Tools\sdk" "-p:JavaSdkDirectory=$Jdk" `
    -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$Tools\kelzik-signing-key.keystore" -p:AndroidSigningKeyAlias=kelzik `
    -p:AndroidSigningKeyPass=env:KELZIK_KEY -p:AndroidSigningStorePass=env:KELZIK_KEY
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$dist = New-Item -ItemType Directory -Force "$PSScriptRoot\..\..\..\dist"
$version = ([xml](Get-Content "$PSScriptRoot\Phone.csproj")).SelectSingleNode('//ApplicationDisplayVersion').InnerText
Copy-Item "$PSScriptRoot\bin\Release\net10.0-android\io.github.painfullfeet.kelzik-Signed.apk" "$dist\Kelzik-$version.apk" -Force
