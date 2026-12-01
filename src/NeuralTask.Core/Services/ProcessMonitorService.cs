using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Core implementation of IProcessMonitorService.
/// Computes normalized CPU %, Disk I/O, and Network I/O deltas without UI dependencies.
/// </summary>
public class ProcessMonitorService : IProcessMonitorService, IDisposable, IAsyncDisposable
{
    private const double HundredNanoSecondsPerSecond = 10_000_000.0;

    private readonly IProcessDataSampler _sampler;
    private readonly ITimeSource _timeSource;
    private readonly int _processorCount;
    private readonly ObservableSnapshotStream _stream = new();
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _samplingExecutionLock = new(1, 1);
    private readonly object _healthLock = new();

    private MonitoringHealthState _healthState = MonitoringHealthState.Starting;
    private DateTimeOffset? _lastSuccessTimestamp;
    private DateTimeOffset? _lastFailureTimestamp;
    private int _consecutiveFailureCount = 0;
    private string? _lastErrorCategory;
    private DateTimeOffset _lastLoggedFailureTime = DateTimeOffset.MinValue;
    private static readonly TimeSpan LogThrottleInterval = TimeSpan.FromSeconds(10);

    private Dictionary<int, ProcessSampleHistory> _history = new();
    private IReadOnlyList<ProcessSnapshot> _currentSnapshot = Array.Empty<ProcessSnapshot>();

    public enum ServiceLifecycleState
    {
        Created,
        Running,
        Stopping,
        Stopped,
        Disposed
    }

    private ServiceLifecycleState _state = ServiceLifecycleState.Created;
    private CancellationTokenSource? _loopCts;
    private Task? _monitorLoopTask;
    private Task? _activeStoppingTask;

    private TimeSpan _refreshInterval = TimeSpan.FromMilliseconds(1000);
    public TimeSpan RefreshInterval
    {
        get => _refreshInterval;
        set
        {
            if (value <= TimeSpan.Zero || value.TotalMilliseconds < 250)
            {
                _refreshInterval = TimeSpan.FromMilliseconds(1000);
            }
            else if (value.TotalMilliseconds > 60_000)
            {
                _refreshInterval = TimeSpan.FromMilliseconds(60_000);
            }
            else
            {
                _refreshInterval = value;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_stateLock)
            {
                return _state == ServiceLifecycleState.Running;
            }
        }
    }

    public ServiceLifecycleState LifecycleState
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    public IObservable<IReadOnlyList<ProcessSnapshot>> Snapshots => _stream;

    public event EventHandler<IReadOnlyList<ProcessSnapshot>>? SnapshotsUpdated;

    public IReadOnlyList<ProcessSnapshot> CurrentSnapshot
    {
        get
        {
            lock (_stateLock)
            {
                return _currentSnapshot;
            }
        }
    }

    public MonitoringHealthReport HealthReport
    {
        get
        {
            lock (_healthLock)
            {
                var now = _timeSource.UtcNow;
                bool isStale = false;
                var state = _healthState;

                if (_lastSuccessTimestamp.HasValue)
                {
                    var stalenessThreshold = TimeSpan.FromMilliseconds(Math.Max(2500, RefreshInterval.TotalMilliseconds * 2.5));
                    if (now - _lastSuccessTimestamp.Value > stalenessThreshold)
                    {
                        isStale = true;
                        if (state == MonitoringHealthState.Healthy)
                        {
                            state = MonitoringHealthState.Degraded;
                        }
                    }
                }

                string summary = state switch
                {
                    MonitoringHealthState.Starting => "Initializing telemetry monitor...",
                    MonitoringHealthState.Healthy => "Telemetry monitor healthy",
                    MonitoringHealthState.Degraded => isStale
                        ? "Telemetry update delayed (stale)"
                        : $"Sampling degraded ({_lastErrorCategory ?? "transient failure"})",
                    MonitoringHealthState.Offline => $"Monitoring offline ({_lastErrorCategory ?? "repeated failures"})",
                    MonitoringHealthState.Stopped => "Monitoring stopped",
                    _ => "Unknown status"
                };

                return new MonitoringHealthReport(
                    State: state,
                    LastSuccessTimestamp: _lastSuccessTimestamp,
                    LastFailureTimestamp: _lastFailureTimestamp,
                    ConsecutiveFailureCount: _consecutiveFailureCount,
                    LastErrorCategory: _lastErrorCategory,
                    IsStale: isStale,
                    StatusSummary: summary);
            }
        }
    }

