using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Core.Interop;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Handles graceful process termination and verified kill-tree operations with immutable process identity validation.
/// Protects critical Windows OS processes, prevents PID-recycling hazards, and offloads all native operations
/// to asynchronous background worker loops to guarantee the UI thread remains responsive.
/// </summary>
public class ProcessActionService : IProcessActionService
{
    private readonly IProcessSafetyPolicy _safetyPolicy;
    private readonly Func<Process, DateTimeOffset>? _startTimeAccessor;
    private readonly Func<Process, string?>? _executablePathAccessor;
    private readonly Func<int, Process>? _processOpener;
    private readonly Action<Process>? _processKiller;

    public ProcessActionService(Func<Process, DateTimeOffset>? startTimeAccessor)
        : this(null, startTimeAccessor, null, null, null)
    {
    }

    public ProcessActionService(
        IProcessSafetyPolicy? safetyPolicy = null,
        Func<Process, DateTimeOffset>? startTimeAccessor = null,
        Func<Process, string?>? executablePathAccessor = null,
        Func<int, Process>? processOpener = null,
        Action<Process>? processKiller = null)
    {
        _safetyPolicy = safetyPolicy ?? ProcessSafetyPolicy.Instance;
        _startTimeAccessor = startTimeAccessor;
        _executablePathAccessor = executablePathAccessor;
        _processOpener = processOpener;
        _processKiller = processKiller;
    }

    public ProcessTree BuildTree(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        return ProcessTreeBuilder.BuildTree(snapshots);
    }

    public Task<ProcessTerminationResult> TerminateProcessAsync(
        ProcessIdentity identity,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (identity == null)
        {
            return Task.FromResult(new ProcessTerminationResult(
                -1,
                "Unknown",
                ProcessTerminationStatus.ValidationFailed,
                "Process termination refused: null ProcessIdentity."));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(new ProcessTerminationResult(
                identity.Pid,
                identity.ProcessName,
                ProcessTerminationStatus.Cancelled,
                "Process termination was cancelled.",
                identity));
        }

        // 1. Centralized Safety Policy Check
        if (_safetyPolicy.IsProtected(identity, out string protectionReason))
        {
            return Task.FromResult(new ProcessTerminationResult(
                identity.Pid,
                identity.ProcessName,
                ProcessTerminationStatus.ProtectedProcess,
                $"Process termination blocked by safety policy: {protectionReason}",
                identity));
        }

        // 2. Reliable Identity Verification Requirement
        // Termination must require verifiable process identity (process name and start time)
        // to prevent blindly terminating recycled PIDs.
        if (string.IsNullOrWhiteSpace(identity.ProcessName) || !identity.StartTime.HasValue)
        {
            return Task.FromResult(new ProcessTerminationResult(
                identity.Pid,
                string.IsNullOrWhiteSpace(identity.ProcessName) ? "Unknown" : identity.ProcessName,
                ProcessTerminationStatus.ValidationFailed,
                "Process termination refused: reliable process identity (both process name and start time) must be provided to prevent terminating recycled PIDs.",
                identity));
        }

        var effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(2000);

        // Offload native Windows process inspection, termination, and wait off the caller's thread
        return Task.Run(async () =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new ProcessTerminationResult(
                    identity.Pid,
                    identity.ProcessName,
                    ProcessTerminationStatus.Cancelled,
                    "Process termination was cancelled.",
                    identity);
            }

            Process process;
            try
            {
                // Note on Win32 Race Conditions:
                // Windows does not expose an atomic "compare-identity-and-kill" syscall for arbitrary PIDs.
                // However, calling Process.GetProcessById(pid) invokes OpenProcess to acquire a kernel
                // SafeProcessHandle. In Windows kernel semantics, as long as an open handle to the EPROCESS block
                // is held by NeuralTask, the kernel guarantees that PID will NOT be recycled for a new process
                // until all handles are closed. Therefore, validating process identity after handle acquisition
                // eliminates the window for PID recycling races prior to calling process.Kill().
                process = _processOpener != null
                    ? _processOpener(identity.Pid)
                    : Process.GetProcessById(identity.Pid);
            }
            catch (ArgumentException)
            {
                return new ProcessTerminationResult(
                    identity.Pid,
                    identity.ProcessName,
                    ProcessTerminationStatus.AlreadyExited,
                    $"Process (PID: {identity.Pid}) has already exited.",
                    identity);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 5) // ERROR_ACCESS_DENIED
            {
                return new ProcessTerminationResult(
                    identity.Pid,
                    identity.ProcessName,
                    ProcessTerminationStatus.AccessDenied,
                    $"Access denied. Process {identity.ProcessName} (PID: {identity.Pid}) is protected or requires elevated Administrator privileges.",
                    identity);
            }
            catch (Exception ex)
            {
                return new ProcessTerminationResult(
                    identity.Pid,
                    identity.ProcessName,
                    ProcessTerminationStatus.UnexpectedFailure,
                    $"Failed to open process PID {identity.Pid}: {ex.Message}",
                    identity);
            }

            using (process)
            {
                if (process.HasExited)
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        identity.ProcessName,
                        ProcessTerminationStatus.AlreadyExited,
                        $"Process (PID: {identity.Pid}) has already exited.",
                        identity);
                }

