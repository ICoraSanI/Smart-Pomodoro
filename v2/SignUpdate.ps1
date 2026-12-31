param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$PrivateKey, [string]$Notes = '')
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Use a three-part numeric version.' }
Set-Location "$PSScriptRoot\.."
$asset = Get-Item -LiteralPath "dist\SmartPomodoro-$Version-Setup.exe"
$manifest = [ordered]@{Version=$Version; File=$asset.Name; Sha256=(Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256).Hash; Size=$asset.Length; Notes=$Notes}
$manifest | ConvertTo-Json | Set-Content -Encoding utf8NoBOM dist/update.json
& openssl dgst -sha256 -sign $PrivateKey -out dist/update.sig dist/update.json
if ($LASTEXITCODE) { throw 'Release metadata signing failed.' }
