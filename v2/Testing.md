# Smart Pomodoro 2.1.0 verification

Windows x64, 31 December 2026. SDK 10.0.405, Avalonia 11.3.12 and Inno Setup 7.1.1. The source checkout had no Git metadata. Tests used disposable profiles, a separate test product and synthetic data.

| Suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Original 2.0.0 C# baseline | 62 | 0 | 0 |
| Legacy Rust, unchanged | 8 | 0 | 0 |
| 2.1.0 standard checks | 150 | 0 | 0 |
| Optional Windows audio checks | 5 | 0 | 0 |
| Optional Windows desktop checks | 5 | 0 | 0 |

Counts represent the successful final runs. The 2.1.0 total is 160 C# assertions. Native checks are separate from the standard headless suite. No live calendar or release account was used.

## Reproduction

~~~powershell
dotnet restore checks --locked-mode
dotnet build SmartPomodoro.slnx -c Release --no-restore
dotnet run --project checks --no-build -c Release
dotnet run --project checks --no-build -c Release -- --desktop
dotnet run --project checks --no-build -c Release -- --audio <test.mp3>
cargo test --locked --offline
.\v2\Build.ps1 -Compiler 'C:\Program Files\Inno Setup 7\ISCC.exe' -TestBuild
.\v2\TestInstaller.ps1 -PreviousSetup <isolated-2.0-test-installer>
.\v2\Source.ps1
~~~

The locked Release build produced zero warnings and zero errors. The test MP3 was generated from the supplied Bell.wav using FFmpeg outside the source tree. The standard checks include the synthetic Rust migration, DPAPI, backups, history, reports, timer recovery, transactional failures, queued calendar writes and authenticated update metadata. Mock HTTP covers Google and Microsoft cache, conflicts, DST, rate limiting, revoked credentials and disconnect. The automatic update tests exercise signature tampering, malformed metadata, checksum failures, cached downloads and rejection of an unsigned executable. No test installer was launched by the updater.

Avalonia Headless rendered all eight pages at 720×520, 1024×820 and 1440×820 and rendered the light theme at the final size. A typed target applied without losing focus. These checks cover rendering and shared state. Windows desktop checks opened a real window and mini timer, cancelled a close dialog, hid to tray, dispatched a synthetic double-click to the tray callback, verified the same session, and closed with a paused checkpoint. Windows audio checks decoded MP3 with ACM, opened two muted output channels, paused, resumed and released both devices.

The isolated Inno test ran a 2.0.0 build with separate test identity and mutex, initialized a profile, upgraded to 2.1.0, repeated the install and uninstalled. It verified the Start menu shortcut, installed version and unchanged database SHA-256 after each operation. The production installer is unsigned. The normal installation stayed running. The first retry was blocked by the test mutex during benchmarking. The isolated test succeeded after that benchmark exited.

Earlier checks exposed an intermittent headless idle input, a test clock unit error and a repeat Opened event when a hidden window was shown. These were corrected before the successful runs. The clean source archive was independently restored, built and checked.

## Remaining verification

Live OAuth, a signed end-to-end update, physical tray menu and hotkey input, multiple monitors and DPI changes, hardware audio switching, long-term memory behavior and unattended recovery from failed installation remain open. No live production database was tested. See [performance](Performance.md) and [development report](BugFixReport.md).