    public event Action<MonitoringHealthReport>? HealthStateChanged;

    public ProcessMonitorService(
        IProcessDataSampler? sampler = null,
        ITimeSource? timeSource = null,
        int? processorCount = null)
    {
        _sampler = sampler ?? Win32ProcessDataSampler.Instance;
        _timeSource = timeSource ?? SystemTimeSource.Instance;
        _processorCount = processorCount ?? Math.Max(1, Environment.ProcessorCount);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_stateLock)
        {
            if (_state == ServiceLifecycleState.Disposed)
                throw new ObjectDisposedException(nameof(ProcessMonitorService));

            if (_state == ServiceLifecycleState.Running)
                return Task.CompletedTask;

            if (_state == ServiceLifecycleState.Stopping)
                throw new InvalidOperationException("Cannot start monitoring while service is in the process of stopping.");

            var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loopCts = cts;
            _state = ServiceLifecycleState.Running;

            lock (_healthLock)
            {
                _healthState = MonitoringHealthState.Starting;
            }
            NotifyHealthChanged(HealthReport);

            _monitorLoopTask = Task.Run(async () =>
            {
                try
                {
                    await MonitorLoopAsync(cts.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_stateLock)
                    {
                        if (_state == ServiceLifecycleState.Running)
                        {
                            _state = ServiceLifecycleState.Stopped;
                        }
                    }
                    cts.Dispose();
                }
            }, cts.Token);

            return Task.CompletedTask;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task stoppingTask;

        lock (_stateLock)
        {
            if (_state == ServiceLifecycleState.Disposed ||
                _state == ServiceLifecycleState.Stopped ||
                _state == ServiceLifecycleState.Created)
            {
                return Task.CompletedTask;
            }

            if (_state == ServiceLifecycleState.Stopping && _activeStoppingTask != null)
            {
                // A stop is already in progress; reuse and await the existing stopping operation
                stoppingTask = _activeStoppingTask;
            }
            else
            {
                _state = ServiceLifecycleState.Stopping;

                try
                {
                    _loopCts?.Cancel();
                }
                catch (ObjectDisposedException) { }

                var loopTask = _monitorLoopTask;
                if (loopTask == null || loopTask.IsCompleted)
                {
                    _state = ServiceLifecycleState.Stopped;
                    _monitorLoopTask = null;
                    _loopCts = null;
                    lock (_healthLock)
                    {
                        _healthState = MonitoringHealthState.Stopped;
                    }
                    NotifyHealthChanged(HealthReport);
                    return Task.CompletedTask;
                }

                _activeStoppingTask = stoppingTask = StopInternalAsync(loopTask);
            }
        }

        return AwaitStoppingTaskWithCallerCancellation(stoppingTask, cancellationToken);
    }

    private async Task StopInternalAsync(Task loopTask)
    {
        try
        {
            await loopTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown via _loopCts.Cancel()
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Process monitor loop faulted during shutdown: {ex}");
        }
        finally
        {
            lock (_stateLock)
            {
                if (_state == ServiceLifecycleState.Stopping)
                {
                    _state = ServiceLifecycleState.Stopped;
                }
                _monitorLoopTask = null;
                _loopCts = null;
                _activeStoppingTask = null;
            }

            lock (_healthLock)
            {
                _healthState = MonitoringHealthState.Stopped;
            }
            NotifyHealthChanged(HealthReport);
        }
    }

    private static async Task AwaitStoppingTaskWithCallerCancellation(Task stoppingTask, CancellationToken cancellationToken)
    {
        if (cancellationToken.CanBeCanceled)
        {
            // If caller cancellation fires, WaitAsync throws OperationCanceledException.
            // This propagates to the caller without clearing _monitorLoopTask or _activeStoppingTask.
            // Ownership of the running background task is strictly preserved until it completes.
            await stoppingTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await stoppingTask.ConfigureAwait(false);
        }
    }

    public IReadOnlyList<ProcessSnapshot> SampleOnce() => SampleOnce(CancellationToken.None);

