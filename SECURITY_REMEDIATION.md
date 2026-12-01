# NeuralTask // Security & Reliability Remediation Plan

This document establishes the official security, reliability, and architectural remediation roadmap for NeuralTask. It maps all 20 source-level audit findings to their exact code locations, details the root causes and architectural risks, prescribes concrete remediation implementations, specifies regression testing criteria, and tracks completion status.

---

## Remediation Dashboard & Summary Matrix

| ID | Title / Finding | Severity | Affected Component | File / Class / Method | Status |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **SEC-01** | Path Prefix Trust Bypass in Digital Signature Verification | **Critical** | `NeuralTask.Core` | [ProcessInfoService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs#L264-L273)<br>`ProcessInfoService.GetSignerInfo` | **Completed** |
| **SEC-02** | Synchronous External Process & UI Thread Blocking in GPU Polling | **Critical** | `NeuralTask.App`<br>`NeuralTask.Core` | [DashboardViewModel.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/DashboardViewModel.cs)<br>`DashboardViewModel.ApplyMetrics`<br>[GpuMetricsService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/GpuMetricsService.cs)<br>`GpuMetricsService.CollectSnapshot` | **Completed** |
| **SEC-03** | Unmanaged GDI Handle Leak in System Tray Graph Generation | **High** | `NeuralTask.App` | [TrayIconService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/Services/TrayIconService.cs)<br>`TrayIconService.UpdateMiniGraph` | **Completed** |
| **SEC-04** | Non-Atomic File Writes Risking Configuration Corruption | **High** | `NeuralTask.App` | [JsonSettingsService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/Services/JsonSettingsService.cs#L143-L151)<br>`JsonSettingsService.SaveSettings` | **Completed** |
| **SEC-05** | Non-Atomic Telemetry History Serialization Truncating Data | **High** | `NeuralTask.Core` | [HistoryStore.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/HistoryStore.cs#L258-L268)<br>`HistoryStore.PersistAsync` | **Completed** |
| **SEC-06** | Indiscriminate Crash Suppression & Relative Crash Log Path | **High** | `NeuralTask.App` | [App.xaml.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/App.xaml.cs)<br>`App.OnStartup` | **Completed** |
| **SEC-07** | ThreadPool & UI Dispatcher Flooding via Unthrottled Task.Run | **High** | `NeuralTask.App` | [ProcessListViewModel.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/ProcessListViewModel.cs)<br>`ProcessListViewModel.ApplySnapshot` | **Completed** |
| **SEC-08** | Unquoted Path Splitting Corrupting Executable Resolution | **High** | `NeuralTask.Core` | [StartupScoreEngine.cs](file:///d:/My Projects/tech-project/src/NeuralTask.Core/Services/StartupScoreEngine.cs#L656-L714)<br>`StartupScoreEngine.ParseCommand` | **Completed** |
| **SEC-09** | Architectural Duplication of GPU Monitoring Subsystems | **High** | `NeuralTask.Core`<br>`NeuralTask.Plugins.Gpu` | `GpuMetricsService` vs `GpuTelemetrySampler` | In Progress (`PluginTelemetryContext` unified) |
| **SEC-10** | Fabricated Hardware Specifications & Hardcoded Display Telemetry | **Medium** | `NeuralTask.Plugins.Gpu` | [GpuTelemetrySampler.cs](file:///d:/My%20Projects/tech-project/src/plugins/NeuralTask.Plugins.Gpu/GpuTelemetrySampler.cs)<br>`GpuTelemetrySampler.DisplayResolution` / `VideoProcessor` | **Completed** |
| **SEC-11** | Undisclosed Synthetic Formulas Masquerading as Hardware Sensors | **Medium** | `NeuralTask.Core` | [SystemMetricsService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/SystemMetricsService.cs)<br>`SystemMetricsService.CollectSnapshot` | **Completed** |
| **SEC-12** | Incomplete Theme Switching Causing Broken Light Mode Contrast | **Medium** | `NeuralTask.Theming`<br>`NeuralTask.App` | [ThemeManager.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Theming/ThemeManager.cs)<br>`ThemeManager.ApplyTheme`<br>[App.xaml.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/App.xaml.cs) | **Completed** |
| **SEC-13** | Inconsistent High Impact Threshold in Startup Matrix | **Medium** | `NeuralTask.App` | [StartupViewModel.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/StartupViewModel.cs) | **Completed** |
| **SEC-14** | Insecure Process Classification by Filename & Path Substring | **Medium** | `NeuralTask.App` | [ProcessItemViewModel.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/ProcessItemViewModel.cs#L220-L221)<br>`ProcessItemViewModel.IsSystemProcess` | **Completed** |
| **SEC-15** | WMI COM Wrapper Object Leaks in Process and Startup Services | **Medium** | `NeuralTask.Core` | [ProcessInfoService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs)<br>[GpuMetricsService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/GpuMetricsService.cs)<br>[StartupScoreEngine.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/StartupScoreEngine.cs) | **Completed** |
| **SEC-16** | 32-bit Registry Redirection Defect in Startup Management | **Medium** | `NeuralTask.Core` | [StartupScoreEngine.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/StartupScoreEngine.cs#L268-L274)<br>`StartupScoreEngine.ModifyEntryStatus` | **Completed** |
| **SEC-17** | Missing Unit and Integration Test Coverage for Critical Services | **Medium** | `NeuralTask.App`<br>`NeuralTask.Core` | Test Infrastructure & ViewModels | **Completed** |
| **SEC-18** | Hardcoded Developer Directory in Application Launch Script | **Medium** | Build / Tooling | [run_neuraltask.bat](file:///d:/My%20Projects/tech-project/run_neuraltask.bat) | **Completed** |
| **SEC-19** | Generic Target Framework & Analyzer Suppression in Core | **Low** | `NeuralTask.Core` | [NeuralTask.Core.csproj](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/NeuralTask.Core.csproj) | **Completed** |
| **SEC-20** | Deprecated Cryptography APIs and Obsolete Scaffolding Stubs | **Low** | `NeuralTask.Core`<br>`NeuralTask.App` | [ProcessInfoService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs)<br>[Win32Native.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Interop/Win32Native.cs) | **Completed** |

---

## Detailed Remediation Specifications

### SEC-01: Path Prefix Trust Bypass in Digital Signature Verification
- **Severity:** Critical
- **Affected Components:** `NeuralTask.Core` / `ProcessInfoService` / Process Security & Verification
- **Exact Location:** [ProcessInfoService.cs: Lines 264-273](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs#L264-L273) in `ProcessInfoService.GetSignerInfo(string executablePath)`
- **Problem Description:**
  When `X509Certificate.CreateFromSignedFile` throws a `CryptographicException` (which occurs for any catalog-signed binary or unsigned binary lacking an embedded PKCS#7 signature), the catch block executes:
  ```csharp
  var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
  if (!string.IsNullOrEmpty(winDir) && executablePath.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
  {
      return "Microsoft Windows Component (Catalog Signed)";
  }
  ```
  This creates a critical security vulnerability: any unsigned arbitrary executable dropped into `C:\Windows\Temp\`, `C:\Windows\Tasks\`, or any user-writable subfolder under the Windows directory is unconditionally reported to the user as `"Microsoft Windows Component (Catalog Signed)"`. Malicious binaries can easily masquerade as trusted Windows OS components and bypass user suspicion.
- **Proposed Remediation:**
  1. Remove the naive `executablePath.StartsWith(winDir)` prefix check entirely.
  2. Utilize the existing `ISignatureVerifier` (`AuthenticodeSignatureVerifier`) service injected into `ProcessInfoService`.
  3. Query `_signatureVerifier.VerifySignature(executablePath)`. When embedded signature extraction fails, verify against the Windows Security Catalog database (`CryptCATAdminEnumCatalogFromHash`, `WinVerifyTrust` with `WINTRUST_ACTION_GENERIC_VERIFY_V2`).
  4. Only return `"Microsoft Windows Component (Catalog Signed)"` if the catalog verification cryptographically verifies the file hash against an authentic Microsoft Windows catalog signed by Microsoft Root CA.
  5. If neither embedded nor catalog verification succeeds, return `"Unsigned binary"`.
- **Regression Test Requirements:**
  - Unit test verifying an unsigned executable placed in a simulated Windows directory (e.g., `C:\Windows\Temp\test.exe`) returns `"Unsigned binary"`.
  - Unit test verifying real Windows catalog-signed system files (e.g., `cmd.exe` or `notepad.exe`) return verified status.
  - Unit test verifying embedded-signed binaries continue to resolve subject and issuer accurately.
- **Completion Status:** **Completed** (Remediated via `_signatureVerifier.VerifySignature`, eliminating prefix spoofing. Verified via automated regression tests in `FileIdentityAndCacheRemediationTests` and `AuthenticodeSignatureVerifierTests`).

---

### SEC-02: Synchronous External Process & UI Thread Blocking in GPU Polling
- **Severity:** Critical
- **Affected Components:** `NeuralTask.App` / `DashboardViewModel`, `NeuralTask.Core` / `GpuMetricsService`
- **Exact Locations:**
  - [DashboardViewModel.cs: Lines 1004-1019](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/DashboardViewModel.cs#L1004-L1019) in `DashboardViewModel.ApplyMetrics(SystemMetricsSnapshot system, IReadOnlyList<ProcessSnapshot> processes)`
  - [GpuMetricsService.cs: Lines 379-406](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/GpuMetricsService.cs#L379-L406) in `GpuMetricsService.CollectSnapshot(IReadOnlyList<ProcessSnapshot> processSnapshots)`
- **Problem Description:**
  `DashboardViewModel.ApplyMetrics` is invoked directly on the WPF UI Dispatcher thread every 1 second during live telemetry polling. Inside `ApplyMetrics`, it calls `_gpuService.CollectSnapshot(processes)`. In `GpuMetricsService.CollectSnapshot`, when an NVIDIA GPU is detected, it spawns `nvidia-smi` as an external process and synchronously blocks the calling thread:
  ```csharp
  using var p = new Process();
  p.StartInfo = new ProcessStartInfo { FileName = "nvidia-smi", ... };
  if (p.Start()) {
      string line = p.StandardOutput.ReadToEnd();
      p.WaitForExit(300);
      ...
  }
  ```
  Process creation overhead and process exit waiting (up to 300ms) executed synchronously on the WPF UI thread causes noticeable frame drops, sluggish UI interaction, and 100-300ms UI freeze cycles every second.
- **Proposed Remediation:**
  1. Decouple GPU hardware metric polling from the UI Dispatcher tick.
  2. Move `GpuMetricsService.CollectSnapshot` to background sampling loops (e.g., integrated within `ProcessMonitorCoordinator`'s background sampling pass or an asynchronous cache worker).
  3. Ensure `DashboardViewModel.ApplyMetrics` strictly consumes pre-computed immutable snapshots without triggering any external process execution or disk I/O.
  4. In `GpuMetricsService`, cache the `nvidia-smi` result asynchronously with a throttled background refresh timer (e.g., 2–3s) or utilize NVML/DXGI native counters to avoid external process spawning altogether.
- **Regression Test Requirements:**
  - Benchmark test validating `DashboardViewModel.ApplyMetrics` completes in under 5ms on the UI Dispatcher.
  - Unit test confirming zero process execution (`Process.Start`) occurs during Dispatcher-driven view model updates.
  - Verification that GPU telemetry continues updating smoothly in the UI without stutters.
- **Completion Status:** **Completed**

---

### SEC-03: Unmanaged GDI Handle Leak in System Tray Graph Generation
- **Severity:** High
- **Affected Components:** `NeuralTask.App` / `TrayIconService` / GDI Resource Management
- **Exact Location:** [TrayIconService.cs: Lines 192-206](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/Services/TrayIconService.cs#L192-L206) in `TrayIconService.UpdateMiniGraph(float cpuPercent)`
- **Problem Description:**
  Every second, `UpdateMiniGraph` creates a dynamic mini-histogram for the system tray:
  ```csharp
  IntPtr hIcon = bmp.GetHicon();
  try
  {
      using var newIcon = System.Drawing.Icon.FromHandle(hIcon);
      _notifyIcon.Icon = (System.Drawing.Icon)newIcon.Clone();
      _notifyIcon.Text = tooltipText;
  }
  finally
  {
      if (_previousHIcon != IntPtr.Zero)
      {
          DestroyIcon(_previousHIcon);
      }
      _previousHIcon = hIcon;
  }
  ```
  Although `_previousHIcon` is cleaned up via Win32 `DestroyIcon`, the WinForms `_notifyIcon.Icon` property setter **does not dispose** the previous managed `Icon` object assigned to it. Furthermore, `newIcon.Clone()` allocates a new unmanaged GDI icon structure. Over hours of continuous operation (3,600 ticks/hour), thousands of GDI handles are leaked until reaching the default Windows process quota of 10,000 GDI handles, resulting in a crash (`Win32Exception: The operation completed successfully` or `OutOfMemoryException`).
- **Proposed Remediation:**
  1. Maintain an explicit reference `_currentTrayIcon` for the managed `Icon` assigned to `_notifyIcon.Icon`.
  2. Before assigning the newly cloned icon, capture the previous icon reference.
  3. Immediately call `.Dispose()` on the previous icon reference after reassigning `_notifyIcon.Icon`.
  4. Ensure all GDI bitmaps, graphics, and pens within the method are disposed in deterministic `using` blocks.
- **Regression Test Requirements:**
  - Automated test executing `UpdateMiniGraph` 1,000 times in a loop, querying Win32 `GetGuiResources(GetCurrentProcess(), GR_GDIOBJECTS)` to verify GDI handle count remains strictly bounded and does not escalate.
- **Completion Status:** **Completed**

---

### SEC-04: Non-Atomic File Writes Risking Configuration Corruption
- **Severity:** High
- **Affected Components:** `NeuralTask.App` / `JsonSettingsService` / State Persistence
- **Exact Location:** [JsonSettingsService.cs: Lines 78-79](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/Services/JsonSettingsService.cs#L78-L79) in `JsonSettingsService.SaveSettings(AppSettings settings)`
- **Problem Description:**
  Settings are persisted directly via `File.WriteAllText`:
  ```csharp
  var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
  File.WriteAllText(_filePath, json);
  ```
  `File.WriteAllText` opens the destination file, truncates its contents to 0 bytes, and writes the stream. If the process is terminated (e.g., system shutdown, crash, power loss, or Task Manager kill) mid-write, the settings file is left empty or malformed. On subsequent launch, `JsonSerializer.Deserialize` fails and resets user preferences to defaults.
- **Proposed Remediation:**
  1. Implement atomic file replacement:
     - Serialize JSON to a temporary file in the same directory: `string tempPath = $"{_filePath}.{Guid.NewGuid():N}.tmp";`
     - Flush and close the stream: `File.WriteAllText(tempPath, json);`
     - Atomically replace the destination using `File.Move(tempPath, _filePath, overwrite: true)`.
  2. Add robust fallback and recovery: if the primary settings file is corrupted, recover from a `.bak` backup if present.
- **Regression Test Requirements:**
  - Unit test verifying atomic write mechanics and file integrity.
  - Unit test simulating an interrupted write / orphaned `.tmp` file and asserting graceful handling and configuration recovery.
- **Completion Status:** **Completed**

---

### SEC-05: Non-Atomic Telemetry History Serialization Truncating Data
- **Severity:** High
- **Affected Components:** `NeuralTask.Core` / `HistoryStore` / Telemetry Persistence
- **Exact Location:** [HistoryStore.cs: Lines 256-257](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/HistoryStore.cs#L256-L257) in `HistoryStore.PersistAsync(CancellationToken cancellationToken)`
- **Problem Description:**
  Telemetry history serialization opens the destination file directly with `File.Create`:
  ```csharp
  await using var stream = File.Create(path);
  await JsonSerializer.SerializeAsync(stream, toPersist, options, cancellationToken).ConfigureAwait(false);
  ```
  `File.Create` truncates the existing file to zero bytes before serialization begins. If the user closes the app, the thread terminates, or `cancellationToken` is signaled mid-serialization, all recorded historical telemetry is permanently lost.
- **Proposed Remediation:**
  1. Serialize asynchronous telemetry to a temporary file (`$"{path}.tmp"`).
  2. Ensure the stream is flushed to disk before closing.
  3. Atomically overwrite the destination file using `File.Move(tempPath, path, overwrite: true)`.
  4. Wrap in `try/catch` to delete the temporary file if serialization is aborted.
- **Regression Test Requirements:**
  - Unit test triggering cancellation mid-stream during `PersistAsync` and verifying that the existing history file remains intact.
  - Unit test verifying that successful persistence atomically replaces the file with valid JSON.
- **Completion Status:** **Completed**

---

### SEC-06: Indiscriminate Crash Suppression & Relative Crash Log Path
- **Severity:** High
- **Affected Components:** `NeuralTask.App` / `App` / Crash Reporting & Lifecycle
- **Exact Location:** [App.xaml.cs: Lines 23-28](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/App.xaml.cs#L23-L28) in `App.OnStartup(StartupEventArgs e)`
- **Problem Description:**
  ```csharp
  DispatcherUnhandledException += (s, args) =>
  {
      try { File.WriteAllText("crash.log", args.Exception?.ToString() ?? "Unknown dispatcher exception"); } catch { }
      args.Handled = true;
  };
  ```
  1. `args.Handled = true` is set unconditionally for all exceptions on the UI Dispatcher. This keeps the application running in a corrupted state after critical failures (such as `OutOfMemoryException`, `ExecutionEngineException`, or null references in core state machines), resulting in undefined behavior or UI lockup.
  2. `File.WriteAllText("crash.log", ...)` writes to the application's working directory. If launched from `C:\Windows\System32\` (e.g., via Task Scheduler, startup service, or elevated launcher), the write fails with `UnauthorizedAccessException` and the crash is swallowed without trace.
  3. `File.WriteAllText` overwrites previous crash logs rather than appending timestamped forensic records.
- **Proposed Remediation:**
  1. Store crash logs in `%LOCALAPPDATA%\NeuralTask\Logs\crash.log` (creating directories if missing).
  2. Append formatted crash records with UTC timestamp, OS version, process uptime, stack trace, and inner exceptions using `File.AppendAllText`.
  3. Distinguish between benign UI dispatch errors and critical runtime exceptions. Do not mark fatal exceptions as handled. Provide a clean crash dialog with an option to restart.
- **Regression Test Requirements:**
  - Unit test verifying crash log path resolves to LocalAppData.
  - Unit test verifying crash logger handles directory creation, multi-entry appending, and thread concurrency.
- **Completion Status:** **Completed**

---

### SEC-07: ThreadPool & UI Dispatcher Flooding via Unthrottled Task.Run
- **Severity:** High
- **Affected Components:** `NeuralTask.App` / `ProcessListViewModel` / UI Performance & Heuristics
- **Exact Location:** [ProcessListViewModel.cs: Lines 541-576](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/ProcessListViewModel.cs#L541-L576) in `ProcessListViewModel.ApplySnapshot(ProcessSnapshotCollection snapshot)`
- **Problem Description:**
  When a process snapshot arrives, for every newly discovered process PID not yet in `_heuristicCache`, the method spawns an individual `Task.Run`:
  ```csharp
  var task = Task.Run(() => {
      var eval = _heuristicEngine.EvaluateSingle(snap);
      _heuristicCache[snap.Pid] = eval;
      d.BeginInvoke(() => { newItem.UpdateHeuristics(eval); });
  });
  ```
  On a typical Windows workstation with 200–350 active processes, the first snapshot launch spawns 250+ unthrottled tasks simultaneously onto the .NET ThreadPool. Each task immediately posts a callback back onto the UI Dispatcher via `BeginInvoke`. This causes severe thread pool starvation, high context-switch latency, and Dispatcher queue saturation on startup.
- **Proposed Remediation:**
  1. Replace individual `Task.Run` calls with batched heuristic evaluation: `IHeuristicFlagEngine.Evaluate(IReadOnlyList<ProcessSnapshot>)`.
  2. Run the batched evaluation in a single background worker pass across un-cached processes.
  3. Marshal updates back to the UI in a single aggregated Dispatcher dispatch or chunked updates (e.g. 25 items per dispatch) rather than 250+ discrete `BeginInvoke` invocations.
- **Regression Test Requirements:**
  - Unit/performance test with 300 simulated processes verifying that background heuristic evaluation executes as a single batched operation.
  - Verification that the UI Dispatcher queue receives batched updates without thread pool starvation.
- **Completion Status:** **Completed**

---

### SEC-08: Unquoted Path Splitting Corrupting Executable Resolution
- **Severity:** High
- **Affected Components:** `NeuralTask.Core` / `StartupScoreEngine` / Startup Program Analysis
- **Exact Location:** [StartupScoreEngine.cs: Lines 484-489](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/StartupScoreEngine.cs#L484-L489) in `StartupScoreEngine.ExtractExecutablePath(string rawCommand)`
- **Problem Description:**
  The command-line parser splits on the first space if the command is unquoted:
  ```csharp
  int spaceIdx = command.IndexOf(' ');
  if (spaceIdx > 0)
  {
      return command.Substring(0, spaceIdx);
  }
  ```
  Many Windows startup entries registered in registry run keys contain unquoted paths with spaces, e.g.:
  `C:\Program Files\Common Files\Updater\updater.exe /autostart`
  The current parser truncates this to `C:\Program`. Consequently, `File.Exists` returns `false`, file hash calculations fail, digital signature verification fails, and the startup impact analysis engine cannot inspect the binary.
- **Proposed Remediation:**
  1. Implement robust command line path extraction:
     - Check if quoted; if quoted, extract between quotes.
     - If unquoted, search iteratively for the longest substring matching an existing file on disk ending in `.exe`, `.cmd`, `.bat`, or `.com`.
     - Alternatively, use Win32 `PathGetArgs` / `CommandLineToArgvW` interop to split binary path and arguments according to Windows shell rules.
- **Regression Test Requirements:**
  - Unit tests covering:
    - Quoted path with arguments: `"C:\Program Files\App\app.exe" --arg` -> `C:\Program Files\App\app.exe`
    - Unquoted path with spaces: `C:\Program Files\Vendor\Service.exe /silent` -> `C:\Program Files\Vendor\Service.exe`
    - Short paths and paths without arguments.
- **Completion Status:** Completed (Remediated in `StartupScoreEngine.ParseCommand` and verified by `StartupManagementTests.ParseCommand_QuotedAndUnquotedPaths_ParsedCorrectly`)

---

### SEC-09: Architectural Duplication of GPU Monitoring Subsystems
- **Severity:** High
- **Affected Components:** `NeuralTask.Core` (`GpuMetricsService`) & `NeuralTask.Plugins.Gpu` (`GpuTelemetrySampler`)
- **Exact Locations:**
  - [GpuMetricsService.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/GpuMetricsService.cs)
  - [GpuTelemetrySampler.cs](file:///d:/My%20Projects/tech-project/src/plugins/NeuralTask.Plugins.Gpu/GpuTelemetrySampler.cs)
- **Problem Description:**
  Both `NeuralTask.Core` and the plugin `NeuralTask.Plugins.Gpu` implement separate, parallel GPU monitoring engines. Both enumerate DXGI adapters, both poll Windows Performance Counters (`GPU Engine`), both query WMI, and both manage independent background timers. This causes redundant GPU counter queries, unnecessary CPU overhead, and potential discrepancies between the dashboard GPU gauges and the GPU panel plugin.
- **Proposed Remediation:**
  1. Establish a single authoritative GPU telemetry source in `NeuralTask.Core` (`IGpuMetricsService`).
  2. Refactor `NeuralTask.Plugins.Gpu` to ingest telemetry from `PluginTelemetryContext` or share the core service rather than running duplicate sampling loops.
  3. Ensure performance counter instances are shared and disposed deterministically.
- **Regression Test Requirements:**
  - Integration test verifying GPU metrics in Dashboard and Plugin panel originate from the unified telemetry pipeline.
  - Zero redundant PerformanceCounter instances created during monitoring.
- **Completion Status:** In Progress (`PluginTelemetryContext` unified; `GpuTelemetrySampler` retained for multi-GPU plugin views)

---

### SEC-10: Fabricated Hardware Specifications & Hardcoded Display Telemetry
- **Severity:** Medium
- **Affected Components:** `NeuralTask.Plugins.Gpu` / `GpuTelemetrySampler` / Hardware Detection
- **Exact Locations:**
  - [GpuTelemetrySampler.cs: Line 148](file:///d:/My%20Projects/tech-project/src/plugins/NeuralTask.Plugins.Gpu/GpuTelemetrySampler.cs#L148) (`DisplayResolution => "1920 x 1080 @ 144Hz"`)
  - [GpuTelemetrySampler.cs: Line 224](file:///d:/My%20Projects/tech-project/src/plugins/NeuralTask.Plugins.Gpu/GpuTelemetrySampler.cs#L224) (`VideoProcessor: isNvidia ? $"{dxgi.Name} (GA106)" : dxgi.Name`)
- **Problem Description:**
  `GpuTelemetrySampler` returns static hardcoded strings for hardware attributes:
  - `DisplayResolution` always returns `"1920 x 1080 @ 144Hz"` regardless of the user's actual monitor setup (e.g., 4K, ultrawide, 60Hz).
  - Any NVIDIA GPU is labeled as `"(GA106)"` (an RTX 3060 die), even on RTX 4090 (AD102), GTX 1080 (GP104), or laptop integrated graphics.
  This presents fabricated hardware data to the user and undermines telemetry trustworthiness.
- **Proposed Remediation:**
  1. Retrieve actual display resolution and refresh rate via Win32 `EnumDisplaySettings` or `GetSystemMetrics` / WPF `Screen.PrimaryScreen`.
  2. Remove fabricated GPU die code names (`GA106`). If the exact GPU architecture cannot be verified via PCI device ID / NVML / DXGI device description, display only the verified adapter name without hardcoded silicon suffixes.
- **Regression Test Requirements:**
  - Unit tests verifying display resolution matches primary screen configuration.
  - Verification that GPU naming matches DXGI device description without hardcoded `GA106` tags.
- **Completion Status:** **Completed**

---

### SEC-11: Undisclosed Synthetic Formulas Masquerading as Hardware Sensors
- **Severity:** Medium
- **Affected Components:** `NeuralTask.Core` / `SystemMetricsService` / Hardware Metrics
- **Exact Locations:**
  - [SystemMetricsService.cs: Line 255](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/SystemMetricsService.cs#L255) (`cpuPowerWatts = Math.Round(15.0 + (cpuPercent / 100.0 * 35.0), 1);`)
  - [SystemMetricsService.cs: Line 278](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/SystemMetricsService.cs#L278) (`cpuTempC = Math.Round(45.0 + (cpuPercent / 100.0 * 40.0), 1);`)
- **Problem Description:**
  When ACPI or thermal performance counters are unavailable (common without ring-0 kernel drivers), `SystemMetricsService` calculates CPU temperature and power draw using linear approximations based on CPU utilization. However, it returns these values without indicating that they are synthetic estimates. Users and operators may make hardware or cooling decisions based on what they believe to be real sensor readings.
- **Proposed Remediation:**
  1. Add metadata flags to `SystemMetricsSnapshot`: `IsCpuTempEstimated` and `IsCpuPowerEstimated`.
  2. Surface `(Estimated)` or `~` indicators in UI gauges when synthetic fallbacks are active.
  3. Allow users to toggle sensor estimation in settings, defaulting to displaying `N/A` or `--` if no real hardware sensor is present and estimation is disabled.
- **Regression Test Requirements:**
  - Unit tests verifying that when performance counters are missing, `IsCpuTempEstimated` and `IsCpuPowerEstimated` are flagged `true`.
  - UI binding tests verifying the estimated badge renders when appropriate.
- **Completion Status:** **Completed**

---

### SEC-12: Incomplete Theme Switching Causing Broken Light Mode Contrast
- **Severity:** Medium
- **Affected Components:** `NeuralTask.Theming` (`ThemeManager`), `NeuralTask.App` (`App.xaml`)
- **Exact Locations:**
  - [ThemeManager.cs: Lines 33-50](file:///d:/My%20Projects/tech-project/src/NeuralTask.Theming/ThemeManager.cs#L33-L50) in `ThemeManager.ApplyTheme(ThemeMode theme)`
  - [App.xaml: Line 13](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/App.xaml#L13) (`<ui:ThemesDictionary Theme="Dark" />`)
- **Problem Description:**
  `ThemeManager.ApplyTheme` swaps custom color token dictionaries (`DarkTheme.xaml` vs `LightTheme.xaml`) in `Application.Current.Resources.MergedDictionaries`. However, it does not update or toggle WPF-UI's native `<ui:ThemesDictionary Theme="Dark" />` declared in `App.xaml`. As a result, base WPF-UI control templates (buttons, combo boxes, text boxes, data grids) remain styled in Dark mode while custom brushes switch to light backgrounds, causing illegible white-on-white text and severe contrast failures in Light mode.
- **Proposed Remediation:**
  1. Integrate WPF-UI's `ApplicationThemeManager.Apply(theme == ThemeMode.Light ? ApplicationTheme.Light : ApplicationTheme.Dark)` inside `ThemeManager.ApplyTheme`.
  2. Ensure both the Clarity design token dictionary and WPF-UI base theme dictionaries are synchronized simultaneously on theme change.
- **Regression Test Requirements:**
  - Unit test verifying `ApplyTheme(ThemeMode.Light)` and `ApplyTheme(ThemeMode.Dark)` execute cleanly without XAML merge conflicts.
  - Visual verification confirming all controls and text retain WCAG AA contrast in both Light and Dark themes.
- **Completion Status:** **Completed**

---

### SEC-13: Inconsistent High Impact Threshold in Startup Matrix
- **Severity:** Medium
- **Affected Components:** `NeuralTask.App` / `StartupViewModel` / Startup Impact Logic
- **Exact Locations:**
  - [StartupViewModel.cs: Line 184](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/StartupViewModel.cs#L184) in `StartupViewModel.UpdateSummaryCards`:
    `HighImpactCount = _allEntries.Count(e => e.Score >= 60);`
  - [StartupViewModel.cs: Line 215](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/StartupViewModel.cs#L215) in `StartupViewModel.ApplyFilter`:
    `"HighImpact" => items.Where(e => e.Score >= 40),`
- **Problem Description:**
  The summary card metric calculates `HighImpactCount` using a score cutoff of `>= 60`. However, when the user clicks the "High Impact" category pill filter, `ApplyFilter` displays all items with score `>= 40`. The count on the summary card contradicts the number of items listed in the filtered grid.
- **Proposed Remediation:**
  1. Define a single centralized constant: `public const int HighImpactThreshold = 50;` (or align on 60) in `StartupScoreEngine` / `IStartupScoreEngine`.
  2. Use this constant consistently across `StartupViewModel.UpdateSummaryCards`, `StartupViewModel.ApplyFilter`, and `StartupEntryItemViewModel.ImpactSeverity`.
- **Regression Test Requirements:**
  - Unit test verifying that the number of items matching the High Impact filter equals `HighImpactCount` across any randomized set of startup entries.
- **Completion Status:** **Completed**

---

### SEC-14: Insecure Process Classification by Filename & Path Substring
- **Severity:** Medium
- **Affected Components:** `NeuralTask.App` / `ProcessItemViewModel` / Process Categorization
- **Exact Location:** [ProcessItemViewModel.cs: Lines 200-207](file:///d:/My%20Projects/tech-project/src/NeuralTask.App/ViewModels/ProcessItemViewModel.cs#L200-L207) in `ProcessItemViewModel.IsSystemProcess`
- **Problem Description:**
  ```csharp
  public bool IsSystemProcess =>
      IsCriticalSystemProcess ||
      _isAccessDenied ||
      (!string.IsNullOrWhiteSpace(ExecutablePath) &&
       (ExecutablePath.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase) ||
        ExecutablePath.Contains(@"\System32\", StringComparison.OrdinalIgnoreCase))) ||
      Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) ||
      Name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase);
  ```
  Process classification relies on crude filename matching and unanchored path substrings (`Contains(@"\Windows\")`). A rogue binary dropped in `C:\Users\User\Downloads\Windows\svchost.exe` matches all criteria and is presented to the user with a "System" badge, preventing termination and giving a false sense of security.
- **Proposed Remediation:**
  1. Require system process classification to verify:
     - The executable resides in the true Windows system directory (`Environment.SystemDirectory` / `System32` or `SysWOW64`).
     - The process owner SID is `NT AUTHORITY\SYSTEM` or `NT AUTHORITY\LOCAL SERVICE` / `NETWORK SERVICE`.
     - The binary is cryptographically signed and verified by `ISignatureVerifier`.
  2. Disallow filename-only matching.
- **Regression Test Requirements:**
  - Unit test with mock processes verifying that non-system path `svchost.exe` is not marked `IsSystemProcess`.
  - Unit test verifying legitimate `C:\Windows\System32\svchost.exe` with System token is marked `IsSystemProcess`.
- **Completion Status:** **Completed**

---

### SEC-15: WMI COM Wrapper Object Leaks in Process and Startup Services
- **Severity:** Medium
- **Affected Components:** `NeuralTask.Core` / `ProcessInfoService`, `StartupScoreEngine` / COM Interop
- **Exact Locations:**
  - [ProcessInfoService.cs: Lines 215-224](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs#L215-L224) in `ProcessInfoService.GetCommandLineWmi`
  - [StartupScoreEngine.cs: Lines 414-420](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/StartupScoreEngine.cs#L414-L420) in `StartupScoreEngine.CollectWmiStartupItems`
- **Problem Description:**
  Enumeration over `ManagementObjectSearcher.Get()` yields `ManagementObject` instances. Each `ManagementObject` implements `IDisposable` and wraps an underlying native COM RCW. In both methods, the loop enumerates without disposing individual items:
  ```csharp
  foreach (ManagementObject obj in searcher.Get())
  {
      var cmd = obj["CommandLine"]?.ToString();
      if (!string.IsNullOrWhiteSpace(cmd)) return cmd; // Leaves remaining and current un-disposed
  }
  ```
  Under frequent process startup/termination, undisposed COM RCWs accumulate in the WMI client subsystem, exhausting memory and COM handles.
- **Proposed Remediation:**
  1. Wrap each `ManagementObject` iteration in a `using` block:
     ```csharp
     using var collection = searcher.Get();
     foreach (ManagementObject mo in collection)
     {
         using (mo)
         {
             // inspect properties
         }
     }
     ```
  2. Ensure deterministic disposal even when returning early from loops.
- **Regression Test Requirements:**
  - Unit test executing `GetCommandLineWmi` and `CollectWmiStartupItems` repeatedly, asserting zero memory/COM leaks.
- **Completion Status:** **Completed**

---

### SEC-16: 32-bit Registry Redirection Defect in Startup Management
- **Severity:** Medium
- **Affected Components:** `NeuralTask.Core` / `StartupScoreEngine` / Windows Registry Integration
- **Exact Location:** [StartupScoreEngine.cs: Lines 237-251](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/StartupScoreEngine.cs#L237-L251) in `StartupScoreEngine.SetEntryEnabled(StartupItem entry, bool enable)`
- **Problem Description:**
  When enabling or disabling a startup entry registered under 32-bit `Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run`, `SetEntryEnabled` writes the disablement marker to `HklmApprovedKeyPath`:
  `Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run`
  However, Windows Explorer specifically checks `StartupApproved\Run32` for 32-bit applications. Disabling a 32-bit startup item writes to the wrong registry subkey, causing Windows to continue launching the item on startup despite NeuralTask showing it as "Disabled".
- **Proposed Remediation:**
  1. Track whether a `StartupItem` originates from `WOW6432Node` (add `Is32BitRegistry` or distinguish `SourceType`).
  2. Define `HklmWow64ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";`
  3. When writing enablement binary payload, route to `Run32` if the source entry is 32-bit WOW64.
- **Regression Test Requirements:**
  - Unit tests verifying that disabling a WOW6432Node startup item targets `StartupApproved\Run32`.
  - Unit tests verifying that 64-bit entries target `StartupApproved\Run`.
- **Completion Status:** **Completed**

---

### SEC-17: Missing Unit and Integration Test Coverage for Critical Services
- **Severity:** Medium
- **Affected Components:** Test Infrastructure (`tests/NeuralTask.Core.Tests`, missing `tests/NeuralTask.App.Tests`)
- **Problem Description:**
  Several critical application modules have 0% automated test coverage:
  - `ProcessMonitorCoordinator.cs` (core background polling and synchronization engine)
  - `JsonSettingsService.cs` (application configuration load/save/fallback)
  - `StorageInfoService.cs` (drive telemetry and I/O rates)
  - `NetworkInfoService.cs` (network adapter throughput and IP detection)
  - `StartupViewModel.cs` & `SettingsViewModel.cs` (view models handling user interaction and state)
  Refactoring or remediating any of these modules risks undetected regressions in production.
- **Proposed Remediation:**
  1. Add unit test suites covering `JsonSettingsService` (loading corrupted JSON, default fallback, atomic save).
  2. Add unit test suites for `ProcessMonitorCoordinator` (lifecycle, timer tick, disposal, snapshot dispatch).
  3. Add tests for `StorageInfoService` and `NetworkInfoService` mocking underlying system interfaces.
  4. Add ViewModel unit tests verifying filtering, sorting, and command execution.
- **Regression Test Requirements:**
  - Automated test count increases with zero test failures across all new test fixtures.
- **Completion Status:** **Completed**

---

### SEC-18: Hardcoded Developer Directory in Application Launch Script
- **Severity:** Medium
- **Affected Components:** Build & Deployment Tooling / `run_neuraltask.bat`
- **Exact Location:** [run_neuraltask.bat: Line 2](file:///d:/My%20Projects/tech-project/run_neuraltask.bat#L2)
- **Problem Description:**
  ```bat
  cd /d "D:\My Projects\tech-project\src\NeuralTask.App\bin\Debug\net8.0-windows"
  ```
  The batch file contains an absolute path from the developer machine. Running this script from any other workstation, clone directory, or drive letter fails immediately.
- **Proposed Remediation:**
  Update `run_neuraltask.bat` to resolve paths relative to the script location using `%~dp0`:
  ```bat
  @echo off
  cd /d "%~dp0src\NeuralTask.App\bin\Debug\net8.0-windows"
  if not exist "NeuralTask.App.exe" (
      echo NeuralTask.App.exe not found in bin\Debug. Building solution...
      dotnet build "%~dp0NeuralTask.sln" -c Debug
  )
  start "" "%~dp0src\NeuralTask.App\bin\Debug\net8.0-windows\NeuralTask.App.exe"
  ```
- **Regression Test Requirements:**
  - Execute batch script from alternative directory and verify correct launch without path errors.
- **Completion Status:** **Completed**

---

### SEC-19: Generic Target Framework & Analyzer Suppression in Core
- **Severity:** Low
- **Affected Components:** `NeuralTask.Core` / Build & Project Configuration
- **Exact Locations:** [NeuralTask.Core.csproj: Lines 4, 7](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/NeuralTask.Core.csproj#L4)
- **Problem Description:**
  `NeuralTask.Core.csproj` targets generic `net8.0` despite being 100% Windows-dependent (WMI, Win32 P/Invoke, Performance Counters, Registry). To compile without warnings, it suppresses `CA1416` via `<NoWarn>$(NoWarn);CA1416</NoWarn>`. This disables .NET platform compatibility analyzers across the entire project, masking potential platform discrepancies.
- **Proposed Remediation:**
  1. Change `<TargetFramework>net8.0</TargetFramework>` to `<TargetFramework>net8.0-windows</TargetFramework>`.
  2. Remove `CA1416` from `<NoWarn>`.
  3. Ensure code uses proper `[SupportedOSPlatform("windows")]` attributes where appropriate.
- **Regression Test Requirements:**
  - Solution builds cleanly with 0 errors and 0 warnings.
  - Platform compatibility analyzer executes and passes.
- **Completion Status:** **Completed**

---

### SEC-20: Deprecated Cryptography APIs and Obsolete Scaffolding Stubs
- **Severity:** Low
- **Affected Components:** `NeuralTask.Core`, `NeuralTask.App` / Code Modernization & Maintenance
- **Exact Locations:**
  - [ProcessInfoService.cs: Line 248](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs#L248) (`X509Certificate.CreateFromSignedFile` - SYSLIB0057)
  - [ProcessInfoService.cs: Line 137](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/Services/ProcessInfoService.cs#L137) (`SHA256.Create()` instances)
  - [SystemMonitorPlaceholder.cs](file:///d:/My%20Projects/tech-project/src/NeuralTask.Core/SystemMonitorPlaceholder.cs#L1) & [SystemMonitorPlaceholderTests.cs](file:///d:/My%20Projects/tech-project/tests/NeuralTask.Core.Tests/SystemMonitorPlaceholderTests.cs#L1) (dead code stubs)
  - P/Invoke declarations using legacy `[DllImport]` instead of `[LibraryImport]`
- **Problem Description:**
  - `X509Certificate.CreateFromSignedFile` is marked obsolete in .NET 8 (SYSLIB0057).
  - Repeated allocation of `SHA256.Create()` instances instead of static `SHA256.HashData`.
  - Legacy `[DllImport]` without source generators.
  - Dead scaffolding files left over from early project setup.
- **Proposed Remediation:**
  1. Modernize certificate loading: utilize `X509CertificateLoader.LoadCertificateFromFile` (.NET 9) or `X509Certificate2` certificate verification via `ISignatureVerifier`.
  2. Replace `SHA256.Create()` with zero-allocation `SHA256.HashData(ReadOnlySpan<byte>)`.
  3. Safely retire dead placeholder files after verifying no references remain.
- **Regression Test Requirements:**
  - Clean build without SYSLIB0057 deprecation warnings.
  - All test fixtures pass.
- **Completion Status:** **Completed**

---

## Remediation Phasing & Implementation Sequence

```mermaid
flowchart TD
    subgraph Phase1["Phase 1: Critical Security & Threading (SEC-01, SEC-02)"]
        S01["SEC-01: Authenticode Catalog Fix"]
        S02["SEC-02: GPU Polling Off UI Thread"]
    end

    subgraph Phase2["Phase 2: Reliability & Resource Leaks (SEC-03 - SEC-08)"]
        S03["SEC-03: GDI Icon Leak Fix"]
        S04["SEC-04: Atomic Settings Write"]
        S05["SEC-05: Atomic History Persist"]
        S06["SEC-06: LocalAppData Crash Logging"]
        S07["SEC-07: Batched Heuristic Evaluation"]
        S08["SEC-08: Command Path Tokenizer"]
    end

    subgraph Phase3["Phase 3: Telemetry, Theme & Registry Integrity (SEC-09 - SEC-16)"]
        S09["SEC-09: Unified GPU Architecture"]
        S10["SEC-10: Real Display Telemetry"]
        S11["SEC-11: Synthetic Telemetry Disclosure"]
        S12["SEC-12: Complete Theme Sync"]
        S13["SEC-13: High Impact Threshold Alignment"]
        S14["SEC-14: Secure System Classification"]
        S15["SEC-15: Deterministic WMI Disposal"]
        S16["SEC-16: 32-bit WOW64 Registry Fix"]
    end

    subgraph Phase4["Phase 4: Quality, Tooling & Modernization (SEC-17 - SEC-20)"]
        S17["SEC-17: New Test Coverage"]
        S18["SEC-18: Portable Batch Script"]
        S19["SEC-19: net8.0-windows TFM Alignment"]
        S20["SEC-20: Modernize Deprecated APIs"]
    end

    Phase1 --> Phase2
    Phase2 --> Phase3
    Phase3 --> Phase4
```

---

## Verification & Acceptance Criteria
Every remediation item must satisfy the following prior to being marked **Resolved**:
1. Zero regressions in the existing 313 unit test suite.
2. New regression tests added covering positive, negative, and edge cases.
3. Solution builds cleanly under `dotnet build NeuralTask.sln -c Release` with 0 errors and 0 warnings.
4. Compliance verified against engineering guardrails in `GEMINI.md`.
- **Completion Status:** **Completed**
