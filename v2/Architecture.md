# Architecture

The C# application sits beside the Rust source. Program owns process startup, the named mutex, profile discovery and migration. Shell builds Avalonia views on demand. Studio is the shared view model and owns the focus engine, preferences and UI notifications. The main window, mini window, tray commands and shortcuts target that same instance.

## Timer

Focus builds a list of intervals in milliseconds. Each focus step takes the lesser of the chosen interval and the unallocated target. A break follows each nonfinal step. Every Nth break is long. Adding five minutes increases the current interval and target together. The projected finish equals the current local time plus the remaining plan. Pausing freezes the active step and advances the current interruption.

Manual uses the supplied lengths. Smart caps focus at 20, 30 or 50 minutes according to target, and respects minimum break settings. Adaptive uses the average focus duration per interval across up to 20 recent completed plans without pauses, bounded to 10–90 minutes. Calendar-aware mode checks the visible cache and offers to fit the target before the next appointment.

A one-second UI pulse measures monotonic elapsed time. Gaps over 15 seconds trigger a sleep interruption. The model checkpoints at transitions and about every five seconds. Recovery reopens a running checkpoint paused. The time since the checkpoint counts as interruption. Finalization writes the run and removes the checkpoint in one transaction. Run IDs make repeat writes idempotent.

## Storage

Database serializes SQLite operations through an asynchronous gate. SQLite calls execute on worker threads with short-lived connections. WAL supports consistent snapshots. Version 2 imports the Rust schema into a temporary copy. It compares all source rows and the backup, applies the schema transactionally, verifies counts and durations, checks integrity and publishes the file with a no-overwrite move. The original profiles retain their own schema.

The legacy task table stores counts, not time. Imported estimates and credit use 25 minutes per legacy Pomodoro. Historical sessions supply a task name without a stable ID. The original task, session, achievement, statistics, goals, settings and activity tables remain available. Legacy Telegram credentials are protected with Windows DPAPI in the new copies. Calendar credentials use current-user DPAPI.

Work stores hierarchy and recurrence. Runs store task ID and the associated names at session start. New task credit is calculated from stored focus time, including incomplete sessions. Activity samples are batched separately. Reports group focus by end date and starting hour. Productivity equals productive seconds divided by active seconds, including neutral and distracting time. Idle time is separate.

Backups use SQLite online backup, ZIP compression, extraction and integrity verification. Restore validates the archive and creates an undo snapshot before replacing the active database. Scheduled exports use the last full day or seven days. Calendar requests, OAuth and configured update checks reach external services.

## Windows

Win32 handles input inactivity, application identification, tray notifications and hotkeys. The app attempts Ctrl+Alt and then Ctrl+Shift with Space and M. Avalonia handles display scaling. The sidebar compacts below 940 logical pixels. Dashboard cards use one to three columns. Background operation uses the same process and suppresses hidden-window clock refreshes.

## 2.1.0 candidate architecture

Studio serializes timer operations, and Focus.Replan retains the completed steps and current accumulated time. Waiting intervals are checkpointed but not counted down. Settings and checkpoint can be written atomically. Owner-managed calendar registration lives beside the executable. The app embeds release trust anchors and verifies signed metadata and publisher identity before installation. WinMM handles separate audio channels with NAudio. The application uses software rendering and TimeProvider for monotonic timing. No database schema change.
