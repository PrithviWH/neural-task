# NeuralTask

**A futuristic process and system monitor for Windows.**

NeuralTask is an open-source Windows task manager designed around a holographic command-center interface and powerful process diagnostics. Monitor system performance, inspect processes, manage startup applications, investigate suspicious activity, and explore historical telemetry — all from a modern desktop experience.

Built with **C#, .NET 8, WPF, and WPF-UI**.

> [!IMPORTANT]
> NeuralTask is **not an antivirus, antimalware, or security product**. Its local heuristic checks are diagnostic aids for identifying potential anomalies. They do not provide threat protection and are not a substitute for certified security software.

---

## Features

### System monitoring

- Real-time CPU, memory, network, and process I/O monitoring
- Configurable sampling intervals: 500 ms, 1 second, or 2 seconds
- Sortable process table with fuzzy search and PID lookup
- Live system performance graphs
- System tray monitoring with CPU/RAM sparkline and resource summary
- Dark **Hologram** and light **Holo-Glass** themes

### Process management

- **Safe process-tree termination** with parent/child creation-time validation to protect against recycled PIDs
- Process hierarchy visualization before terminating a process tree
- Clear handling of protected and inaccessible system processes
- **Copy Process Info** with executable path, command line, SHA-256 hash, digital signature, and resource usage
- Keyboard shortcuts for quick process inspection

### Startup analysis

- Explainable **0–100 startup impact score**
- Separate time and resource impact breakdowns
- Startup discovery across Windows registry keys, Startup folders, and WMI
- Enable or disable startup entries using Windows-native `StartupApproved` flags
- Administrative elevation only when required for machine-wide changes

### Local heuristic triage

NeuralTask evaluates running processes using four transparent diagnostic rules:

| Rule | Description |
|---|---|
| Digital signature | Identifies missing or invalid Authenticode signatures |
| Execution path | Flags processes running from selected Temp, Downloads, or AppData locations |
| Handle count | Identifies unusually high handle counts relative to a statistical baseline |
| Name mimicry | Detects suspiciously similar system process names and misplaced system binaries |

Each finding includes a human-readable explanation.

Sensitivity profiles: **Conservative**, **Standard**, and **Aggressive**.

All heuristic analysis runs locally. NeuralTask does not perform cloud-based reputation lookups or telemetry reporting.

### Historical telemetry

- Rolling history with configurable 15, 30, or 60-minute retention
- Interactive timeline for reviewing previous system metrics
- One-click return to live monitoring
- Optional local persistence across application restarts
- Bounded memory usage through fixed-capacity history buffers

### Data export

- Versioned JSON snapshots for diagnostics and integrations
- RFC 4180-compliant CSV export for spreadsheets
- Process hierarchy, system metrics, resource usage, and heuristic findings included in snapshots

---

## Screenshots

![NeuralTask dashboard in the dark Hologram theme](screenshots/screen_dashboard_dark.png)

_Dashboard in the dark Hologram theme._

---

## Getting started

### Requirements

- Windows 10 or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build from source

### Build and run

Clone the repository:

```powershell
git clone https://github.com/PrithviWH/neural-task.git
cd neural-task
```

Restore dependencies and build:

```powershell
dotnet restore NeuralTask.sln
dotnet build NeuralTask.sln --configuration Release
```

Run the application:

```powershell
dotnet run --project src/NeuralTask.App/NeuralTask.App.csproj
```

### Run tests

```powershell
dotnet test NeuralTask.sln
```

---

## Project structure

```text
src/
├── NeuralTask.App        # WPF application, views, view models, and DI
├── NeuralTask.Core       # Telemetry, process management, and Win32 interop
├── NeuralTask.Theming    # Design tokens, resources, and theme switching
└── NeuralTask.Harness    # Command-line diagnostics and verification

tests/
└── NeuralTask.Core.Tests # Automated xUnit test suite
```

---

## Measurement and accuracy

NeuralTask uses native Windows APIs and system interface counters wherever possible.

| Metric | Measurement source |
|---|---|
| System CPU | `GetSystemTimes` delta calculations |
| Physical memory | `GlobalMemoryStatusEx` |
| Network throughput | Active IPv4 interface byte counters |
| Process I/O | `GetProcessIoCounters` read/write deltas |
| Process CPU | `GetProcessTimes` sampled over time |
| Process memory | Windows process working-set information |
| Per-process network | Not currently available |

**Accuracy note:** Process I/O is reported as process I/O activity, not physical disk throughput. Per-process network traffic is shown as unavailable rather than estimated or misrepresented.

### Performance design

- Non-blocking monitoring and UI updates
- Intermediate UI frames are dropped when the interface is busy instead of queuing stale updates
- Process rows are updated in place to preserve selection and scrolling
- Fixed-capacity history buffers prevent unbounded memory growth
- Background operations help keep the interface responsive

---

## Technology stack

- **Language:** C#
- **Framework:** .NET 8
- **Desktop UI:** WPF
- **UI library:** WPF-UI
- **Architecture:** MVVM with dependency injection
- **Telemetry:** Windows APIs, Win32 interop, WMI, and network interface counters
- **Testing:** xUnit

WPF and WPF-UI provide the flexibility needed for NeuralTask’s custom interface, Windows desktop integration, and self-contained application publishing.

---

## Roadmap

| Version | Status | Highlights |
|---|---|---|
| v0.1 | Released | Hologram themes, process monitoring, search, process-tree termination, and tray graph |
| v0.2 | Released | Startup scoring, heuristic triage, process diagnostics, and Holo-Glass redesign |
| v0.3 | Current | Historical telemetry, timeline scrubbing, and JSON/CSV export |
| v0.4+ | Planned | Plugin architecture, community widgets, and ETW boot tracing |

---

## Privacy

NeuralTask is designed for local system diagnostics.

- System monitoring and heuristic analysis run locally
- Historical telemetry is stored locally when persistence is enabled
- No cloud-based heuristic lookups or telemetry reporting

---

## License

The project is open source, with the final license (MIT or GPLv3) to be selected after community discussion. This section will be updated once the decision is made.
