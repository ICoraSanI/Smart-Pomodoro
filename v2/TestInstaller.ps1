param([string]$PreviousSetup)
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$root = Join-Path (Resolve-Path target).Path ("setup-" + [guid]::NewGuid())
$install = Join-Path $root 'app'
$profile = Join-Path $root 'profile'
$setup = (Resolve-Path dist/SmartPomodoro-Test-Setup.exe).Path
function Run([string]$path, [string]$options) {
    $process = Start-Process $path -ArgumentList $options -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "$path returned $($process.ExitCode)" }
}
$flags = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$install`" /TASKS=desktopicon"
if ($PreviousSetup) { Run $PreviousSetup $flags } else { Run $setup $flags }
$exe = Join-Path $install 'SmartPomodoro.exe'
Run $exe "--migrate --data-dir `"$profile`""
$db = Join-Path $profile 'study.sqlite3'
$hash = (Get-FileHash $db).Hash
$before = (Get-Item $exe).VersionInfo.ProductVersion
if ($PreviousSetup -and $before -notlike '2.0.0*') { throw 'Expected 2.0.0 test installer' }
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Smart Pomodoro Test.lnk'
if (!(Test-Path $shortcut)) { throw 'Start menu shortcut missing' }
Write-Output 'Installed and initialized profile'
Run $setup $flags
if ((Get-FileHash $db).Hash -ne $hash) { throw 'Upgrade changed database' }
$after = (Get-Item $exe).VersionInfo.ProductVersion
if ($after -notlike '2.1.0*') { throw 'Upgrade version mismatch' }
Write-Output "Upgrade $before to $after preserved profile"
Run $setup $flags
if ((Get-FileHash $db).Hash -ne $hash) { throw 'Repeat install changed database' }
Write-Output 'Repeat installation preserved profile'
Run (Join-Path $install 'unins000.exe') '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
if ((Test-Path $exe) -or (Test-Path $shortcut) -or (Get-FileHash $db).Hash -ne $hash) { throw 'Uninstall failed' }
Write-Output 'Uninstalled and preserved profile'
