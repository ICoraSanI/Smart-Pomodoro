# Smart Pomodoro

Smart Pomodoro is a native Rust desktop timer for Windows 10 and 11. It keeps sessions, tasks, preferences, and focus statistics in a local SQLite database.

## Install and launch

Double-click **dist\SmartPomodoro_Installer.exe**. The Rust installer sets up the app for your Windows account, creates the **Smart Pomodoro Tracker** desktop icon, and opens the app. Subsequent launches go straight through the desktop icon. You can share the installer as a single file or run **dist\SmartPomodoro.exe** directly.

From a source checkout, double-click **Pomodoro Tracker.bat** to build, package, install, and launch the app. Building requires stable Rust with the x64 MSVC toolchain, Visual Studio C++ Build Tools, and a Windows SDK. This release was tested with Rust 1.100.1. To rebuild both distribution files without installing, run the following in PowerShell.

~~~powershell
.\Install.ps1 -PackageOnly
~~~

Both distribution filenames contain the same Rust program. Opening the installer filename runs setup. The executable includes the multi-resolution application icon, alert sounds, and SQLite.

## Use the tracker

- **Focus** offers focus, short break, and long break timers. Choose a session task, start the timer, or extend it by five minutes. Use **Ctrl+Space** to start, pause, or resume and **Ctrl+R** to reset. The notification area menu also controls the timer while the window is minimized.
- **Tasks** lets you set priorities and session estimates, search the queue, edit tasks, mark them done, and reopen them. A completed focus session credits the task selected when it started.
- **Insights** shows seven days of focus time, your current streak, all-time sessions, today's focus score, and earned achievements. An active day is a day with a completed focus session. A streak continues through yesterday until you have a chance to work today.
- **History** includes completed focus sessions and breaks. Search by task and filter by session type or date. CSV export includes every matching session across all pages.
- **Settings** includes timer presets and custom durations, long-break frequency, daily goals, idle pause, automatic starts, themes, dashboard sections, always-on-top, rain, custom alarm audio, optional Telegram alerts, and database backups. Set idle pause to zero to disable it. Window activity tracking is opt-in and runs only during timed sessions.

Closing the app pauses an active timer. A running timer is checkpointed every five seconds so an unexpected exit can recover the session paused. Completed sessions, task credit, goals, and the next timer state are saved together.

## Data and upgrades

The installed application and database live in **%LOCALAPPDATA%\SmartPomodoro**. The first upgrade makes a **pomodoro-before-rust-*.sqlite3** backup beside the existing **pomodoro_tracker.db**. Setup also recognizes a database beside the old source launcher or in its **dist** folder when the installed profile has no database. An executable beside an existing database opens that portable profile.

Use **Settings → Back up database** for a consistent SQLite snapshot. To restore one, close the app, keep a copy of the current data folder, and copy the snapshot into that folder as **pomodoro_tracker.db**. Schedule image files are stored separately in **uploads**. Keep those files and any referenced custom audio when moving your profile.

## Development

~~~powershell
cargo run --locked
cargo test --locked
cargo build --release --locked
~~~

For an isolated profile, run **cargo run --locked -- --data-dir .\target\test-profile**. The release executable is **target\release\smart-pomodoro.exe**.
