# Smart Pomodoro 2.1.0 development report

## Timer and desktop

| Issue | Cause and correction | Evidence |
|---|---|---|
| Closing | The 2.0 Close handler unconditionally hid the window. A failed tray registration also left no reliable way to return. Desktop.cs, Shell.cs and Pages.cs now guard shutdown, offer three choices and disable hiding without a registered icon. | Windows dialog cancellation, hide, restore and saved exit checkpoint passed. |
| Startup | A fresh 2.0 timer starts Ready. A recovered inactivity pause could immediately auto-resume. Windows testing also reproduced a second Opened event when returning from the tray. Program.cs now initializes once. Focus.cs marks recovery separately from inactivity. | Ready launch and same-session tray restoration passed. The original inactivity auto-resume path was identified by inspection. |
| Plan edits | Active editing was disabled and the prepared plan could diverge from saved preferences. Studio.cs, Shell.cs and Focus.cs now read text directly, calculate a draft, keep elapsed work and commit settings with the checkpoint. | Typed 60-minute target, 120-minute expansion, running break edits, paused edits, shortened steps, 70-minute finish and simulated write failure passed. A started run retains its task attribution. |
| Breaks | The old builder already inserted breaks. The reported skipped break was not reproduced. Controls could overlap the pulse, and automatic transitions were unconditional. Studio.cs serializes commands and Focus.cs supports waiting at each boundary. | Exact 120-minute sequence, manual starts, shortened final step, pause, recovery and independent sound events passed. |

## Other features

- **Completed and verified** in the tested paths. Windows x64 build, timer checks, native close and tray callback, audio decoding and muted device playback, SQLite migration, headless rendering and isolated upgrade.
- **Implemented but awaiting external configuration** for Google and Microsoft OAuth, GitHub metadata signing and trusted publisher verification. No live accounts or signed releases were used.
- **Partially completed** for calendar coverage. Recurrence uses expanded instances. All-day display is read-only. Explicit conflict comparison supports keeping a local change or discarding it. Linked events use one link per task and kind. Automatic merging and series-wide editing remain unavailable.
- **Partially completed** for audio and updates. Manual playback and volume work through WinMM. Automatic device switching, a separate remember-audio toggle, automatic rollback and a live signed upgrade remain unverified or unavailable. The audio selection and volume persist automatically.
- **Performance** uses software rendering and optional reduced polling. See [measurements](Performance.md) and [coverage](Testing.md).

## Release files

The installer and source archive are separate. Their SHA-256 values are in dist/SHA256.txt. The project includes the original Rust source, icon, licenses and database schema. The unsigned candidate requires the owner steps in [OWNER_SETUP_GUIDE.md](../OWNER_SETUP_GUIDE.md) before distribution with online services. No public release was created.
