using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Status outcomes for verified process termination.
/// </summary>
public enum ProcessTerminationStatus
{
    Success,
    AlreadyExited,
    IdentityMismatch,
    ProtectedProcess,
    AccessDenied,
    ValidationFailed,
    UnexpectedFailure,
    Cancelled,

    // Aliases for backward compatibility
    RefusedAmbiguousIdentity = ValidationFailed,
    Failed = UnexpectedFailure
}

public record ProcessTerminationResult(
    int Pid,
    string ProcessName,
    ProcessTerminationStatus Status,
    string Message,
    ProcessIdentity? TargetIdentity = null
);

public record TreeTerminationResult(
    int RootPid,
    IReadOnlyList<ProcessTerminationResult> ProcessResults,
    bool OverallSuccess,
    string Message = ""
);

public interface IProcessActionService
{
    /// <summary>
    /// Safely terminates an operating system process after strictly verifying its immutable identity
    /// (PID, start time, and executable path) to prevent PID-recycling hazards.
    /// </summary>
    Task<ProcessTerminationResult> TerminateProcessAsync(
        ProcessIdentity identity,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Safely terminates an entire process topology tree, validating the identity of every single node
    /// in the topology and revalidating the complete termination plan immediately before execution.
    /// </summary>
    Task<TreeTerminationResult> TerminateTreeAsync(
        ProcessIdentity rootIdentity,
        IReadOnlyList<ProcessSnapshot> currentSnapshots,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Constructs a hierarchical ProcessTree from snapshot data.
    /// </summary>
    ProcessTree BuildTree(IReadOnlyList<ProcessSnapshot> snapshots);

    /// <summary>
    /// Backward-compatibility overload constructing a ProcessIdentity from individual parameters.
    /// </summary>
    Task<ProcessTerminationResult> TerminateProcessAsync(
        int pid,
        string? expectedProcessName = null,
        DateTimeOffset? expectedStartTime = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Backward-compatibility overload constructing a root ProcessIdentity from snapshots.
    /// </summary>
    Task<TreeTerminationResult> TerminateTreeAsync(
        int rootPid,
        IReadOnlyList<ProcessSnapshot> currentSnapshots,
        CancellationToken cancellationToken = default);
}