                string liveName = process.ProcessName;

                // 1. Process Name validation
                if (!MatchesProcessName(liveName, identity.ProcessName))
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.IdentityMismatch,
                        $"Identity mismatch detected: Process PID {identity.Pid} is named '{liveName}', but expected '{identity.ProcessName}'. Termination aborted for safety.",
                        identity);
                }

                // 2. Start-time validation: prevent PID recycling hazards
                DateTimeOffset actualStart;
                try
                {
                    actualStart = _startTimeAccessor != null
                        ? _startTimeAccessor(process)
                        : new DateTimeOffset(process.StartTime);
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // When QueryInformation is denied (e.g. for protected system processes or elevation boundaries),
                    // start time cannot be verified. Refuse termination safely.
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.ValidationFailed,
                        $"Process termination refused: unable to verify start time for {liveName} (PID: {identity.Pid}) due to insufficient permissions (Access Denied). Refusing termination to prevent ambiguous kill of recycled or protected processes.",
                        identity);
                }
                catch (InvalidOperationException)
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.AlreadyExited,
                        $"Process (PID: {identity.Pid}) has already exited.",
                        identity);
                }

                if (Math.Abs((actualStart - identity.StartTime.Value).TotalSeconds) > 2.0)
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.IdentityMismatch,
                        $"PID recycling detected: Process {liveName} (PID: {identity.Pid}) was recycled (started at {actualStart:HH:mm:ss}, expected {identity.StartTime.Value:HH:mm:ss}). Termination aborted for safety.",
                        identity);
                }

                // 3. Executable Path validation when available in identity
                if (!string.IsNullOrWhiteSpace(identity.ExecutablePath))
                {
                    string? liveExePath = null;
                    try
                    {
                        liveExePath = _executablePathAccessor != null
                            ? _executablePathAccessor(process)
                            : GetProcessExecutablePath(process);
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        liveExePath = null;
                    }

                    if (liveExePath == null)
                    {
                        return new ProcessTerminationResult(
                            identity.Pid,
                            liveName,
                            ProcessTerminationStatus.ValidationFailed,
                            $"Process termination refused: executable path for {liveName} (PID: {identity.Pid}) could not be verified. Expected '{identity.ExecutablePath}'.",
                            identity);
                    }

                    if (!PathsMatch(liveExePath, identity.ExecutablePath))
                    {
                        return new ProcessTerminationResult(
                            identity.Pid,
                            liveName,
                            ProcessTerminationStatus.IdentityMismatch,
                            $"Executable path mismatch detected: Process PID {identity.Pid} binary is '{liveExePath}', but expected '{identity.ExecutablePath}'. Termination aborted for safety.",
                            identity);
                    }
                }

                // 4. Live process OS safety validation
                if (_safetyPolicy.IsProtected(process, out string liveProtectionReason))
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.ProtectedProcess,
                        $"Process termination blocked by safety policy: {liveProtectionReason}",
                        identity);
                }

                // 5. Termination execution
                try
                {
                    if (_processKiller != null)
                    {
                        _processKiller(process);
                    }
                    else
                    {
                        process.Kill();
                    }
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 5)
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.AccessDenied,
                        $"Access denied attempting to kill process {liveName} (PID: {identity.Pid}). Elevated privileges required.",
                        identity);
                }
                catch (InvalidOperationException)
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.AlreadyExited,
                        $"Process {liveName} (PID: {identity.Pid}) has already exited.",
                        identity);
                }
                catch (Exception ex)
                {
                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.UnexpectedFailure,
                        $"Termination failed for {liveName} (PID: {identity.Pid}): {ex.Message}",
                        identity);
                }

                // 6. Asynchronous exit confirmation
                int timeoutMs = Math.Max(100, (int)effectiveTimeout.TotalMilliseconds);
                using var timeoutCts = new CancellationTokenSource(timeoutMs);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

                try
                {
                    await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return new ProcessTerminationResult(
                            identity.Pid,
                            liveName,
                            ProcessTerminationStatus.Cancelled,
                            "Process termination was cancelled.",
                            identity);
                    }

                    return new ProcessTerminationResult(
                        identity.Pid,
                        liveName,
                        ProcessTerminationStatus.UnexpectedFailure,
                        $"Process {liveName} (PID: {identity.Pid}) did not exit within {timeoutMs}ms.",
                        identity);
                }

                return new ProcessTerminationResult(
                    identity.Pid,
                    liveName,
                    ProcessTerminationStatus.Success,
                    $"Successfully terminated {liveName} (PID: {identity.Pid}).",
                    identity);
            }
        }, cancellationToken);
    }

    public async Task<TreeTerminationResult> TerminateTreeAsync(
        ProcessIdentity rootIdentity,
        IReadOnlyList<ProcessSnapshot> currentSnapshots,
        CancellationToken cancellationToken = default)
    {
        if (rootIdentity == null)
        {
            return new TreeTerminationResult(
                -1,
                new[] { new ProcessTerminationResult(-1, "Unknown", ProcessTerminationStatus.ValidationFailed, "Null root ProcessIdentity provided.") },
                false,
                "Tree termination aborted: null root identity.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new TreeTerminationResult(
                rootIdentity.Pid,
                new[] { new ProcessTerminationResult(rootIdentity.Pid, rootIdentity.ProcessName, ProcessTerminationStatus.Cancelled, "Tree termination was cancelled.") },
                false,
                "Tree termination cancelled.");
        }

        // Offload tree construction and traversal to background task to avoid UI hitching
        List<int> pidsToTerminate;
        try
        {
            pidsToTerminate = await Task.Run(() =>
            {
                var tree = BuildTree(currentSnapshots);
                var descendantPids = tree.GetDescendantPids(rootIdentity.Pid);

                // Collect all target PIDs starting from deepest leaves first, then up to the root process
                // to avoid leaves being orphaned or re-parented midway through termination.
                var list = new List<int>(descendantPids);
                list.Reverse();
                list.Add(rootIdentity.Pid);
                return list;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new TreeTerminationResult(
                rootIdentity.Pid,
                new[] { new ProcessTerminationResult(rootIdentity.Pid, rootIdentity.ProcessName, ProcessTerminationStatus.Cancelled, "Tree termination was cancelled.") },
                false,
                "Tree termination cancelled.");
        }

        var snapshotMap = currentSnapshots?.ToDictionary(s => s.Pid) ?? new Dictionary<int, ProcessSnapshot>();
        var targetPlan = new List<ProcessIdentity>(pidsToTerminate.Count);

        // 1. Build and validate target ProcessIdentity for every node in the topology (Task 7)
        foreach (var pid in pidsToTerminate)
        {
            if (pid == rootIdentity.Pid)
            {
                targetPlan.Add(rootIdentity);
                continue;
            }

            snapshotMap.TryGetValue(pid, out var snap);
            if (snap == null || string.IsNullOrWhiteSpace(snap.Name) || !snap.StartTime.HasValue)
            {
                return new TreeTerminationResult(
                    rootIdentity.Pid,
                    new[]
                    {
                        new ProcessTerminationResult(
                            pid,
                            snap?.Name ?? "Unknown",
                            ProcessTerminationStatus.ValidationFailed,
                            $"Descendant process (PID: {pid}) lacks verifiable identity in snapshot. Termination refused.")
                    },
                    false,
                    "Tree termination aborted: descendant process lacks verifiable identity.");
            }

            targetPlan.Add(snap.ToIdentity());
        }

        // 2. Revalidate the complete termination plan immediately before executing it (Task 8 & 9)
        // If any target is protected or has a live identity mismatch, abort the entire plan safely.
        foreach (var target in targetPlan)
        {
            if (_safetyPolicy.IsProtected(target, out string reason))
            {
                return new TreeTerminationResult(
                    rootIdentity.Pid,
                    new[]
                    {
                        new ProcessTerminationResult(
                            target.Pid,
                            target.ProcessName,
                            ProcessTerminationStatus.ProtectedProcess,
                            $"Tree termination blocked: target '{target.ProcessName}' (PID: {target.Pid}) is protected: {reason}",
                            target)
                    },
                    false,
                    "Tree termination aborted: protected process detected in topology.");
            }

            try
            {
                using var proc = _processOpener != null ? _processOpener(target.Pid) : Process.GetProcessById(target.Pid);
                if (!proc.HasExited)
                {
                    if (!MatchesProcessName(proc.ProcessName, target.ProcessName))
                    {
                        return new TreeTerminationResult(
                            rootIdentity.Pid,
                            new[]
                            {
                                new ProcessTerminationResult(
                                    target.Pid,
                                    proc.ProcessName,
                                    ProcessTerminationStatus.IdentityMismatch,
                                    $"Tree termination aborted: target PID {target.Pid} name changed from '{target.ProcessName}' to '{proc.ProcessName}'.",
                                    target)
                            },
                            false,
                            "Tree termination aborted: child process identity mismatch.");
                    }

                    if (target.StartTime.HasValue)
                    {
                        DateTimeOffset actualStart;
                        try
                        {
                            actualStart = _startTimeAccessor != null ? _startTimeAccessor(proc) : new DateTimeOffset(proc.StartTime);
                            if (Math.Abs((actualStart - target.StartTime.Value).TotalSeconds) > 2.0)
                            {
                                return new TreeTerminationResult(
                                    rootIdentity.Pid,
                                    new[]
                                    {
                                        new ProcessTerminationResult(
                                            target.Pid,
                                            proc.ProcessName,
                                            ProcessTerminationStatus.IdentityMismatch,
                                            $"Tree termination aborted: target PID {target.Pid} was recycled (started at {actualStart:HH:mm:ss}, expected {target.StartTime.Value:HH:mm:ss}).",
                                            target)
                                    },
                                    false,
                                    "Tree termination aborted: child process identity mismatch.");
                            }
                        }
                        catch (System.ComponentModel.Win32Exception)
                        {
                            return new TreeTerminationResult(
                                rootIdentity.Pid,
                                new[]
                                {
                                    new ProcessTerminationResult(
                                        target.Pid,
                                        proc.ProcessName,
                                        ProcessTerminationStatus.ValidationFailed,
                                        $"Tree termination aborted: unable to verify start time for PID {target.Pid} (Access Denied).",
                                        target)
                                },
                                false,
                                "Tree termination aborted: validation failed.");
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(target.ExecutablePath))
                    {
                        string? livePath = null;
                        try
                        {
                            livePath = _executablePathAccessor != null ? _executablePathAccessor(proc) : GetProcessExecutablePath(proc);
                        }
                        catch { }

                        if (livePath != null && !PathsMatch(livePath, target.ExecutablePath))
                        {
                            return new TreeTerminationResult(
                                rootIdentity.Pid,
                                new[]
                                {
                                    new ProcessTerminationResult(
                                        target.Pid,
                                        proc.ProcessName,
                                        ProcessTerminationStatus.IdentityMismatch,
                                        $"Tree termination aborted: target PID {target.Pid} executable changed to '{livePath}'.",
                                        target)
                                },
                                false,
                                "Tree termination aborted: executable mismatch.");
                        }
                    }
                }
            }
            catch (ArgumentException)
            {
                // Process already exited before termination plan executed; handled gracefully during execution
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                return new TreeTerminationResult(
                    rootIdentity.Pid,
                    new[]
                    {
                        new ProcessTerminationResult(
                            target.Pid,
                            target.ProcessName,
                            ProcessTerminationStatus.AccessDenied,
                            $"Tree termination aborted: access denied to PID {target.Pid}.",
                            target)
                    },
                    false,
                    "Tree termination aborted: access denied.");
            }
        }

        // 3. Execution of pre-validated plan in reverse topological order (leaves to root)
        var results = new List<ProcessTerminationResult>(targetPlan.Count);
        bool allSuccessful = true;

        foreach (var target in targetPlan)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                results.Add(new ProcessTerminationResult(
                    target.Pid,
                    target.ProcessName,
                    ProcessTerminationStatus.Cancelled,
                    "Tree termination was cancelled.",
                    target));
                allSuccessful = false;
                break;
            }

            var res = await TerminateProcessAsync(target, cancellationToken: cancellationToken).ConfigureAwait(false);
            results.Add(res);

            if (res.Status != ProcessTerminationStatus.Success && res.Status != ProcessTerminationStatus.AlreadyExited)
            {
                allSuccessful = false;
                // If a process changed or failed mid-execution, safely abort remaining terminations
                break;
            }
        }

        return new TreeTerminationResult(rootIdentity.Pid, results, allSuccessful);
    }

    public Task<ProcessTerminationResult> TerminateProcessAsync(
        int pid,
        string? expectedProcessName = null,
        DateTimeOffset? expectedStartTime = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var identity = new ProcessIdentity(pid, expectedProcessName ?? string.Empty, expectedStartTime);
        return TerminateProcessAsync(identity, timeout, cancellationToken);
    }

    public Task<TreeTerminationResult> TerminateTreeAsync(
        int rootPid,
        IReadOnlyList<ProcessSnapshot> currentSnapshots,
        CancellationToken cancellationToken = default)
    {
        var rootSnap = currentSnapshots?.FirstOrDefault(s => s.Pid == rootPid);
        var rootIdentity = rootSnap != null
            ? rootSnap.ToIdentity()
            : new ProcessIdentity(rootPid, "Unknown", null);

        return TerminateTreeAsync(rootIdentity, currentSnapshots ?? Array.Empty<ProcessSnapshot>(), cancellationToken);
    }

    private static bool MatchesProcessName(string actual, string expected)
    {
        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) return true;
        var a = actual.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? actual[..^4] : actual;
        var e = expected.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? expected[..^4] : expected;
        return string.Equals(a, e, StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetProcessExecutablePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch
        {
            try
            {
                if (process.Handle != IntPtr.Zero)
                {
                    var sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (Win32Native.QueryFullProcessImageName(process.Handle, 0, sb, ref size))
                    {
                        return sb.ToString();
                    }
                }
            }
            catch { }
            return null;
        }
    }

    private static bool PathsMatch(string path1, string path2)
    {
        if (string.Equals(path1, path2, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            var full1 = Path.GetFullPath(path1);
            var full2 = Path.GetFullPath(path2);
            return string.Equals(full1, full2, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
