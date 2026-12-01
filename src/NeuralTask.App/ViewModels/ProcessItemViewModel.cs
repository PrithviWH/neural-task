using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NeuralTask.App.Services;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;

namespace NeuralTask.App.ViewModels;

public class ProcessItemViewModel : ViewModelBase
{
    private double _cpuPercent;
    private long _ramBytes;
    private double _diskBytesPerSec;
    private bool _isAccessDenied;
    private string _cpuDisplay = "0.00%";
    private string _ramDisplay = "0.0 MB";
    private string _ioDisplay = "—";
    private ProcessHeuristicResult? _heuristicResult;
    private ImageSource? _icon;
    private bool _iconAttempted;
    private int _depth;
    private bool _hasChildren;
    private int _childrenCount;
    private bool _isExpanded = true;
    private bool _isVisibleInTree = true;
    private string? _parentName;

    public int Pid { get; }
    public string Name { get; }
    public int ParentPid { get; }
    public string ParentPidDisplay => ParentPid > 0 ? ParentPid.ToString() : "—";
    public DateTimeOffset? StartTime { get; }
    public string? ExecutablePath { get; private set; }

    public List<ProcessItemViewModel> Children { get; } = new();

    public ICommand ToggleExpandCommand { get; }
    public Action? OnExpandStateChanged { get; set; }

    public ProcessHeuristicResult? HeuristicResult
    {
        get => _heuristicResult;
        private set
        {
            if (SetProperty(ref _heuristicResult, value))
            {
                OnPropertyChanged(nameof(HasFlags));
                OnPropertyChanged(nameof(FlagCount));
                OnPropertyChanged(nameof(FlagBadgeText));
                OnPropertyChanged(nameof(FlagTooltip));
                OnPropertyChanged(nameof(FlagBadgeBrush));
            }
        }
    }

    public bool HasFlags => _heuristicResult?.HasFlags ?? false;
    public int FlagCount => _heuristicResult?.FlagCount ?? 0;
    public string FlagBadgeText => _heuristicResult != null && _heuristicResult.HasFlags
        ? $"⚠ {_heuristicResult.FlagCount} {(_heuristicResult.FlagCount == 1 ? "FLAG" : "FLAGS")}"
        : string.Empty;

    public string FlagTooltip => _heuristicResult?.TooltipText ?? "No heuristic anomalies detected.";

