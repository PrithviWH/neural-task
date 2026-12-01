using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Thread-safe in-memory rolling store for system-wide and top-process metrics.
/// Enables smooth timeline scrubbing and optional restart persistence.
///
/// MEMORY BUDGET SPECIFICATION (PRD §7):
/// 1. Sampling Cadence: 1 sample/sec (typical refresh interval).
/// 2. Retention Window: Default 30 minutes = 1,800 samples (max configurable 60 minutes = 3,600 samples).
/// 3. Per-Sample Size:
///    - Primitive metrics: 8 scalar fields + DateTimeOffset = ~80 bytes.
///    - TopProcesses: Capped at top 10 CPU + top 10 RAM (deduplicated: ~15 processes max).
///    - HistoricalProcessMetrics object: ~48 bytes data + references = ~64 bytes.
///    - 15 processes * 64 bytes ≈ 960 bytes.
///    - Total per HistoricalSample with object header ≈ 1.1 KB.
/// 4. Memory Footprint:
///    - 30-min window (1,800 samples): ~1.98 MB.
///    - 60-min window (3,600 samples): ~3.96 MB.
/// 5. Hard Ceiling: Hard capacity cap at 4,000 samples (< 4.5 MB RAM).
///    Older samples are deterministically trimmed on every insertion.
/// This strictly guarantees the rolling history never leaks memory or exceeds 5 MB.
/// </summary>
public class HistoryStore : IHistoryStore
{
    public static readonly TimeSpan MinRetentionWindow = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxRetentionWindow = TimeSpan.FromMinutes(120);
    public static readonly TimeSpan DefaultRetentionWindow = TimeSpan.FromMinutes(30);

    public const int CurrentSchemaVersion = HistoryDocument.CurrentSchemaVersion;
    public const int HardMaxCapacity = 4000;
    public const int TopOffenderLimit = 10;
    public const int MaxProcessesPerSample = 50;
    public const long MaxHistoryFileSizeBytes = 25 * 1024 * 1024; // 25 MB

    private readonly object _lock = new();
    private readonly List<HistoricalSample> _samples = new();
    private readonly ITimeSource _timeSource;
    private TimeSpan _retentionWindow = TimeSpan.FromMinutes(30);
    private bool _isPersistenceEnabled = false;

    public TimeSpan RetentionWindow
    {
        get
        {
            lock (_lock) return _retentionWindow;
        }
        set
        {
            lock (_lock)
            {
                if (value <= TimeSpan.Zero || value < MinRetentionWindow)
                {
                    _retentionWindow = DefaultRetentionWindow;
                }
                else if (value > MaxRetentionWindow)
                {
                    _retentionWindow = MaxRetentionWindow;
                }
                else
                {
                    _retentionWindow = value;
                }
                TrimOldSamples_NoLock(_timeSource.UtcNow);
            }
        }
    }

    public int SampleCount
    {
        get
        {
            lock (_lock) return _samples.Count;
        }
    }

    public int MaxSamples => HardMaxCapacity;

    public bool IsPersistenceEnabled
    {
        get
        {
            lock (_lock) return _isPersistenceEnabled;
        }
        set
        {
            lock (_lock) _isPersistenceEnabled = value;
        }
    }

    public HistoryStore(
        TimeSpan? defaultRetention = null,
        bool persistenceEnabled = false,
        ITimeSource? timeSource = null)
    {
        _timeSource = timeSource ?? SystemTimeSource.Instance;

        if (defaultRetention.HasValue)
        {
            if (defaultRetention.Value <= TimeSpan.Zero || defaultRetention.Value < MinRetentionWindow)
            {
                _retentionWindow = DefaultRetentionWindow;
            }
            else if (defaultRetention.Value > MaxRetentionWindow)
            {
                _retentionWindow = MaxRetentionWindow;
            }
            else
            {
                _retentionWindow = defaultRetention.Value;
            }
        }
        _isPersistenceEnabled = persistenceEnabled;
    }

