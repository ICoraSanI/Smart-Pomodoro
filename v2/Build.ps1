param([string]$Dotnet = "dotnet", [string]$Compiler = "ISCC.exe", [switch]$TestBuild)
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
& $Dotnet restore checks --locked-mode
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $Dotnet build SmartPomodoro.slnx -c Release --no-restore
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $Dotnet run --project checks --no-build -c Release
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$publish = Join-Path (Get-Location) ("target\publish-" + [guid]::NewGuid().ToString('N'))
& $Dotnet publish v2 -c Release -r win-x64 --self-contained -o $publish -p:DebugType=None -p:RestoreLockedMode=true
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$version = ([xml](Get-Content -Raw v2/SmartPomodoro.csproj)).Project.PropertyGroup.Version
if ($env:SMARTPOMODORO_SIGNTOOL -and $env:SMARTPOMODORO_CERT) {
    & $env:SMARTPOMODORO_SIGNTOOL sign /sha1 $env:SMARTPOMODORO_CERT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 "$publish/SmartPomodoro.exe"
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
& $Compiler /Qp "/DPayload=$publish" v2/Installer.iss
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$installer = "dist/SmartPomodoro-$version-Setup.exe"
if ($env:SMARTPOMODORO_SIGNTOOL -and $env:SMARTPOMODORO_CERT) {
    & $env:SMARTPOMODORO_SIGNTOOL sign /sha1 $env:SMARTPOMODORO_CERT /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $installer
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
Get-FileHash $installer -Algorithm SHA256 | ForEach-Object { "$($_.Hash)  $([IO.Path]::GetFileName($_.Path))" } | Set-Content dist/SHA256.txt
if ($TestBuild) {
    & $Compiler /Qp /DTestBuild "/DPayload=$publish" v2/Installer.iss
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
