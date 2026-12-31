# Smart Pomodoro 2.1.0 release candidate

The Windows app and installer feature the new tomato timer icon. The source includes the original transparent PNG and a ten-size Windows ICO.

This Windows x64 build introduces a native Avalonia dashboard, a target-based timer with separate interruption accounting, a floating timer, task hierarchy, calendar workflows, activity monitoring, local analytics and verified backups.

The Rust implementation remains available. Version 2 copies the original profile once. A Rust install and a 2.0 install can coexist. The installer uses a separate application directory. Calendar integration requires owner-managed OAuth registration. The installer is unsigned.

## Known limitations

- Website domains are unavailable. Activity uses foreground application names, with optional titles. Historical Rust activity, achievement records and unused preferences remain in the imported tables.
- Legacy session rows use names and lack stable task identifiers. Legacy credit uses a 25-minute conversion. A recovered Rust break is followed by a 25-minute focus interval.
- Calendar updates cover expanded instances in a bounded window. Series-wide editing, full all-day handling and automatic conflict merging are unavailable. A failed remote write can remain pending until manually resolved.
- The task calendar groups items by deadline. The board uses status buttons. The dashboard uses discrete size and position controls. Reports use fixed metrics with period and text filters.
- Activity timing is sampled. The app must be running for scheduled actions. Automatic exports and backups are opt-in. Scheduled actions resume at the next maintenance check.
- Telegram alerts and the schedule image remain legacy features. The C# app supports notification sounds and ambient audio.
- AI coaching, cloud database sync, advanced gamification, portable distribution are deferred.

See the test and performance reports for measured coverage and open verification.

## 2.1.0 development candidate — not released

Run Build.ps1 with the .NET 10 SDK and Inno Setup 7 compiler. Use -TestBuild to create a separate test product. Verify TestInstaller.ps1 and run Source.ps1 to prepare a clean archive. The candidate is unsigned and has no configured service registrations. See the owner guide for signing, verification and manual publication.
