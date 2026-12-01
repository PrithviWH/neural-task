using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.Win32;
using NeuralTask.Core.Common;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Startup Score Engine (PRD §8.3 & §11 Fallback):
/// Enumerates startup entries via Registry and WMI, correlates them with boot timing and live process telemetry,
/// and produces a normalized 0-100 impact score with an explainable time vs. resource contribution breakdown.
/// </summary>
[SupportedOSPlatform("windows")]
public class StartupScoreEngine : IStartupScoreEngine
{
    public const int HighImpactThreshold = 60;
    public const int ModerateImpactThreshold = 40;
    private const string HkcuRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string HklmRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string HklmWow64RunKeyPath = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

    private const string HkcuApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string HklmApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string HklmWow64ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";

    private static readonly byte[] EnabledBinaryPayload = { 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
    private static readonly byte[] DisabledBinaryPayload = { 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };

    public int BootWindowSeconds { get; set; } = 45;

    public virtual bool IsAdministrator
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public Task<IReadOnlyList<StartupEntry>> EnumerateStartupEntriesAsync(IReadOnlyList<ProcessSnapshot>? liveSnapshots = null)
    {
        return Task.Run<IReadOnlyList<StartupEntry>>(() =>
        {
            var entries = new Dictionary<string, StartupEntry>(StringComparer.OrdinalIgnoreCase);

            // 1. Enumerate HKCU Run Key
            EnumerateRegistryKey(Registry.CurrentUser, HkcuRunKeyPath, HkcuApprovedKeyPath, StartupSourceType.RegistryRunCurrentUser, entries, is32Bit: false);

            // 2. Enumerate HKLM Run Key
            EnumerateRegistryKey(Registry.LocalMachine, HklmRunKeyPath, HklmApprovedKeyPath, StartupSourceType.RegistryRunLocalMachine, entries, is32Bit: false);

            // 3. Enumerate HKLM WOW6432Node Run Key (routes to Run32 approved key path)
            EnumerateRegistryKey(Registry.LocalMachine, HklmWow64RunKeyPath, HklmWow64ApprovedKeyPath, StartupSourceType.RegistryRunLocalMachine, entries, is32Bit: true);

            // 4. Enumerate User Startup Folder
            EnumerateStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSourceType.StartupFolderCurrentUser, entries);

            // 5. Enumerate Common Startup Folder
            EnumerateStartupFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSourceType.StartupFolderLocalMachine, entries);

            // 6. Supplement with WMI Win32_StartupCommand (PRD §8.1)
            EnumerateWmiStartupCommands(entries);

            // 7. Correlate with live processes and calculate explainable scores
            var resultList = new List<StartupEntry>(entries.Values);
            foreach (var entry in resultList)
            {
                ProcessSnapshot? matchedProcess = null;
                if (liveSnapshots != null && liveSnapshots.Count > 0)
                {
                    matchedProcess = FindMatchingProcess(entry, liveSnapshots);
                    if (matchedProcess != null)
                    {
                        entry.AssociatedPid = matchedProcess.Pid;
                    }
                }

                entry.Score = CalculateScore(entry.Name, entry.ExecutablePath, matchedProcess);
            }

            return resultList
                .OrderByDescending(e => e.Score?.TotalScore ?? 0)
                .ThenBy(e => e.Name)
                .ToList();
        });
    }

    public StartupScoreBreakdown CalculateScore(
        string entryName,
        string? executablePath,
        ProcessSnapshot? liveProcess,
        TimeSpan? systemUptime = null)
    {
        double windowSeconds = Math.Max(15, BootWindowSeconds);
        var factors = new List<string>();

        if (liveProcess != null)
        {
            // Case 1: Active correlated process during logon / post-boot window
            var uptime = systemUptime ?? TimeSpan.FromMilliseconds(Environment.TickCount64);
            var bootTime = DateTime.Now - uptime;

            double bootDelaySeconds;
            if (liveProcess.StartTime.HasValue && liveProcess.StartTime.Value >= bootTime)
            {
                bootDelaySeconds = Math.Max(0.0, (liveProcess.StartTime.Value - bootTime).TotalSeconds);
            }
            else
            {
                bootDelaySeconds = 2.0; // Early logon start
            }

            double activeDurationSeconds = Math.Clamp(windowSeconds - (bootDelaySeconds > windowSeconds ? windowSeconds * 0.3 : bootDelaySeconds), 5.0, windowSeconds);

            // CPU time estimate based on process activity
            double cpuTimeSeconds = Math.Round((liveProcess.CpuPercent / 100.0) * activeDurationSeconds + (liveProcess.RamBytes > 200_000_000 ? 1.5 : 0.5), 2);
            long ioBytes = (long)Math.Max(liveProcess.DiskBytesPerSec * activeDurationSeconds, 1_500_000);

            // 1. Time Score (0 - 50 points):
            double bootContentionMultiplier = bootDelaySeconds < 15.0 ? 1.25 : 1.0;
            double timeRatio = Math.Clamp(activeDurationSeconds / windowSeconds, 0.0, 1.0);
            double timeScore = Math.Clamp(timeRatio * 40.0 * bootContentionMultiplier, 0.0, 50.0);

            // 2. Resource Score (0 - 50 points):
            double cpuRatio = Math.Clamp(cpuTimeSeconds / (windowSeconds * 0.15), 0.0, 1.0);
            double cpuComponent = cpuRatio * 30.0;

            double ioRatio = Math.Clamp((double)ioBytes / (80.0 * 1024.0 * 1024.0), 0.0, 1.0);
            double ioComponent = ioRatio * 20.0;

            double resourceScore = Math.Clamp(cpuComponent + ioComponent, 0.0, 50.0);

            // 3. Normalized Overall Impact Score (0 - 100)
            int totalScore = (int)Math.Clamp(Math.Round(timeScore + resourceScore), 0, 100);

            string rating = GetImpactRating(totalScore);
            double ioMb = Math.Round(ioBytes / (1024.0 * 1024.0), 1);
            string summary = $"Active for {activeDurationSeconds:0.0}s during logon window ({bootDelaySeconds:0.0}s post-boot delay), consuming {cpuTimeSeconds:0.0}s CPU time and {ioMb} MB I/O.";

            factors.Add($"Correlated live process active (PID {liveProcess.Pid})");
            factors.Add($"Sampled CPU load: {liveProcess.CpuPercent:0.0}%");
            factors.Add($"Sampled memory working set: {liveProcess.RamBytes / (1024.0 * 1024.0):0.0} MB");
            factors.Add($"Estimated disk throughput: {ioMb:0.0} MB");
            factors.Add($"Time contribution: {Math.Round(timeScore, 1)} / 50 pts; Resource contribution: {Math.Round(resourceScore, 1)} / 50 pts");
            factors.Add("Telemetry provenance: Live process sampling (Non-ETW fallback estimate)");

            return new StartupScoreBreakdown(
                TotalScore: totalScore,
                TimeScore: Math.Round(timeScore, 1),
                ResourceScore: Math.Round(resourceScore, 1),
                CpuTimeSeconds: Math.Round(cpuTimeSeconds, 2),
                IoBytes: ioBytes,
                ActiveDurationSeconds: Math.Round(activeDurationSeconds, 1),
                BootDelaySeconds: Math.Round(bootDelaySeconds, 1),
                ImpactRating: rating,
                Summary: summary,
                Origin: StartupScoreOrigin.Estimated,
                Confidence: StartupScoreConfidence.Medium,
                Methodology: "Live Process Telemetry Sampling (Non-ETW)",
                ScoringFactors: factors
            );
        }

        // Case 2 & 3: No live process currently running
        string? resolvedPath = null;
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            resolvedPath = PathSecurityHelper.NormalizePath(executablePath);
        }

        if (resolvedPath != null && File.Exists(resolvedPath))
        {
            long fileSizeBytes = 0;
            try
            {
                fileSizeBytes = new FileInfo(resolvedPath).Length;
            }
            catch { }

            double timeScore;
            double resourceScore;
            string category;

            if (fileSizeBytes > 80_000_000)
            {
                // Heavy Electron / Chromium runtime package (e.g. Teams, Discord, Spotify)
                timeScore = 32.0;
                resourceScore = 36.0;
                category = "Heavy Electron / Chromium runtime package (>80 MB)";
            }
            else if (fileSizeBytes > 10_000_000)
            {
                // Standard desktop application
                timeScore = 18.0;
                resourceScore = 18.0;
                category = "Standard native/managed application (10–80 MB)";
            }
            else
            {
                // Lightweight background utility / tray helper
                timeScore = 6.0;
                resourceScore = 6.0;
                category = "Lightweight background utility (<10 MB)";
            }

            int totalScore = (int)Math.Clamp(Math.Round(timeScore + resourceScore), 0, 100);
            string rating = GetImpactRating(totalScore);

            string sizeFormatted = FormatFileSize(fileSizeBytes);
            string summary = $"Estimated impact based on executable binary footprint ({sizeFormatted}) and application complexity. Process is not currently active; exact boot duration and I/O require an active ETW boot trace.";

            factors.Add($"Executable binary size: {sizeFormatted}");
            factors.Add($"Complexity category: {category}");
            factors.Add("Application state: Offline (Not active during session)");
            factors.Add("Exact boot duration and physical I/O unmeasured without active ETW boot trace");
            factors.Add($"Heuristic time contribution: {Math.Round(timeScore, 1)} / 50 pts; Resource contribution: {Math.Round(resourceScore, 1)} / 50 pts");
            factors.Add("Telemetry provenance: Static footprint heuristic");

            return new StartupScoreBreakdown(
                TotalScore: totalScore,
                TimeScore: Math.Round(timeScore, 1),
                ResourceScore: Math.Round(resourceScore, 1),
                CpuTimeSeconds: null, // Never fabricate precise values for unmeasured offline processes
                IoBytes: null,
                ActiveDurationSeconds: null,
                BootDelaySeconds: null,
                ImpactRating: rating,
                Summary: summary,
                Origin: StartupScoreOrigin.Estimated,
                Confidence: StartupScoreConfidence.Low,
                Methodology: "Static Executable Footprint Heuristic",
                ScoringFactors: factors
            );
        }

        // Case 3: Target binary missing or unresolvable
        factors.Add("Target binary could not be resolved or does not exist on disk");
        factors.Add("Process is not currently active");
        factors.Add("Telemetry data unavailable");

        return new StartupScoreBreakdown(
            TotalScore: 0,
            TimeScore: 0.0,
            ResourceScore: 0.0,
            CpuTimeSeconds: null,
            IoBytes: null,
            ActiveDurationSeconds: null,
            BootDelaySeconds: null,
            ImpactRating: "Unavailable",
            Summary: "Impact score unavailable: executable target could not be resolved or does not exist on disk.",
            Origin: StartupScoreOrigin.Unavailable,
            Confidence: StartupScoreConfidence.None,
            Methodology: "None (Target missing)",
            ScoringFactors: factors
        );
    }

    private static string GetImpactRating(int totalScore) => totalScore switch
    {
        >= 80 => "Severe",
        >= HighImpactThreshold => "High",
        >= ModerateImpactThreshold => "Moderate",
        >= 20 => "Low",
        _ => "Minimal"
    };

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    public bool SetEntryEnabled(StartupEntry entry, bool enable)
    {
        var result = ModifyEntryStatus(entry, enable);
        return result.Success;
    }

    public StartupOperationResult ModifyEntryStatus(StartupEntry entry, bool enable)
    {
        ArgumentNullException.ThrowIfNull(entry);

        try
        {
            // 1. Task 9: Do not report success when no change was made
            if (entry.IsEnabled == enable)
            {
                return StartupOperationResult.Unchanged(
                    $"Entry '{entry.Name}' is already {(enable ? "enabled" : "disabled")}. No change made.");
            }

            // 2. Task 7 & 8: Implement enable/disable operations only for mechanisms with verified support
            if (entry.SourceType == StartupSourceType.ScheduledTask ||
                entry.SourceType == StartupSourceType.OtherUnsupported)
            {
                Trace.TraceWarning($"Attempted to modify unsupported startup entry source '{entry.SourceType}' for '{entry.Name}'.");
                return StartupOperationResult.Unsupported(
                    $"Enable/disable operations are not supported for '{entry.SourceType}'. Only Registry Run keys and Startup Folders are supported.");
            }

            // 3. User Registry (HKCU)
            if (entry.SourceType == StartupSourceType.RegistryRunCurrentUser)
            {
                return ModifyRegistryEntry(Registry.CurrentUser, HkcuApprovedKeyPath, entry, enable);
            }

            // 4. Machine Registry (HKLM)
            if (entry.SourceType == StartupSourceType.RegistryRunLocalMachine)
            {
                if (!IsAdministrator)
                {
                    Trace.TraceWarning($"Access denied attempting to modify machine-wide registry entry '{entry.Name}'. Administrator elevation required.");
                    return StartupOperationResult.Denied(
                        $"Access denied: Administrator privileges are required to modify machine-wide startup entry '{entry.Name}'.");
                }

                // SEC-16: Route 32-bit WOW64 entries to StartupApproved\Run32
                bool isWow64 = entry.Is32BitRegistry ||
                               (!string.IsNullOrEmpty(entry.RegistryKeyPath) &&
                                entry.RegistryKeyPath.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase));

                string approvedPath = isWow64 ? HklmWow64ApprovedKeyPath : HklmApprovedKeyPath;
                return ModifyRegistryEntry(Registry.LocalMachine, approvedPath, entry, enable);
            }

            // 5. Startup Folders (CurrentUser & LocalMachine)
            if (entry.SourceType == StartupSourceType.StartupFolderCurrentUser ||
                entry.SourceType == StartupSourceType.StartupFolderLocalMachine)
            {
                if (entry.SourceType == StartupSourceType.StartupFolderLocalMachine && !IsAdministrator)
                {
                    Trace.TraceWarning($"Access denied attempting to modify all-users startup folder entry '{entry.Name}'. Administrator elevation required.");
                    return StartupOperationResult.Denied(
                        $"Access denied: Administrator privileges are required to modify all-users startup folder entry '{entry.Name}'.");
                }

                return ModifyStartupFolderEntry(entry, enable);
            }

            return StartupOperationResult.Unsupported(
                $"Unsupported startup source mechanism '{entry.SourceType}'.");
        }
        catch (UnauthorizedAccessException ex)
        {
            Trace.TraceWarning($"Access denied modifying startup entry '{entry.Name}': {ex.Message}");
            return StartupOperationResult.Denied($"Access denied: {ex.Message}");
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Failed to modify startup entry '{entry.Name}': {ex.Message}");
            return StartupOperationResult.Failure($"Failed to modify startup entry '{entry.Name}': {ex.Message}");
        }
    }

    private static StartupOperationResult ModifyRegistryEntry(
        RegistryKey rootKey,
        string approvedKeyPath,
        StartupEntry entry,
        bool enable)
    {
        try
        {
            using var key = rootKey.CreateSubKey(approvedKeyPath, true);
            if (key == null)
            {
                return StartupOperationResult.Failure(
                    $"Failed to open registry key '{rootKey.Name}\\{approvedKeyPath}' for writing.");
            }

            key.SetValue(entry.Name, enable ? EnabledBinaryPayload : DisabledBinaryPayload, RegistryValueKind.Binary);
            entry.IsEnabled = enable;
            return StartupOperationResult.Succeeded(
                $"Successfully {(enable ? "enabled" : "disabled")} registry startup entry '{entry.Name}'.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return StartupOperationResult.Denied($"Access denied writing to registry: {ex.Message}");
        }
        catch (Exception ex)
        {
            return StartupOperationResult.Failure($"Registry operation failed: {ex.Message}");
        }
    }

    private static StartupOperationResult ModifyStartupFolderEntry(StartupEntry entry, bool enable)
    {
        var currentPath = entry.FilePath ?? (File.Exists(entry.Location) ? entry.Location : entry.Command);
        if (string.IsNullOrEmpty(currentPath) || !File.Exists(currentPath))
        {
            return StartupOperationResult.NotFound(
                $"Cannot modify startup entry '{entry.Name}': Target file '{currentPath}' does not exist on disk.");
        }

        try
        {
            if (!enable)
            {
                if (currentPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                {
                    entry.IsEnabled = false;
                    return StartupOperationResult.Unchanged(
                        $"Startup file '{entry.Name}' is already disabled.");
                }

                var newPath = currentPath + ".disabled";
                // Safety rule: Never delete an existing destination file. If destination exists, abort safely.
                if (File.Exists(newPath))
                {
                    return StartupOperationResult.Failure(
                        $"Cannot disable '{entry.Name}': Destination file '{newPath}' already exists.");
                }

                File.Move(currentPath, newPath);
                entry.FilePath = newPath;
                entry.Command = newPath;
                if (entry.Location == currentPath)
                {
                    entry.Location = newPath;
                }
                if (entry.TargetPath == currentPath)
                {
                    entry.TargetPath = newPath;
                }
                entry.IsEnabled = false;
                return StartupOperationResult.Succeeded(
                    $"Successfully disabled startup folder entry '{entry.Name}'.");
            }
            else
            {
                if (!currentPath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                {
                    entry.IsEnabled = true;
                    return StartupOperationResult.Unchanged(
                        $"Startup file '{entry.Name}' is already enabled.");
                }

                var newPath = currentPath.Substring(0, currentPath.Length - ".disabled".Length);
                // Safety rule: Never delete an existing destination file. If destination exists, abort safely.
                if (File.Exists(newPath))
                {
                    return StartupOperationResult.Failure(
                        $"Cannot enable '{entry.Name}': Destination file '{newPath}' already exists.");
                }

                File.Move(currentPath, newPath);
                entry.FilePath = newPath;
                entry.Command = newPath;
                if (entry.Location == currentPath)
                {
                    entry.Location = newPath;
                }
                if (entry.TargetPath == currentPath)
                {
                    entry.TargetPath = newPath;
                }
                entry.IsEnabled = true;
                return StartupOperationResult.Succeeded(
                    $"Successfully enabled startup folder entry '{entry.Name}'.");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            return StartupOperationResult.Denied(
                $"Access denied renaming startup folder entry '{currentPath}': {ex.Message}");
        }
        catch (Exception ex)
        {
            return StartupOperationResult.Failure(
                $"Failed to rename startup folder file: {ex.Message}");
        }
    }

    private void EnumerateRegistryKey(
        RegistryKey rootKey,
        string runPath,
        string approvedPath,
        StartupSourceType sourceType,
        Dictionary<string, StartupEntry> destination,
        bool is32Bit = false)
    {
        try
        {
            using var runKey = rootKey.OpenSubKey(runPath, false);
            if (runKey == null) return;

            using var approvedKey = rootKey.OpenSubKey(approvedPath, false);

            foreach (var valueName in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName)) continue;

                var command = runKey.GetValue(valueName)?.ToString() ?? string.Empty;
                ParseCommand(command, out string? targetPath, out string? arguments);

                bool isEnabled = true;
                if (approvedKey != null)
                {
                    if (approvedKey.GetValue(valueName) is byte[] binaryData && binaryData.Length > 0)
                    {
                        // 0x02 = Enabled, 0x03 or 0x01 = Disabled
                        isEnabled = (binaryData[0] == 0x02);
                    }
                }

                string regPath = $@"{rootKey.Name}\{runPath}";
                var id = $"{sourceType}_{valueName}";
                destination[id] = new StartupEntry(
                    id: id,
                    name: valueName,
                    command: command,
                    executablePath: targetPath,
                    location: regPath,
                    sourceType: sourceType,
                    isEnabled: isEnabled,
                    filePath: targetPath,
                    containingDirectory: !string.IsNullOrEmpty(targetPath) ? Path.GetDirectoryName(targetPath) : null,
                    registryKeyPath: regPath,
                    arguments: arguments,
                    is32BitRegistry: is32Bit
                );
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to enumerate registry key '{rootKey.Name}\\{runPath}': {ex.Message}");
        }
    }

    private void EnumerateStartupFolder(string folderPath, StartupSourceType sourceType, Dictionary<string, StartupEntry> destination)
    {
        if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return;

        try
        {
            var files = Directory.GetFiles(folderPath);
            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                bool isEnabled = !fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                var effectiveFileName = isEnabled ? fileName : fileName.Substring(0, fileName.Length - 9);
                var cleanName = Path.GetFileNameWithoutExtension(effectiveFileName);

                var id = $"{sourceType}_{effectiveFileName}";
                if (!destination.ContainsKey(id))
                {
                    var targetPath = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? null : file;
                    var entry = new StartupEntry(
                        id: id,
                        name: cleanName,
                        command: file,
                        executablePath: targetPath,
                        location: file,
                        sourceType: sourceType,
                        isEnabled: isEnabled,
                        filePath: file,
                        containingDirectory: folderPath,
                        registryKeyPath: null,
                        arguments: null,
                        is32BitRegistry: false
                    );
                    destination[id] = entry;
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"Failed to enumerate startup folder '{folderPath}': {ex.Message}");
        }
    }

    private void EnumerateWmiStartupCommands(Dictionary<string, StartupEntry> destination)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Caption, Command, Description, Location, User FROM Win32_StartupCommand");
            using var collection = searcher.Get();

            foreach (ManagementObject item in collection)
            {
                using (item) // SEC-15: dispose WMI COM object RCW
                {
                    var name = item["Caption"]?.ToString() ?? item["Description"]?.ToString() ?? string.Empty;
                    var command = item["Command"]?.ToString() ?? string.Empty;
                    var location = item["Location"]?.ToString() ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(name)) continue;

                    // Avoid duplicating entries already retrieved via direct Registry or Startup folders
                    bool alreadyExists = destination.Values.Any(existing =>
                        existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(existing.Command) && existing.Command.Equals(command, StringComparison.OrdinalIgnoreCase)));

                    if (alreadyExists) continue;

                    var sourceType = ClassifyStartupSource(location, command, out bool is32Bit);
                    ParseCommand(command, out string? targetPath, out string? arguments);

                    string containingDir = string.Empty;
                    if (sourceType == StartupSourceType.StartupFolderCurrentUser || sourceType == StartupSourceType.StartupFolderLocalMachine)
                    {
                        containingDir = location;
                    }
                    else if (!string.IsNullOrEmpty(targetPath))
                    {
                        containingDir = Path.GetDirectoryName(targetPath) ?? string.Empty;
                    }

                    string? regKey = (sourceType == StartupSourceType.RegistryRunLocalMachine || sourceType == StartupSourceType.RegistryRunCurrentUser)
                        ? location
                        : null;

                    var id = $"WMI_{location}_{name}";
                    if (!destination.ContainsKey(id))
                    {
                        destination[id] = new StartupEntry(
                            id: id,
                            name: name,
                            command: command,
                            executablePath: targetPath,
                            location: location,
                            sourceType: sourceType,
                            isEnabled: true,
                            filePath: targetPath,
                            containingDirectory: containingDir,
                            registryKeyPath: regKey,
                            arguments: arguments,
                            is32BitRegistry: is32Bit
                        );
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning($"WMI startup command enumeration failed: {ex.Message}");
        }
    }

    public static StartupSourceType ClassifyStartupSource(string location, string? command, out bool is32Bit)
    {
        is32Bit = false;
        if (string.IsNullOrWhiteSpace(location))
        {
            return StartupSourceType.OtherUnsupported;
        }

        var loc = location.Trim();

        // 1. Check for Scheduled Tasks
        if (loc.StartsWith("Task", StringComparison.OrdinalIgnoreCase) ||
            loc.Contains("ScheduledTask", StringComparison.OrdinalIgnoreCase) ||
            loc.Contains(@"\Tasks\", StringComparison.OrdinalIgnoreCase))
        {
            return StartupSourceType.ScheduledTask;
        }

        // 2. Check for Registry Run Keys (never infer from string matching on arbitrary binary paths)
        if (loc.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ||
            loc.StartsWith(@"HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase))
        {
            if (loc.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
            {
                is32Bit = true;
            }
            return StartupSourceType.RegistryRunLocalMachine;
        }

        if (loc.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) ||
            loc.StartsWith(@"HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase) ||
            loc.StartsWith("HKU", StringComparison.OrdinalIgnoreCase) ||
            loc.StartsWith(@"HKEY_USERS", StringComparison.OrdinalIgnoreCase))
        {
            return StartupSourceType.RegistryRunCurrentUser;
        }

        // 3. Check for Startup Folders
        if (loc.Equals("Startup", StringComparison.OrdinalIgnoreCase))
        {
            return StartupSourceType.StartupFolderCurrentUser;
        }

        if (loc.Equals("Common Startup", StringComparison.OrdinalIgnoreCase))
        {
            return StartupSourceType.StartupFolderLocalMachine;
        }

        string userStartup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        string commonStartup = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);

        if (!string.IsNullOrEmpty(userStartup) && loc.StartsWith(userStartup, StringComparison.OrdinalIgnoreCase))
        {
            return StartupSourceType.StartupFolderCurrentUser;
        }

        if (!string.IsNullOrEmpty(commonStartup) && loc.StartsWith(commonStartup, StringComparison.OrdinalIgnoreCase))
        {
            return StartupSourceType.StartupFolderLocalMachine;
        }

        return StartupSourceType.OtherUnsupported;
    }

    public static void ParseCommand(string rawCommand, out string? targetPath, out string? arguments)
    {
        targetPath = null;
        arguments = null;

        if (string.IsNullOrWhiteSpace(rawCommand)) return;

        string command = Environment.ExpandEnvironmentVariables(rawCommand.Trim());

        if (command.StartsWith("\""))
        {
            int closingQuote = command.IndexOf('\"', 1);
            if (closingQuote > 1)
            {
                targetPath = command.Substring(1, closingQuote - 1);
                arguments = closingQuote + 1 < command.Length ? command.Substring(closingQuote + 1).Trim() : string.Empty;
                return;
            }
        }

        // If whole unquoted string exists on disk as a file (handles unquoted paths with spaces)
        if (File.Exists(command))
        {
            targetPath = command;
            arguments = string.Empty;
            return;
        }

        // Iteratively search for executable extensions followed by space or end of string
        string[] extensions = { ".exe", ".bat", ".cmd", ".com", ".lnk" };
        foreach (var ext in extensions)
        {
            int extIdx = -1;
            while ((extIdx = command.IndexOf(ext, extIdx + 1, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int endOfPath = extIdx + ext.Length;
                if (endOfPath == command.Length || char.IsWhiteSpace(command[endOfPath]) || command[endOfPath] == '/')
                {
                    string candidate = command.Substring(0, endOfPath).Trim();
                    string args = command.Substring(endOfPath).Trim();
                    targetPath = candidate;
                    arguments = args;
                    return;
                }
            }
        }

        // Fallback: split on first space
        int spaceIdx = command.IndexOf(' ');
        if (spaceIdx > 0)
        {
            targetPath = command.Substring(0, spaceIdx);
            arguments = command.Substring(spaceIdx + 1).Trim();
            return;
        }

        targetPath = command;
        arguments = string.Empty;
    }

    private static ProcessSnapshot? FindMatchingProcess(StartupEntry entry, IReadOnlyList<ProcessSnapshot> snapshots)
    {
        var exeName = !string.IsNullOrEmpty(entry.ExecutablePath)
            ? Path.GetFileName(entry.ExecutablePath)
            : entry.Name;

        if (string.IsNullOrEmpty(exeName)) return null;

        var exeWithoutExt = Path.GetFileNameWithoutExtension(exeName);

        return snapshots.FirstOrDefault(p =>
            p.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Equals(exeWithoutExt + ".exe", StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrEmpty(p.ExecutablePath) && !string.IsNullOrEmpty(entry.ExecutablePath) &&
             p.ExecutablePath.Equals(entry.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        );
    }

    private static string? ExtractExecutablePath(string command)
    {
        ParseCommand(command, out string? targetPath, out _);
        return targetPath;
    }
}
