using System;

namespace NeuralTask.Core.Models;

/// <summary>
/// Immutable, allocation-free composite cache key for thread-safe heuristic results,
/// robustly verifying process identity across PID recycling and execution path changes.
/// </summary>
public readonly record struct HeuristicCacheKey : IEquatable<HeuristicCacheKey>
{
    public int Pid { get; }
    public string ProcessName { get; }
    public DateTimeOffset? StartTime { get; }
    public string? ExecutablePath { get; }

    public HeuristicCacheKey(ProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Pid = snapshot.Pid;
        ProcessName = (snapshot.Name ?? string.Empty).ToLowerInvariant();
        StartTime = snapshot.StartTime;
        ExecutablePath = snapshot.ExecutablePath?.ToLowerInvariant();
    }

    public HeuristicCacheKey(ProcessIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        Pid = identity.Pid;
        ProcessName = (identity.ProcessName ?? string.Empty).ToLowerInvariant();
        StartTime = identity.StartTime;
        ExecutablePath = identity.ExecutablePath?.ToLowerInvariant();
    }

    public HeuristicCacheKey(int pid, string processName, DateTimeOffset? startTime, string? executablePath)
    {
        Pid = pid;
        ProcessName = (processName ?? string.Empty).ToLowerInvariant();
        StartTime = startTime;
        ExecutablePath = executablePath?.ToLowerInvariant();
    }

    public bool Equals(HeuristicCacheKey other)
    {
        return Pid == other.Pid &&
               string.Equals(ProcessName, other.ProcessName, StringComparison.Ordinal) &&
               Nullable.Equals(StartTime, other.StartTime) &&
               string.Equals(ExecutablePath, other.ExecutablePath, StringComparison.Ordinal);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Pid, ProcessName, StartTime, ExecutablePath);
    }
}
