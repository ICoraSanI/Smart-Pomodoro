<p align="center"><img src="app_icon.png" alt="Smart Pomodoro" width="112"></p>

# Smart Pomodoro

A Windows focus timer and study planner with a floating timer, tasks, calendar and progress reports. Your study history stays on your computer.

**[Download Smart Pomodoro 2.1.0 for Windows](https://github.com/ICoraSanI/Smart-Pomodoro/releases/download/v2.1.0/SmartPomodoro-2.1.0-Setup.exe)**

For Windows 10 and 11 (x64). The unsigned installer includes .NET 10. To upgrade, choose **Exit** in the sidebar or tray, then run the installer. Your existing study profile stays in place.

Version 2.1.0 restores unfinished sessions paused, preserves progress when you edit a plan, and lets you choose when breaks and focus intervals start. Settings includes notification sounds, optional ambient audio and Efficiency Mode.

This build works offline. New Google and Microsoft sign-ins and automatic updates require a configured build.

[Release notes](https://github.com/ICoraSanI/Smart-Pomodoro/releases/tag/v2.1.0) · [All downloads](https://github.com/ICoraSanI/Smart-Pomodoro/releases) · [MIT license](LICENSE) · [Third-party notices](licenses/README.md)

## Build from source

On Windows x64, install the .NET 10 SDK and run these commands from the repository root in PowerShell.

~~~powershell
dotnet restore checks --locked-mode
dotnet build SmartPomodoro.slnx -c Release --no-restore
dotnet run --project checks --no-build -c Release
~~~

The Windows app is in [v2](v2), the checks are in [checks](checks), and the original Rust version is in [src](src). For an isolated run, pass a new folder to the app with `--data-dir`. Use the sidebar Exit command to close the app first.

[Build and packaging](v2/Development.md) · [Test results](v2/Testing.md) · [Owner setup](OWNER_SETUP_GUIDE.md) · [Changes](CHANGELOG.md)
