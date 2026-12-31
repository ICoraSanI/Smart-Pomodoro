$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$profile = "target\rust-test-" + [guid]::NewGuid()
$clock = [Diagnostics.Stopwatch]::StartNew()
$process = Start-Process target\release\smart-pomodoro.exe -ArgumentList "--data-dir $profile" -WindowStyle Hidden -PassThru
try {
    if (!$process.WaitForInputIdle(10000)) { throw "Rust window timeout" }
    $startup = $clock.ElapsedMilliseconds
    Start-Sleep 5
    $process.Refresh()
    $cpu = $process.TotalProcessorTime
    $clock.Restart()
    Start-Sleep 30
    $process.Refresh()
    [pscustomobject]@{
        InputIdleMs = $startup
        CpuPercent = ($process.TotalProcessorTime - $cpu).TotalMilliseconds * 100 / $clock.ElapsedMilliseconds
        WorkingSet = $process.WorkingSet64
        PrivateBytes = $process.PrivateMemorySize64
        FileBytes = (Get-Item target\release\smart-pomodoro.exe).Length
    } | ConvertTo-Json
}
finally {
    if (!$process.HasExited) { $process.CloseMainWindow() | Out-Null }
    if (!$process.WaitForExit(5000)) { throw "Close test window manually" }
}
