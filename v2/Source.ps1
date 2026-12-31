$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$version = ([xml](Get-Content -Raw v2/SmartPomodoro.csproj)).Project.PropertyGroup.Version
$archive = "dist/SmartPomodoro-$version-Source.zip"
$files = Get-ChildItem -File -Force | Where-Object Name -in @(
    'README.md','CHANGELOG.md','OWNER_SETUP_GUIDE.md','LICENSE','.gitignore',
    'app_icon.ico','app_icon.png','SmartPomodoro.slnx','Cargo.toml','Cargo.lock','build.rs',
    'Install.ps1','Pomodoro Tracker.bat')
$files += Get-ChildItem checks,v2,src,licenses,.github/workflows -File -Recurse -Force |
    Where-Object {
        if ($_.FullName -match '[\\/](bin|obj|target|dist|\.git|__pycache__)[\\/]') { return $false }
        if ($_.Extension -in @('.cs','.csproj','.rs','.sql','.md','.wav','.py','.ps1','.iss','.yml')) { return $true }
        if ($_.Directory.Name -eq 'licenses' -and $_.Extension -eq '.txt') { return $true }
        return $_.Name -in @('packages.lock.json','calendar-public.example.json')
    }
if (!$files.Where({ $_.Name -eq 'SmartPomodoro.csproj' }) -or !$files.Where({ $_.Name -eq 'Checks.csproj' })) {
    throw 'Missing project files'
}
$zip = [IO.Compression.ZipFile]::Open((Join-Path (Get-Location) $archive), [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in $files) {
        $name = [IO.Path]::GetRelativePath((Get-Location).Path, $file.FullName).Replace('\','/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $name) | Out-Null
    }
} finally { $zip.Dispose() }
Get-FileHash $archive -Algorithm SHA256 | ForEach-Object { "$($_.Hash)  $([IO.Path]::GetFileName($_.Path))" } | Add-Content dist/SHA256.txt
Write-Output "$archive contains $($files.Count) files"
