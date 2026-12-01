# NeuralTask

**A futuristic process and system monitor for Windows.**

NeuralTask is an open-source task manager with a holographic HUD look and serious process-management tools: safe kill-tree, explainable startup scoring, and local heuristic triage. It is built with WPF on .NET 8 and WPF-UI.

> **Disclaimer:** NeuralTask is **not an antivirus, antimalware, or security product**. Its heuristic flags are local diagnostic aids for triage only and are not a substitute for certified security software.

---

## Features

### Live monitoring
- Real-time CPU, RAM, network, and per-process I/O, sampled every 500 ms, 1 s, or 2 s (configurable without restart)
- Sortable process table with fuzzy search (`chr` matches `chrome.exe`) and PID lookup
- System tray icon with a live CPU/RAM sparkline and hover summary
- Light (Holo-Glass) and dark (Hologram) themes, both verified for WCAG AA contrast

### Process management
- **Safe kill-tree:** validates parent/child start times so recycled PIDs never cause unrelated processes to be killed
- Topology dialog that shows the process hierarchy before termination
- Protected system processes return a clear inline message instead of an error dialog
- **Copy Process Info:** structured report with path, command line, async SHA-256, signer, and resource usage (`Ctrl+C` / `Ctrl+Shift+C`)

### Startup impact
- Objective **0–100 score**, split into Time (0–50) and Resource (0–50), with a plain-English explanation
- Scans HKCU/HKLM Run keys, WOW6432Node, both Startup folders, and WMI
- Enable/disable uses Windows' native `StartupApproved` flags, so changes stay in sync with Task Manager
- Runs as a standard user; prompts for elevation only when editing machine-wide entries

### Heuristic triage
Four transparent, fully local rules. No cloud lookups or telemetry.

| Rule | What it flags |
|---|---|
| Signature | Missing, invalid, or revoked Authenticode signatures |
| Path | Execution from Temp, Downloads, or AppData (developer tools exempt in Conservative mode) |
| Handle count | Counts above the population's 95th percentile and a noise floor |
| Name mimicry | Typo-squatted system names and system binaries running from the wrong folder |

Every flag includes a human-readable reason. Sensitivity: Conservative (default), Standard, or Aggressive.

### History and export
- Rolling in-memory history (15, 30, or 60 min) under a 4.5 MB ceiling, with a scrubbable timeline and one-click return to live
- Optional local-only persistence to `%LOCALAPPDATA%\NeuralTask\telemetry_history.json`
- Snapshot export to versioned JSON (`schemaVersion 1.0.0`) or RFC 4180 CSV

---

## Quick start

Requires Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/your-username/NeuralTask.git
cd NeuralTask
dotnet build NeuralTask.sln --configuration Release
dotnet run --project src/NeuralTask.App/NeuralTask.App.csproj
```

Run the tests:

```powershell
dotnet test NeuralTask.sln
```

---

## Project structure

```
src/
  NeuralTask.App        WPF shell, views, view models, dependency injection
  NeuralTask.Core       Telemetry engine, process tree, Win32 interop
  NeuralTask.Theming    Design tokens, brushes, fonts, theme switching
  NeuralTask.Harness    Terminal CLI for headless diagnostics
tests/
  NeuralTask.Core.Tests xUnit test suite
```

---

## How it measures

| Metric | Source |
|---|---|
| System CPU | `GetSystemTimes` idle/kernel/user deltas |
| Memory | `GlobalMemoryStatusEx` |
| Network | Active IPv4 interface byte deltas |
| Process I/O | `GetProcessIoCounters` read + write deltas, shown as *Process I/O Rate* |
| Process CPU / RAM | Toolhelp snapshots and `GetProcessTimes` deltas, normalized by core count |
| Per-process network | Shown as `—`. Windows has no reliable user-mode source for this without a kernel driver or ETW tracing, so NeuralTask does not guess |

**Performance design:** UI frames are dropped rather than queued when the UI is busy, process rows are updated in place (selection and scroll are preserved), and chart history uses fixed 60-sample ring buffers.

**Why WPF?** WinUI 3 templates were unavailable in the dev environment. WPF + WPF-UI gives Mica/Acrylic backdrops, single-file self-contained publishing, and sub-second cold start.

---

## Roadmap

| Version | Status | Highlights |
|---|---|---|
| v0.1 | Released | Themes, live process table, fuzzy search, kill-tree, tray graph |
| v0.2 | Released | Startup scoring, heuristics, Copy Process Info, light theme redesign |
| v0.3 | Current | History store, timeline scrubber, JSON/CSV export |
| v0.4+ | Planned | Plugin architecture, community widgets, ETW boot tracing |

---

## License

License is pending (MIT or GPLv3) and will be finalized after community discussion.
