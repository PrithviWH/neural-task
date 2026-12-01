<div align="center">

# NeuralTask

**A futuristic AI-hologram process & system monitor for Windows.**

[![Build & Test](https://github.com/PrithviWH/neural-task/actions/workflows/ci.yml/badge.svg)](https://github.com/PrithviWH/neural-task/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/PrithviWH/neural-task?color=00E5FF&label=release)](https://github.com/PrithviWH/neural-task/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D4)](https://github.com/PrithviWH/neural-task)
[![Framework](https://img.shields.io/badge/.NET-8.0%20WPF--UI-6D28D9)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/license-MIT-10B981)](LICENSE)

<br />

<img src="screenshots/screen_dashboard_dark.png" alt="NeuralTask Hologram Dashboard" width="90%" />

</div>

---

## Overview

**NeuralTask** is an open-source, native Windows task manager and diagnostics HUD built with **.NET 8**, **WPF**, and **WPF-UI**. It pairs a restrained holographic dark/light interface with developer-grade system utilities:

- **Live Telemetry & Scrubbable History:** Real-time CPU, RAM, GPU, Process I/O, and dual-stack Network waveforms (`GetSystemTimes`, `GlobalMemoryStatusEx`, `GetProcessIoCounters`) with a bounded 15–60m rolling history scrubber and optional local persistence.
- **Process Matrix & Safe Kill-Tree:** Fuzzy subsequence search, multi-column sorting, parent-child start-time verification to prevent recycled-PID collateral kills, and a neural topology confirmation dialog.
- **Explainable Startup Impact Scoring:** 0–100 score decomposed into Time vs. Resource impact across Registry (`HKCU`/`HKLM`/`WOW6432Node`), Startup folders, and WMI, with native `StartupApproved` toggling.
- **Local-Only Anomaly Triage:** Offline Authenticode & Windows catalog verification (`WinVerifyTrust` / `CryptCATAdmin`), execution path checks, statistical $P_{95}$ handle baselines, and system-binary mimicry detection *(diagnostic aid only — not an antivirus)*.
- **Developer Diagnostics & Exports:** One-click structured **Copy Process Info** (with async streaming SHA-256 hash), versioned JSON (`1.0.0`), and RFC 4180 CSV snapshot exports.
- **Extensible Plugin System:** Local `/plugins` discovery with manifest validation, SHA-256 trust verification, and a first-party **GPU Monitor** plugin (`NeuralTask.Plugins.Gpu`).
- **System Tray Mini-Graph:** Sub-millisecond GDI+ live CPU/RAM sparkline in the Windows notification area.

---

## Installation

### Option 1: PowerShell Installer (Recommended)
Installs the latest release to `%LOCALAPPDATA%\NeuralTask\App`, creates a Start Menu shortcut, and registers an entry in Windows Installed Apps (no admin required):

```powershell
irm https://raw.githubusercontent.com/PrithviWH/neural-task/main/install.ps1 | iex
```

To uninstall:
```powershell
.\install.ps1 -Uninstall
```

### Option 2: Portable Release ZIP
1. Download the latest `NeuralTask-v*-win-x64.zip` from [**GitHub Releases**](https://github.com/PrithviWH/neural-task/releases/latest).
2. Extract anywhere and run `NeuralTask.App.exe` (keep the `plugins/` folder alongside the `.exe` for GPU monitoring).

### Option 3: Build from Source
**Prerequisites:** Windows 10/11 (x64 or ARM64) and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/PrithviWH/neural-task.git
cd neural-task
dotnet build NeuralTask.sln --configuration Release
dotnet run --project src/NeuralTask.App/NeuralTask.App.csproj -c Release
```

To run the automated test suite:
```powershell
dotnet test NeuralTask.sln --configuration Release --filter "Category!=UI" -- xUnit.ParallelizeTestCollections=false
```

To publish a self-contained single-file build:
```powershell
dotnet publish src/NeuralTask.App/NeuralTask.App.csproj -c Release -p:PublishProfile=win-x64-singlefile
```

---

## Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+1` / `Ctrl+D` | Dashboard |
| `Ctrl+2` / `Ctrl+P` | Processes |
| `Ctrl+3` / `Ctrl+S` | Startup Matrix |
| `Ctrl+4` / `Ctrl+O` | Settings |
| `Ctrl+C` / `Ctrl+Shift+C` | Copy selected process telemetry |

---

## Architecture

| Project | Role |
|---|---|
| `NeuralTask.App` | WPF-UI shell, ViewModels, DI (`AppHost`), system tray, settings, plugin host |
| `NeuralTask.Core` | Win32/WMI telemetry, process tree, startup scoring, heuristics, history & export |
| `NeuralTask.Theming` | Dark Hologram & Light Holo-Glass design tokens (`ThemeManager`) |
| `NeuralTask.Contracts` | Public `INeuralTaskPanel` plugin SDK |
| `NeuralTask.Plugins.Gpu` | First-party DirectX / GPU Engine & VRAM telemetry plugin |
| `NeuralTask.Harness` | Headless CLI benchmark harness for `ProcessMonitorService` |
| `NeuralTask.Core.Tests` | Automated xUnit test suite |

For plugin authoring details, see [PLUGIN_DEVELOPMENT.md](PLUGIN_DEVELOPMENT.md).

---

## License

Licensed under the [**MIT License**](LICENSE).
