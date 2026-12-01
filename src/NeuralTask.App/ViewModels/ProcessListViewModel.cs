using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;

namespace NeuralTask.App.ViewModels;

public class ProcessListViewModel : ViewModelBase, IDisposable, IAsyncDisposable
{
    private readonly IProcessActionService _actionService;
    private readonly IHeuristicFlagEngine _heuristicEngine;
    private readonly IProcessInfoService _processInfoService;
    private readonly IProcessInspectorViewModelFactory _inspectorFactory;
    private readonly Dictionary<int, ProcessItemViewModel> _allProcessesMap = new();
    private readonly List<ProcessItemViewModel> _allProcessesList = new();
    private readonly ConcurrentDictionary<HeuristicCacheKey, ProcessHeuristicResult> _heuristicCache = new();
    private readonly ConcurrentDictionary<HeuristicCacheKey, byte> _inFlightEvaluations = new();
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _pidCancellationSources = new();
    private readonly ConcurrentDictionary<Task, byte> _activeBackgroundTasks = new();
    private readonly System.Windows.Threading.Dispatcher? _dispatcher;
    private readonly SemaphoreSlim _terminationLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _terminationStateLock = new();
    private Task? _activeTerminationTask;
    private bool _terminationLockDisposed;
    private bool _isDisposed;
    private IReadOnlyList<ProcessSnapshot> _lastSnapshots = Array.Empty<ProcessSnapshot>();

    private string _searchText = string.Empty;
    private string _sortColumn = "CpuPercent";
    private bool _sortAscending = false;
    private ProcessItemViewModel? _selectedProcess;
    private int _totalCount;
    private int _filteredCount;

    private bool _isStatusBannerVisible;
    private string _statusBannerMessage = string.Empty;
    private bool _statusBannerIsError;

    private bool _isInspectorVisible = true;
    private ProcessInspectorViewModel? _inspectorDetails;
    private bool _isTreeViewMode;
    private string _selectedFilterCategory = "All";

    private bool _isPidColumnVisible = true;
    private bool _isCpuColumnVisible = true;
    private bool _isRamColumnVisible = true;
    private bool _isIoColumnVisible = true;
    private bool _isNetworkColumnVisible = true;
    private bool _isParentPidColumnVisible = true;
    private bool _isStartTimeColumnVisible = true;
    private bool _isColumnsPopupOpen = false;

    // --- Stable Sorting & Debouncing State ---
    private readonly Dictionary<int, int> _previousRowOrder = new();
    private DateTime _lastSortTime = DateTime.MinValue;
    private readonly TimeSpan _sortDebounceInterval = TimeSpan.FromSeconds(2.5);
    private bool _needsImmediateSort = true;
    private const double CpuNoiseThreshold = 0.25; // 0.25% CPU noise deadband
    private const long RamNoiseThreshold = 10 * 1024 * 1024; // 10 MB RAM noise deadband

    public ObservableCollection<ProcessItemViewModel> FilteredProcesses { get; } = new();

    public Func<ProcessSnapshot, IReadOnlyList<ProcessSnapshot>, Task<(bool confirmed, bool entireTree)>>? ConfirmKillTreeCallback { get; set; }
    public Func<ProcessSnapshot, Task<bool>>? ConfirmKillProcessCallback { get; set; }

    public event Action? RequestScannerSweep;

