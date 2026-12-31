# Windows performance report

Measurements from this Windows x64 development machine on 30 December 2026. CPU is process CPU time divided by wall time, expressed as a percentage of one logical processor. Memory is the working set at the end of the interval. Each test used a new local profile, no calendar accounts and activity tracking off.

| Build and phase | Sample | CPU | Working set | Private bytes |
|---|---:|---:|---:|---:|
| Rust release, idle | 30 s | 0.00% | 94.2 MiB | 92.1 MiB |
| .NET first run, idle | 15 s | 7.39% | 141.8 MiB | 116.1 MiB |
| .NET first run, active | 15 s | 11.24% | 153.6 MiB | 122.1 MiB |
| .NET first run, hidden | 120 s | 4.00% | 149.6 MiB | 116.0 MiB |
| .NET second run, idle | 30 s | 21.82% | 179.5 MiB | 149.5 MiB |
| .NET second run, active | 30 s | 9.47% | 178.2 MiB | 140.1 MiB |
| .NET second run, hidden | 300 s | 3.72% | 180.1 MiB | 140.6 MiB |

Startup to the end of the initial .NET window load took 1,356 ms and 1,267 ms. Rust reached Windows input idle in 810 ms. These are different milestones. The second .NET run included a five-second warmup and reduced hidden-window binding updates. The timer recorded 329.4 seconds of focus through the active and hidden intervals. Handles changed from 754 to 744 during the hidden period. This short run cannot establish long-term memory stability.

The .NET build used more RAM and idle CPU than the Rust baseline. The high and variable idle CPU remains an open performance issue. These samples do not establish an optimization target. The two benchmark builds preceded final reporting, calendar and migration adjustments.

| Artifact | Bytes |
|---|---:|
| Rust executable | 9,378,304 |
| .NET app host | 276,480 |
| .NET application assembly | 586,752 |
| Self-contained Windows payload, 220 files | 106,975,804 |
| Inno Setup installer | 35,402,897 |

The size measurements reflect the tomato icon rebuild before the public installer added license files. The payload total excludes the generated uninstaller, shortcuts and user data. The [public release](https://github.com/ICoraSanI/Smart-Pomodoro/releases/tag/v2.0.0) lists the current installer checksum.

Run the published executable with `--benchmark --data-dir target\fresh-profile` in a new directory to repeat the .NET measurement. It writes benchmark.json in that folder and exits. The Rust idle comparison uses `pwsh -File v2\Compare.ps1`. The process windows were started with a hidden startup hint. Actual visibility and composition behavior depend on Windows.

## 2.1.0 candidate

Measured on 31 December 2026 using the same Windows machine, .NET SDK 10.0.405, self-contained win-x64 builds, the native benchmark and disposable profiles. The 2.0 baseline used a separate mutex and show message to avoid the running installation. Both active samples used idle pause disabled, tracking off, no accounts, audio off and default performance settings. The 2.1 measurement preceded the final tray restore and audio controls fixes.

| Metric | 2.0.0 | 2.1.0 | Change |
|---|---:|---:|---:|
| First observed startup | 2,839 ms | 5,378 ms | 89% slower |
| Repeat startup | 1,342 ms | 3,278 ms | 144% slower |
| Idle CPU, 30 s | 5.26% | 0.68% | 87% lower |
| Active CPU, 30 s | 16.34% | 11.77% | 28% lower |
| Hidden CPU, 300 s | 5.14% | 0.87% | 83% lower |
| Idle working set | 132.3 MiB | 89.7 MiB | 32% lower |
| Active working set | 156.3 MiB | 112.0 MiB | 28% lower |
| Hidden working set | 156.5 MiB | 106.3 MiB | 32% lower |
| Final published payload | 106,975,804 bytes | 111,812,318 bytes | 4.5% larger |
| Installer | 35,451,316 bytes | 39,354,616 bytes | 11.0% larger |

Startup measures process start through initial Shell load. The first launch was not a controlled cold boot. Repeat launches reused initialized test databases. Actual focus reached 329.744 and 329.358 seconds. The first pair of runs paused for inactivity after 46.569 and 0.207 seconds respectively, so their CPU figures are excluded. Both versions reported hotkey registration error 1409 with the installed copy running.

The idle goal was met in the repeat run. Active CPU and repeat startup exceeded targets. Software rendering reduced the measured working set and hidden CPU. Efficiency Mode also reduces animation and background polling, with no separate measured comparison. The samples do not establish peak RAM, sustained leak behavior, audio overhead, or a separately minimized window result. The 2.1 hidden handle count stayed at 432 between the active and hidden samples.
