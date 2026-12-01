using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.App.Services;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using NeuralTask.Theming;
using Xunit;

namespace NeuralTask.Core.Tests;

[Trait("Category", "WindowsIntegration")]
public class WindowsIntegrationTests : IDisposable
{
    private readonly List<Process> _spawnedProcesses = new();
    private readonly List<string> _tempDirectories = new();
    private readonly List<string> _tempFiles = new();

    public void Dispose()
    {
        foreach (var p in _spawnedProcesses)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                }
                p.Dispose();
            }
            catch { }
        }

        foreach (var file in _tempFiles)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch { }
        }

        foreach (var dir in _tempDirectories)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch { }
        }
    }

    private string CreateTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"nt_test_{Guid.NewGuid():N}.tmp");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        _tempFiles.Add(path);
        return path;
    }

    private string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nt_dir_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        _tempDirectories.Add(path);
        return path;
    }

    private Process StartDisposableProcess(string arguments = "/c timeout 30")
    {
        var psi = new ProcessStartInfo("cmd.exe", arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        var p = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch disposable test process.");
        _spawnedProcesses.Add(p);
        Thread.Sleep(100); // Allow process startup
        return p;
    }

    [Fact]
    public void ActualProcessEnumeration_ReturnsActiveWindowsProcesses_IncludingCurrentProcess()
    {
        var sampler = new Win32ProcessDataSampler();
        var samples = sampler.CollectRawSamples();

        Assert.NotEmpty(samples);
        Assert.True(samples.Count > 10, $"Expected at least 10 active processes on Windows, got {samples.Count}");

        int currentPid = Environment.ProcessId;
        var currentSample = samples.FirstOrDefault(s => s.Pid == currentPid);

        Assert.NotNull(currentSample);
        Assert.True(currentSample.WorkingSetBytes > 0, "Current process memory should be greater than zero.");
        Assert.False(string.IsNullOrWhiteSpace(currentSample.Name), "Current process name should not be empty.");
    }

    [Fact]
    public async Task AccessDeniedProcessHandling_ProtectedSystemProcess_ReturnsSafelyWithoutCrash()
    {
        var actionService = new ProcessActionService();

        // PID 4 is always System on Windows - terminating it is strictly prohibited
        var systemIdentity = new ProcessIdentity(4, "System", DateTime.UtcNow.AddDays(-1), @"C:\Windows\System32\ntoskrnl.exe");
        var result = await actionService.TerminateProcessAsync(systemIdentity);

        Assert.Equal(ProcessTerminationStatus.ProtectedProcess, result.Status);
    }

    [Fact]
    public async Task SafeTermination_DedicatedTestProcess_TerminatesSuccessfully()
    {
        var process = StartDisposableProcess("/c timeout 45");
        int pid = process.Id;
        var startTime = process.StartTime;

        var actionService = new ProcessActionService();
        var identity = new ProcessIdentity(pid, "cmd.exe", startTime, process.MainModule?.FileName);

        var result = await actionService.TerminateProcessAsync(identity);

        Assert.Equal(ProcessTerminationStatus.Success, result.Status);

        bool exited = process.WaitForExit(3000);
        Assert.True(exited, "Process should have terminated and exited.");
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task ParentChildProcessTreeHandling_RealProcesses_BuildsAndTerminatesTree()
    {
        // Launch a parent process that spawns a child ping process
        var parent = StartDisposableProcess("/c ping -n 45 127.0.0.1 > nul");
        int parentPid = parent.Id;

        // Allow child process to be spawned by cmd
        Thread.Sleep(500);

        var sampler = new Win32ProcessDataSampler();
        var rawSamples = sampler.CollectRawSamples();

        var snapshots = rawSamples.Select(s => new ProcessSnapshot(
            s.Pid,
            s.Name,
            s.ParentPid,
            0.0,
            s.WorkingSetBytes,
            0,
            0,
            s.StartTime,
            s.ExecutablePath,
            false)).ToList();

        var parentSnapshot = snapshots.FirstOrDefault(s => s.Pid == parentPid);
        Assert.NotNull(parentSnapshot);

        var tree = ProcessTreeBuilder.BuildTree(snapshots);
        var descendantPids = tree.GetDescendantPids(parentSnapshot.Pid);
        var descendants = snapshots.Where(s => descendantPids.Contains(s.Pid)).ToList();

        var actionService = new ProcessActionService();
        var treeResult = await actionService.TerminateTreeAsync(parentSnapshot.ToIdentity(), snapshots);

        Assert.True(treeResult.OverallSuccess, "Tree termination should succeed.");
        Assert.NotEmpty(treeResult.ProcessResults);

        bool parentExited = parent.WaitForExit(3000);
        Assert.True(parentExited);
    }

    [Fact]
    public void StartupFolderOperations_IsolatedTestDirectory_EnablesAndDisablesWithoutAffectingRealStartup()
    {
        var isolatedDir = CreateTempDirectory();
        var testScript = Path.Combine(isolatedDir, "test_agent.bat");
        File.WriteAllText(testScript, "@echo off\r\necho running agent", Encoding.UTF8);

        var entry = new StartupEntry(
            id: "test_agent",
            name: "Test Agent",
            command: testScript,
            executablePath: testScript,
            location: testScript,
            sourceType: StartupSourceType.StartupFolderCurrentUser,
            isEnabled: true,
            filePath: testScript,
            containingDirectory: isolatedDir);

        // Disabling moves/renames the startup file in the isolated folder
        var engine = new StartupScoreEngine();
        var disableResult = engine.ModifyEntryStatus(entry, enable: false);

        Assert.True(disableResult.Success);
        Assert.False(File.Exists(testScript), "Original file should no longer exist after disable.");

        // Check that a disabled marker or file exists
        var disabledFiles = Directory.GetFiles(isolatedDir, "*test_agent*");
        Assert.NotEmpty(disabledFiles);

        // Enabling restores the file
        var enableResult = engine.ModifyEntryStatus(entry, enable: true);
        Assert.True(enableResult.Success);
        Assert.True(File.Exists(testScript), "Original file should be restored after enable.");
    }

    [Fact]
    public async Task RealFileHashing_ComputesCorrectSha256_AndInvalidatesOnChange()
    {
        string initialContent = "NeuralTask Real File Hashing Test Content 2026";
        var tempFile = CreateTempFile(initialContent);

        var infoService = new ProcessInfoService();
        string hash1 = await infoService.ComputeFileHashAsync(tempFile);

        byte[] expectedBytes = SHA256.HashData(new UTF8Encoding(false).GetBytes(initialContent));
        string expectedHex = Convert.ToHexString(expectedBytes).ToLowerInvariant();

        Assert.Equal(expectedHex, hash1);

        // Modify file content & update timestamp
        Thread.Sleep(50);
        string updatedContent = "Updated content for cache invalidation verification";
        File.WriteAllText(tempFile, updatedContent, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(tempFile, DateTime.UtcNow.AddSeconds(2));

        string hash2 = await infoService.ComputeFileHashAsync(tempFile);

        byte[] updatedBytes = SHA256.HashData(new UTF8Encoding(false).GetBytes(updatedContent));
        string updatedHex = Convert.ToHexString(updatedBytes).ToLowerInvariant();

        Assert.Equal(updatedHex, hash2);
        Assert.NotEqual(hash1, hash2);
    }

    [Fact]
    public void SignatureVerification_RealWindowsSystemBinary_ReturnsSignedByMicrosoft()
    {
        string systemCmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.True(File.Exists(systemCmd), "cmd.exe must exist in System32");

        var verifier = AuthenticodeSignatureVerifier.Instance;
        var result = verifier.VerifySignature(systemCmd);

        Assert.Equal(SignatureStatus.Signed, result);

        string signer = ProcessInfoService.Instance.GetSignerInfo(systemCmd);
        Assert.Contains("Microsoft", signer, StringComparison.OrdinalIgnoreCase);

        // Unsigned temp file
        var unsignedFile = CreateTempFile("unsigned test data");
        var unsignedResult = verifier.VerifySignature(unsignedFile);

        Assert.Equal(SignatureStatus.Unsigned, unsignedResult);
    }

    [Fact]
    public void SettingsPersistence_RoundTripsJsonAtomically_AndPreservesData()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"nt_settings_{Guid.NewGuid():N}.json");
        _tempFiles.Add(tempPath);

        var service1 = new JsonSettingsService(tempPath);
        var initialSettings = new AppSettings(
            Theme: ThemeMode.Light,
            RefreshIntervalMs: 5000,
            HistoryRetentionMinutes: 45);

        service1.SaveSettings(initialSettings);
        Assert.True(File.Exists(tempPath), "Settings file must be created on disk.");

        // Read file contents directly to verify atomic valid JSON
        string json = File.ReadAllText(tempPath);
        Assert.Contains("\"Theme\": 1", json); // ThemeMode.Light = 1

        // Reload with a clean instance pointing to the same file
        var service2 = new JsonSettingsService(tempPath);
        Assert.Equal(ThemeMode.Light, service2.CurrentSettings.Theme);
        Assert.Equal(5000, service2.CurrentSettings.RefreshIntervalMs);
        Assert.Equal(45, service2.CurrentSettings.HistoryRetentionMinutes);
    }

    [Fact]
    public async Task HistoryRecovery_SavesAndRecoversTelemetryHistory_WithAccurateMetrics()
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"nt_history_{Guid.NewGuid():N}.json");
        _tempFiles.Add(tempPath);

        var store1 = new HistoryStore { IsPersistenceEnabled = true };
        var sys1 = new SystemMetricsSnapshot(
            CpuPercent: 28.5,
            TotalMemoryBytes: 32_000_000_000,
            UsedMemoryBytes: 16_000_000_000,
            AvailableMemoryBytes: 16_000_000_000,
            MemoryPercent: 50.0,
            ProcessIoBytesPerSec: 10_000_000,
            NetworkReceivedBytesPerSec: 50_000,
            NetworkSentBytesPerSec: 25_000,
            ProcessorName: "Ryzen 9",
            LogicalCoreCount: 16,
            OsVersion: "Windows 11",
            ProcessCount: 180,
            Uptime: TimeSpan.FromHours(5));

        var procs1 = new List<ProcessSnapshot>
        {
            new ProcessSnapshot(1001, "proc1.exe", 0, 12.0, 500_000_000, 1000, null, null, @"C:\proc1.exe")
        };

        var time1 = DateTimeOffset.UtcNow.AddMinutes(-5);
        store1.AddSample(time1, sys1, procs1);

        var sys2 = new SystemMetricsSnapshot(
            CpuPercent: 62.0,
            TotalMemoryBytes: 32_000_000_000,
            UsedMemoryBytes: 20_000_000_000,
            AvailableMemoryBytes: 12_000_000_000,
            MemoryPercent: 62.5,
            ProcessIoBytesPerSec: 20_000_000,
            NetworkReceivedBytesPerSec: 80_000,
            NetworkSentBytesPerSec: 40_000,
            ProcessorName: "Ryzen 9",
            LogicalCoreCount: 16,
            OsVersion: "Windows 11",
            ProcessCount: 185,
            Uptime: TimeSpan.FromHours(5).Add(TimeSpan.FromMinutes(2)));

        var procs2 = new List<ProcessSnapshot>
        {
            new ProcessSnapshot(1001, "proc1.exe", 0, 30.0, 600_000_000, 2000, null, null, @"C:\proc1.exe")
        };

        var time2 = DateTimeOffset.UtcNow;
        store1.AddSample(time2, sys2, procs2);

        await store1.PersistAsync(tempPath);
        Assert.True(File.Exists(tempPath));

        var store2 = new HistoryStore();
        bool loaded = await store2.LoadPersistedAsync(tempPath);

        Assert.True(loaded);
        Assert.Equal(2, store2.SampleCount);

        var history = store2.GetHistory();
        Assert.Equal(2, history.Count);
        Assert.Equal(28.5, history[0].CpuPercent);
        Assert.Equal(62.0, history[1].CpuPercent);
    }
}
