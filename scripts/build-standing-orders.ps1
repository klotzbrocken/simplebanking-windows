param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot) 'native/standing-orders'
$version = '1.3.5'
$hash = '565891E6538F495CEBE6600C38192AE761745750A261B65C509177CE7EC3A15D'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$stage = Join-Path $tempRoot ('simplebanking-standing-orders-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $stage | Out-Null
try {
    $archive = Join-Path $stage 'bun.tgz'
    Invoke-WebRequest "https://registry.npmjs.org/@oven/bun-windows-x64-baseline/-/bun-windows-x64-baseline-$version.tgz" -OutFile $archive
    if ((Get-FileHash $archive).Hash -ne $hash) { throw 'Bun-Paket: SHA256 stimmt nicht überein.' }
    & tar.exe -xf $archive -C $stage
    if ($LASTEXITCODE -ne 0) { throw 'Bun-Paket konnte nicht entpackt werden.' }
    $bun = Join-Path $stage 'package/bin/bun.exe'
    Copy-Item "$source/bridge.js","$source/package.json","$source/bun.lock" $stage
    Push-Location $stage
    try {
        & $bun install --frozen-lockfile --ignore-scripts
        if ($LASTEXITCODE -ne 0) { throw 'YAXI-JavaScript-Abhängigkeiten konnten nicht installiert werden.' }
        & $bun build --compile --target=bun-windows-x64-baseline bridge.js --outfile sb_standing_orders.exe
        if ($LASTEXITCODE -ne 0) { throw 'Build des Dauerauftragsdienstes fehlgeschlagen.' }
        $response = '{"op":"version"}' | & ./sb_standing_orders.exe
        if ($LASTEXITCODE -ne 0 -or ($response | ConvertFrom-Json).service -ne 'StandingOrders') {
            throw 'Der Dauerauftragsdienst konnte nicht gestartet werden.'
        }
        Copy-Item ./sb_standing_orders.exe $OutputDirectory -Force
        $notices = Join-Path $OutputDirectory 'StandingOrders-ThirdParty-Notices.txt'
        $runtime = Invoke-RestMethod "https://raw.githubusercontent.com/oven-sh/bun/bun-v$version/LICENSE.md"
        $header = @"
simplebanking Windows standing orders helper
Bun source and relinking instructions: https://github.com/oven-sh/bun/tree/bun-v$version
Patched JavaScriptCore/WebKit: https://github.com/oven-sh/webkit
The application source, pinned dependencies and bundling script are in this release's
source archive under native/standing-orders and scripts/build-standing-orders.ps1.

$runtime
"@
        Set-Content -LiteralPath $notices -Value $header -Encoding utf8
        Get-ChildItem -LiteralPath node_modules -Recurse -File |
            Where-Object Name -Match '^(LICEN[CS]E|COPYING|NOTICE)([.-]|$)' |
            Sort-Object FullName | ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($stage,$_.FullName)
                Add-Content -LiteralPath $notices -Encoding utf8 -Value ([Environment]::NewLine + "--- $relative ---" + [Environment]::NewLine + (Get-Content -LiteralPath $_.FullName -Raw))
            }
    } finally { Pop-Location }
} finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path $resolved) -eq $tempRoot.TrimEnd('\','/')) {
        for ($attempt = 0; $attempt -lt 3; $attempt++) {
            try { Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop; break }
            catch {
                if ($attempt -eq 2) { Write-Warning "Temporärer Buildordner konnte nicht entfernt werden: $resolved" }
                else { Start-Sleep -Milliseconds 500 }
            }
        }
    }
}
