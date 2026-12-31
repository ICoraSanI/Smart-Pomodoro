# Owner setup guide — 2.1.0 development candidate

The supplied Windows installer works offline. To build a configured version, first install the .NET 10 SDK for Windows x64 from https://dotnet.microsoft.com/download/dotnet/10.0 and an approved Inno Setup compiler from https://jrsoftware.org/isinfo.php. Open PowerShell in the extracted source directory and run:

```powershell
dotnet --list-sdks
dotnet restore checks --locked-mode
dotnet build SmartPomodoro.slnx -c Release --no-restore
dotnet run --project checks --no-build -c Release
.\v2\Build.ps1 -Compiler 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

Adjust the compiler path to its actual installation location. Stop if checks fail. Use isolated `--data-dir` profiles, not your personal profile; run installer tests before distributing. The installer remains unsigned unless separately signed with an authorized signing certificate. For a separate Windows test installation, add -TestBuild to Build.ps1 and run v2/TestInstaller.ps1.

## Google (application owner only)

1. Open https://console.cloud.google.com/ and create or select a project for Smart Pomodoro.
2. Enable Google Calendar API, configure the OAuth consent screen/branding and test users.
3. Create a Desktop app OAuth client. Record the client ID and the Google-generated desktop compatibility value if required by the provider. Desktop applications are public clients; this is not a confidential server credential and PKCE remains necessary. Never use a web application's client secret.
4. Copy `v2/calendar-public.example.json` as `v2/calendar-public.json`; fill the Google values locally. Do not upload real credentials, OAuth tokens or server secrets. Build the installer after configuring the file, or place the config beside SmartPomodoro.exe for isolated testing.
5. In Calendar, click Sign in with Google. Complete provider consent with a test account. Confirm that calendars load and that explicit test changes synchronize both ways. Complete Google's applicable consent/verification requirements before distributing.

Allow the Calendar events and calendar list read-only scopes used by the app. Review the consent screen and submit the production verification request if required. [Desktop OAuth](https://developers.google.com/identity/protocols/oauth2/native-app) · [Calendar setup](https://developers.google.com/workspace/calendar/api/quickstart/python) · [Verification](https://developers.google.com/identity/protocols/oauth2/production-readiness/sensitive-scope-verification)

## Microsoft (application owner only)

1. Open https://entra.microsoft.com/ and register an application for the intended account types (personal and organizational if appropriate for the common endpoint used by the app).
2. Configure mobile/desktop public-client authentication with the loopback redirect `http://localhost/`. The app uses a temporary port on localhost. Enable public client flows. Do not create a confidential client secret.
3. Add Microsoft Graph delegated `Calendars.ReadWrite` and `User.Read` and permit offline access. Follow any tenant admin consent requirements.
4. Copy the application/client ID into the Microsoft section of the same configuration. Build and test using a dedicated calendar account. Confirm both cached reads and explicit edits. Reconnect only with the same account.

[Desktop registration](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-registration) · [Redirects](https://learn.microsoft.com/en-us/entra/identity-platform/reply-url) · [Graph permissions](https://learn.microsoft.com/en-us/graph/permissions-reference)

## GitHub and secure updates

1. Release URL is currently hard-coded to https://github.com/ICoraSanI/Smart-Pomodoro/releases/. If your release repository differs, change the constant in `v2/Updates.cs` before building. Do not publish until authorization and tests are complete.
2. Generate an RSA private key of at least 2048 bits using an approved tool, keep it offline outside the source tree, and export the public key in PEM SubjectPublicKeyInfo format as `v2/update-public.pem`. The build embeds this key in the application. Export the SHA-256 fingerprint of your Authenticode signer as 64 hexadecimal characters in v2/publisher.sha256 before building. Never distribute the private key.
3. Build and verify the installer, then (if available) Authenticode-sign it before generating release metadata. With OpenSSL installed, run `pwsh -File v2/SignUpdate.ps1 -Version 2.1.0 -PrivateKey C:\secure\private.pem -Notes "Release notes"`. This writes update.json and update.sig in dist. Verify the signature independently and preserve the signed bytes exactly.
4. The manual-dispatch GitHub Actions workflow prepares a candidate artifact (not a public release); confirm Inno Setup is present on the runner. Run native checks and publish manually only after accepting the release. Publish the exact installer, update.json and update.sig together under a tag such as v2.1.0. Keep the public key stable across versions unless using a separately trusted rollover process.
5. For 2.1.1 and later, synchronize project, installer, file name, workflow, changelog and documentation, rerun checks, sign the final installer and generate a new signed manifest. Test update discovery and verified download on an isolated previous installation. The app verifies the signature, version, checksum, Windows trust and publisher fingerprint before launching an installer. Configure both trust anchors before shipping the first version that should receive updates.

## Publishing and recovery

1. Create a repository or use the existing Smart-Pomodoro repository. Enable Actions, protect the release environment with required reviewers, and follow [the update setup](v2/AutoUpdateSetup.md) for signing variables. Keep the private key offline when signing locally.
2. Run the workflow manually. Download the artifact. Verify the SHA-256 and signature. Create a draft release with the version tag. Attach the installer, update.json, update.sig and checksum. Publish only after checking the exact files. [GitHub releases](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository)
3. Use a disposable installation with the same trust anchors and an older version. Check for updates, download, verify the release notes, and test installation on exit. Reopen an unfinished plan and confirm it is paused.
4. For a failed release, stop distribution of the affected installer. Check the installed version and preserve the profile. Reinstall a known-good signed package manually if compatible. Publish a corrected higher version for automatic upgrades. For an incompatible checkpoint, restore a verified backup after saving the current profile separately.