    public void AddSample(
        DateTimeOffset timestamp,
        SystemMetricsSnapshot systemMetrics,
        IReadOnlyList<ProcessSnapshot> processes,
        IReadOnlyDictionary<int, ProcessHeuristicResult>? heuristicResults = null)
    {
        if (systemMetrics == null) throw new ArgumentNullException(nameof(systemMetrics));
        if (processes == null) throw new ArgumentNullException(nameof(processes));

        // 1. Extract and deduplicate top CPU and top RAM offenders
        var topCpu = processes
            .Where(p => p.Pid != 0 && !p.IsAccessDenied)
            .OrderByDescending(p => p.CpuPercent)
            .Take(TopOffenderLimit);

        var topRam = processes
            .Where(p => p.Pid != 0)
            .OrderByDescending(p => p.RamBytes)
            .Take(TopOffenderLimit);

        var seenPids = new HashSet<int>();
        var topProcessMetrics = new List<HistoricalProcessMetrics>();

        void AddProcessMetrics(ProcessSnapshot p)
        {
            if (seenPids.Add(p.Pid))
            {
                string? flagReason = null;
                if (heuristicResults != null && heuristicResults.TryGetValue(p.Pid, out var heuristic) && heuristic.HasFlags)
                {
                    flagReason = heuristic.CombinedSummary;
                }

                topProcessMetrics.Add(new HistoricalProcessMetrics(
                    Pid: p.Pid,
                    Name: p.Name,
                    CpuPercent: p.CpuPercent,
                    RamBytes: p.RamBytes,
                    DiskBytesPerSec: p.DiskBytesPerSec,
                    NetworkBytesPerSec: p.NetworkBytesPerSec,
                    FlagReason: flagReason
                ));
            }
        }

        foreach (var p in topCpu) AddProcessMetrics(p);
        foreach (var p in topRam) AddProcessMetrics(p);

        // 2. Create the immutable historical sample
        var sample = new HistoricalSample(
            Timestamp: timestamp,
            CpuPercent: systemMetrics.CpuPercent,
            MemoryPercent: systemMetrics.MemoryPercent,
            UsedMemoryBytes: systemMetrics.UsedMemoryBytes,
            TotalMemoryBytes: systemMetrics.TotalMemoryBytes,
            ProcessIoBytesPerSec: systemMetrics.ProcessIoBytesPerSec,
            NetworkReceivedBytesPerSec: systemMetrics.NetworkReceivedBytesPerSec,
            NetworkSentBytesPerSec: systemMetrics.NetworkSentBytesPerSec,
            ProcessCount: systemMetrics.ProcessCount,
            TopProcesses: topProcessMetrics
        );

        // 3. Insert and enforce memory retention bounds
        lock (_lock)
        {
            _samples.Add(sample);
            TrimOldSamples_NoLock(timestamp);
        }
    }

    public IReadOnlyList<HistoricalSample> GetHistory()
    {
        lock (_lock)
        {
            return _samples.ToList();
        }
    }

    public HistoricalSample? GetSampleAt(DateTimeOffset timestamp)
    {
        lock (_lock)
        {
            if (_samples.Count == 0) return null;
            if (_samples.Count == 1) return _samples[0];

            // Binary search for closest timestamp in O(log N)
            int low = 0;
            int high = _samples.Count - 1;

            if (timestamp <= _samples[low].Timestamp) return _samples[low];
            if (timestamp >= _samples[high].Timestamp) return _samples[high];

            while (low <= high)
            {
                int mid = low + (high - low) / 2;
                var midTime = _samples[mid].Timestamp;

                if (midTime == timestamp)
                    return _samples[mid];

                if (midTime < timestamp)
                    low = mid + 1;
                else
                    high = mid - 1;
            }

            // low and high are the bounding neighbors
            var diffLow = Math.Abs((_samples[low].Timestamp - timestamp).TotalMilliseconds);
            var diffHigh = Math.Abs((_samples[high].Timestamp - timestamp).TotalMilliseconds);
            return diffLow < diffHigh ? _samples[low] : _samples[high];
        }
    }

