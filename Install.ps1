[CmdletBinding()]
param(
    [string] $ReleaseExe,
    [switch] $PackageOnly,
    [switch] $Launch
)

$ErrorActionPreference = 'Stop'
$fromSource = !$ReleaseExe
if ($fromSource) {
    $manifest = Join-Path $PSScriptRoot 'Cargo.toml'
    & cargo build --release --locked --manifest-path $manifest
    if ($LASTEXITCODE -ne 0) { throw 'The Rust release build failed.' }
    $metadata = & cargo metadata --format-version 1 --no-deps --manifest-path $manifest | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'Could not locate the Cargo build folder.' }
    $ReleaseExe = Join-Path $metadata.target_directory 'release\smart-pomodoro.exe'
}
$source = (Resolve-Path -LiteralPath $ReleaseExe).Path
if ($fromSource -or $PackageOnly) {
    $dist = Join-Path $PSScriptRoot 'dist'
    [IO.Directory]::CreateDirectory($dist) | Out-Null
    foreach ($name in @('SmartPomodoro.exe', 'SmartPomodoro_Installer.exe')) {
        $package = Join-Path $dist $name
        if ($source -ne $package) { [IO.File]::Copy($source, $package, $true) }
        Write-Output "Packaged $package"
    }
}
if ($PackageOnly) { return }

$arguments = @('--install')
foreach ($candidate in @('pomodoro_tracker.db','dist\pomodoro_tracker.db')) {
    $legacy = Join-Path $PSScriptRoot $candidate
    if (Test-Path -LiteralPath $legacy -PathType Leaf) {
        $arguments += @('--legacy-db', ('"' + $legacy + '"'))
        break
    }
}
if ($Launch) { $arguments += '--launch' }
$setup = Start-Process -FilePath $source -ArgumentList $arguments -WindowStyle Hidden -PassThru
$setup.WaitForExit()
if ($setup.ExitCode -ne 0) { throw 'Setup failed. Close running copies of Smart Pomodoro and check that your Windows profile is writable.' }
Write-Output 'Installed. Open Smart Pomodoro Tracker on your desktop.'