    private static readonly SolidColorBrush MutedTertiaryBrush = CreateFrozenBrush(Color.FromRgb(0x71, 0x75, 0x8A));
    private static readonly SolidColorBrush MutedAmberBrush = CreateFrozenBrush(Color.FromRgb(0xF0, 0xA9, 0x4E));
    private static readonly SolidColorBrush TealBrush = CreateFrozenBrush(Color.FromRgb(0x2D, 0xD4, 0xC6));
    private static readonly SolidColorBrush IndigoBrush = CreateFrozenBrush(Color.FromRgb(0x83, 0x89, 0xFF));

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush ResolveThemeBrush(string key, Brush fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is Brush brush)
        {
            return brush;
        }
        return fallback;
    }

    public Brush FlagBadgeBrush
    {
        get
        {
            if (_heuristicResult == null || !_heuristicResult.HasFlags)
            {
                return ResolveThemeBrush("BrushTextTertiary", MutedTertiaryBrush);
            }

            return _heuristicResult.MaxSeverity switch
            {
                HeuristicSeverity.Warning => ResolveThemeBrush("BrushAccentWarning", MutedAmberBrush),
                HeuristicSeverity.Notice => ResolveThemeBrush("BrushAccentSecondary", TealBrush),
                _ => ResolveThemeBrush("BrushAccentPrimary", IndigoBrush)
            };
        }
    }

    public double CpuPercent
    {
        get => _cpuPercent;
        private set
        {
            if (SetProperty(ref _cpuPercent, value))
            {
                CpuDisplay = _isAccessDenied ? "—" : $"{_cpuPercent:F2}%";
                OnPropertyChanged(nameof(CpuBarPercent));
                OnPropertyChanged(nameof(IsHighCpu));
            }
        }
    }

    public string CpuDisplay
    {
        get => _cpuDisplay;
        private set => SetProperty(ref _cpuDisplay, value);
    }

    public long RamBytes
    {
        get => _ramBytes;
        private set
        {
            if (SetProperty(ref _ramBytes, value))
            {
                RamDisplay = FormatBytes(_ramBytes);
                OnPropertyChanged(nameof(RamBarPercent));
                OnPropertyChanged(nameof(IsHighRam));
            }
        }
    }

    public string RamDisplay
    {
        get => _ramDisplay;
        private set => SetProperty(ref _ramDisplay, value);
    }

    public double DiskBytesPerSec
    {
        get => _diskBytesPerSec;
        private set
        {
            if (SetProperty(ref _diskBytesPerSec, value))
            {
                IoDisplay = _isAccessDenied || _diskBytesPerSec <= 0 ? "—" : FormatRate(_diskBytesPerSec);
            }
        }
    }

    public string IoDisplay
    {
        get => _ioDisplay;
        private set => SetProperty(ref _ioDisplay, value);
    }

    public string NetworkDisplay => "—";

    public bool IsAccessDenied
    {
        get => _isAccessDenied;
        private set
        {
            if (SetProperty(ref _isAccessDenied, value))
            {
                if (_isAccessDenied)
                {
                    CpuDisplay = "—";
                    IoDisplay = "—";
                }
                OnPropertyChanged(nameof(IsSystemProcess));
                OnPropertyChanged(nameof(IsCriticalSystemProcess));
                OnPropertyChanged(nameof(CanTerminate));
            }
        }
    }

    public ImageSource? Icon
    {
        get
        {
            if (_icon == null && !_iconAttempted)
            {
                _iconAttempted = true;
                _icon = ProcessIconCache.GetIcon(ExecutablePath, loaded =>
                {
                    _icon = loaded;
                    OnPropertyChanged(nameof(Icon));
                    OnPropertyChanged(nameof(HasIcon));
                });
            }
            return _icon;
        }
        private set
        {
            if (SetProperty(ref _icon, value))
            {
                OnPropertyChanged(nameof(HasIcon));
            }
        }
    }

    public bool HasIcon => Icon != null;

    /// <summary>
    /// Immutable ProcessIdentity representing this item at current telemetry state.
    /// </summary>
    public ProcessIdentity Identity => new(Pid, Name, StartTime, ExecutablePath);

    public bool IsCriticalSystemProcess =>
        ProcessSafetyPolicy.Instance.IsCriticalProcess(Pid, Name, ExecutablePath, out _);

    public bool IsSystemProcess =>
        ProcessSafetyPolicy.Instance.IsSystemProcess(Pid, Name, ExecutablePath, _isAccessDenied);

    public bool CanTerminate => !ProcessSafetyPolicy.Instance.IsCriticalProcess(Pid, Name, ExecutablePath, out _);

    public bool IsSystemOnlyProcess => IsSystemProcess && !IsCriticalSystemProcess;

    public string SystemBadgeText => IsCriticalSystemProcess ? "Protected" : (IsSystemProcess ? "System" : "");

    // --- Resource Bars & Visual Highlights ---
    public double CpuBarPercent => Math.Min(100.0, Math.Max(0.0, _cpuPercent));

    public double RamBarPercent
    {
        get
        {
            // Normalize up to 4 GB for visual bar scale
            double mb = _ramBytes / (1024.0 * 1024.0);
            return Math.Min(100.0, Math.Max(0.0, (mb / 4096.0) * 100.0));
        }
    }

    public bool HasCpuLoad => _cpuPercent >= 0.1;
    public bool HasRamLoad => _ramBytes >= 10L * 1024L * 1024L; // >= 10 MB
    public bool IsHighCpu => _cpuPercent >= 15.0;
    public bool IsHighRam => _ramBytes >= 1024L * 1024L * 1024L; // >= 1 GB

    // --- Hierarchy / Parent-Child Tree View ---
    public int Depth
    {
        get => _depth;
        set
        {
            if (SetProperty(ref _depth, value))
            {
                OnPropertyChanged(nameof(IndentWidth));
                OnPropertyChanged(nameof(IndentMargin));
            }
        }
    }

    public double IndentWidth => _depth * 16.0;
    public Thickness IndentMargin => new Thickness(_depth * 16.0, 0, 0, 0);

    public bool HasChildren
    {
        get => _hasChildren;
        set => SetProperty(ref _hasChildren, value);
    }

    public int ChildrenCount
    {
        get => _childrenCount;
        set => SetProperty(ref _childrenCount, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                OnExpandStateChanged?.Invoke();
            }
        }
    }

    public bool IsVisibleInTree
    {
        get => _isVisibleInTree;
        set => SetProperty(ref _isVisibleInTree, value);
    }

    public string? ParentName
    {
        get => _parentName;
        set => SetProperty(ref _parentName, value);
    }

    public string FormattedStartTime => StartTime.HasValue
        ? StartTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "—";

    public string ShortStartTime => StartTime.HasValue
        ? StartTime.Value.ToLocalTime().ToString("HH:mm:ss")
        : "—";

    public string UptimeDisplay
    {
        get
        {
            if (!StartTime.HasValue) return "—";
            var elapsed = DateTimeOffset.UtcNow - StartTime.Value;
            if (elapsed.TotalDays >= 1)
            {
                return $"{(int)elapsed.TotalDays}d {elapsed.Hours}h {elapsed.Minutes}m";
            }
            if (elapsed.TotalHours >= 1)
            {
                return $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s";
            }
            return $"{elapsed.Minutes}m {elapsed.Seconds}s";
        }
    }

    public ProcessItemViewModel(ProcessSnapshot snapshot)
    {
        Pid = snapshot.Pid;
        Name = string.IsNullOrEmpty(snapshot.Name) ? $"PID {snapshot.Pid}" : snapshot.Name;
        ParentPid = snapshot.ParentPid;
        StartTime = snapshot.StartTime;
        ExecutablePath = snapshot.ExecutablePath;
        _isAccessDenied = snapshot.IsAccessDenied;

        _cpuPercent = snapshot.CpuPercent;
        _ramBytes = snapshot.RamBytes;
        _diskBytesPerSec = snapshot.DiskBytesPerSec;

        _cpuDisplay = _isAccessDenied ? "—" : $"{_cpuPercent:F2}%";
        _ramDisplay = FormatBytes(_ramBytes);
        _ioDisplay = _isAccessDenied || _diskBytesPerSec <= 0 ? "—" : FormatRate(_diskBytesPerSec);

        ToggleExpandCommand = new RelayCommand(() =>
        {
            IsExpanded = !IsExpanded;
        });
    }

    public bool MatchesSnapshot(ProcessSnapshot snapshot)
    {
        if (snapshot == null) return false;
        return Identity.Matches(snapshot);
    }

    public void UpdateFrom(ProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Pid != Pid)
        {
            throw new InvalidOperationException(
                $"Cannot update ProcessItemViewModel (PID: {Pid}) with snapshot for a different PID: {snapshot.Pid}.");
        }

        if (StartTime.HasValue && snapshot.StartTime.HasValue &&
            Math.Abs((StartTime.Value - snapshot.StartTime.Value).TotalSeconds) > 2.0)
        {
            throw new InvalidOperationException(
                $"Cannot update ProcessItemViewModel (PID: {Pid}, Started: {StartTime.Value:HH:mm:ss}) with recycled process snapshot (Started: {snapshot.StartTime.Value:HH:mm:ss}). A new ProcessItemViewModel must be instantiated for recycled PID identities.");
        }

        if (!string.IsNullOrWhiteSpace(Name) && !string.IsNullOrWhiteSpace(snapshot.Name) &&
            !ProcessIdentity.MatchesProcessName(Name, snapshot.Name))
        {
            throw new InvalidOperationException(
                $"Cannot update ProcessItemViewModel (PID: {Pid}, Name: '{Name}') with snapshot having different name '{snapshot.Name}'.");
        }

        if (!string.IsNullOrWhiteSpace(ExecutablePath) && !string.IsNullOrWhiteSpace(snapshot.ExecutablePath) &&
            !ProcessIdentity.PathsMatch(ExecutablePath, snapshot.ExecutablePath))
        {
            throw new InvalidOperationException(
                $"Cannot update ProcessItemViewModel (PID: {Pid}, Path: '{ExecutablePath}') with snapshot having different executable path '{snapshot.ExecutablePath}'.");
        }

        IsAccessDenied = snapshot.IsAccessDenied;
        CpuPercent = snapshot.CpuPercent;
        RamBytes = snapshot.RamBytes;
        DiskBytesPerSec = snapshot.DiskBytesPerSec;

        if (ExecutablePath == null && snapshot.ExecutablePath != null)
        {
            ExecutablePath = snapshot.ExecutablePath;
            _iconAttempted = false; // Retry icon retrieval with new path
            OnPropertyChanged(nameof(ExecutablePath));
            OnPropertyChanged(nameof(Icon));
        }
    }

    public void UpdateHeuristics(ProcessHeuristicResult result)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } d && !d.CheckAccess())
        {
            if (!d.HasShutdownStarted && !d.HasShutdownFinished)
            {
                try
                {
                    d.BeginInvoke(() => UpdateHeuristics(result));
                }
                catch
                {
                }
            }
            return;
        }

        HeuristicResult = result;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "—";
        double mb = bytes / (1024.0 * 1024.0);
        if (mb >= 1024.0)
        {
            return $"{mb / 1024.0:F2} GB";
        }
        return $"{mb:F1} MB";
    }

    private static string FormatRate(double bytesPerSec)
    {
        if (bytesPerSec <= 0) return "—";
        double kb = bytesPerSec / 1024.0;
        if (kb >= 1024.0)
        {
            return $"{kb / 1024.0:F2} MB/s";
        }
        return $"{kb:F1} KB/s";
    }
}
