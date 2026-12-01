using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NeuralTask.App.Services;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using NeuralTask.Theming;
using Xunit;

namespace NeuralTask.Core.Tests;

public class SettingsHardeningTests
{
    private class FakeSampler : IProcessDataSampler
    {
        public List<RawProcessSample> Samples { get; set; } = new();
        public IReadOnlyList<RawProcessSample> CollectRawSamples() => Samples;
    }

    private class FakeSystemMetricsService : ISystemMetricsService
    {
        public SystemMetricsSnapshot SnapshotToReturn { get; set; } = new(
            CpuPercent: 10.0,
            TotalMemoryBytes: 16_000_000_000,
            UsedMemoryBytes: 8_000_000_000,
            AvailableMemoryBytes: 8_000_000_000,
            MemoryPercent: 50.0,
            ProcessIoBytesPerSec: 1_000_000,
            NetworkReceivedBytesPerSec: 50_000,
            NetworkSentBytesPerSec: 20_000,
            ProcessorName: "Mock CPU",
            LogicalCoreCount: 4,
            OsVersion: "Windows 11",
            ProcessCount: 50,
            Uptime: TimeSpan.FromHours(1)
        );

        public SystemMetricsSnapshot CollectSnapshot(IReadOnlyList<ProcessSnapshot> processes) => SnapshotToReturn;
    }

