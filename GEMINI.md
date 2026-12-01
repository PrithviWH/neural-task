# NeuralTask // Engineering & Architecture Guardrails

This repository contains NeuralTask, a high-performance Windows system telemetry HUD built with .NET 8, WPF, and native Win32/WMI interop. When modifying or extending code in this repository, strictly adhere to the following architectural guardrails:

## 1. UI Thread & Dispatcher Invariants
- **Zero Blocking on UI Thread:** Never execute external processes (`Process.Start`, `WaitForExit`), disk queries (`DriveInfo.GetDrives()`), WMI queries (`ManagementObjectSearcher`), or Windows Performance Counter polling directly on the WPF UI Dispatcher thread (e.g., inside `DashboardViewModel.ApplyMetrics` or View event handlers).
- **Background Sampling Only:** All native Win32, GPU, network, and storage polling must be executed asynchronously on background sampling threads (e.g., within `ProcessMonitorCoordinator` or background loops). Only push immutable snapshot results to the UI Dispatcher.
- **Batched Heuristic Evaluation:** Never launch unthrottled per-process background tasks (`Task.Run`) inside snapshot loops. Always utilize `IHeuristicFlagEngine.Evaluate(IReadOnlyList<ProcessSnapshot>)` to batch process triage in a single parallelized pass.

## 2. Security & Digital Signature Verification
- **Strict Authenticode Verification:** Never assume an executable is signed or trusted based on its file path (e.g., checking `StartsWith(C:\Windows)` or containing `\System32\`). Attackers can drop unsigned binaries into user-writable directories under `C:\Windows\Temp`.
- **Offline Catalog Checks:** Always verify signatures using `ISignatureVerifier` (`WinVerifyTrust` and `CryptCATAdmin` catalog verification).
- **Process Classification:** Do not classify a process as a legitimate "System Process" based solely on filename (e.g., `svchost.exe`). Verify that its executable path is located within the verified system directory and cryptographically signed.

## 3. Handle Lifecycle & Resource Management
- **GDI & System Tray Handles:** WinForms `NotifyIcon.Icon` does not dispose previous `Icon` instances when overwritten. When rendering live mini-graphs in `TrayIconService`, always store the previously active `Icon` reference and call `Dispose()` on it after assigning the new icon to prevent exhausting the Windows 10,000 GDI handle limit.
- **WMI COM Object Disposal:** Every `ManagementObject` returned during `searcher.Get()` enumeration wraps an unmanaged COM interface. Always wrap `ManagementObject` in a `using` statement or call `Dispose()` explicitly.
- **Process Handles:** When acquiring process handles via native Win32 `OpenProcess` or `CreateToolhelp32Snapshot`, ensure all handles are closed in deterministic `finally` blocks or encapsulated within `SafeProcessHandle`.

## 4. File Persistence & State Reliability
- **Atomic File Writes:** Never write configuration or history JSON directly to target files (`File.WriteAllText` or `File.Create`). Always write to a temporary file (`$"{filePath}.tmp"`), flush the stream, and atomically replace the destination file using `File.Move(tempPath, filePath, overwrite: true)`.
- **Path Resolution in Scripts:** Never hardcode absolute developer paths in batch files or tools. Always resolve paths relative to script location (e.g., `%~dp0`).
- **Crash Logging Paths:** Always write crash logs to `%LOCALAPPDATA%\NeuralTask\` rather than relative working directories, which fail with `UnauthorizedAccessException` when launched from system directories.
