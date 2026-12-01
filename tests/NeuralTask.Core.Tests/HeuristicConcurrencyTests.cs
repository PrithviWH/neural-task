using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class HeuristicConcurrencyTests
{
    private class ControlledHeuristicFlagEngine : IHeuristicFlagEngine
    {
        public HeuristicSensitivity Sensitivity { get; set; } = HeuristicSensitivity.Conservative;
        public TaskCompletionSource<bool> EvaluationStarted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> EvaluationBlocker { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int EvaluationCallCount { get; private set; }
        public bool SimulateDelay { get; set; } = true;

        public void Reset()
        {
            EvaluationStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            EvaluationBlocker = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public IReadOnlyDictionary<int, ProcessHeuristicResult> Evaluate(IReadOnlyList<ProcessSnapshot> snapshots)
        {
            EvaluationCallCount++;
            EvaluationStarted.TrySetResult(true);

            if (SimulateDelay)
            {
                EvaluationBlocker.Task.Wait(TimeSpan.FromSeconds(5));
            }

            var dict = new Dictionary<int, ProcessHeuristicResult>();
            foreach (var s in snapshots)
            {
                dict[s.Pid] = EvaluateSingle(s);
            }
            return dict;
        }

        public ProcessHeuristicResult EvaluateSingle(ProcessSnapshot snapshot, int handleCountPercentileThreshold = 3500)
        {
            if (snapshot.Name.Contains("flagged", StringComparison.OrdinalIgnoreCase))
            {
                var flags = new List<ProcessHeuristicFlag>
                {
                    new("PATH_ANOMALY", "Suspicious Path", "Binary located in temporary folder", HeuristicSeverity.Warning)
                };
                return new ProcessHeuristicResult(snapshot.Pid, snapshot.Name, flags);
            }

            return ProcessHeuristicResult.Clean;
        }
    }

    [Fact]
    public async Task ConcurrentHeuristicEvaluation_EvaluatesBatchesInBackground_WithoutUIBlocking()
    {
        // Arrange
        var engine = new ControlledHeuristicFlagEngine { SimulateDelay = false };
        var listVm = new ProcessListViewModel(heuristicEngine: engine);

        var tStart = DateTimeOffset.UtcNow;
        var snapshots = Enumerable.Range(100, 20)
            .Select(i => new ProcessSnapshot(i, $"worker_{i}.exe", 1, 1.0, 1024, 0, 0, tStart, $@"C:\bin\worker_{i}.exe", false))
            .ToList();

        // Act
        listVm.ApplySnapshot(snapshots);

        // Wait up to 2 seconds for background batched task to complete
        for (int i = 0; i < 40 && listVm.FilteredProcesses.Any(p => p.HeuristicResult == null); i++)
        {
            await Task.Delay(50);
        }

        // Assert
        Assert.Equal(20, listVm.FilteredProcesses.Count);
        Assert.All(listVm.FilteredProcesses, p => Assert.NotNull(p.HeuristicResult));
        Assert.True(engine.EvaluationCallCount >= 1, "Expected batched evaluation call");
    }

    [Fact]
    public async Task ProcessDisappearingDuringEvaluation_CancelsEvaluationAndDoesNotResurrectRow()
    {
        // Arrange: Start with controlled delay so evaluation is in-flight
        var engine = new ControlledHeuristicFlagEngine { SimulateDelay = true };
        var listVm = new ProcessListViewModel(
            heuristicEngine: engine,
            dispatcher: System.Windows.Threading.Dispatcher.CurrentDispatcher);

        var tStart = DateTimeOffset.UtcNow;
        var snapDisappearing = new ProcessSnapshot(500, "flagged_temp.exe", 1, 1.0, 1024, 0, 0, tStart, @"C:\temp.exe", false);
        var snapStaying = new ProcessSnapshot(501, "staying.exe", 1, 1.0, 1024, 0, 0, tStart, @"C:\stay.exe", false);

        // Tick 1: Both processes start evaluation
        listVm.ApplySnapshot(new[] { snapDisappearing, snapStaying });

        // Wait until background evaluation has started
        await engine.EvaluationStarted.Task;

        // Tick 2: PID 500 exits before evaluation unblocks
        listVm.ApplySnapshot(new[] { snapStaying });
        Assert.Single(listVm.FilteredProcesses);
        Assert.Equal(501, listVm.FilteredProcesses[0].Pid);

        // Release the background evaluation
        engine.EvaluationBlocker.TrySetResult(true);

        // Wait for background continuation and pump Dispatcher queue deterministically
        for (int i = 0; i < 40; i++)
        {
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => { }));

            if (listVm.FilteredProcesses.Count == 1 && listVm.FilteredProcesses[0].HeuristicResult != null)
            {
                break;
            }
            await Task.Delay(50);
        }

        // Assert: PID 500 must NOT be in the list, and PID 501 must be updated
        Assert.Single(listVm.FilteredProcesses);
        Assert.Equal(501, listVm.FilteredProcesses[0].Pid);
        Assert.NotNull(listVm.FilteredProcesses[0].HeuristicResult);
    }

    [Fact]
    public async Task PidReusedDuringEvaluation_DoesNotApplyStaleResultsToNewProcess()
    {
        // Arrange
        var engine = new ControlledHeuristicFlagEngine { SimulateDelay = true };
        var listVm = new ProcessListViewModel(heuristicEngine: engine);

        var tOriginal = new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
        var tRecycled = new DateTimeOffset(2026, 11, 23, 10, 30, 0, TimeSpan.Zero);

        // Tick 1: Process with flagged name starts
        var snapOld = new ProcessSnapshot(600, "flagged_malware.exe", 1, 1.0, 1024, 0, 0, tOriginal, @"C:\malware.exe", false);
        listVm.ApplySnapshot(new[] { snapOld });

        // Wait until evaluation of snapOld starts
        await engine.EvaluationStarted.Task;

        // Tick 2: PID 600 is recycled by a clean new process with different start time before evaluation unblocks
        var snapNew = new ProcessSnapshot(600, "clean_service.exe", 1, 1.0, 1024, 0, 0, tRecycled, @"C:\service.exe", false);
        listVm.ApplySnapshot(new[] { snapNew });

        // Release the evaluation of snapOld
        engine.EvaluationBlocker.TrySetResult(true);

        // Allow continuation to run
        await Task.Delay(100);

        // Assert: Process 600 in the matrix must be clean_service.exe and must NOT have snapOld's flagged heuristics
        var currentItem = listVm.FilteredProcesses.First(p => p.Pid == 600);
        Assert.Equal("clean_service.exe", currentItem.Name);
        Assert.Equal(tRecycled, currentItem.StartTime);
        Assert.False(currentItem.HasFlags, "Recycled process must not inherit old process's heuristic flags");
    }

    [Fact]
    public void ProcessItemViewModel_FlagBadgeBrush_IsFrozenAndThreadSafe()
    {
        // Verify that FlagBadgeBrush is a frozen Freezable that can be read safely on any thread
        var snap = new ProcessSnapshot(700, "flagged.exe", 1, 1.0, 1024, 0, 0, DateTimeOffset.UtcNow, null, false);
        var item = new ProcessItemViewModel(snap);

        var flagResult = new ProcessHeuristicResult(700, "flagged.exe", new List<ProcessHeuristicFlag>
        {
            new("PATH_ANOMALY", "Suspicious Path", "Binary located in temporary folder", HeuristicSeverity.Warning)
        });

        item.UpdateHeuristics(flagResult);

        // Read brush from a worker thread
        Brush? brushFromBackground = null;
        var thread = new Thread(() =>
        {
            brushFromBackground = item.FlagBadgeBrush;
            Assert.True(brushFromBackground.IsFrozen, "Brush must be frozen for cross-thread access");
        });
        thread.Start();
        thread.Join();

        Assert.NotNull(brushFromBackground);
        Assert.True(brushFromBackground.IsFrozen);
    }

    [Fact]
    public async Task CancellationDuringShutdown_CancelsInFlightTasksWithoutUnobservedExceptions()
    {
        // Arrange
        var engine = new ControlledHeuristicFlagEngine { SimulateDelay = true };
        var listVm = new ProcessListViewModel(heuristicEngine: engine);

        var snap = new ProcessSnapshot(800, "flagged.exe", 1, 1.0, 1024, 0, 0, DateTimeOffset.UtcNow, null, false);
        listVm.ApplySnapshot(new[] { snap });

        await engine.EvaluationStarted.Task;

        // Act: Dispose the ViewModel while task is blocked
        listVm.Dispose();

        // Release blocker
        engine.EvaluationBlocker.TrySetResult(true);

        // Allow background thread to unwind
        await Task.Delay(100);

        // Assert: Filtered processes cleared cleanly, no crash
        Assert.Empty(listVm.FilteredProcesses);
    }

    [Fact]
    public async Task MultipleOverlappingRefreshCycles_PreventDuplicateEvaluations()
    {
        // Arrange
        var engine = new ControlledHeuristicFlagEngine { SimulateDelay = false };
        var listVm = new ProcessListViewModel(heuristicEngine: engine);

        var tStart = DateTimeOffset.UtcNow;
        var snap = new ProcessSnapshot(900, "stable.exe", 1, 1.0, 1024, 0, 0, tStart, @"C:\stable.exe", false);

        // Rapidly call ApplySnapshot 10 times with the same snapshot
        for (int i = 0; i < 10; i++)
        {
            listVm.ApplySnapshot(new[] { snap });
        }

        // Allow background tasks to complete
        for (int i = 0; i < 20 && listVm.FilteredProcesses[0].HeuristicResult == null; i++)
        {
            await Task.Delay(50);
        }

        // Assert: The engine should have been called only once for this stable identity
        Assert.Equal(1, engine.EvaluationCallCount);
    }

    [Fact]
    public void CacheConcurrency_ConcurrentReadsWritesAndClears_RemainThreadSafe()
    {
        // Stress test HeuristicCacheKey in ConcurrentDictionary across multiple threads
        var cache = new ConcurrentDictionary<HeuristicCacheKey, ProcessHeuristicResult>();
        var cleanResult = ProcessHeuristicResult.Clean;
        var tBase = DateTimeOffset.UtcNow;

        var exceptions = new ConcurrentBag<Exception>();

        Parallel.For(0, 1000, i =>
        {
            try
            {
                var snap = new ProcessSnapshot(i % 100, $"proc_{i % 50}.exe", 1, 0.0, 1024, 0, 0, tBase.AddSeconds(i % 10), $@"C:\app_{i % 50}.exe", false);
                var key = new HeuristicCacheKey(snap);

                cache[key] = cleanResult;

                if (cache.TryGetValue(key, out var retrieved))
                {
                    Assert.Same(cleanResult, retrieved);
                }

                if (i % 50 == 0)
                {
                    cache.TryRemove(key, out _);
                }
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        });

        Assert.Empty(exceptions);
    }
}
