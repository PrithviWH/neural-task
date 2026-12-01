using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class HistoryStoreHardeningTests
{
    private class FakeTimeSource : ITimeSource
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        public long TimestampTicks { get; set; } = 1000;
        public double TicksPerSecond { get; set; } = 1000.0;
    }

    private static SystemMetricsSnapshot CreateSystemMetrics(double cpu = 20.0, double ram = 40.0)
    {
        return new SystemMetricsSnapshot(
            CpuPercent: cpu,
            TotalMemoryBytes: 16L * 1024 * 1024 * 1024,
            UsedMemoryBytes: 8L * 1024 * 1024 * 1024,
            AvailableMemoryBytes: 8L * 1024 * 1024 * 1024,
            MemoryPercent: ram,
            ProcessIoBytesPerSec: 1024 * 500,
            NetworkReceivedBytesPerSec: 1024 * 50,
            NetworkSentBytesPerSec: 1024 * 25,
            ProcessorName: "Ryzen 9",
            LogicalCoreCount: 16,
            OsVersion: "Windows 11",
            ProcessCount: 150,
            Uptime: TimeSpan.FromHours(10));
    }

    private static IReadOnlyList<ProcessSnapshot> CreateProcesses(int count = 5)
    {
        var list = new List<ProcessSnapshot>(count);
        for (int i = 1; i <= count; i++)
        {
            list.Add(new ProcessSnapshot(
                Pid: 1000 + i,
                Name: $"Proc_{i}.exe",
                ParentPid: 1000,
                CpuPercent: i * 2.0,
                RamBytes: i * 1024 * 1024 * 50,
                DiskBytesPerSec: i * 1024,
                NetworkBytesPerSec: null,
                StartTime: DateTimeOffset.UtcNow.AddHours(-1),
                ExecutablePath: $@"C:\Tools\Proc_{i}.exe"));
        }
        return list;
    }

    // 1. Interrupted write leaves previous history intact and cleans up temp file
    [Fact]
    public async Task PersistAsync_WhenInterruptedByCancellation_LeavesPreviousHistoryIntactAndCleansUpTemp()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"history_interrupt_{Guid.NewGuid():N}.json");
        var tempPath = $"{tempFile}.tmp";

        try
        {
            var store = new HistoryStore(persistenceEnabled: true);
            var now = DateTimeOffset.UtcNow;
            store.AddSample(now.AddMinutes(-10), CreateSystemMetrics(cpu: 10.0), CreateProcesses());
            store.AddSample(now.AddMinutes(-5), CreateSystemMetrics(cpu: 20.0), CreateProcesses());

            // 1. Initial successful persist
            await store.PersistAsync(tempFile);
            Assert.True(File.Exists(tempFile));
            var originalContent = await File.ReadAllTextAsync(tempFile);

            // 2. Add another sample and attempt persist with an already cancelled token
            store.AddSample(now.AddMinutes(-1), CreateSystemMetrics(cpu: 30.0), CreateProcesses());
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await store.PersistAsync(tempFile, cts.Token);
            });

            // 3. Verify target file was NOT corrupted or overwritten by the cancelled write
            Assert.True(File.Exists(tempFile));
            var postContent = await File.ReadAllTextAsync(tempFile);
            Assert.Equal(originalContent, postContent);

            // 4. Verify temporary file was deleted in cleanup
            Assert.False(File.Exists(tempPath));

            // 5. Verify file loads cleanly
            var store2 = new HistoryStore(persistenceEnabled: true);
            bool loaded = await store2.LoadPersistedAsync(tempFile);
            Assert.True(loaded);
            Assert.Equal(2, store2.SampleCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempPath)) File.Delete(tempPath);
            var backup = $"{tempFile}.bak";
            if (File.Exists(backup)) File.Delete(backup);
        }
    }

    // 2. Failed replacement preserves previous valid history
    [Fact]
    public async Task PersistAsync_WhenDestinationIsLocked_PreservesPreviousValidHistory()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"history_lock_{Guid.NewGuid():N}.json");
        var tempPath = $"{tempFile}.tmp";
        var backupPath = $"{tempFile}.bak";

        try
        {
            var store = new HistoryStore(persistenceEnabled: true);
            var now = DateTimeOffset.UtcNow;
            store.AddSample(now.AddMinutes(-5), CreateSystemMetrics(cpu: 15.0), CreateProcesses());
            await store.PersistAsync(tempFile);

            var originalLength = new FileInfo(tempFile).Length;
            Assert.True(originalLength > 0);

            // Add new sample
            store.AddSample(now.AddMinutes(-1), CreateSystemMetrics(cpu: 45.0), CreateProcesses());

            // Lock the target file with FileShare.None so replacement cannot complete
            using (var lockStream = new FileStream(tempFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                {
                    await store.PersistAsync(tempFile);
                });
            }

            // Verify temp file was cleaned up
            Assert.False(File.Exists(tempPath));

            // Verify target file survived intact
            var store2 = new HistoryStore(persistenceEnabled: true);
            bool loaded = await store2.LoadPersistedAsync(tempFile);
            Assert.True(loaded);
            Assert.Equal(1, store2.SampleCount);
            Assert.Equal(15.0, store2.GetHistory()[0].CpuPercent);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (File.Exists(backupPath)) File.Delete(backupPath);
        }
    }

    // 3. Corrupted primary file automatically recovers using backup file
    [Fact]
    public async Task LoadPersistedAsync_WhenPrimaryIsCorrupt_RecoversFromBackup()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"history_backup_recov_{Guid.NewGuid():N}.json");
        var backupPath = $"{tempFile}.bak";

        try
        {
            var store = new HistoryStore(persistenceEnabled: true);
            var now = DateTimeOffset.UtcNow;
            store.AddSample(now.AddMinutes(-10), CreateSystemMetrics(cpu: 35.0), CreateProcesses());
            store.AddSample(now.AddMinutes(-2), CreateSystemMetrics(cpu: 70.0), CreateProcesses());

            await store.PersistAsync(tempFile);
            Assert.True(File.Exists(tempFile));
            Assert.True(File.Exists(backupPath));

            // Corrupt the primary file with broken JSON
            await File.WriteAllTextAsync(tempFile, "{\"SchemaVersion\": 1, \"Samples\": [ broken truncated json !@#$");

            var store2 = new HistoryStore(persistenceEnabled: true);
            bool loaded = await store2.LoadPersistedAsync(tempFile);

            Assert.True(loaded);
            Assert.Equal(2, store2.SampleCount);
            Assert.Equal(35.0, store2.GetHistory()[0].CpuPercent);
            Assert.Equal(70.0, store2.GetHistory()[1].CpuPercent);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(backupPath)) File.Delete(backupPath);
        }
    }

    // 4. When both primary and backup are corrupted, returns false without throwing
    [Fact]
    public async Task LoadPersistedAsync_WhenBothPrimaryAndBackupCorrupt_ReturnsFalseWithoutThrowing()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"history_both_corrupt_{Guid.NewGuid():N}.json");
        var backupPath = $"{tempFile}.bak";

        try
        {
            await File.WriteAllTextAsync(tempFile, "bad primary content");
            await File.WriteAllTextAsync(backupPath, "bad backup content");

            var store = new HistoryStore(persistenceEnabled: true);
            bool loaded = await store.LoadPersistedAsync(tempFile);

            Assert.False(loaded);
            Assert.Equal(0, store.SampleCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
            if (File.Exists(backupPath)) File.Delete(backupPath);
        }
    }

    // 5. Oversized history file is rejected without unbounded memory consumption
    [Fact]
    public async Task LoadPersistedAsync_WhenFileExceedsMaxSize_RejectsWithoutLoading()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"history_oversized_{Guid.NewGuid():N}.json");

        try
        {
            // Create a file exceeding 25 MB
            using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write))
            {
                fs.SetLength(HistoryStore.MaxHistoryFileSizeBytes + 1024);
            }

            var store = new HistoryStore(persistenceEnabled: true);
            bool loaded = await store.LoadPersistedAsync(tempFile);

            Assert.False(loaded);
            Assert.Equal(0, store.SampleCount);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    // 6. Enforces HardMaxCapacity during load, retaining only the newest entries
    [Fact]
    public async Task LoadPersistedAsync_WhenEntriesExceedHardMaxCapacity_RetainsOnlyNewest()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"history_capacity_{Guid.NewGuid():N}.json");

        try
        {
            var baseTime = DateTimeOffset.UtcNow;
            const int totalToGenerate = 4500;
            var samples = new List<HistoricalSample>(totalToGenerate);

            for (int i = 0; i < totalToGenerate; i++)
            {
                samples.Add(new HistoricalSample(
                    Timestamp: baseTime.AddSeconds(i - totalToGenerate),
                    CpuPercent: (i % 100),
                    MemoryPercent: 50.0,
                    UsedMemoryBytes: 8L * 1024 * 1024 * 1024,
                    TotalMemoryBytes: 16L * 1024 * 1024 * 1024,
                    ProcessIoBytesPerSec: 1000,
                    NetworkReceivedBytesPerSec: 500,
                    NetworkSentBytesPerSec: 250,
                    ProcessCount: 100,
                    TopProcesses: Array.Empty<HistoricalProcessMetrics>()));
            }

            var doc = new HistoryDocument(1, baseTime, samples);
            var json = JsonSerializer.Serialize(doc);
            await File.WriteAllTextAsync(tempFile, json);

            // Set retention window wide enough (2 hours) so all generated samples are within window
            var store = new HistoryStore(defaultRetention: TimeSpan.FromHours(2), persistenceEnabled: true);
            bool loaded = await store.LoadPersistedAsync(tempFile);

            Assert.True(loaded);
            Assert.Equal(HistoryStore.HardMaxCapacity, store.SampleCount);

            var history = store.GetHistory();
            // Verify oldest 500 were dropped and newest 4000 were kept
            Assert.Equal(samples[^HistoryStore.HardMaxCapacity].Timestamp, history[0].Timestamp);
            Assert.Equal(samples[^1].Timestamp, history[^1].Timestamp);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    // 7. Rejection of invalid timestamps
    [Theory]
    [InlineData("0001-01-01T00:00:00Z")] // MinValue
    [InlineData("9999-12-31T23:59:59Z")] // Far future
    [InlineData("1969-12-31T23:59:59Z")] // Pre-UnixEpoch
    [InlineData("2026-06-01T13:00:00Z")] // 1 hour in future relative to fixed fake now
    public void IsValidSample_RejectsInvalidTimestamps(string timestampString)
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var cutoff = now.AddMinutes(-30);
        var ts = DateTimeOffset.Parse(timestampString);

        var sample = new HistoricalSample(
            Timestamp: ts,
            CpuPercent: 15.0,
            MemoryPercent: 50.0,
            UsedMemoryBytes: 1000,
            TotalMemoryBytes: 2000,
            ProcessIoBytesPerSec: 100,
            NetworkReceivedBytesPerSec: 10,
            NetworkSentBytesPerSec: 10,
            ProcessCount: 10,
            TopProcesses: Array.Empty<HistoricalProcessMetrics>());

        Assert.False(HistoryStore.IsValidSample(sample, now, cutoff));
    }

    // 8. Rejection of negative or non-finite system metrics
    [Fact]
    public void IsValidSample_RejectsNegativeAndNonFiniteMetrics()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var cutoff = now.AddMinutes(-30);

        HistoricalSample Create(double cpu, double mem, long usedRam, long totalRam, double io, double netIn, double netOut, int procCount) =>
            new(now.AddMinutes(-5), cpu, mem, usedRam, totalRam, io, netIn, netOut, procCount, Array.Empty<HistoricalProcessMetrics>());

        // Negative CPU
        Assert.False(HistoryStore.IsValidSample(Create(-5.0, 50, 10, 20, 10, 10, 10, 10), now, cutoff));
        // CPU > 100%
        Assert.False(HistoryStore.IsValidSample(Create(105.0, 50, 10, 20, 10, 10, 10, 10), now, cutoff));
        // NaN CPU
        Assert.False(HistoryStore.IsValidSample(Create(double.NaN, 50, 10, 20, 10, 10, 10, 10), now, cutoff));
        // Infinity Memory
        Assert.False(HistoryStore.IsValidSample(Create(10.0, double.PositiveInfinity, 10, 20, 10, 10, 10, 10), now, cutoff));
        // Negative UsedMemoryBytes
        Assert.False(HistoryStore.IsValidSample(Create(10.0, 50, -100, 20, 10, 10, 10, 10), now, cutoff));
        // Negative TotalMemoryBytes
        Assert.False(HistoryStore.IsValidSample(Create(10.0, 50, 10, -20, 10, 10, 10, 10), now, cutoff));
        // Negative ProcessIo
        Assert.False(HistoryStore.IsValidSample(Create(10.0, 50, 10, 20, -5, 10, 10, 10), now, cutoff));
        // Negative ProcessCount
        Assert.False(HistoryStore.IsValidSample(Create(10.0, 50, 10, 20, 10, 10, 10, -1), now, cutoff));

        // Valid sample
        Assert.True(HistoryStore.IsValidSample(Create(10.0, 50, 10, 20, 10, 10, 10, 10), now, cutoff));
    }

    // 9. Rejection of malformed process identities
    [Fact]
    public void IsValidSample_RejectsMalformedProcessIdentities()
    {
        var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var cutoff = now.AddMinutes(-30);

        HistoricalSample CreateWithProcess(HistoricalProcessMetrics proc) =>
            new(now.AddMinutes(-5), 10.0, 50.0, 1000, 2000, 100, 10, 10, 10, new[] { proc });

        // Negative PID
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(-1, "proc.exe", 10, 1000, 100)), now, cutoff));
        // Null name
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(100, null!, 10, 1000, 100)), now, cutoff));
        // Empty/whitespace name
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(100, "   ", 10, 1000, 100)), now, cutoff));
        // Negative process CPU
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(100, "proc.exe", -1.0, 1000, 100)), now, cutoff));
        // Negative process RAM
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(100, "proc.exe", 10.0, -500, 100)), now, cutoff));
        // Negative process Disk
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(100, "proc.exe", 10.0, 1000, -10)), now, cutoff));
        // Negative process Network
        Assert.False(HistoryStore.IsValidSample(CreateWithProcess(new(100, "proc.exe", 10.0, 1000, 10, -5.0)), now, cutoff));

        // Valid process
        Assert.True(HistoryStore.IsValidSample(CreateWithProcess(new(100, "proc.exe", 10.0, 1000, 10, null)), now, cutoff));

        // Oversized process collection (> 50)
        var oversizedProcs = Enumerable.Range(1, 55)
            .Select(i => new HistoricalProcessMetrics(i, $"proc_{i}.exe", 1.0, 1000, 100))
            .ToList();
        var oversizedSample = new HistoricalSample(now.AddMinutes(-5), 10.0, 50.0, 1000, 2000, 100, 10, 10, 10, oversizedProcs);
        Assert.False(HistoryStore.IsValidSample(oversizedSample, now, cutoff));
    }

    // 10. Schema compatibility: supports both legacy JSON array and versioned envelope
    [Fact]
    public async Task LoadPersistedAsync_SupportsBothLegacyArrayAndVersionedEnvelope()
    {
        var legacyFile = Path.Combine(Path.GetTempPath(), $"history_legacy_{Guid.NewGuid():N}.json");
        var versionedFile = Path.Combine(Path.GetTempPath(), $"history_versioned_{Guid.NewGuid():N}.json");

        try
        {
            var now = DateTimeOffset.UtcNow;
            var sample = new HistoricalSample(
                Timestamp: now.AddMinutes(-5),
                CpuPercent: 42.0,
                MemoryPercent: 55.0,
                UsedMemoryBytes: 8000,
                TotalMemoryBytes: 16000,
                ProcessIoBytesPerSec: 100,
                NetworkReceivedBytesPerSec: 20,
                NetworkSentBytesPerSec: 10,
                ProcessCount: 50,
                TopProcesses: new[] { new HistoricalProcessMetrics(100, "test.exe", 5.0, 1024, 50) });

            // 1. Write legacy format: [ { ... } ]
            var legacyJson = JsonSerializer.Serialize(new[] { sample });
            await File.WriteAllTextAsync(legacyFile, legacyJson);

            var store1 = new HistoryStore(persistenceEnabled: true);
            bool loadedLegacy = await store1.LoadPersistedAsync(legacyFile);
            Assert.True(loadedLegacy);
            Assert.Equal(1, store1.SampleCount);
            Assert.Equal(42.0, store1.GetHistory()[0].CpuPercent);

            // 2. Write versioned format: { "SchemaVersion": 1, ... }
            var versionedDoc = new HistoryDocument(1, now, new[] { sample });
            var versionedJson = JsonSerializer.Serialize(versionedDoc);
            await File.WriteAllTextAsync(versionedFile, versionedJson);

            var store2 = new HistoryStore(persistenceEnabled: true);
            bool loadedVersioned = await store2.LoadPersistedAsync(versionedFile);
            Assert.True(loadedVersioned);
            Assert.Equal(1, store2.SampleCount);
            Assert.Equal(42.0, store2.GetHistory()[0].CpuPercent);
        }
        finally
        {
            if (File.Exists(legacyFile)) File.Delete(legacyFile);
            if (File.Exists(versionedFile)) File.Delete(versionedFile);
        }
    }
}
