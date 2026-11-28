param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'
$setupPath = (Resolve-Path -LiteralPath $Setup).Path
$installed = Join-Path $env:LOCALAPPDATA 'Programs/simplebanking/simplebanking.exe'
$logDirectory = Join-Path (Split-Path $PSScriptRoot) '.build'
New-Item -ItemType Directory -Force $logDirectory | Out-Null
$expected = ([xml](Get-Content (Join-Path (Split-Path $PSScriptRoot) 'src/SimpleBanking.Windows/SimpleBanking.Windows.csproj') -Raw)).Project.PropertyGroup.Version
if (Test-Path -LiteralPath $installed) { throw 'Für den Installationstest ist eine saubere Windows-Instanz erforderlich.' }
function Invoke-Setup([string]$operation) {
    $log = Join-Path $logDirectory "installer-$operation.log"
    $arguments = @("/$operation", '/quiet', '/norestart', '/log', ('"' + $log + '"'))
    $process = Start-Process -FilePath $setupPath -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw "Setup $operation endete mit Exitcode $($process.ExitCode). Protokoll: $log" }
}
try {
    Invoke-Setup 'install'
    $version = (Get-Item -LiteralPath $installed -Force).VersionInfo.ProductVersion.Split('+')[0]
    if ($version -ne $expected) { throw "Installierte Version $version statt $expected." }
    $smoke = Join-Path $logDirectory 'installed-self-tests.json'
    $process = Start-Process -FilePath $installed -ArgumentList @('--self-test', '--report', ('"' + $smoke + '"')) -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw "Selbsttests der Installation endeten mit Exitcode $($process.ExitCode)." }
    $report = Get-Content -LiteralPath $smoke -Raw | ConvertFrom-Json
    if ($report.failed -ne 0 -or !($report.tests.name -contains 'Standing orders helper exchanges JSON with the Windows client')) {
        throw 'Der installierte Build hat die vollständigen Selbsttests nicht bestanden.'
    }
    $process = Start-Process -FilePath $installed -ArgumentList @('--demo','--smoke-test') -Wait -PassThru -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw "Der installierte Demo-Start endete mit Exitcode $($process.ExitCode)." }
    Write-Output "Installiert und gestartet: $version. $($report.passed) Selbsttests bestanden."
} finally {
    if (Test-Path -LiteralPath $installed) { Invoke-Setup 'uninstall' }
}
if (Test-Path -LiteralPath $installed) { throw 'Die Testinstallation wurde nicht vollständig entfernt.' }
Write-Output 'Installation, Programmstart und Deinstallation erfolgreich.'