    public IReadOnlyList<ProcessSnapshot> SampleOnce(CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            // Documented lifecycle policy:
            // Once shutdown begins (Stopping, Stopped, or Disposed), new sampling operations
            // are rejected and the last valid snapshot is returned immediately without acquiring
            // locks or accessing native Win32/WMI APIs.
            if (_state != ServiceLifecycleState.Running && _state != ServiceLifecycleState.Created)
            {
                return _currentSnapshot;
            }
        }

        if (cancellationToken.IsCancellationRequested) return _currentSnapshot;

        if (!_samplingExecutionLock.Wait(0))
        {
            // Prevent overlapping sampling passes
            return _currentSnapshot;
        }

        try
        {
            lock (_stateLock)
            {
                if (_state != ServiceLifecycleState.Running && _state != ServiceLifecycleState.Created)
                {
                    return _currentSnapshot;
                }
            }

            if (cancellationToken.IsCancellationRequested) return _currentSnapshot;

            var rawSamples = _sampler.CollectRawSamples();
            if (cancellationToken.IsCancellationRequested) return _currentSnapshot;

            var currentTicks = _timeSource.TimestampTicks;
            var ticksPerSecond = _timeSource.TicksPerSecond;

            var snapshots = new List<ProcessSnapshot>(rawSamples.Count);
            var newHistory = new Dictionary<int, ProcessSampleHistory>(rawSamples.Count);

            lock (_stateLock)
            {
                if (_state == ServiceLifecycleState.Disposed) return _currentSnapshot;

                foreach (var raw in rawSamples)
                {
                    if (raw.IsAccessDenied)
                    {
                        snapshots.Add(new ProcessSnapshot(
                            Pid: raw.Pid,
                            Name: raw.Name,
                            ParentPid: raw.ParentPid,
                            CpuPercent: 0.0,
                            RamBytes: raw.WorkingSetBytes,
                            DiskBytesPerSec: 0.0,
                            NetworkBytesPerSec: null,
                            StartTime: raw.StartTime,
                            ExecutablePath: raw.ExecutablePath,
                            IsAccessDenied: true,
                            HandleCount: raw.HandleCount));

                        continue;
                    }

                    var totalCpuTicks = raw.KernelTimeTicks + raw.UserTimeTicks;
                    var totalDiskBytes = raw.ReadTransferBytes + raw.WriteTransferBytes;
                    // Note: IO_COUNTERS.OtherTransferCount measures non-read/non-write control and device I/O (IOCTLs, named pipes).
                    // It does NOT represent network transfer. Per-process network throughput is unavailable via IO_COUNTERS.
                    double? netBytesPerSec = null;

                    double cpuPercent = 0.0;
                    double diskBytesPerSec = 0.0;

                    if (_history.TryGetValue(raw.Pid, out var prev))
                    {
                        bool isRecycledPid = false;

                        // Detect PID recycling based on StartTime or ExecutablePath
                        if (raw.StartTime.HasValue && prev.StartTime.HasValue &&
                            Math.Abs((raw.StartTime.Value - prev.StartTime.Value).TotalSeconds) > 1.0)
                        {
                            isRecycledPid = true;
                        }
                        else if (!string.IsNullOrWhiteSpace(raw.ExecutablePath) && !string.IsNullOrWhiteSpace(prev.ExecutablePath) &&
                                 !string.Equals(raw.ExecutablePath, prev.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                        {
                            isRecycledPid = true;
                        }
                        else if (totalCpuTicks < prev.TotalCpuTicks)
                        {
                            isRecycledPid = true;
                        }

                        if (!isRecycledPid)
                        {
                            var deltaTicks = currentTicks - prev.TimestampTicks;
                            var deltaSeconds = deltaTicks / ticksPerSecond;

                            if (deltaSeconds > 0.0001)
                            {
                                var deltaCpuTicks = totalCpuTicks - prev.TotalCpuTicks;
                                if (deltaCpuTicks > 0)
                                {
                                    var cpuSecondsConsumed = deltaCpuTicks / HundredNanoSecondsPerSecond;
                                    var rawCpuPercent = (cpuSecondsConsumed / (deltaSeconds * _processorCount)) * 100.0;
                                    cpuPercent = Math.Clamp(Math.Round(rawCpuPercent, 2), 0.0, 100.0);
                                }

                                if (totalDiskBytes >= prev.DiskBytes)
                                {
                                    var deltaDisk = totalDiskBytes - prev.DiskBytes;
                                    diskBytesPerSec = Math.Round(deltaDisk / deltaSeconds, 2);
                                }
                            }
                        }
                    }

                    newHistory[raw.Pid] = new ProcessSampleHistory(
                        TimestampTicks: currentTicks,
                        TotalCpuTicks: totalCpuTicks,
                        DiskBytes: totalDiskBytes,
                        NetworkBytes: 0,
                        StartTime: raw.StartTime,
                        ExecutablePath: raw.ExecutablePath);

                    snapshots.Add(new ProcessSnapshot(
                        Pid: raw.Pid,
                        Name: raw.Name,
                        ParentPid: raw.ParentPid,
                        CpuPercent: cpuPercent,
                        RamBytes: raw.WorkingSetBytes,
                        DiskBytesPerSec: diskBytesPerSec,
                        NetworkBytesPerSec: netBytesPerSec,
                        StartTime: raw.StartTime,
                        ExecutablePath: raw.ExecutablePath,
                        IsAccessDenied: false,
                        HandleCount: raw.HandleCount));
                }

                // Replace history dictionary (evicts terminated processes, preventing memory leaks)
                _history = newHistory;
                _currentSnapshot = snapshots;
            }

            bool shouldPublish;
            lock (_stateLock)
            {
                shouldPublish = (_state == ServiceLifecycleState.Running || _state == ServiceLifecycleState.Created) && !cancellationToken.IsCancellationRequested;
            }

            if (shouldPublish)
            {
                _stream.Publish(snapshots);
                SnapshotsUpdated?.Invoke(this, snapshots);
            }

            RecordSamplingSuccess();
            return snapshots;
        }
        catch (OperationCanceledException)
        {
            return _currentSnapshot;
        }
        catch (Exception ex)
        {
            RecordSamplingFailure(ex);
            return _currentSnapshot;
        }
        finally
        {
            _samplingExecutionLock.Release();
        }
    }

    public void CheckHealth()
    {
        MonitoringHealthReport? reportToNotify = null;
        lock (_healthLock)
        {
            if (_lastSuccessTimestamp.HasValue)
            {
                var stalenessThreshold = TimeSpan.FromMilliseconds(Math.Max(2500, RefreshInterval.TotalMilliseconds * 2.5));
                if (_timeSource.UtcNow - _lastSuccessTimestamp.Value > stalenessThreshold)
                {
                    if (_healthState == MonitoringHealthState.Healthy)
                    {
                        _healthState = MonitoringHealthState.Degraded;
                    }
                    reportToNotify = HealthReport;
                }
            }
        }

        if (reportToNotify != null)
        {
            NotifyHealthChanged(reportToNotify);
        }
    }

    private void RecordSamplingSuccess()
    {
        MonitoringHealthReport? reportToNotify = null;
        lock (_healthLock)
        {
            var prevCount = _consecutiveFailureCount;
            var prevState = _healthState;
            _lastSuccessTimestamp = _timeSource.UtcNow;
            _consecutiveFailureCount = 0;
            _lastErrorCategory = null;

            if (_healthState != MonitoringHealthState.Stopped)
            {
                _healthState = MonitoringHealthState.Healthy;
            }

            if (prevState != MonitoringHealthState.Healthy || prevCount > 0)
            {
                reportToNotify = HealthReport;
                if (prevCount > 0)
                {
                    Trace.TraceInformation("ProcessMonitorService: Sampling recovered and transitioned to Healthy.");
                }
            }
        }

        if (reportToNotify != null)
        {
            NotifyHealthChanged(reportToNotify);
        }
    }

    private void RecordSamplingFailure(Exception ex)
    {
        MonitoringHealthReport report;
        bool shouldLog = false;
        lock (_healthLock)
        {
            var now = _timeSource.UtcNow;
            _lastFailureTimestamp = now;
            _consecutiveFailureCount++;
            _lastErrorCategory = CategorizeException(ex);

            if (_consecutiveFailureCount >= 3)
            {
                _healthState = MonitoringHealthState.Offline;
            }
            else
            {
                _healthState = MonitoringHealthState.Degraded;
            }

            if (_consecutiveFailureCount == 1 || (now - _lastLoggedFailureTime) >= LogThrottleInterval)
            {
                shouldLog = true;
                _lastLoggedFailureTime = now;
            }

            report = HealthReport;
        }

        if (shouldLog)
        {
            Trace.TraceWarning($"ProcessMonitorService: Sampling failed ({report.LastErrorCategory}, consecutive failures: {report.ConsecutiveFailureCount}). Health state: {report.State}.");
        }

        NotifyHealthChanged(report);
    }

    public static string CategorizeException(Exception ex)
    {
        if (ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            return "AccessDenied";
        if (ex is System.ComponentModel.Win32Exception)
            return "Win32NativeError";
        if (ex is TimeoutException)
            return "SamplingTimeout";
        if (ex is OutOfMemoryException)
            return "ResourceExhaustion";
        if (ex is System.IO.IOException)
            return "DeviceIoError";
        if (ex is InvalidOperationException)
            return "InvalidState";
        return "UnexpectedError";
    }

    private void NotifyHealthChanged(MonitoringHealthReport report)
    {
        var handlers = HealthStateChanged?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<MonitoringHealthReport>)handler)(report);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"ProcessMonitorService: HealthStateChanged handler threw: {ex}");
            }
        }
    }

    private async Task MonitorLoopAsync(CancellationToken ct)
    {
        // Initial prime sample so the subsequent sample can compute deltas immediately
        try
        {
            SampleOnce(ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            RecordSamplingFailure(ex);
        }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RefreshInterval, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
                SampleOnce(ct);
                CheckHealth();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                RecordSamplingFailure(ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? taskToAwait;
        lock (_stateLock)
        {
            if (_state == ServiceLifecycleState.Disposed) return;
            _state = ServiceLifecycleState.Disposed;

            try
            {
                _loopCts?.Cancel();
            }
            catch (ObjectDisposedException) { }

            taskToAwait = _activeStoppingTask ?? _monitorLoopTask;
        }

        // 1. Await the monitoring loop if active
        if (taskToAwait != null)
        {
            try
            {
                await taskToAwait.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.TraceError($"Error awaiting monitor loop on disposal: {ex}");
            }
        }

        lock (_healthLock)
        {
            _healthState = MonitoringHealthState.Stopped;
        }
        NotifyHealthChanged(HealthReport);

        // 2. Await active native sampling pass before disposing dependent resources.
        // Direct asynchronous wait without check-then-act or fire-and-forget tasks!
        await _samplingExecutionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _stream.Dispose();
        }
        finally
        {
            _samplingExecutionLock.Release();
            _samplingExecutionLock.Dispose();
        }
    }

    public void Dispose()
    {
        Task? taskToAwait;
        lock (_stateLock)
        {
            if (_state == ServiceLifecycleState.Disposed) return;
            _state = ServiceLifecycleState.Disposed;

            try
            {
                _loopCts?.Cancel();
            }
            catch (ObjectDisposedException) { }

            taskToAwait = _activeStoppingTask ?? _monitorLoopTask;
        }

        if (taskToAwait != null && !taskToAwait.IsCompleted)
        {
            try
            {
                taskToAwait.Wait(TimeSpan.FromSeconds(2));
            }
            catch { }
        }

        lock (_healthLock)
        {
            _healthState = MonitoringHealthState.Stopped;
        }
        NotifyHealthChanged(HealthReport);

        // Synchronous bounded wait for active native sampling to complete.
        // Policy: If native sampling cannot be interrupted and does not complete within 2 seconds,
        // we log a warning and do NOT dispose the semaphore or stream out from under the running thread,
        // avoiding ObjectDisposedException or use-after-free corruption.
        bool acquired = false;
        try
        {
            acquired = _samplingExecutionLock.Wait(TimeSpan.FromSeconds(2));
        }
        catch (ObjectDisposedException) { }

        if (acquired)
        {
            try
            {
                _stream.Dispose();
            }
            finally
            {
                _samplingExecutionLock.Release();
                _samplingExecutionLock.Dispose();
            }
        }
        else
        {
            Trace.TraceWarning("ProcessMonitorService: Sampling operation did not complete within disposal timeout. Resources will remain allocated to prevent use-after-free.");
        }
    }

    private record ProcessSampleHistory(
        long TimestampTicks,
        long TotalCpuTicks,
        ulong DiskBytes,
        ulong NetworkBytes,
        DateTimeOffset? StartTime = null,
        string? ExecutablePath = null);
}
