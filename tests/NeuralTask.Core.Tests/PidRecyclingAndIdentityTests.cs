using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.App.ViewModels;
using NeuralTask.Core.Models;
using NeuralTask.Core.Services;
using Xunit;

namespace NeuralTask.Core.Tests;

public class PidRecyclingAndIdentityTests
{
    private class MockProcessActionService : IProcessActionService
    {
        public List<ProcessIdentity> TerminatedIdentities { get; } = new();
        public List<ProcessIdentity> TerminatedTreeIdentities { get; } = new();

        public ProcessTree BuildTree(IReadOnlyList<ProcessSnapshot> snapshots) =>
            ProcessTreeBuilder.BuildTree(snapshots);

        public Task<ProcessTerminationResult> TerminateProcessAsync(
            ProcessIdentity identity,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            TerminatedIdentities.Add(identity);
            return Task.FromResult(new ProcessTerminationResult(
                identity.Pid,
                identity.ProcessName,
                ProcessTerminationStatus.Success,
                $"Terminated {identity.ProcessName} (PID: {identity.Pid})"
            ));
        }

        public Task<TreeTerminationResult> TerminateTreeAsync(
            ProcessIdentity rootIdentity,
            IReadOnlyList<ProcessSnapshot> currentSnapshots,
            CancellationToken cancellationToken = default)
        {
            TerminatedTreeIdentities.Add(rootIdentity);
            return Task.FromResult(new TreeTerminationResult(
                rootIdentity.Pid,
                new[]
                {
                    new ProcessTerminationResult(
                        rootIdentity.Pid,
                        rootIdentity.ProcessName,
                        ProcessTerminationStatus.Success,
                        "Root terminated")
                },
                true
            ));
        }

        public Task<ProcessTerminationResult> TerminateProcessAsync(
            int pid,
            string? expectedProcessName = null,
            DateTimeOffset? expectedStartTime = null,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var identity = new ProcessIdentity(pid, expectedProcessName ?? "unknown", expectedStartTime);
            return TerminateProcessAsync(identity, timeout, cancellationToken);
        }

        public Task<TreeTerminationResult> TerminateTreeAsync(
            int rootPid,
            IReadOnlyList<ProcessSnapshot> currentSnapshots,
            CancellationToken cancellationToken = default)
        {
            var rootSnap = currentSnapshots.FirstOrDefault(s => s.Pid == rootPid);
            var rootIdentity = rootSnap?.ToIdentity() ?? new ProcessIdentity(rootPid, "unknown", null);
            return TerminateTreeAsync(rootIdentity, currentSnapshots, cancellationToken);
        }
    }

    [Fact]
    public void SamePid_WithDifferentStartTimes_ThrowsOnUpdateFromAndCreatesNewViewModelInReconciliation()
    {
        // 1. ProcessItemViewModel.UpdateFrom must refuse to silently update when StartTime differs
        var t1 = new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2026, 11, 23, 10, 15, 0, TimeSpan.Zero);

        var snap1 = new ProcessSnapshot(1234, "worker.exe", 1, 2.5, 1000, 0, 0, t1, @"C:\bin\worker.exe", false);
        var snap2 = new ProcessSnapshot(1234, "worker.exe", 1, 3.0, 1500, 0, 0, t2, @"C:\bin\worker.exe", false);

        var itemVm = new ProcessItemViewModel(snap1);
        Assert.Equal(t1, itemVm.StartTime);

        var ex = Assert.Throws<InvalidOperationException>(() => itemVm.UpdateFrom(snap2));
        Assert.Contains("recycled process snapshot", ex.Message);

        // 2. ProcessListViewModel.ApplySnapshot must detect the recycled PID, replace the old ViewModel instance,
        // and update telemetry accurately without throwing
        var listVm = new ProcessListViewModel();
        listVm.ApplySnapshot(new[] { snap1 });

        Assert.Single(listVm.FilteredProcesses);
        var initialItem = listVm.FilteredProcesses[0];
        Assert.Equal(t1, initialItem.StartTime);

        // Next reconciliation tick delivers recycled PID
        listVm.ApplySnapshot(new[] { snap2 });

        Assert.Single(listVm.FilteredProcesses);
        var updatedItem = listVm.FilteredProcesses[0];

