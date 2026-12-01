using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using NeuralTask.App.Services;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;

namespace NeuralTask.App.ViewModels;

public class MainWindowViewModel : ViewModelBase, IDisposable, IAsyncDisposable
{
    private static readonly SolidColorBrush HealthyBrush = CreateFrozenBrush(Color.FromRgb(0x10, 0xB9, 0x81)); // Emerald
    private static readonly SolidColorBrush DegradedBrush = CreateFrozenBrush(Color.FromRgb(0xF0, 0xA9, 0x4E)); // Amber
    private static readonly SolidColorBrush OfflineBrush = CreateFrozenBrush(Color.FromRgb(0xF2, 0x77, 0x7C)); // Red
    private static readonly SolidColorBrush StartingBrush = CreateFrozenBrush(Color.FromRgb(0x83, 0x89, 0xFF)); // Indigo
    private static readonly SolidColorBrush StoppedBrush = CreateFrozenBrush(Color.FromRgb(0x71, 0x75, 0x8A)); // Slate

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private readonly ProcessMonitorCoordinator _coordinator;
    private readonly TrayIconService _trayIconService;
    private readonly IPluginManager _pluginManager;
    private readonly Action _onRestoreRequested;
    private readonly Action _onExitRequested;
    private string _statusBadgeText = "System online";
    private MonitoringHealthState _healthState = MonitoringHealthState.Starting;
    private bool _isTelemetryStale = false;
    private int _selectedTabIndex = 0;
    private readonly SemaphoreSlim _pluginTickLock = new(1, 1);
    private Task? _lastPluginTickTask;
    private bool _isDisposed;
    public int DisposeAsyncCount { get; private set; }
    public int DisposeCount { get; private set; }
    public int TotalDisposalCount => DisposeCount + DisposeAsyncCount;

    public Task StartupLoadTask { get; }

    public DashboardViewModel Dashboard { get; }
    public ProcessListViewModel ProcessList { get; }
    public StartupViewModel Startup { get; }
    public SettingsViewModel Settings { get; }
    public IPluginManager PluginManager => _pluginManager;

    public event Action? RequestRestoreWindow;
    public event Action? RequestExitApplication;

    public string StatusBadgeText
    {
        get => _statusBadgeText;
        private set => SetProperty(ref _statusBadgeText, value);
    }

    public MonitoringHealthState HealthState
    {
        get => _healthState;
        private set
        {
            if (SetProperty(ref _healthState, value))
            {
                OnPropertyChanged(nameof(StatusDotBrush));
            }
        }
    }

    public bool IsTelemetryStale
    {
        get => _isTelemetryStale;
        private set
        {
            if (SetProperty(ref _isTelemetryStale, value))
            {
                OnPropertyChanged(nameof(StatusDotBrush));
            }
        }
    }

