$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
$buildRoot = Join-Path $projectRoot '.build'
New-Item -ItemType Directory -Force $buildRoot | Out-Null
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (!$dotnet -and $env:DOTNET_ROOT) { $dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe' }
if (!$dotnet -or !(Test-Path $dotnet)) { throw 'Bitte .NET SDK 10 installieren und dotnet zum PATH hinzufügen.' }
$env:DOTNET_ROOT = Split-Path $dotnet
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_ROLL_FORWARD = 'LatestMajor'
$wix = Join-Path $buildRoot 'tools/wix-4.0.6/tools/net6.0/any/wix.dll'
$wixBal = Join-Path $buildRoot 'tools/wixtoolset.bal.wixext-4.0.6/wixext4/WixToolset.Bal.wixext.dll'
function Install-WixPackage([string]$id,[string]$hash,[string]$requiredFile) {
    if (Test-Path -LiteralPath $requiredFile) { return }
    $destination = Join-Path $buildRoot "tools/$id-4.0.6"
    New-Item -ItemType Directory -Force (Split-Path $destination) | Out-Null
    $archive = "$destination.zip"
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $hash) {
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$id/4.0.6/$id.4.0.6.nupkg" -OutFile $archive
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $hash) { throw "WiX-Paket $id hat eine abweichende SHA-256-Prüfsumme." }
    Expand-Archive -LiteralPath $archive -DestinationPath $destination -Force
    if (!(Test-Path -LiteralPath $requiredFile)) { throw "Datei für das WiX-Paket $id fehlt." }
}
function Initialize-Wix {
    Install-WixPackage 'wix' 'A94DD42AE1FB56B32DA180E2173CEDA4F0D10B4C8871C5EE59ECB502131A1EB6' $wix
}
function Initialize-WixBal {
    Install-WixPackage 'wixtoolset.bal.wixext' '3C012FAD4301AEDB9C3EB85F66DBB58103B38D84A8D5A1E46B9A998C6D220D66' $wixBal
}