        // Must be a brand new ViewModel instance
        Assert.NotSame(initialItem, updatedItem);
        Assert.Equal(1234, updatedItem.Pid);
        Assert.Equal(t2, updatedItem.StartTime);
    }

    [Fact]
    public void SamePid_WithDifferentExecutablePaths_ThrowsOnUpdateFromAndReplacesRowInReconciliation()
    {
        // Arrange
        var now = DateTimeOffset.UtcNow;
        var snapOriginal = new ProcessSnapshot(2048, "app.exe", 1, 1.0, 1000, 0, 0, now, @"C:\Program Files\App\app.exe", false);
        var snapMalicious = new ProcessSnapshot(2048, "app.exe", 1, 5.0, 2000, 0, 0, now, @"C:\Users\Temp\app.exe", false);

        // 1. ProcessItemViewModel.UpdateFrom throws on path mismatch
        var itemVm = new ProcessItemViewModel(snapOriginal);
        var ex = Assert.Throws<InvalidOperationException>(() => itemVm.UpdateFrom(snapMalicious));
        Assert.Contains("different executable path", ex.Message);

        // 2. ProcessListViewModel reconciliation handles path replacement
        var listVm = new ProcessListViewModel();
        listVm.ApplySnapshot(new[] { snapOriginal });

        var initialItem = listVm.FilteredProcesses[0];
        Assert.Equal(@"C:\Program Files\App\app.exe", initialItem.ExecutablePath);

        listVm.ApplySnapshot(new[] { snapMalicious });

        Assert.Single(listVm.FilteredProcesses);
        var replacedItem = listVm.FilteredProcesses[0];
        Assert.NotSame(initialItem, replacedItem);
        Assert.Equal(@"C:\Users\Temp\app.exe", replacedItem.ExecutablePath);
    }

    [Fact]
    public void ParentExits_AndPidGetsReused_ChildIsOrphanedAndNotAdoptedByRecycledParent()
    {
        // Scenario:
        // Child started at 10:00:00 with ParentPid 500.
        // Original parent (PID 500) exits.
        // Windows recycles PID 500 for a new process that starts at 10:20:00.
        var tChild = new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
        var tRecycledParent = new DateTimeOffset(2026, 11, 23, 10, 20, 0, TimeSpan.Zero);

        var recycledParentSnap = new ProcessSnapshot(500, "new_service.exe", 1, 1.0, 5000, 0, 0, tRecycledParent, @"C:\new_service.exe", false);
        var survivingChildSnap = new ProcessSnapshot(600, "orphan_worker.exe", 500, 2.0, 3000, 0, 0, tChild, @"C:\orphan_worker.exe", false);

        // 1. ProcessTreeBuilder verifies child is flagged as orphaned
        var snapshots = new[] { recycledParentSnap, survivingChildSnap };
        var tree = ProcessTreeBuilder.BuildTree(snapshots);

        var childNode = tree.AllNodesByPid[600];
        var parentNode = tree.AllNodesByPid[500];

        Assert.True(childNode.IsOrphaned);
        Assert.Null(childNode.Parent);
        Assert.Empty(parentNode.Children);
        Assert.Contains(childNode, tree.RootNodes);

        // 2. ProcessListViewModel verifies child does not inherit recycled parent name or hierarchy
        var listVm = new ProcessListViewModel();
        listVm.ApplySnapshot(snapshots);

        var childItem = listVm.FilteredProcesses.First(p => p.Pid == 600);
        var parentItem = listVm.FilteredProcesses.First(p => p.Pid == 500);

        Assert.Null(childItem.ParentName);
        Assert.Empty(parentItem.Children);
        Assert.False(parentItem.HasChildren);

        // In Tree View mode, both should be displayed as top-level roots
        listVm.IsTreeViewMode = true;
        Assert.Equal(2, listVm.FilteredProcesses.Count);
        Assert.Contains(listVm.FilteredProcesses, p => p.Pid == 600);
        Assert.Contains(listVm.FilteredProcesses, p => p.Pid == 500);
    }

    [Fact]
    public void ChildSurvivesParentTermination_ChildRemainsInListWithNullParentName()
    {
        // Arrange
        var tBase = DateTimeOffset.UtcNow.AddMinutes(-10);
        var parentSnap = new ProcessSnapshot(700, "parent.exe", 1, 1.0, 2000, 0, 0, tBase, @"C:\parent.exe", false);
        var childSnap = new ProcessSnapshot(701, "child.exe", 700, 1.5, 1000, 0, 0, tBase.AddMinutes(1), @"C:\child.exe", false);

        var listVm = new ProcessListViewModel();

        // Tick 1: Both parent and child running
        listVm.ApplySnapshot(new[] { parentSnap, childSnap });
        Assert.Equal(2, listVm.TotalCount);

        var childItemT1 = listVm.FilteredProcesses.First(p => p.Pid == 701);
        Assert.Equal("parent.exe", childItemT1.ParentName);

        // Tick 2: Parent terminates; child survives
        listVm.ApplySnapshot(new[] { childSnap });

        Assert.Equal(1, listVm.TotalCount);
        Assert.Single(listVm.FilteredProcesses);

        var childItemT2 = listVm.FilteredProcesses[0];
        Assert.Equal(701, childItemT2.Pid);
        Assert.Null(childItemT2.ParentName);
        Assert.Same(childItemT1, childItemT2); // Preserves in-place identity
    }

    [Fact]
    public void ProcessDisappearsDuringReconciliation_RemovesRowAndClearsSelection()
    {
        // Arrange
        var snapA = new ProcessSnapshot(801, "procA.exe", 1, 2.0, 1000, 0, 0, DateTimeOffset.UtcNow, null, false);
        var snapB = new ProcessSnapshot(802, "procB.exe", 1, 1.0, 2000, 0, 0, DateTimeOffset.UtcNow, null, false);

        var listVm = new ProcessListViewModel();
        listVm.ApplySnapshot(new[] { snapA, snapB });

        // Select procA
        listVm.SelectedProcess = listVm.FilteredProcesses.First(p => p.Pid == 801);
        Assert.True(listVm.HasSelectedProcess);
        Assert.NotNull(listVm.InspectorDetails);

        // Next tick: procA exits, only procB remains
        listVm.ApplySnapshot(new[] { snapB });

        Assert.Single(listVm.FilteredProcesses);
        Assert.Equal(802, listVm.FilteredProcesses[0].Pid);

        // Selection must be cleared because selected process disappeared
        Assert.Null(listVm.SelectedProcess);
        Assert.False(listVm.HasSelectedProcess);
        Assert.False(listVm.CanTerminateSelected);
        Assert.Null(listVm.InspectorDetails);
    }

    [Fact]
    public void SelectionRemainsValidAfterRefresh_PreservesMatchingIdentity_AndClearsOnPidRecycle()
    {
        // Arrange
        var t1000 = new DateTimeOffset(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);
        var t1030 = new DateTimeOffset(2026, 11, 23, 10, 30, 0, TimeSpan.Zero);

        var originalSnap = new ProcessSnapshot(900, "target.exe", 1, 2.0, 1000, 0, 0, t1000, @"C:\target.exe", false);

        var listVm = new ProcessListViewModel();
        listVm.ApplySnapshot(new[] { originalSnap });

        listVm.SelectedProcess = listVm.FilteredProcesses[0];
        Assert.NotNull(listVm.SelectedProcess);
        Assert.Equal(900, listVm.SelectedProcess.Pid);
        Assert.Equal(t1000, listVm.SelectedProcess.StartTime);

        // Subcase A: Normal update with same identity -> selection must be preserved
        var updatedSnap = new ProcessSnapshot(900, "target.exe", 1, 4.5, 1200, 0, 0, t1000, @"C:\target.exe", false);
        listVm.ApplySnapshot(new[] { updatedSnap });

        Assert.NotNull(listVm.SelectedProcess);
        Assert.Equal(900, listVm.SelectedProcess.Pid);
        Assert.Equal(t1000, listVm.SelectedProcess.StartTime);
        Assert.Equal("4.50%", listVm.SelectedProcess.CpuDisplay);

        // Subcase B: PID 900 is recycled by an unrelated process with different start time
        var recycledSnap = new ProcessSnapshot(900, "target.exe", 1, 1.0, 500, 0, 0, t1030, @"C:\target.exe", false);
        listVm.ApplySnapshot(new[] { recycledSnap });

        // Selection MUST be cleared; must not latch onto the new process
        Assert.Null(listVm.SelectedProcess);
        Assert.False(listVm.HasSelectedProcess);
        Assert.False(listVm.CanTerminateSelected);
        Assert.Null(listVm.InspectorDetails);
    }

    [Fact]
    public async Task CommandsReferToSelectedIdentity_EnsuresTerminationUsesCurrentIdentity()
    {
        // Arrange
        var tStart = new DateTimeOffset(2026, 11, 23, 11, 0, 0, TimeSpan.Zero);
        var snap = new ProcessSnapshot(1500, "victim.exe", 1, 1.0, 2048, 0, 0, tStart, @"C:\victim.exe", false);

        var mockActionService = new MockProcessActionService();
        var listVm = new ProcessListViewModel(actionService: mockActionService);

        listVm.ApplySnapshot(new[] { snap });
        listVm.SelectedProcess = listVm.FilteredProcesses[0];

        // Act
        await listVm.TerminateSelectedAsync();

        // Assert
        Assert.Single(mockActionService.TerminatedIdentities);
        var terminated = mockActionService.TerminatedIdentities[0];
        Assert.Equal(1500, terminated.Pid);
        Assert.Equal("victim.exe", terminated.ProcessName);
        Assert.Equal(tStart, terminated.StartTime);
        Assert.Equal(@"C:\victim.exe", terminated.ExecutablePath);
    }
}