    // 1. Negative retention
    [Fact]
    public void NegativeRetention_FallsBackToDefault_PreservesValidSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_neg_ret_{Guid.NewGuid():N}.json");
        try
        {
            var json = """
            {
                "Theme": "Light",
                "RefreshIntervalMs": 2000,
                "IsAmbientAnimationEnabled": false,
                "HistoryRetentionMinutes": -45,
                "TrayIconMetric": "RAM",
                "SchemaVersion": 2
            }
            """;
            File.WriteAllText(tempFile, json);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Retention must fall back safely to positive default
            Assert.Equal(AppSettings.DefaultHistoryRetentionMinutes, loaded.HistoryRetentionMinutes);
            Assert.True(loaded.HistoryRetentionMinutes > 0);

            // Valid settings must be preserved
            Assert.Equal(ThemeMode.Light, loaded.Theme);
            Assert.Equal(2000, loaded.RefreshIntervalMs);
            Assert.False(loaded.IsAmbientAnimationEnabled);
            Assert.Equal("RAM", loaded.TrayIconMetric);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempFile + ".bak")) File.Delete(tempFile + ".bak");
        }
    }

    // 2. Zero refresh interval
    [Fact]
    public void ZeroRefreshInterval_FallsBackToDefault_PreservesValidSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_zero_interval_{Guid.NewGuid():N}.json");
        try
        {
            var json = """
            {
                "Theme": "Dark",
                "RefreshIntervalMs": 0,
                "IsMinimizeToTrayEnabled": false,
                "HistoryRetentionMinutes": 60,
                "SchemaVersion": 2
            }
            """;
            File.WriteAllText(tempFile, json);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Zero refresh interval must fall back to default
            Assert.Equal(AppSettings.DefaultRefreshIntervalMs, loaded.RefreshIntervalMs);
            Assert.True(loaded.RefreshIntervalMs >= AppSettings.MinRefreshIntervalMs);

            // Valid fields preserved
            Assert.Equal(ThemeMode.Dark, loaded.Theme);
            Assert.False(loaded.IsMinimizeToTrayEnabled);
            Assert.Equal(60, loaded.HistoryRetentionMinutes);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempFile + ".bak")) File.Delete(tempFile + ".bak");
        }
    }

    // 3. Extremely large refresh interval
    [Fact]
    public void ExtremelyLargeRefreshInterval_FallsBackToDefault_PreservesValidSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_large_interval_{Guid.NewGuid():N}.json");
        try
        {
            var json = """
            {
                "Theme": "Light",
                "RefreshIntervalMs": 9999999,
                "TrayIconMetric": "CPU",
                "SchemaVersion": 2
            }
            """;
            File.WriteAllText(tempFile, json);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Interval exceeding maximum bound must fall back to default
            Assert.Equal(AppSettings.DefaultRefreshIntervalMs, loaded.RefreshIntervalMs);
            Assert.True(loaded.RefreshIntervalMs <= AppSettings.MaxRefreshIntervalMs);
            Assert.Equal(ThemeMode.Light, loaded.Theme);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempFile + ".bak")) File.Delete(tempFile + ".bak");
        }
    }

    // 4. Missing configuration
    [Fact]
    public void MissingConfiguration_ReturnsDefaultSettings_StartsNormally()
    {
        var nonExistentFile = Path.Combine(Path.GetTempPath(), $"missing_settings_{Guid.NewGuid():N}.json");
        Assert.False(File.Exists(nonExistentFile));

        var service = new JsonSettingsService(nonExistentFile);
        var loaded = service.CurrentSettings;

        Assert.NotNull(loaded);
        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        Assert.Equal(AppSettings.DefaultRefreshIntervalMs, loaded.RefreshIntervalMs);
        Assert.Equal(AppSettings.DefaultHistoryRetentionMinutes, loaded.HistoryRetentionMinutes);
        Assert.Equal(AppSettings.CurrentSchemaVersion, loaded.SchemaVersion);
    }

    // 5. Empty or whitespace file
    [Fact]
    public void EmptyOrWhitespaceFile_ReturnsDefaultSettings_WithoutExceptions()
    {
        var emptyFile = Path.Combine(Path.GetTempPath(), $"empty_settings_{Guid.NewGuid():N}.json");
        var whitespaceFile = Path.Combine(Path.GetTempPath(), $"ws_settings_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(emptyFile, "");
            File.WriteAllText(whitespaceFile, "   \r\n\t   ");

            var emptyService = new JsonSettingsService(emptyFile);
            Assert.Equal(AppSettings.DefaultRefreshIntervalMs, emptyService.CurrentSettings.RefreshIntervalMs);

            var wsService = new JsonSettingsService(whitespaceFile);
            Assert.Equal(AppSettings.DefaultRefreshIntervalMs, wsService.CurrentSettings.RefreshIntervalMs);
        }
        finally
        {
            if (File.Exists(emptyFile)) File.Delete(emptyFile);
            if (File.Exists(whitespaceFile)) File.Delete(whitespaceFile);
        }
    }

    // 6. Invalid JSON
    [Fact]
    public void InvalidJson_CreatesBackup_AndReturnsDefaultSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_corrupt_{Guid.NewGuid():N}.json");
        var backupFile = tempFile + ".bak";
        try
        {
            var corruptContent = "{\"Theme\": \"Light\", \"RefreshIntervalMs\": broken syntax!!!";
            File.WriteAllText(tempFile, corruptContent);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Must fall back to defaults without throwing
            Assert.NotNull(loaded);
            Assert.Equal(ThemeMode.Dark, loaded.Theme);
            Assert.Equal(AppSettings.DefaultRefreshIntervalMs, loaded.RefreshIntervalMs);

            // Must create a backup file before recovery
            Assert.True(File.Exists(backupFile));
            Assert.Equal(corruptContent, File.ReadAllText(backupFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(backupFile)) File.Delete(backupFile);
        }
    }

    // 7. Unknown enum
    [Fact]
    public void UnknownEnum_ReplacedWithDefault_PreservesValidSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_unknown_enum_{Guid.NewGuid():N}.json");
        try
        {
            var json = """
            {
                "Theme": "CyberpunkNeon2077",
                "RefreshIntervalMs": 500,
                "HeuristicSensitivity": "SuperHyperParanoid",
                "TrayIconMetric": "UNKNOWN_GPU_METRIC",
                "HistoryRetentionMinutes": 15,
                "SchemaVersion": 2
            }
            """;
            File.WriteAllText(tempFile, json);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Invalid enums and strings must reset to safe defaults
            Assert.Equal(ThemeMode.Dark, loaded.Theme);
            Assert.Equal(HeuristicSensitivity.Conservative, loaded.HeuristicSensitivity);
            Assert.Equal("CPU", loaded.TrayIconMetric);

            // Valid fields must be preserved
            Assert.Equal(500, loaded.RefreshIntervalMs);
            Assert.Equal(15, loaded.HistoryRetentionMinutes);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempFile + ".bak")) File.Delete(tempFile + ".bak");
        }
    }

    // 8. Older schema version
    [Fact]
    public void OlderSchemaVersion_MigratesToCurrentVersion_PreservesAllFields()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_older_schema_{Guid.NewGuid():N}.json");
        try
        {
            // V1 legacy file without SchemaVersion or with SchemaVersion: 1
            var json = """
            {
                "Theme": "Light",
                "RefreshIntervalMs": 2000,
                "IsAmbientAnimationEnabled": false,
                "IsMinimizeToTrayEnabled": true,
                "TrayIconMetric": "RAM",
                "HeuristicSensitivity": "Aggressive",
                "HistoryRetentionMinutes": 60,
                "IsHistoryPersistenceEnabled": true,
                "SchemaVersion": 1
            }
            """;
            File.WriteAllText(tempFile, json);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Schema version upgraded to current
            Assert.Equal(AppSettings.CurrentSchemaVersion, loaded.SchemaVersion);

            // All valid fields preserved across migration
            Assert.Equal(ThemeMode.Light, loaded.Theme);
            Assert.Equal(2000, loaded.RefreshIntervalMs);
            Assert.False(loaded.IsAmbientAnimationEnabled);
            Assert.True(loaded.IsMinimizeToTrayEnabled);
            Assert.Equal("RAM", loaded.TrayIconMetric);
            Assert.Equal(HeuristicSensitivity.Aggressive, loaded.HeuristicSensitivity);
            Assert.Equal(60, loaded.HistoryRetentionMinutes);
            Assert.True(loaded.IsHistoryPersistenceEnabled);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempFile + ".bak")) File.Delete(tempFile + ".bak");
        }
    }

    // 9. Future unsupported schema version
    [Fact]
    public void FutureUnsupportedSchemaVersion_CreatesBackup_SalvagesValidFields_ResetsVersion()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_future_schema_{Guid.NewGuid():N}.json");
        var backupFile = tempFile + ".bak";
        try
        {
            var json = """
            {
                "Theme": "Light",
                "RefreshIntervalMs": 500,
                "FutureSettingField": "QuantumTelemetryEnabled",
                "SchemaVersion": 999
            }
            """;
            File.WriteAllText(tempFile, json);

            var service = new JsonSettingsService(tempFile);
            var loaded = service.CurrentSettings;

            // Backup created because schema is unsupported
            Assert.True(File.Exists(backupFile));
            Assert.Equal(json, File.ReadAllText(backupFile));

            // Known fields salvaged
            Assert.Equal(ThemeMode.Light, loaded.Theme);
            Assert.Equal(500, loaded.RefreshIntervalMs);

            // Version reset to current supported version
            Assert.Equal(AppSettings.CurrentSchemaVersion, loaded.SchemaVersion);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(backupFile)) File.Delete(backupFile);
        }
    }

    // 10. Corrupted configuration recovery lifecycle
    [Fact]
    public void CorruptedConfigurationRecovery_FullLifecycle_RecoversAndPersistsCleanly()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"settings_lifecycle_{Guid.NewGuid():N}.json");
        var backupFile = tempFile + ".bak";
        try
        {
            // Start with corrupted configuration file
            File.WriteAllText(tempFile, "BAD_DATA_NOT_JSON{{{{");

            var service = new JsonSettingsService(tempFile);
            var initial = service.CurrentSettings;

            Assert.Equal(AppSettings.DefaultRefreshIntervalMs, initial.RefreshIntervalMs);
            Assert.True(File.Exists(backupFile));

            // Save new valid configuration
            service.SaveSettings(initial with { RefreshIntervalMs = 2000, Theme = ThemeMode.Light });

            // Reload from disk to verify atomic persistence was successful
            var reloadedService = new JsonSettingsService(tempFile);
            Assert.Equal(2000, reloadedService.CurrentSettings.RefreshIntervalMs);
            Assert.Equal(ThemeMode.Light, reloadedService.CurrentSettings.Theme);
            Assert.False(File.Exists(tempFile + ".tmp"));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(backupFile)) File.Delete(backupFile);
        }
    }

    // 11. HistoryStore retention bounds validation
    [Fact]
    public void HistoryStore_RetentionWindow_NegativeOrZero_FallsBackSafely()
    {
        var store = new HistoryStore();

        // Assign negative retention
        store.RetentionWindow = TimeSpan.FromMinutes(-15);
        Assert.Equal(HistoryStore.DefaultRetentionWindow, store.RetentionWindow);

        // Assign zero retention
        store.RetentionWindow = TimeSpan.Zero;
        Assert.Equal(HistoryStore.DefaultRetentionWindow, store.RetentionWindow);
    }

    [Fact]
    public void HistoryStore_RetentionWindow_Excessive_ClampsSafely()
    {
        var store = new HistoryStore();

        // Assign retention exceeding 120 minutes
        store.RetentionWindow = TimeSpan.FromHours(24);
        Assert.Equal(HistoryStore.MaxRetentionWindow, store.RetentionWindow);
    }

    // 12. ProcessMonitorCoordinator interval validation
    [Fact]
    public void ProcessMonitorCoordinator_SetInterval_GuardsAgainstExcessiveOrNegativeIntervals()
    {
        var fakeSampler = new FakeSampler();
        var monitorService = new ProcessMonitorService(fakeSampler);
        var fakeMetrics = new FakeSystemMetricsService();
        using var coordinator = new ProcessMonitorCoordinator(monitorService, fakeMetrics);

        // Negative interval resets to default 1000ms
        coordinator.SetInterval(TimeSpan.FromMilliseconds(-500));
        Assert.Equal(TimeSpan.FromMilliseconds(AppSettings.DefaultRefreshIntervalMs), coordinator.RefreshInterval);

        // Zero interval resets to default 1000ms
        coordinator.SetInterval(TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromMilliseconds(AppSettings.DefaultRefreshIntervalMs), coordinator.RefreshInterval);

        // Excessive interval clamps to MaxRefreshIntervalMs (60,000ms)
        coordinator.SetInterval(TimeSpan.FromHours(10));
        Assert.Equal(TimeSpan.FromMilliseconds(AppSettings.MaxRefreshIntervalMs), coordinator.RefreshInterval);
    }
}