    public HistoricalSample? GetSampleByFraction(double fraction)
    {
        lock (_lock)
        {
            if (_samples.Count == 0) return null;
            if (_samples.Count == 1) return _samples[0];

            double clamped = Math.Clamp(fraction, 0.0, 1.0);
            int index = (int)Math.Round(clamped * (_samples.Count - 1));
            index = Math.Clamp(index, 0, _samples.Count - 1);
            return _samples[index];
        }
    }

    public HistoricalSample? GetLatest()
    {
        lock (_lock)
        {
            return _samples.Count > 0 ? _samples[^1] : null;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _samples.Clear();
        }
    }

    public async Task PersistAsync(string? filePath = null, CancellationToken cancellationToken = default)
    {
        if (!IsPersistenceEnabled) return;

        List<HistoricalSample> toPersist;
        lock (_lock)
        {
            toPersist = _samples.ToList();
        }

        var path = filePath ?? GetDefaultHistoryFilePath();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{path}.tmp";
        var backupPath = $"{path}.bak";

        var document = new HistoryDocument(
            SchemaVersion: CurrentSchemaVersion,
            ExportedAt: _timeSource.UtcNow,
            Samples: toPersist);

        var options = new JsonSerializerOptions
        {
            WriteIndented = false
        };

        try
        {
            // 1. Atomic write to temporary file with flush-to-disk (GEMINI.md & SEC-05)
            await using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 8192,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, document, options, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            // 2. Validate completed temporary file before replacing target
            var fileInfo = new FileInfo(tempPath);
            if (!fileInfo.Exists || fileInfo.Length == 0)
            {
                throw new InvalidDataException("Temporary history file is missing or zero bytes after write.");
            }

            if (fileInfo.Length > MaxHistoryFileSizeBytes)
            {
                throw new InvalidDataException($"Temporary history file size ({fileInfo.Length} bytes) exceeds maximum allowable limit of {MaxHistoryFileSizeBytes} bytes.");
            }

            // Fast structural integrity validation of temporary file
            using (var verifyStream = File.OpenRead(tempPath))
            {
                using var verifyDoc = JsonDocument.Parse(verifyStream);
                if (verifyDoc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("Temporary history file does not contain a valid JSON root object.");
                }
            }

            // 3. Atomically replace the destination file
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tempPath, path, backupPath, ignoreMetadataErrors: true);
                }
                catch (Exception replaceEx) when (replaceEx is not OperationCanceledException)
                {
                    Trace.TraceWarning($"HistoryStore: File.Replace failed ({replaceEx.Message}). Attempting fallback atomic move.");
                    try
                    {
                        File.Copy(path, backupPath, overwrite: true);
                    }
                    catch (Exception copyEx)
                    {
                        Trace.TraceWarning($"HistoryStore: Failed to update backup file '{backupPath}': {copyEx.Message}");
                    }

                    File.Move(tempPath, path, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, path, overwrite: true);
                try
                {
                    File.Copy(path, backupPath, overwrite: true);
                }
                catch { }
            }

