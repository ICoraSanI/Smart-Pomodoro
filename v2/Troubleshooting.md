# Troubleshooting the 2.1.0 candidate

- No SDKs found: install .NET 10 SDK (not just runtime); confirm `dotnet --list-sdks`.
- No compiler: locate ISCC.exe and pass its actual path to Build.ps1.
- Calendar registration missing: configure owner file according to OWNER_SETUP_GUIDE.md; offline timer and local calendar do not require it.
- Update key missing: configure the trusted public key first. Never bypass signature validation.
- Audio error: try a WAV file, check device availability and mute settings, then use an isolated profile to reproduce.
- Close save failure: app should remain open; resolve storage problem and retry. Never force-close with unsaved progress unless you accept the recovery risk.
