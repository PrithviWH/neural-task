using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.App;
using NeuralTask.App.Services;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class AuditRemediationTests
{
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [Fact]
    public void JsonSettingsService_AtomicSaveAndCorruptRecovery_WorksCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NeuralTask_Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            // 1. Corrupt JSON recovers to defaults
            File.WriteAllText(settingsPath, "{ invalid json !!!");
            var service = new JsonSettingsService(settingsPath);
            Assert.NotNull(service.CurrentSettings);

            // 2. Atomic save leaves no .tmp file and persists values
            var updated = service.CurrentSettings with { RefreshIntervalMs = 500, HistoryRetentionMinutes = 60 };
            service.SaveSettings(updated);

            Assert.False(File.Exists($"{settingsPath}.tmp"));
            Assert.True(File.Exists(settingsPath));

            var reloaded = new JsonSettingsService(settingsPath);
            Assert.Equal(500, reloaded.CurrentSettings.RefreshIntervalMs);
            Assert.Equal(60, reloaded.CurrentSettings.HistoryRetentionMinutes);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void StorageInfoService_ReturnsValidSnapshot()
    {
        var service = new StorageInfoService();
        var snapshot = service.GetStorageSnapshot();

        Assert.NotNull(snapshot);
        Assert.True(snapshot.TotalCapacityBytes >= 0);
        Assert.True(snapshot.TotalUsedBytes >= 0);
        Assert.InRange(snapshot.TotalPercentUsed, 0.0, 100.0);
    }

    [Fact]
    public void NetworkInfoService_ReturnsValidAdapterSnapshot()
    {
        var service = new NetworkInfoService();
        var snapshot = service.GetPrimaryAdapterInfo();

        Assert.NotNull(snapshot);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Name));
    }

    [Fact]
    public void App_CrashLogger_AppendsEntriesAndClassifiesFatalExceptions()
    {
        Assert.True(App.App.IsFatalException(new OutOfMemoryException()));
        Assert.True(App.App.IsFatalException(new InvalidOperationException("outer", new AccessViolationException())));
        Assert.False(App.App.IsFatalException(new InvalidOperationException("recoverable")));

        var tempDir = Path.Combine(Path.GetTempPath(), $"NeuralTask_Crash_{Guid.NewGuid():N}");
        var logPath = Path.Combine(tempDir, "Logs", "crash.log");

        try
        {
            App.App.AppendCrashLog("Test1", new InvalidOperationException("first error"), customLogPath: logPath);
            App.App.AppendCrashLog("Test2", new InvalidOperationException("second error"), customLogPath: logPath);

            var content = File.ReadAllText(logPath);
            Assert.Contains("first error", content);
            Assert.Contains("second error", content);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TrayIconService_UpdateMetrics_DoesNotLeakGdiHandles()
    {
        if (!OperatingSystem.IsWindows()) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"NeuralTask_Tray_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            var settings = new JsonSettingsService(settingsPath);
            using var tray = new TrayIconService(settings);
            var sys = new SystemMetricsSnapshot(
                25.0, 16L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024,
                50.0, 1024, 2048, 512, "Test CPU", 8, "Windows 11", 100, TimeSpan.FromHours(1));
            var procs = Array.Empty<ProcessSnapshot>();

            // Warm up
            tray.UpdateMetrics(procs, sys);
            uint baselineHandles = GetGuiResources(GetCurrentProcess(), 0 /* GR_GDIOBJECTS */);

            for (int i = 0; i < 200; i++)
            {
                tray.UpdateMetrics(procs, sys);
            }

            uint afterHandles = GetGuiResources(GetCurrentProcess(), 0 /* GR_GDIOBJECTS */);
            long delta = (long)afterHandles - (long)baselineHandles;
            // Allow small variance for GC/GDI+, but verify we didn't leak 200+ Icon handles
            Assert.True(delta < 20, $"GDI handle count grew by {delta}");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StartupViewModel_HighImpactCount_MatchesHighImpactFilter()
    {
        var entries = new List<StartupEntry>
        {
            CreateStartupEntry("a", 30),
            CreateStartupEntry("b", 45),
            CreateStartupEntry("c", 60),
            CreateStartupEntry("d", 85)
        };

        var engine = new StubStartupScoreEngine(entries);
        var monitor = new StubProcessMonitorService();
        using var vm = new StartupViewModel(engine, monitor);

        await vm.LoadEntriesAsync();
        vm.SelectedFilterCategory = "HighImpact";

        Assert.Equal(2, vm.HighImpactCount);
        Assert.Equal(vm.HighImpactCount, vm.FilteredEntries.Count);
    }

    [Fact]
    public void PluginManager_UnmanifestedGpuNamedDll_IsNotAutoTrusted()
    {
        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var gpuDllCandidate = Path.Combine(baseDir, "NeuralTask.Plugins.Gpu.dll");
        Assert.True(File.Exists(gpuDllCandidate));

        var tempDir = Path.Combine(Path.GetTempPath(), $"NeuralTask_EvilGpu_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // Copy DLL with "Gpu" in its filename and NO plugin.json manifest
            File.Copy(gpuDllCandidate, Path.Combine(tempDir, "EvilGpuPlugin.dll"), overwrite: true);

            using var manager = new PluginManager(tempDir);
            manager.DiscoverAndLoadPlugins();

            var panel = Assert.Single(manager.LoadedPanels);
            Assert.Equal(NeuralTask.Contracts.PluginTrustLevel.Unverified, panel.TrustLevel);
            Assert.False(panel.IsEnabled);

            manager.UnloadAll();
        }
        finally
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void GpuTelemetrySampler_DeduplicatesDuplicateDxgiIntegratedAdapters()
    {
        var resolver = new StubGpuAdapterResolver(new[]
        {
            new NeuralTask.Plugins.Gpu.GpuAdapterIdentity("NVIDIA GeForce RTX 3060 Laptop GPU", "0x0_0x100", 6L * 1024 * 1024 * 1024, 0x10DE, 0x2520, false),
            new NeuralTask.Plugins.Gpu.GpuAdapterIdentity("AMD Radeon(TM) Graphics", "0x0_0x200", 512L * 1024 * 1024, 0x1002, 0x1638, false),
            new NeuralTask.Plugins.Gpu.GpuAdapterIdentity("AMD Radeon(TM) Graphics", "0x0_0x201", 512L * 1024 * 1024, 0x1002, 0x1638, false)
        });

        using var sampler = new NeuralTask.Plugins.Gpu.GpuTelemetrySampler(adapterResolver: resolver);
        sampler.DiscoverDevices();

        Assert.Equal(2, sampler.DiscoveredDevices.Count);
        Assert.Single(sampler.DiscoveredDevices, d => d.Name.Contains("AMD Radeon"));
    }

    private sealed class StubGpuAdapterResolver : NeuralTask.Plugins.Gpu.IGpuAdapterResolver
    {
        private readonly IReadOnlyList<NeuralTask.Plugins.Gpu.GpuAdapterIdentity> _adapters;
        public StubGpuAdapterResolver(IReadOnlyList<NeuralTask.Plugins.Gpu.GpuAdapterIdentity> adapters) => _adapters = adapters;
        public IReadOnlyList<NeuralTask.Plugins.Gpu.GpuAdapterIdentity> DiscoverAdapters() => _adapters;
    }

    private static StartupEntry CreateStartupEntry(string name, int score)
    {
        string rating = score >= StartupScoreEngine.HighImpactThreshold ? "High" : "Moderate";
        var breakdown = new StartupScoreBreakdown(score, score / 2.0, score - (score / 2.0), 1.0, 1024, 0.5, 0.2, rating, "Test");
        return new StartupEntry(
            id: $"id-{name}",
            name: name,
            command: $"C:\\Apps\\{name}.exe",
            executablePath: $"C:\\Apps\\{name}.exe",
            location: "HKCU\\Run",
            sourceType: StartupSourceType.RegistryRunCurrentUser,
            isEnabled: true,
            score: breakdown);
    }

    private sealed class StubStartupScoreEngine : IStartupScoreEngine
    {
        private readonly IReadOnlyList<StartupEntry> _entries;
        public StubStartupScoreEngine(IReadOnlyList<StartupEntry> entries) => _entries = entries;
        public int BootWindowSeconds { get; set; } = 45;
        public bool IsAdministrator => false;
        public Task<IReadOnlyList<StartupEntry>> EnumerateStartupEntriesAsync(IReadOnlyList<ProcessSnapshot>? liveSnapshots = null)
            => Task.FromResult(_entries);
        public StartupScoreBreakdown CalculateScore(string entryName, string? executablePath, ProcessSnapshot? liveProcess, TimeSpan? systemUptime = null)
            => new(0, 0, 0, 0, 0, 0, 0, "Low", "Stub");
        public StartupOperationResult ModifyEntryStatus(StartupEntry entry, bool enable)
            => StartupOperationResult.Succeeded("OK");
        public bool SetEntryEnabled(StartupEntry entry, bool enable) => true;
    }

    private sealed class StubProcessMonitorService : IProcessMonitorService
    {
        public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromSeconds(1);
        public bool IsRunning => false;
        public IObservable<IReadOnlyList<ProcessSnapshot>> Snapshots => throw new NotImplementedException();
        public IReadOnlyList<ProcessSnapshot> CurrentSnapshot => Array.Empty<ProcessSnapshot>();
        public MonitoringHealthReport HealthReport => new(MonitoringHealthState.Healthy, DateTimeOffset.UtcNow, null, 0, null, false, "OK");
#pragma warning disable CS0067
        public event EventHandler<IReadOnlyList<ProcessSnapshot>>? SnapshotsUpdated;
        public event Action<MonitoringHealthReport>? HealthStateChanged;
#pragma warning restore CS0067
        public void CheckHealth() { }
        public IReadOnlyList<ProcessSnapshot> SampleOnce() => Array.Empty<ProcessSnapshot>();
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