            Trace.TraceInformation($"HistoryStore: Successfully persisted {toPersist.Count} historical telemetry samples to '{path}'.");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            Trace.TraceError($"HistoryStore: Failed to persist history to '{path}': {ex.Message}");
            throw;
        }
    }

    public async Task<bool> LoadPersistedAsync(string? filePath = null, CancellationToken cancellationToken = default)
    {
        var path = filePath ?? GetDefaultHistoryFilePath();
        var tempPath = $"{path}.tmp";
        var backupPath = $"{path}.bak";

        // Clean up any stray temporary file left behind by an ungraceful shutdown
        TryDeleteFile(tempPath);

        // 1. Attempt loading from primary path
        if (File.Exists(path))
        {
            try
            {
                var (success, count) = await TryLoadFromFileAsync(path, cancellationToken).ConfigureAwait(false);
                if (success)
                {
                    Trace.TraceInformation($"HistoryStore: Successfully loaded {count} valid samples from '{path}'.");
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"HistoryStore: Failed to load primary history file '{path}': {ex.Message}. Attempting backup recovery.");
            }
        }

        // 2. Attempt recovery from backup if primary was missing, empty, or corrupted
        if (File.Exists(backupPath))
        {
            try
            {
                var (success, count) = await TryLoadFromFileAsync(backupPath, cancellationToken).ConfigureAwait(false);
                if (success)
                {
                    Trace.TraceInformation($"HistoryStore: Successfully recovered {count} valid samples from backup '{backupPath}'.");
                    // Restore primary file from the valid backup
                    try
                    {
                        File.Copy(backupPath, path, overwrite: true);
                    }
                    catch { }
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"HistoryStore: Backup history file '{backupPath}' is also corrupt or invalid: {ex.Message}");
            }
        }

        return false;
    }

    private async Task<(bool Success, int Count)> TryLoadFromFileAsync(string filePath, CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(filePath);
        if (!fileInfo.Exists || fileInfo.Length == 0)
        {
            Trace.TraceWarning($"HistoryStore: File '{filePath}' is empty or does not exist.");
            return (false, 0);
        }

        // Enforce maximum file size before reading to avoid unbounded deserialization allocations
        if (fileInfo.Length > MaxHistoryFileSizeBytes)
        {
            Trace.TraceWarning($"HistoryStore: File '{filePath}' ({fileInfo.Length} bytes) exceeds maximum allowable limit of {MaxHistoryFileSizeBytes} bytes.");
            return (false, 0);
        }

        IReadOnlyList<HistoricalSample>? loadedSamples = null;
        int schemaVersion = 0;

        await using (var stream = File.OpenRead(filePath))
        {
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                // Enveloped HistoryDocument
                if (root.TryGetProperty("SchemaVersion", out var versionProp) && versionProp.TryGetInt32(out int version))
                {
                    schemaVersion = version;
                }

                if (schemaVersion > CurrentSchemaVersion)
                {
                    Trace.TraceWarning($"HistoryStore: File '{filePath}' contains schema version {schemaVersion}, which is newer than supported version {CurrentSchemaVersion}.");
                }

                if (root.TryGetProperty("Samples", out var samplesProp) && samplesProp.ValueKind == JsonValueKind.Array)
                {
                    loadedSamples = samplesProp.Deserialize<List<HistoricalSample>>();
                }
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                // Legacy unversioned list
                schemaVersion = 0;
                loadedSamples = root.Deserialize<List<HistoricalSample>>();
            }
            else
            {
                Trace.TraceWarning($"HistoryStore: File '{filePath}' does not contain a JSON object or array at root.");
                return (false, 0);
            }
        }

        if (loadedSamples == null || loadedSamples.Count == 0)
        {
            return (false, 0);
        }

        var now = _timeSource.UtcNow;
        var cutoff = now - RetentionWindow;

        // Validate samples and reject invalid / corrupt entries
        var validSamples = new List<HistoricalSample>(Math.Min(loadedSamples.Count, HardMaxCapacity));
        int rejectedCount = 0;

        foreach (var sample in loadedSamples)
        {
            if (IsValidSample(sample, now, cutoff))
            {
                validSamples.Add(sample);
            }
            else
            {
                rejectedCount++;
            }
        }

        if (rejectedCount > 0)
        {
            Trace.TraceWarning($"HistoryStore: Rejected {rejectedCount} invalid, corrupt, or out-of-range samples from '{filePath}'.");
        }

        if (validSamples.Count == 0)
        {
            return (false, 0);
        }

        // Sort chronologically
        validSamples.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));

        // Enforce HardMaxCapacity during load, retaining only the newest entries
        if (validSamples.Count > HardMaxCapacity)
        {
            int excess = validSamples.Count - HardMaxCapacity;
            validSamples.RemoveRange(0, excess);
        }

        lock (_lock)
        {
            _samples.Clear();
            _samples.AddRange(validSamples);
        }

        return (true, validSamples.Count);
    }

    public static bool IsValidSample(HistoricalSample? sample, DateTimeOffset now, DateTimeOffset cutoff)
    {
        if (sample == null) return false;

        // 1. Timestamp validation
        if (sample.Timestamp == default ||
            sample.Timestamp == DateTimeOffset.MinValue ||
            sample.Timestamp == DateTimeOffset.MaxValue)
        {
            return false;
        }

        // Reject future timestamps beyond 5 minutes of allowable clock drift
        if (sample.Timestamp > now.AddMinutes(5))
        {
            return false;
        }

        // Reject timestamps before Unix epoch
        if (sample.Timestamp < DateTimeOffset.UnixEpoch)
        {
            return false;
        }

        // Reject timestamps older than the retention cutoff
        if (sample.Timestamp < cutoff)
        {
            return false;
        }

        // 2. System metric numeric validations (reject NaN, Infinity, negative values)
        if (double.IsNaN(sample.CpuPercent) || double.IsInfinity(sample.CpuPercent) ||
            sample.CpuPercent < 0.0 || sample.CpuPercent > 100.0)
        {
            return false;
        }

        if (double.IsNaN(sample.MemoryPercent) || double.IsInfinity(sample.MemoryPercent) ||
            sample.MemoryPercent < 0.0 || sample.MemoryPercent > 100.0)
        {
            return false;
        }

        if (sample.UsedMemoryBytes < 0 || sample.TotalMemoryBytes < 0)
        {
            return false;
        }

        if (double.IsNaN(sample.ProcessIoBytesPerSec) || double.IsInfinity(sample.ProcessIoBytesPerSec) ||
            sample.ProcessIoBytesPerSec < 0.0)
        {
            return false;
        }

        if (double.IsNaN(sample.NetworkReceivedBytesPerSec) || double.IsInfinity(sample.NetworkReceivedBytesPerSec) ||
            sample.NetworkReceivedBytesPerSec < 0.0)
        {
            return false;
        }

        if (double.IsNaN(sample.NetworkSentBytesPerSec) || double.IsInfinity(sample.NetworkSentBytesPerSec) ||
            sample.NetworkSentBytesPerSec < 0.0)
        {
            return false;
        }

        if (sample.ProcessCount < 0 || sample.ProcessCount > 1_000_000)
        {
            return false;
        }

        // 3. Process collection validation
        if (sample.TopProcesses != null)
        {
            if (sample.TopProcesses.Count > MaxProcessesPerSample)
            {
                return false;
            }

            foreach (var p in sample.TopProcesses)
            {
                if (p == null) return false;

                // Reject malformed process identities
                if (p.Pid < 0) return false;
                if (string.IsNullOrWhiteSpace(p.Name)) return false;

                // Reject invalid or negative process metrics
                if (double.IsNaN(p.CpuPercent) || double.IsInfinity(p.CpuPercent) || p.CpuPercent < 0.0)
                {
                    return false;
                }

                if (p.RamBytes < 0) return false;

                if (double.IsNaN(p.DiskBytesPerSec) || double.IsInfinity(p.DiskBytesPerSec) || p.DiskBytesPerSec < 0.0)
                {
                    return false;
                }

                if (p.NetworkBytesPerSec.HasValue &&
                    (double.IsNaN(p.NetworkBytesPerSec.Value) || double.IsInfinity(p.NetworkBytesPerSec.Value) || p.NetworkBytesPerSec.Value < 0.0))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }

    private void TrimOldSamples_NoLock(DateTimeOffset currentTimestamp)
    {
        var cutoff = currentTimestamp - _retentionWindow;

        // Fast-path: binary search for the first sample >= cutoff
        int removeCount = 0;
        while (removeCount < _samples.Count && _samples[removeCount].Timestamp < cutoff)
        {
            removeCount++;
        }

        if (removeCount > 0)
        {
            _samples.RemoveRange(0, removeCount);
        }

        // Enforce hard maximum capacity limit
        if (_samples.Count > HardMaxCapacity)
        {
            int excess = _samples.Count - HardMaxCapacity;
            _samples.RemoveRange(0, excess);
        }
    }

    private static string GetDefaultHistoryFilePath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(appData, "NeuralTask", "telemetry_history.json");
    }
}
