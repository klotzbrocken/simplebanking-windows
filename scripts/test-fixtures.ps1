$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$lengths = @{
    AT=20; BE=16; CH=21; CZ=24; DE=22; DK=18; EE=20; ES=24; FI=18; FR=27
    GB=22; HU=28; IE=22; IT=27; LI=21; LT=20; LU=20; LV=21; MT=31; NL=18
    NO=15; PL=28; PT=25; RO=24; SE=24; SI=19; SK=24
}
$extensions = @('.cs','.json','.csv','.xml','.yaml','.yml','.md','.txt','.sql','.ps1','.cpp','.tsv','.jsonl','.ofx','.mt940','.resx','.log')
# Scan the source tree only. Skip generated build, package and private configuration folders.
$files = foreach ($folder in 'src','scripts','docs','native','installer','.github','tests','fixtures') {
    $source = Join-Path $root $folder
    if (Test-Path -LiteralPath $source) {
        Get-ChildItem -LiteralPath $source -Recurse -File |
            Where-Object { $_.Extension -in $extensions -and $_.FullName -notmatch '[\\/](bin|obj|lib|node_modules)[\\/]' }
    }
}
$files = @($files) + @(Get-ChildItem -LiteralPath $root -File | Where-Object { $_.Extension -in $extensions })
$issues = 0
foreach ($file in $files) {
    $lineNumber = 0
    foreach ($line in [IO.File]::ReadLines($file.FullName)) {
        $lineNumber++
        foreach ($match in [regex]::Matches($line, '(?i)(?<![a-z0-9])(?=(([a-z]{2})\d{2}(?:[ -]?[a-z0-9]){11,30}))')) {
            $length = $lengths[$match.Groups[2].Value]
            $value = ($match.Groups[1].Value -replace '[ -]', '').ToUpperInvariant()
            if (!$length -or $value.Length -lt $length) { continue }
            $number = $value.Substring(0,$length)
            $remainder = 0
            foreach ($character in ($number.Substring(4)+$number.Substring(0,4)).ToCharArray()) {
                $digit = [int]$character
                if ($digit -ge 65) { $remainder = ($remainder * 100 + $digit - 55) % 97 }
                else { $remainder = ($remainder * 10 + $digit - 48) % 97 }
            }
            if ($remainder -eq 1) {
                Write-Warning "Kontonummer in $($file.Name), Zeile $lineNumber"
                $issues++
            }
        }
    }
}
if ($issues) { throw "$issues mögliche IBANs in Quell- oder Testdaten. Bitte synthetische Konten verwenden." }
Write-Output "IBAN-Prüfung bestanden ($($files.Count) Dateien)."