    private static Brush ResolveThemeBrush(string key, Brush fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }
        return fallback;
    }

    public Brush StatusDotBrush => HealthState switch
    {
        MonitoringHealthState.Healthy => ResolveThemeBrush("BrushAccentSecondary", HealthyBrush),
        MonitoringHealthState.Degraded => ResolveThemeBrush("BrushAccentWarning", DegradedBrush),
        MonitoringHealthState.Offline => ResolveThemeBrush("BrushAccentDanger", OfflineBrush),
        MonitoringHealthState.Starting => ResolveThemeBrush("BrushAccentPrimary", StartingBrush),
        MonitoringHealthState.Stopped => ResolveThemeBrush("BrushTextTertiary", StoppedBrush),
        _ => ResolveThemeBrush("BrushTextTertiary", StoppedBrush)
    };

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public MainWindowViewModel(
        ProcessMonitorCoordinator coordinator,
        TrayIconService trayIconService,
        IPluginManager pluginManager,
        DashboardViewModel dashboard,
        ProcessListViewModel processList,
        StartupViewModel startup,
        SettingsViewModel settings)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _trayIconService = trayIconService ?? throw new ArgumentNullException(nameof(trayIconService));
        _pluginManager = pluginManager ?? throw new ArgumentNullException(nameof(pluginManager));

        Dashboard = dashboard ?? throw new ArgumentNullException(nameof(dashboard));
        ProcessList = processList ?? throw new ArgumentNullException(nameof(processList));
        Startup = startup ?? throw new ArgumentNullException(nameof(startup));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));

        _coordinator.UpdateReceived += OnMonitoringUpdateReceived;
        _coordinator.HealthStateChanged += OnHealthStateChanged;

        _onRestoreRequested = () => RequestRestoreWindow?.Invoke();
        _onExitRequested = () => RequestExitApplication?.Invoke();
        _trayIconService.RestoreRequested += _onRestoreRequested;
        _trayIconService.ExitRequested += _onExitRequested;

        // Discover and load local extension plugins from /plugins
        try
        {
            _pluginManager.DiscoverAndLoadPlugins();
        }
        catch
        {
        }

        // Initial tracked background load of startup matrix
        StartupLoadTask = Task.Run(async () =>
        {
            try
            {
                await Startup.LoadEntriesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Startup matrix initial load error: {ex}");
            }
        });
    }

    public async Task StartMonitoringAsync(CancellationToken cancellationToken = default)
    {
        await _coordinator.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopMonitoringAsync(CancellationToken cancellationToken = default)
    {
        await _coordinator.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OnMonitoringUpdateReceived(ProcessMonitoringUpdate update)
    {
        // 1. Update Dashboard (with pre-computed background GPU/storage/network snapshots)
        Dashboard.ApplyMetrics(
            update.Processes,
            update.SystemMetrics,
            update.GpuMetrics,
            update.StorageMetrics,
            update.NetworkMetrics);

        // 2. Update Process List
        ProcessList.ApplySnapshot(update.Processes);

        // 3. Update System Tray Icon live mini-graph & tooltip
        _trayIconService.UpdateMetrics(update.Processes, update.SystemMetrics);

        // 5. Dispatch telemetry tick to loaded plugins on background thread safely with ownership tracking
        var pluginContext = new NeuralTask.Contracts.PluginTelemetryContext(
            update.SystemMetrics.CpuPercent,
            update.SystemMetrics.TotalMemoryBytes,
            update.SystemMetrics.UsedMemoryBytes,
            update.SystemMetrics.AvailableMemoryBytes,
            update.Processes.Count,
            DateTime.UtcNow,
            update.GpuMetrics?.IsSupported == true ? update.GpuMetrics.UtilizationPercent : null,
            update.GpuMetrics?.IsSupported == true ? update.GpuMetrics.DedicatedMemoryUsedBytes : null,
            update.GpuMetrics?.IsSupported == true ? update.GpuMetrics.DedicatedMemoryTotalBytes : null);

        if (!_isDisposed && _pluginTickLock.Wait(0))
        {
            _lastPluginTickTask = Task.Run(() =>
            {
                try
                {
                    if (!_isDisposed)
                    {
                        _pluginManager.DispatchTelemetryTick(pluginContext);
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"Plugin telemetry tick dispatch failed: {ex.Message}");
                }
                finally
                {
                    try
                    {
                        _pluginTickLock.Release();
                    }
                    catch (ObjectDisposedException) { }
                }
            });
        }

        // 6. Update Header Status & Health State
        if (update.Health != null)
        {
            ApplyHealthReport(update.Health);
        }
        else
        {
            HealthState = MonitoringHealthState.Healthy;
            IsTelemetryStale = false;
        }

        if (HealthState == MonitoringHealthState.Healthy && !IsTelemetryStale)
        {
            StatusBadgeText = $"Online • {update.Processes.Count} processes";
        }
    }

    private void OnHealthStateChanged(MonitoringHealthReport report)
    {
        ApplyHealthReport(report);
    }

    public void ApplyHealthReport(MonitoringHealthReport report)
    {
        HealthState = report.State;
        IsTelemetryStale = report.IsStale;

        switch (report.State)
        {
            case MonitoringHealthState.Healthy:
                if (report.IsStale)
                {
                    StatusBadgeText = "Degraded • Telemetry stale";
                }
                break;
            case MonitoringHealthState.Degraded:
                StatusBadgeText = report.IsStale
                    ? "Degraded • Telemetry stale"
                    : $"Degraded • {report.LastErrorCategory ?? "Retrying sampling..."}";
                break;
            case MonitoringHealthState.Offline:
                StatusBadgeText = $"Offline • {report.LastErrorCategory ?? "Telemetry unavailable"}";
                break;
            case MonitoringHealthState.Starting:
                StatusBadgeText = "Initializing monitoring...";
                break;
            case MonitoringHealthState.Stopped:
                StatusBadgeText = "Monitoring stopped";
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        DisposeAsyncCount++;
        if (_isDisposed) return;
        _isDisposed = true;

        _coordinator.UpdateReceived -= OnMonitoringUpdateReceived;
        _coordinator.HealthStateChanged -= OnHealthStateChanged;
        _trayIconService.RestoreRequested -= _onRestoreRequested;
        _trayIconService.ExitRequested -= _onExitRequested;

        if (StartupLoadTask != null && !StartupLoadTask.IsCompleted)
        {
            try
            {
                await StartupLoadTask.ConfigureAwait(false);
            }
            catch { }
        }

        var lastTick = _lastPluginTickTask;
        if (lastTick != null && !lastTick.IsCompleted)
        {
            try
            {
                await lastTick.ConfigureAwait(false);
            }
            catch { }
        }
        _pluginTickLock.Dispose();

        await _coordinator.DisposeAsync().ConfigureAwait(false);
        Dashboard.Dispose();
        await ProcessList.DisposeAsync().ConfigureAwait(false);
        Startup.Dispose();
        Settings.Dispose();
        _trayIconService.Dispose();
        _pluginManager.Dispose();
        RequestRestoreWindow = null;
        RequestExitApplication = null;
    }

    public void Dispose()
    {
        DisposeCount++;
        if (_isDisposed) return;
        _isDisposed = true;

        _coordinator.UpdateReceived -= OnMonitoringUpdateReceived;
        _coordinator.HealthStateChanged -= OnHealthStateChanged;
        _trayIconService.RestoreRequested -= _onRestoreRequested;
        _trayIconService.ExitRequested -= _onExitRequested;

        if (StartupLoadTask != null && !StartupLoadTask.IsCompleted)
        {
            try { StartupLoadTask.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        }

        var lastTick = _lastPluginTickTask;
        if (lastTick != null && !lastTick.IsCompleted)
        {
            try { lastTick.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        }
        _pluginTickLock.Dispose();

        _coordinator.Dispose();
        Dashboard.Dispose();
        ProcessList.Dispose();
        Startup.Dispose();
        Settings.Dispose();
        _trayIconService.Dispose();
        _pluginManager.Dispose();
        RequestRestoreWindow = null;
        RequestExitApplication = null;
    }
}