    public ICommand ReScanCommand { get; }
    public ICommand CopyProcessInfoCommand { get; }
    public ICommand ToggleInspectorCommand { get; }
    public ICommand CloseInspectorCommand { get; }
    public ICommand ToggleTreeViewCommand { get; }
    public ICommand SetFilterCategoryCommand { get; }
    public ICommand ToggleColumnsPopupCommand { get; }
    public ICommand EndTaskCommand { get; }
    public ICommand EndTreeCommand { get; }
    public ICommand OpenContainingFolderCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _needsImmediateSort = true;
                ApplyFilterAndSort();
            }
        }
    }

    public string SortColumn
    {
        get => _sortColumn;
        set
        {
            if (SetProperty(ref _sortColumn, value))
            {
                NotifySortGlyphs();
            }
        }
    }

    public bool SortAscending
    {
        get => _sortAscending;
        set
        {
            if (SetProperty(ref _sortAscending, value))
            {
                NotifySortGlyphs();
            }
        }
    }

    public ProcessItemViewModel? SelectedProcess
    {
        get => _selectedProcess;
        set
        {
            if (SetProperty(ref _selectedProcess, value))
            {
                OnPropertyChanged(nameof(HasSelectedProcess));
                OnPropertyChanged(nameof(CanTerminateSelected));
                OnPropertyChanged(nameof(CanTerminateTreeSelected));

                if (_selectedProcess != null)
                {
                    InspectorDetails = _inspectorFactory.Create(_selectedProcess);
                    InspectorDetails.RequestShowStatus += (msg, isErr) => ShowStatus(msg, isErr);
                    IsInspectorVisible = true;
                }
                else
                {
                    InspectorDetails = null;
                }
            }
        }
    }

    public bool HasSelectedProcess => _selectedProcess != null;
    public bool CanTerminateSelected => _selectedProcess != null && _selectedProcess.CanTerminate;
    public bool CanTerminateTreeSelected => _selectedProcess != null && _selectedProcess.CanTerminate;

    public bool IsInspectorVisible
    {
        get => _isInspectorVisible;
        set => SetProperty(ref _isInspectorVisible, value);
    }

    public ProcessInspectorViewModel? InspectorDetails
    {
        get => _inspectorDetails;
        private set => SetProperty(ref _inspectorDetails, value);
    }

    public bool IsTreeViewMode
    {
        get => _isTreeViewMode;
        set
        {
            if (SetProperty(ref _isTreeViewMode, value))
            {
                OnPropertyChanged(nameof(ViewModeDisplay));
                _needsImmediateSort = true;
                ApplyFilterAndSort();
            }
        }
    }

    public string ViewModeDisplay => _isTreeViewMode ? "Tree" : "Flat";

    public string SelectedFilterCategory
    {
        get => _selectedFilterCategory;
        set
        {
            if (SetProperty(ref _selectedFilterCategory, value))
            {
                OnPropertyChanged(nameof(IsFilterAll));
                OnPropertyChanged(nameof(IsFilterApps));
                OnPropertyChanged(nameof(IsFilterSystem));
                OnPropertyChanged(nameof(IsFilterHighUsage));
                OnPropertyChanged(nameof(IsFilterAnomalies));
                _needsImmediateSort = true;
                ApplyFilterAndSort();
            }
        }
    }

    public bool IsFilterAll => _selectedFilterCategory == "All";
    public bool IsFilterApps => _selectedFilterCategory == "Apps";
    public bool IsFilterSystem => _selectedFilterCategory == "System";
    public bool IsFilterHighUsage => _selectedFilterCategory == "HighUsage";
    public bool IsFilterAnomalies => _selectedFilterCategory == "Anomalies";

    // --- Column Visibility Settings ---
    public bool IsPidColumnVisible
    {
        get => _isPidColumnVisible;
        set => SetProperty(ref _isPidColumnVisible, value);
    }

    public bool IsCpuColumnVisible
    {
        get => _isCpuColumnVisible;
        set => SetProperty(ref _isCpuColumnVisible, value);
    }

    public bool IsRamColumnVisible
    {
        get => _isRamColumnVisible;
        set => SetProperty(ref _isRamColumnVisible, value);
    }

    public bool IsIoColumnVisible
    {
        get => _isIoColumnVisible;
        set => SetProperty(ref _isIoColumnVisible, value);
    }

    public bool IsNetworkColumnVisible
    {
        get => _isNetworkColumnVisible;
        set => SetProperty(ref _isNetworkColumnVisible, value);
    }

    public bool IsParentPidColumnVisible
    {
        get => _isParentPidColumnVisible;
        set => SetProperty(ref _isParentPidColumnVisible, value);
    }

    public bool IsStartTimeColumnVisible
    {
        get => _isStartTimeColumnVisible;
        set => SetProperty(ref _isStartTimeColumnVisible, value);
    }

    public bool IsColumnsPopupOpen
    {
        get => _isColumnsPopupOpen;
        set => SetProperty(ref _isColumnsPopupOpen, value);
    }

    // --- Sort Glyphs ---
    public string NameSortGlyph => GetSortGlyph("Name");
    public string PidSortGlyph => GetSortGlyph("Pid");
    public string CpuSortGlyph => GetSortGlyph("CpuPercent");
    public string RamSortGlyph => GetSortGlyph("RamBytes");
    public string IoSortGlyph => GetSortGlyph("DiskBytesPerSec");
    public string ParentPidSortGlyph => GetSortGlyph("ParentPid");
    public string StartTimeSortGlyph => GetSortGlyph("StartTime");

    private string GetSortGlyph(string column)
    {
        if (!_sortColumn.Equals(column, StringComparison.OrdinalIgnoreCase)) return "";
        return _sortAscending ? " ▲" : " ▼";
    }

    private void NotifySortGlyphs()
    {
        OnPropertyChanged(nameof(NameSortGlyph));
        OnPropertyChanged(nameof(PidSortGlyph));
        OnPropertyChanged(nameof(CpuSortGlyph));
        OnPropertyChanged(nameof(RamSortGlyph));
        OnPropertyChanged(nameof(IoSortGlyph));
        OnPropertyChanged(nameof(ParentPidSortGlyph));
        OnPropertyChanged(nameof(StartTimeSortGlyph));
    }

    public int TotalCount
    {
        get => _totalCount;
        private set
        {
            if (SetProperty(ref _totalCount, value))
            {
                OnPropertyChanged(nameof(ProcessCountDisplay));
            }
        }
    }

    public int FilteredCount
    {
        get => _filteredCount;
        private set
        {
            if (SetProperty(ref _filteredCount, value))
            {
                OnPropertyChanged(nameof(ProcessCountDisplay));
            }
        }
    }

    public string ProcessCountDisplay =>
        string.IsNullOrWhiteSpace(_searchText) && _selectedFilterCategory == "All"
            ? $"{_totalCount} active processes"
            : $"{_filteredCount} of {_totalCount} processes";

    public bool IsStatusBannerVisible
    {
        get => _isStatusBannerVisible;
        set => SetProperty(ref _isStatusBannerVisible, value);
    }

    public string StatusBannerMessage
    {
        get => _statusBannerMessage;
        set => SetProperty(ref _statusBannerMessage, value);
    }

    public bool StatusBannerIsError
    {
        get => _statusBannerIsError;
        set => SetProperty(ref _statusBannerIsError, value);
    }

    public int FlaggedCount => _allProcessesList.Count(p => p.HasFlags);

    public string FlaggedCountDisplay => $"Triage: {FlaggedCount} anomalies";

    public ProcessListViewModel(
        IProcessActionService? actionService = null,
        IHeuristicFlagEngine? heuristicEngine = null,
        IProcessInfoService? processInfoService = null,
        IProcessInspectorViewModelFactory? inspectorFactory = null,
        System.Windows.Threading.Dispatcher? dispatcher = null)
    {
        _actionService = actionService ?? new ProcessActionService();
        _heuristicEngine = heuristicEngine ?? new HeuristicFlagEngine();
        _processInfoService = processInfoService ?? ProcessInfoService.Instance;
        _inspectorFactory = inspectorFactory ?? new ProcessInspectorViewModelFactory(_processInfoService);
        _dispatcher = dispatcher ?? System.Windows.Application.Current?.Dispatcher;

        ReScanCommand = new RelayCommand(TriggerReScan);
        CopyProcessInfoCommand = new RelayCommand(async () => await CopyProcessInfoAsync());
        ToggleInspectorCommand = new RelayCommand(() =>
        {
            IsInspectorVisible = !IsInspectorVisible;
            if (IsInspectorVisible && SelectedProcess == null && FilteredProcesses.Count > 0)
            {
                SelectedProcess = FilteredProcesses[0];
            }
        });
        CloseInspectorCommand = new RelayCommand(() => IsInspectorVisible = false);
        ToggleTreeViewCommand = new RelayCommand(() => IsTreeViewMode = !IsTreeViewMode);
        SetFilterCategoryCommand = new RelayCommand(param =>
        {
            if (param is string cat)
            {
                SelectedFilterCategory = cat;
            }
        });
        ToggleColumnsPopupCommand = new RelayCommand(() => IsColumnsPopupOpen = !IsColumnsPopupOpen);
        EndTaskCommand = new RelayCommand(async _ =>
        {
            try
            {
                await TerminateSelectedAsync();
            }
            catch (Exception ex)
            {
                ShowStatus($"Termination failed: {ex.Message}", isError: true);
            }
        }, _ => CanTerminateSelected);

        EndTreeCommand = new RelayCommand(async _ =>
        {
            try
            {
                await TerminateTreeSelectedAsync();
            }
            catch (Exception ex)
            {
                ShowStatus($"Tree termination failed: {ex.Message}", isError: true);
            }
        }, _ => CanTerminateTreeSelected);
        OpenContainingFolderCommand = new RelayCommand(OpenContainingFolder);
    }

    public void OpenContainingFolder()
    {
        var item = SelectedProcess;
        if (item == null || string.IsNullOrWhiteSpace(item.ExecutablePath) || !File.Exists(item.ExecutablePath))
        {
            ShowStatus("Cannot open location: Executable path is unavailable or protected.", true);
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{item.ExecutablePath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowStatus($"Failed to open folder: {ex.Message}", true);
        }
    }

    public async Task CopyProcessInfoAsync(ProcessItemViewModel? target = null)
    {
        var item = target ?? SelectedProcess;
        if (item == null)
        {
            ShowStatus("No process selected • Select a row to copy telemetry", true);
            return;
        }

        var snapshot = _lastSnapshots.FirstOrDefault(s => item.MatchesSnapshot(s))
                       ?? new ProcessSnapshot(item.Pid, item.Name, item.ParentPid, item.CpuPercent, item.RamBytes, 0, 0, item.StartTime, item.ExecutablePath, false);

        ShowStatus($"Computing SHA-256 and telemetry report for {item.Name} (PID {item.Pid})...", false);

        try
        {
            var report = await _processInfoService.GenerateReportAsync(snapshot);

            System.Windows.Clipboard.SetText(report.FormattedText);

            string shortHash = report.Sha256Hash.Length >= 8 ? report.Sha256Hash[..8] : report.Sha256Hash;
            ShowStatus($"Copied telemetry report to clipboard • {item.Name} (PID {item.Pid}) • SHA-256: {shortHash}...", false);
        }
        catch (Exception ex)
        {
            ShowStatus($"Failed to copy telemetry: {ex.Message}", true);
        }
    }

    public void TriggerReScan()
    {
        if (_lastSnapshots == null || _lastSnapshots.Count == 0) return;
        if (_isDisposed || _disposeCts.IsCancellationRequested) return;

        ShowStatus("Running heuristic audit across active processes...", false);
        StartBatchHeuristicEvaluation(_lastSnapshots, isFullAudit: true);
    }

    private void StartBatchHeuristicEvaluation(IReadOnlyList<ProcessSnapshot> snapshotsToEvaluate, bool isFullAudit = false)
    {
        if (snapshotsToEvaluate == null || snapshotsToEvaluate.Count == 0) return;
        if (_isDisposed || _disposeCts.IsCancellationRequested) return;

        var batch = new List<ProcessSnapshot>(snapshotsToEvaluate.Count);
        foreach (var snap in snapshotsToEvaluate)
        {
            var key = new HeuristicCacheKey(snap);

            if (!isFullAudit && _heuristicCache.ContainsKey(key))
            {
                continue;
            }

            if (_inFlightEvaluations.TryAdd(key, 0))
            {
                batch.Add(snap);

                // Cancel any previous in-flight evaluation for this PID
                var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                if (_pidCancellationSources.TryGetValue(snap.Pid, out var oldCts))
                {
                    try { oldCts.Cancel(); oldCts.Dispose(); } catch { }
                }
                _pidCancellationSources[snap.Pid] = linkedCts;
            }
        }

        if (batch.Count == 0) return;

        var task = Task.Run(() =>
        {
            try
            {
                if (_isDisposed || _disposeCts.IsCancellationRequested) return;

                // Evaluate batch in parallel (PRD §8.4 & GEMINI.md batched parallel pass)
                var results = _heuristicEngine.Evaluate(batch);

                if (_isDisposed || _disposeCts.IsCancellationRequested) return;

                // Populate cache thread-safely
                foreach (var snap in batch)
                {
                    if (results.TryGetValue(snap.Pid, out var evalResult))
                    {
                        var key = new HeuristicCacheKey(snap);
                        _heuristicCache[key] = evalResult;
                    }
                }

                // Dispatch UI updates strictly onto Dispatcher
                DispatchToUi(() =>
                {
                    if (_isDisposed) return;

                    foreach (var snap in batch)
                    {
                        // Check if evaluation was cancelled for this PID
                        if (_pidCancellationSources.TryGetValue(snap.Pid, out var pidCts) && pidCts.IsCancellationRequested)
                        {
                            continue;
                        }

                        // Ensure results are applied ONLY if the process identity still matches
                        if (_allProcessesMap.TryGetValue(snap.Pid, out var item) &&
                            item.MatchesSnapshot(snap) &&
                            results.TryGetValue(snap.Pid, out var evalResult))
                        {
                            item.UpdateHeuristics(evalResult);
                        }
                    }

                    OnPropertyChanged(nameof(FlaggedCount));
                    OnPropertyChanged(nameof(FlaggedCountDisplay));

                    if (isFullAudit)
                    {
                        int totalFlagged = _allProcessesList.Count(p => p.HasFlags);
                        ShowStatus($"Heuristic audit complete • {totalFlagged} anomalies identified (not an antivirus)", false);
                        RequestScannerSweep?.Invoke();
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Expected when cancelled on shutdown, dispose, or supersession
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Background heuristic evaluation error: {ex.Message}");
            }
            finally
            {
                foreach (var snap in batch)
                {
                    _inFlightEvaluations.TryRemove(new HeuristicCacheKey(snap), out _);
                }
            }
        });

        _activeBackgroundTasks.TryAdd(task, 0);
        task.ContinueWith(t =>
        {
            _activeBackgroundTasks.TryRemove(t, out _);
            if (t.IsFaulted && t.Exception != null)
            {
                var _ = t.Exception.Flatten();
            }
        }, TaskContinuationOptions.ExecuteSynchronously);
    }

    private void DispatchToUi(Action action)
    {
        if (_isDisposed) return;

        var d = _dispatcher ?? System.Windows.Application.Current?.Dispatcher;
        if (d != null && d.Thread.IsAlive)
        {
            if (d.HasShutdownStarted || d.HasShutdownFinished) return;

            if (!d.CheckAccess())
            {
                try
                {
                    d.BeginInvoke(action);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"UI Dispatch failed: {ex.Message}");
                }
                return;
            }
        }

        action();
    }

    public void ShowStatus(string message, bool isError = false)
    {
        DispatchToUi(() =>
        {
            StatusBannerMessage = message;
            StatusBannerIsError = isError;
            IsStatusBannerVisible = true;
        });
    }

    public void DismissStatus()
    {
        IsStatusBannerVisible = false;
        StatusBannerMessage = string.Empty;
    }

    public void SortBy(string column)
    {
        if (_sortColumn.Equals(column, StringComparison.OrdinalIgnoreCase))
        {
            SortAscending = !SortAscending;
        }
        else
        {
            SortColumn = column;
            SortAscending = column switch
            {
                "Name" => true,
                "Pid" => true,
                "ParentPid" => true,
                "StartTime" => true,
                _ => false // CPU, RAM, IO default to descending
            };
        }

        _needsImmediateSort = true;
        ApplyFilterAndSort();
    }

    public void ApplySnapshot(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        _lastSnapshots = snapshots;
        var incomingPids = new HashSet<int>(snapshots.Count);
        ProcessIdentity? previouslySelectedIdentity = _selectedProcess?.Identity;
        bool listStructureChanged = false;
        bool hasSignificantChange = false;
        var uncachedSnapshots = new List<ProcessSnapshot>();

        // 1. Update existing items in place & add new items
        foreach (var snap in snapshots)
        {
            incomingPids.Add(snap.Pid);
            var cacheKey = new HeuristicCacheKey(snap);

            if (_allProcessesMap.TryGetValue(snap.Pid, out var existing))
            {
                if (existing.MatchesSnapshot(snap))
                {
                    if (Math.Abs(existing.CpuPercent - snap.CpuPercent) >= 5.0)
                    {
                        hasSignificantChange = true;
                    }
                    existing.UpdateFrom(snap);

                    if (existing.HeuristicResult == null)
                    {
                        if (_heuristicCache.TryGetValue(cacheKey, out var cached))
                        {
                            existing.UpdateHeuristics(cached);
                        }
                        else
                        {
                            uncachedSnapshots.Add(snap);
                        }
                    }
                }
                else
                {
                    // PID was recycled by Windows!
                    listStructureChanged = true;

                    // Invalidate stale file hash and signature cache
                    if (!string.IsNullOrWhiteSpace(existing.ExecutablePath))
                    {
                        _processInfoService.InvalidateCache(existing.ExecutablePath);
                    }
                    if (!string.IsNullOrWhiteSpace(snap.ExecutablePath))
                    {
                        _processInfoService.InvalidateCache(snap.ExecutablePath);
                    }

                    // Cancel any previous in-flight evaluation for the dead process
                    if (_pidCancellationSources.TryRemove(existing.Pid, out var oldCts))
                    {
                        try { oldCts.Cancel(); oldCts.Dispose(); } catch { }
                    }

                    // Remove stale heuristics from cache
                    _heuristicCache.TryRemove(new HeuristicCacheKey(existing.Identity), out _);

                    // Create fresh ProcessItemViewModel
                    int existingIndex = _allProcessesList.IndexOf(existing);
                    var newItem = new ProcessItemViewModel(snap);
                    newItem.OnExpandStateChanged = () =>
                    {
                        _needsImmediateSort = true;
                        ApplyFilterAndSort();
                    };

                    if (_heuristicCache.TryGetValue(cacheKey, out var cached))
                    {
                        newItem.UpdateHeuristics(cached);
                    }
                    else
                    {
                        uncachedSnapshots.Add(snap);
                    }

                    _allProcessesMap[snap.Pid] = newItem;
                    if (existingIndex >= 0)
                    {
                        _allProcessesList[existingIndex] = newItem;
                    }
                    else
                    {
                        _allProcessesList.Add(newItem);
                    }

                    _previousRowOrder.Remove(existing.Pid);
                }
            }
            else
            {
                listStructureChanged = true;
                var newItem = new ProcessItemViewModel(snap);
                newItem.OnExpandStateChanged = () =>
                {
                    _needsImmediateSort = true;
                    ApplyFilterAndSort();
                };

                if (_heuristicCache.TryGetValue(cacheKey, out var cached))
                {
                    newItem.UpdateHeuristics(cached);
                }
                else
                {
                    uncachedSnapshots.Add(snap);
                }

                _allProcessesMap[snap.Pid] = newItem;
                _allProcessesList.Add(newItem);
            }
        }

        // 2. Remove terminated processes
        for (int i = _allProcessesList.Count - 1; i >= 0; i--)
        {
            var item = _allProcessesList[i];
            if (!incomingPids.Contains(item.Pid))
            {
                listStructureChanged = true;
                _allProcessesMap.Remove(item.Pid);
                _heuristicCache.TryRemove(new HeuristicCacheKey(item.Identity), out _);
                if (_pidCancellationSources.TryRemove(item.Pid, out var oldCts))
                {
                    try { oldCts.Cancel(); oldCts.Dispose(); } catch { }
                }
                _allProcessesList.RemoveAt(i);
                _previousRowOrder.Remove(item.Pid);
            }
        }

        TotalCount = _allProcessesList.Count;

        // 3. Update Parent Names and Child Hierarchies
        UpdateHierarchyRelations(snapshots);

        // 4. Stable Sort & Debounce Check
        bool timeToResort = (DateTime.UtcNow - _lastSortTime) >= _sortDebounceInterval;
        bool shouldResort = _needsImmediateSort || listStructureChanged || FilteredProcesses.Count == 0 || timeToResort || hasSignificantChange;

        if (shouldResort)
        {
            ApplyFilterAndSort();
        }

        // 5. Restore selection and refresh live metrics in Inspector
        if (previouslySelectedIdentity != null)
        {
            if (_allProcessesMap.TryGetValue(previouslySelectedIdentity.Pid, out var candidate) &&
                candidate.Identity.Matches(previouslySelectedIdentity))
            {
                if (!ReferenceEquals(_selectedProcess, candidate))
                {
                    SelectedProcess = candidate;
                }
                else
                {
                    OnPropertyChanged(nameof(CanTerminateSelected));
                    OnPropertyChanged(nameof(CanTerminateTreeSelected));
                    InspectorDetails?.RefreshMetrics();
                }
            }
            else
            {
                SelectedProcess = null;
            }
        }

        // 6. Launch batched background evaluation for uncached processes
        if (uncachedSnapshots.Count > 0 && !_isDisposed && !_disposeCts.IsCancellationRequested)
        {
            StartBatchHeuristicEvaluation(uncachedSnapshots, isFullAudit: false);
        }
    }

    private void UpdateHierarchyRelations(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        // Clear children
        foreach (var item in _allProcessesList)
        {
            item.Children.Clear();
            item.HasChildren = false;
            item.ChildrenCount = 0;
            item.Depth = 0;
            item.ParentName = null;
        }

        var tree = ProcessTreeBuilder.BuildTree(snapshots);

        // Map parent names and populate child lists only for verified parent-child relationships
        foreach (var item in _allProcessesList)
        {
            if (tree.AllNodesByPid.TryGetValue(item.Pid, out var node) &&
                node.Parent != null &&
                !node.IsOrphaned)
            {
                int parentPid = node.Parent.Process.Pid;
                if (_allProcessesMap.TryGetValue(parentPid, out var parentItem) &&
                    parentItem.MatchesSnapshot(node.Parent.Process))
                {
                    item.ParentName = parentItem.Name;
                    parentItem.Children.Add(item);
                    parentItem.HasChildren = true;
                    parentItem.ChildrenCount = parentItem.Children.Count;
                }
            }
        }
    }

    private async Task ExecuteTerminationWithLockAsync(Func<CancellationToken, Task> operation)
    {
        lock (_terminationStateLock)
        {
            if (_isDisposed) return;
        }

        if (!await _terminationLock.WaitAsync(0).ConfigureAwait(true))
        {
            ShowStatus("A process termination operation is already in progress.", isError: false);
            return;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_terminationStateLock)
        {
            if (_isDisposed)
            {
                _terminationLock.Release();
                return;
            }
            _activeTerminationTask = tcs.Task;
        }

        try
        {
            await operation(_disposeCts.Token).ConfigureAwait(true);
        }
        finally
        {
            bool disposeNow = false;
            try
            {
                _terminationLock.Release();
            }
            finally
            {
                lock (_terminationStateLock)
                {
                    tcs.TrySetResult(true);
                    _activeTerminationTask = null;
                    if (_isDisposed && !_terminationLockDisposed)
                    {
                        _terminationLockDisposed = true;
                        disposeNow = true;
                    }
                }

                if (disposeNow)
                {
                    _terminationLock.Dispose();
                    _disposeCts.Dispose();
                }
            }
        }
    }

    public Task TerminateSelectedAsync()
    {
        return ExecuteTerminationWithLockAsync(async ct =>
        {
            if (_selectedProcess == null)
            {
                ShowStatus("Please select a target process from the matrix first.", isError: true);
                return;
            }

            var targetIdentity = _selectedProcess.Identity;
            int targetPid = targetIdentity.Pid;
            string targetName = targetIdentity.ProcessName;

            if (_selectedProcess.IsCriticalSystemProcess)
            {
                ShowStatus($"Access Denied: Protected System process '{targetName}' (PID: {targetPid}) is critical to Windows operation and cannot be terminated.", isError: true);
                return;
            }

            // Check if process has descendants on a background thread to prevent UI hitching
            var snapshots = _lastSnapshots;
            var descendantPids = await Task.Run(() =>
            {
                var tree = _actionService.BuildTree(snapshots);
                return tree.GetDescendantPids(targetPid);
            }, ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested) return;

            if (descendantPids.Count > 0 && ConfirmKillTreeCallback != null)
            {
                var rootSnap = snapshots.FirstOrDefault(s => _selectedProcess.MatchesSnapshot(s))
                               ?? new ProcessSnapshot(targetPid, targetName, 0, 0, 0, 0, 0, targetIdentity.StartTime, targetIdentity.ExecutablePath, false);
                var childSnaps = snapshots.Where(s => descendantPids.Contains(s.Pid)).ToList();

                var (confirmed, entireTree) = await ConfirmKillTreeCallback(rootSnap, childSnaps);
                if (!confirmed || ct.IsCancellationRequested)
                {
                    return;
                }

                if (entireTree)
                {
                    var treeResult = await _actionService.TerminateTreeAsync(targetIdentity, snapshots, cancellationToken: ct).ConfigureAwait(true);
                    if (ct.IsCancellationRequested) return;
                    if (treeResult.OverallSuccess)
                    {
                        ShowStatus($"[KILL-TREE COMPLETED] Successfully terminated {treeResult.ProcessResults.Count} processes in '{targetName}' topology.", isError: false);
                    }
                    else
                    {
                        var failed = treeResult.ProcessResults.Where(r => r.Status != ProcessTerminationStatus.Success && r.Status != ProcessTerminationStatus.AlreadyExited).ToList();
                        var firstFailure = failed.FirstOrDefault();
                        string failureReason = firstFailure != null ? $" ({firstFailure.Status}: {firstFailure.Message})" : string.Empty;
                        ShowStatus($"[TERMINATION ABORTED] Terminated {treeResult.ProcessResults.Count - failed.Count} processes. Operation aborted safely: {failureReason}", isError: true);
                    }
                    return;
                }
            }

            // Single process termination confirmation
            var targetSnap = snapshots.FirstOrDefault(s => _selectedProcess.MatchesSnapshot(s));

            if (ConfirmKillProcessCallback != null)
            {
                var snapForConfirm = targetSnap ?? new ProcessSnapshot(targetPid, targetName, 0, 0, 0, 0, 0, targetIdentity.StartTime, targetIdentity.ExecutablePath, false);
                bool confirmed = await ConfirmKillProcessCallback(snapForConfirm);
                if (!confirmed || ct.IsCancellationRequested) return;
            }

            // Single process termination with verifiable immutable ProcessIdentity
            var result = await _actionService.TerminateProcessAsync(
                targetIdentity,
                cancellationToken: ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested) return;

            if (result.Status == ProcessTerminationStatus.Success)
            {
                ShowStatus($"[SUCCESS] {result.Message}", isError: false);
            }
            else if (result.Status == ProcessTerminationStatus.AlreadyExited)
            {
                ShowStatus($"[INFO] {result.Message}", isError: false);
            }
            else if (result.Status == ProcessTerminationStatus.Cancelled)
            {
                ShowStatus($"[CANCELLED] {result.Message}", isError: false);
            }
            else if (result.Status == ProcessTerminationStatus.IdentityMismatch)
            {
                ShowStatus($"[ABORTED - PID RECYCLED] {result.Message}", isError: true);
            }
            else if (result.Status == ProcessTerminationStatus.ProtectedProcess)
            {
                ShowStatus($"[PROTECTED PROCESS] {result.Message}", isError: true);
            }
            else if (result.Status == ProcessTerminationStatus.AccessDenied)
            {
                ShowStatus($"[ACCESS DENIED] {result.Message}", isError: true);
            }
            else if (result.Status == ProcessTerminationStatus.ValidationFailed)
            {
                ShowStatus($"[VALIDATION REFUSED] {result.Message}", isError: true);
            }
            else
            {
                ShowStatus($"[TERMINATION FAILED] {result.Message}", isError: true);
            }
        });
    }

    public Task TerminateTreeSelectedAsync()
    {
        return ExecuteTerminationWithLockAsync(async ct =>
        {
            if (_selectedProcess == null)
            {
                ShowStatus("Please select a target process from the matrix first.", isError: true);
                return;
            }

            var targetIdentity = _selectedProcess.Identity;
            int targetPid = targetIdentity.Pid;
            string targetName = targetIdentity.ProcessName;

            if (_selectedProcess.IsCriticalSystemProcess)
            {
                ShowStatus($"Access Denied: Protected System process '{targetName}' (PID: {targetPid}) cannot be terminated.", isError: true);
                return;
            }

            var snapshots = _lastSnapshots;
            var descendantPids = await Task.Run(() =>
            {
                var tree = _actionService.BuildTree(snapshots);
                return tree.GetDescendantPids(targetPid);
            }, ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested) return;

            var rootSnap = snapshots.FirstOrDefault(s => _selectedProcess.MatchesSnapshot(s))
                           ?? new ProcessSnapshot(targetPid, targetName, 0, 0, 0, 0, 0, targetIdentity.StartTime, targetIdentity.ExecutablePath, false);

            if (ConfirmKillTreeCallback != null)
            {
                var childSnaps = snapshots.Where(s => descendantPids.Contains(s.Pid)).ToList();

                var (confirmed, entireTree) = await ConfirmKillTreeCallback(rootSnap, childSnaps);
                if (!confirmed || ct.IsCancellationRequested) return;

                var treeResult = await _actionService.TerminateTreeAsync(targetIdentity, snapshots, cancellationToken: ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested) return;
                if (treeResult.OverallSuccess)
                {
                    ShowStatus($"[KILL-TREE COMPLETED] Successfully terminated {treeResult.ProcessResults.Count} processes in '{targetName}' topology.", isError: false);
                }
                else
                {
                    var failed = treeResult.ProcessResults.Where(r => r.Status != ProcessTerminationStatus.Success && r.Status != ProcessTerminationStatus.AlreadyExited).ToList();
                    var firstFailure = failed.FirstOrDefault();
                    string failureReason = firstFailure != null ? $" ({firstFailure.Status}: {firstFailure.Message})" : string.Empty;
                    ShowStatus($"[TERMINATION ABORTED] Terminated {treeResult.ProcessResults.Count - failed.Count} processes. Operation aborted safely: {failureReason}", isError: true);
                }
            }
            else
            {
                var treeResult = await _actionService.TerminateTreeAsync(targetIdentity, snapshots, cancellationToken: ct).ConfigureAwait(true);
                if (ct.IsCancellationRequested) return;
                ShowStatus($"Terminated {treeResult.ProcessResults.Count} processes in tree.", !treeResult.OverallSuccess);
            }
        });
    }

    public int DisposeAsyncCount { get; private set; }
    public int DisposeCount { get; private set; }
    public int TotalDisposalCount => DisposeCount + DisposeAsyncCount;

    public async ValueTask DisposeAsync()
    {
        DisposeAsyncCount++;
        Task? taskToWait = null;
        lock (_terminationStateLock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
            taskToWait = _activeTerminationTask;
        }

        CleanupState();

        var pendingBgTasks = _activeBackgroundTasks.Keys.ToArray();
        if (pendingBgTasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(pendingBgTasks).ConfigureAwait(false);
            }
            catch { }
        }

        if (taskToWait != null)
        {
            try
            {
                await taskToWait.ConfigureAwait(false);
            }
            catch
            {
            }
        }
        else
        {
            lock (_terminationStateLock)
            {
                if (!_terminationLockDisposed)
                {
                    _terminationLockDisposed = true;
                    _terminationLock.Dispose();
                    _disposeCts.Dispose();
                }
            }
        }
    }

    public void Dispose()
    {
        DisposeCount++;
        lock (_terminationStateLock)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }

            CleanupState();

            var pendingBgTasks = _activeBackgroundTasks.Keys.ToArray();
            if (pendingBgTasks.Length > 0)
            {
                try
                {
                    Task.WaitAll(pendingBgTasks, TimeSpan.FromMilliseconds(500));
                }
                catch { }
            }

            if (_activeTerminationTask == null && !_terminationLockDisposed)
            {
                _terminationLockDisposed = true;
                _terminationLock.Dispose();
                _disposeCts.Dispose();
            }
        }
    }

    private void CleanupState()
    {
        ConfirmKillTreeCallback = null;
        ConfirmKillProcessCallback = null;
        RequestScannerSweep = null;

        _allProcessesList.Clear();
        _allProcessesMap.Clear();
        _heuristicCache.Clear();
        _inFlightEvaluations.Clear();

        foreach (var kvp in _pidCancellationSources)
        {
            try { kvp.Value.Cancel(); kvp.Value.Dispose(); } catch { }
        }
        _pidCancellationSources.Clear();

        _previousRowOrder.Clear();

        if (System.Windows.Application.Current?.Dispatcher is { } d)
        {
            if (!d.HasShutdownStarted && !d.HasShutdownFinished)
            {
                if (!d.CheckAccess())
                {
                    try { d.Invoke(FilteredProcesses.Clear); } catch { }
                }
                else
                {
                    FilteredProcesses.Clear();
                }
            }
        }
        else
        {
            FilteredProcesses.Clear();
        }
    }

    private void ApplyFilterAndSort()
    {
        IEnumerable<ProcessItemViewModel> items = _allProcessesList;

        // 1. Category Filter
        items = _selectedFilterCategory switch
        {
            "Apps" => items.Where(p => !p.IsSystemProcess),
            "System" => items.Where(p => p.IsSystemProcess),
            "HighUsage" => items.Where(p => p.CpuPercent >= 5.0 || p.RamBytes >= 500 * 1024 * 1024),
            "Anomalies" => items.Where(p => p.HasFlags),
            _ => items
        };

        // 2. Search Filter
        if (!string.IsNullOrWhiteSpace(_searchText))
        {
            var query = _searchText.Trim();
            items = items.Where(p => MatchesFuzzy(p, query));
        }

        List<ProcessItemViewModel> resultList;

        if (_isTreeViewMode)
        {
            // Build hierarchical view:
            // Find root items in current filtered set
            var filteredSet = new HashSet<int>(items.Select(i => i.Pid));
            var roots = _allProcessesList.Where(p => p.ParentName == null).ToList();

            // Sort roots
            roots = SortItems(roots);

            var flattened = new List<ProcessItemViewModel>();
            foreach (var root in roots)
            {
                // Only include root if it or any of its descendants match the filter
                if (HasMatchingDescendant(root, filteredSet))
                {
                    FlattenHierarchy(root, 0, flattened, filteredSet);
                }
            }

            resultList = flattened;
        }
        else
        {
            // Flat List View
            foreach (var item in items)
            {
                item.Depth = 0;
            }
            resultList = SortItems(items);
        }

        FilteredCount = resultList.Count;

        // Synchronize with ObservableCollection efficiently
        SyncObservableCollection(FilteredProcesses, resultList);

        // Record positions for stable comparison tie-breaking
        _previousRowOrder.Clear();
        for (int i = 0; i < resultList.Count; i++)
        {
            _previousRowOrder[resultList[i].Pid] = i;
        }

        _lastSortTime = DateTime.UtcNow;
        _needsImmediateSort = false;
    }

    private static bool HasMatchingDescendant(ProcessItemViewModel node, HashSet<int> matchedPids)
    {
        if (matchedPids.Contains(node.Pid)) return true;
        foreach (var child in node.Children)
        {
            if (HasMatchingDescendant(child, matchedPids)) return true;
        }
        return false;
    }

    private static void FlattenHierarchy(ProcessItemViewModel node, int depth, List<ProcessItemViewModel> target, HashSet<int> matchedPids)
    {
        node.Depth = depth;
        target.Add(node);

        if (node.IsExpanded)
        {
            foreach (var child in node.Children)
            {
                if (HasMatchingDescendant(child, matchedPids))
                {
                    FlattenHierarchy(child, depth + 1, target, matchedPids);
                }
            }
        }
    }

    private List<ProcessItemViewModel> SortItems(IEnumerable<ProcessItemViewModel> items)
    {
        var list = items.ToList();

        list.Sort((a, b) =>
        {
            int cmp = _sortColumn switch
            {
                "Name" => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                "Pid" => a.Pid.CompareTo(b.Pid),
                "ParentPid" => a.ParentPid.CompareTo(b.ParentPid),
                "StartTime" => Nullable.Compare(a.StartTime, b.StartTime),
                "DiskBytesPerSec" => CompareWithDeadband(a.DiskBytesPerSec, b.DiskBytesPerSec, 10240.0), // 10 KB/s noise threshold
                "RamBytes" => CompareWithDeadband(a.RamBytes, b.RamBytes, RamNoiseThreshold),
                "Network" => 0, // Per-process network telemetry unavailable; preserve stable order
                _ => CompareWithDeadband(a.CpuPercent, b.CpuPercent, CpuNoiseThreshold) // "CpuPercent"
            };

            // If primary values are tied or within noise deadband, preserve previous relative order!
            if (cmp == 0)
            {
                bool hasA = _previousRowOrder.TryGetValue(a.Pid, out int idxA);
                bool hasB = _previousRowOrder.TryGetValue(b.Pid, out int idxB);

                if (hasA && hasB)
                {
                    cmp = idxA.CompareTo(idxB);
                }
                else if (hasA)
                {
                    return -1; // existing row stays higher
                }
                else if (hasB)
                {
                    return 1;
                }
                else
                {
                    // Fallback tie-breaker: deterministic by Name then Pid
                    int nameCmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    cmp = nameCmp != 0 ? nameCmp : a.Pid.CompareTo(b.Pid);
                }
            }
            else
            {
                if (!_sortAscending)
                {
                    cmp = -cmp;
                }
            }

            return cmp;
        });

        return list;
    }

    private static int CompareWithDeadband(double a, double b, double threshold)
    {
        if (Math.Abs(a - b) < threshold)
        {
            return 0; // within noise deadband -> treat as equal
        }
        return a.CompareTo(b);
    }

    private static int CompareWithDeadband(long a, long b, long threshold)
    {
        if (Math.Abs(a - b) < threshold)
        {
            return 0; // within noise deadband -> treat as equal
        }
        return a.CompareTo(b);
    }

    private static bool MatchesFuzzy(ProcessItemViewModel item, string query)
    {
        if (item.Pid.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return FuzzyMatcher.IsMatch(item.Name, query);
    }

    private static void SyncObservableCollection<T>(ObservableCollection<T> target, IList<T> source)
    {
        if (target.Count == 0)
        {
            foreach (var item in source)
            {
                target.Add(item);
            }
            return;
        }

        var sourceSet = new HashSet<T>(source);

        // 1. Remove items no longer in source
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!sourceSet.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        // 2. Align items to match source order
        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (i < target.Count)
            {
                if (!EqualityComparer<T>.Default.Equals(target[i], item))
                {
                    int existingIdx = target.IndexOf(item);
                    if (existingIdx >= 0)
                    {
                        target.Move(existingIdx, i);
                    }
                    else
                    {
                        target.Insert(i, item);
                    }
                }
            }
            else
            {
                target.Add(item);
            }
        }
    }
}
