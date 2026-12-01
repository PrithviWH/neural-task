using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NeuralTask.App.Services;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class MonitoringHealthAndTelemetryTests
{
    private class FakeTimeSource : ITimeSource
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
        public long TimestampTicks { get; set; } = 1000;
        public double TicksPerSecond { get; set; } = 1000.0;
    }

    private class ThrowingOrReturningSampler : IProcessDataSampler
    {
        public Func<IReadOnlyList<RawProcessSample>>? Action { get; set; }

        public IReadOnlyList<RawProcessSample> CollectRawSamples()
        {
            if (Action != null) return Action();
            return Array.Empty<RawProcessSample>();
        }
    }

    // 1. Telemetry accuracy: Network is null by default, disk is preserved
    [Fact]
    public void ProcessSnapshot_NetworkBytesPerSec_DefaultsToNull()
    {
        var snapshot = new ProcessSnapshot(1, "test.exe", 0, 0, 1024, 500);
        Assert.Null(snapshot.NetworkBytesPerSec);
        Assert.Equal(500.0, snapshot.DiskBytesPerSec);
    }

    [Fact]
    public void ProcessMonitorService_PreservesDiskIo_AndMarksNetworkAsNull()
    {
        var timeSource = new FakeTimeSource();
        var sampler = new ThrowingOrReturningSampler();
        using var service = new ProcessMonitorService(sampler, timeSource, processorCount: 1);

        timeSource.TimestampTicks = 1000;
        sampler.Action = () => new List<RawProcessSample>
        {
            new(100, "app.exe", 0, 1000, 1000, 5000, 1000, 2000, 9999, null, null, false)
        };
        service.SampleOnce();

        timeSource.TimestampTicks = 2000; // 1 second elapsed
        sampler.Action = () => new List<RawProcessSample>
        {
            new(100, "app.exe", 0, 2000, 2000, 5000, 5000, 6000, 19999, null, null, false)
        };
        var snapshot = service.SampleOnce();

        Assert.Single(snapshot);
        var proc = snapshot[0];
        // Read delta = 4000, Write delta = 4000 => Total Disk = 8000 bytes/sec
        Assert.Equal(8000.0, proc.DiskBytesPerSec);
        // Network must remain unavailable (null), NOT 10,000 from OtherTransferBytes
        Assert.Null(proc.NetworkBytesPerSec);
    }

    // 2. Monitoring Health Initial State
    [Fact]
    public void InitialHealthState_IsStarting()
    {
        var sampler = new ThrowingOrReturningSampler();
        using var service = new ProcessMonitorService(sampler);

        var report = service.HealthReport;
        Assert.Equal(MonitoringHealthState.Starting, report.State);
        Assert.Null(report.LastSuccessTimestamp);
        Assert.Null(report.LastFailureTimestamp);
        Assert.Equal(0, report.ConsecutiveFailureCount);
        Assert.Null(report.LastErrorCategory);
        Assert.False(report.IsStale);
    }

    // 3. Successful sampling transitions to Healthy
    [Fact]
    public void SuccessfulSample_TransitionsToHealthy()
    {
        var timeSource = new FakeTimeSource { UtcNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) };
        var sampler = new ThrowingOrReturningSampler();
        using var service = new ProcessMonitorService(sampler, timeSource);

        var events = new List<MonitoringHealthReport>();
        service.HealthStateChanged += report => events.Add(report);

        service.SampleOnce();

        var report = service.HealthReport;
        Assert.Equal(MonitoringHealthState.Healthy, report.State);
        Assert.Equal(timeSource.UtcNow, report.LastSuccessTimestamp);
        Assert.Null(report.LastFailureTimestamp);
        Assert.Equal(0, report.ConsecutiveFailureCount);
        Assert.Null(report.LastErrorCategory);
        Assert.False(report.IsStale);
        Assert.Contains("healthy", report.StatusSummary, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(events);
    }

    // 4. Single sampling failure transitions to Degraded, categorizes error, no sensitive leak
    [Fact]
    public void SingleSamplingFailure_TransitionsToDegraded_CategorizesError()
    {
        var timeSource = new FakeTimeSource { UtcNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) };
        var sampler = new ThrowingOrReturningSampler();
        using var service = new ProcessMonitorService(sampler, timeSource);

        // First successful sample
        sampler.Action = () => Array.Empty<RawProcessSample>();
        service.SampleOnce();
        Assert.Equal(MonitoringHealthState.Healthy, service.HealthReport.State);

        // Next sample fails with UnauthorizedAccessException
        timeSource.UtcNow = timeSource.UtcNow.AddSeconds(1);
        sampler.Action = () => throw new UnauthorizedAccessException("C:\\Users\\SecretAdmin\\Token.txt access denied");

        var snapshot = service.SampleOnce();
        Assert.NotNull(snapshot);

        var report = service.HealthReport;
        Assert.Equal(MonitoringHealthState.Degraded, report.State);
        Assert.Equal(1, report.ConsecutiveFailureCount);
        Assert.Equal("AccessDenied", report.LastErrorCategory);
        Assert.Equal(timeSource.UtcNow, report.LastFailureTimestamp);
        // Verify no sensitive internal path or message leaked
        Assert.DoesNotContain("SecretAdmin", report.StatusSummary);
        Assert.DoesNotContain("Token.txt", report.StatusSummary);
    }

    // 5. Multiple consecutive failures (>= 3) transition to Offline
    [Fact]
    public void ThreeConsecutiveFailures_TransitionsToOffline()
    {
        var timeSource = new FakeTimeSource { UtcNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) };
        var sampler = new ThrowingOrReturningSampler
        {
            Action = () => throw new Win32Exception(5, "Access is denied")
        };
        using var service = new ProcessMonitorService(sampler, timeSource);

        service.SampleOnce(); // failure 1 -> Degraded
        Assert.Equal(MonitoringHealthState.Degraded, service.HealthReport.State);
        Assert.Equal(1, service.HealthReport.ConsecutiveFailureCount);

        service.SampleOnce(); // failure 2 -> Degraded
        Assert.Equal(MonitoringHealthState.Degraded, service.HealthReport.State);
        Assert.Equal(2, service.HealthReport.ConsecutiveFailureCount);

        service.SampleOnce(); // failure 3 -> Offline
        Assert.Equal(MonitoringHealthState.Offline, service.HealthReport.State);
        Assert.Equal(3, service.HealthReport.ConsecutiveFailureCount);
        Assert.Equal("Win32NativeError", service.HealthReport.LastErrorCategory);
        Assert.Contains("offline", service.HealthReport.StatusSummary, StringComparison.OrdinalIgnoreCase);
    }

    // 6. Recovery after failure transitions back to Healthy and resets count
    [Fact]
    public void RecoveryAfterFailures_TransitionsBackToHealthy()
    {
        var timeSource = new FakeTimeSource { UtcNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) };
        var sampler = new ThrowingOrReturningSampler
        {
            Action = () => throw new IOException("I/O error reading process table")
        };
        using var service = new ProcessMonitorService(sampler, timeSource);

        // Fail 3 times -> Offline
        service.SampleOnce();
        service.SampleOnce();
        service.SampleOnce();
        Assert.Equal(MonitoringHealthState.Offline, service.HealthReport.State);

        // Now recover
        timeSource.UtcNow = timeSource.UtcNow.AddSeconds(5);
        sampler.Action = () => new List<RawProcessSample>
        {
            new(10, "healthy.exe", 0, 0, 0, 1024, 0, 0, 0, null, null, false)
        };

        var events = new List<MonitoringHealthReport>();
        service.HealthStateChanged += r => events.Add(r);

        var snapshot = service.SampleOnce();
        Assert.Single(snapshot);

        var report = service.HealthReport;
        Assert.Equal(MonitoringHealthState.Healthy, report.State);
        Assert.Equal(0, report.ConsecutiveFailureCount);
        Assert.Null(report.LastErrorCategory);
        Assert.Equal(timeSource.UtcNow, report.LastSuccessTimestamp);
        Assert.NotEmpty(events);
        Assert.Equal(MonitoringHealthState.Healthy, events[^1].State);
    }

    // 7. Stale telemetry detection
    [Fact]
    public void StaleTelemetry_WhenThresholdExceeded_ReportsDegradedAndStale()
    {
        var timeSource = new FakeTimeSource { UtcNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero) };
        var sampler = new ThrowingOrReturningSampler();
        using var service = new ProcessMonitorService(sampler, timeSource);
        service.RefreshInterval = TimeSpan.FromMilliseconds(1000);

        // First sample at t = 0 -> Healthy
        service.SampleOnce();
        Assert.Equal(MonitoringHealthState.Healthy, service.HealthReport.State);
        Assert.False(service.HealthReport.IsStale);

        // Advance time by 3 seconds (> 2.5 * 1000ms threshold)
        timeSource.UtcNow = timeSource.UtcNow.AddSeconds(3);

        var report = service.HealthReport;
        Assert.True(report.IsStale);
        Assert.Equal(MonitoringHealthState.Degraded, report.State);
        Assert.Contains("stale", report.StatusSummary, StringComparison.OrdinalIgnoreCase);

        // CheckHealth also fires HealthStateChanged
        MonitoringHealthReport? eventReport = null;
        service.HealthStateChanged += r => eventReport = r;
        service.CheckHealth();
        Assert.NotNull(eventReport);
        Assert.True(eventReport.IsStale);
        Assert.Equal(MonitoringHealthState.Degraded, eventReport.State);
    }

    // 8. Cancellation requested does not count as failure
    [Fact]
    public void CancellationRequested_DoesNotCountAsFailure()
    {
        var sampler = new ThrowingOrReturningSampler();
        using var service = new ProcessMonitorService(sampler);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        service.SampleOnce(cts.Token);

        var report = service.HealthReport;
        Assert.Equal(0, report.ConsecutiveFailureCount);
        Assert.Null(report.LastFailureTimestamp);
    }

    // 9. Stop and Dispose transition state to Stopped
    [Fact]
    public async Task StopAsyncAndDispose_TransitionStateToStopped()
    {
        var sampler = new ThrowingOrReturningSampler();
        var service = new ProcessMonitorService(sampler);

        await service.StartAsync();
        Assert.Equal(MonitoringHealthState.Starting, service.HealthReport.State);

        await service.StopAsync();
        Assert.Equal(MonitoringHealthState.Stopped, service.HealthReport.State);

        service.Dispose();
        Assert.Equal(MonitoringHealthState.Stopped, service.HealthReport.State);
    }

    // 10. Exception categorization maps correctly and safely
    [Theory]
    [InlineData(typeof(UnauthorizedAccessException), "AccessDenied")]
    [InlineData(typeof(System.Security.SecurityException), "AccessDenied")]
    [InlineData(typeof(Win32Exception), "Win32NativeError")]
    [InlineData(typeof(TimeoutException), "SamplingTimeout")]
    [InlineData(typeof(OutOfMemoryException), "ResourceExhaustion")]
    [InlineData(typeof(IOException), "DeviceIoError")]
    [InlineData(typeof(InvalidOperationException), "InvalidState")]
    [InlineData(typeof(NotSupportedException), "UnexpectedError")]
    public void CategorizeException_MapsCommonExceptionsSafely(Type exceptionType, string expectedCategory)
    {
        var ex = (Exception)Activator.CreateInstance(exceptionType, "Detailed sensitive message")!;
        var category = ProcessMonitorService.CategorizeException(ex);
        Assert.Equal(expectedCategory, category);
    }

    // 11. ProcessReport format explains network rate limitation
    [Fact]
    public void ProcessReport_FormatReport_ExplainsNetworkLimitation()
    {
        var text = ProcessReport.FormatReport(
            pid: 500,
            name: "chrome.exe",
            parentPid: 100,
            executablePath: @"C:\chrome.exe",
            commandLine: "chrome.exe --flag",
            sha256Hash: "abcdef",
            signerInfo: "Google LLC",
            cpuPercent: 12.5,
            ramBytes: 1024 * 1024 * 50,
            ioBytesPerSec: 2048,
            startTime: DateTimeOffset.UtcNow);

        Assert.Contains("Network Rate : [Unavailable // Requires ETW / NDIS Filter]", text);
        Assert.Contains("Process I/O  : 2.0 KB/s", text);
    }

    // 12. MainWindowViewModel displays dynamic health state and status dot brush
    [Fact]
    public void MainWindowViewModel_DisplaysHealthStateAndDynamicStatus()
    {
        var provider = ChildViewModelDependencyInjectionTests.CreateTestServiceProvider();
        using var mainWindowVm = provider.GetRequiredService<MainWindowViewModel>();

        // Starting state
        mainWindowVm.ApplyHealthReport(new MonitoringHealthReport(
            MonitoringHealthState.Starting, null, null, 0, null, false, "Initializing..."));
        Assert.Equal(MonitoringHealthState.Starting, mainWindowVm.HealthState);
        Assert.Contains("Initializing", mainWindowVm.StatusBadgeText);
        Assert.NotNull(mainWindowVm.StatusDotBrush);

        // Healthy state
        mainWindowVm.ApplyHealthReport(new MonitoringHealthReport(
            MonitoringHealthState.Healthy, DateTimeOffset.UtcNow, null, 0, null, false, "Healthy"));
        Assert.Equal(MonitoringHealthState.Healthy, mainWindowVm.HealthState);
        Assert.False(mainWindowVm.IsTelemetryStale);

        // Degraded state (stale)
        mainWindowVm.ApplyHealthReport(new MonitoringHealthReport(
            MonitoringHealthState.Degraded, DateTimeOffset.UtcNow.AddSeconds(-10), null, 0, null, true, "Telemetry stale"));
        Assert.Equal(MonitoringHealthState.Degraded, mainWindowVm.HealthState);
        Assert.True(mainWindowVm.IsTelemetryStale);
        Assert.Contains("Degraded • Telemetry stale", mainWindowVm.StatusBadgeText);

        // Offline state
        mainWindowVm.ApplyHealthReport(new MonitoringHealthReport(
            MonitoringHealthState.Offline, null, DateTimeOffset.UtcNow, 3, "Win32NativeError", false, "Offline"));
        Assert.Equal(MonitoringHealthState.Offline, mainWindowVm.HealthState);
        Assert.Contains("Offline", mainWindowVm.StatusBadgeText);

        // Stopped state
        mainWindowVm.ApplyHealthReport(new MonitoringHealthReport(
            MonitoringHealthState.Stopped, null, null, 0, null, false, "Stopped"));
        Assert.Equal(MonitoringHealthState.Stopped, mainWindowVm.HealthState);
        Assert.Contains("Monitoring stopped", mainWindowVm.StatusBadgeText);
    }
}
