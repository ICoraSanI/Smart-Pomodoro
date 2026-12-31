# Development milestones

1. The original Rust suite passed 8 tests. The .NET 10 build uses Avalonia Win32, Skia, SQLite and Dapper. The first headless dashboard and migration checks passed with a synthetic v1 database.
2. The timer uses monotonic deltas and a shared view model. Tests cover a shortened final interval, pause/resume, extension, checkpoint recovery and idempotent finalization. Windows integration uses a tray menu, global hotkeys and a floating view. Headless checks confirmed the shared timer and closing the mini window.
3. Added task hierarchy, recurring work, three task views, calendar editing and OAuth. Mock Google and Graph responses passed time zone, repeated sync and offline cache checks. Live accounts require user configuration.
4. Added opt-in activity tracking, exports, analytics and verified backups. Fixed leftover SQLite verification files, a sidebar reparenting defect, inconsistent SQLite numeric types and a history query on the wrong thread.
5. Built and tested the x64 installer with an isolated product identity. Added shortcut fallbacks and suppressed hidden-window updates. Recorded the performance comparison and release limitations.

## 2.1.0 build gate

The development candidate requires .NET 10 and Inno Setup as before. Build.ps1 publishes into a unique empty target directory. The manually dispatched Windows workflow prepares candidate artifacts; it does not publish releases. See the owner setup guide and current test report before use.
