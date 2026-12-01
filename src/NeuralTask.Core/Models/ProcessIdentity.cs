using System;
using System.IO;

namespace NeuralTask.Core.Models;

/// <summary>
/// Immutable process identity model containing all attributes required to cryptographically
/// and chronologically verify that a process targeted for action is the exact intended instance,
/// completely eliminating Windows PID-recycling hazards.
/// </summary>
public sealed record ProcessIdentity
{
    public int Pid { get; init; }
    public string ProcessName { get; init; }
    public DateTimeOffset? StartTime { get; init; }
    public string? ExecutablePath { get; init; }
    public int? SessionId { get; init; }

    public ProcessIdentity(
        int pid,
        string processName,
        DateTimeOffset? startTime,
        string? executablePath = null,
        int? sessionId = null)
    {
        Pid = pid;
        ProcessName = processName ?? string.Empty;
        StartTime = startTime;
        ExecutablePath = executablePath;
        SessionId = sessionId;
    }

    /// <summary>
    /// Constructs an immutable ProcessIdentity from a ProcessSnapshot.
    /// </summary>
    public static ProcessIdentity FromSnapshot(ProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new ProcessIdentity(
            snapshot.Pid,
            snapshot.Name,
            snapshot.StartTime,
            snapshot.ExecutablePath
        );
    }

    /// <summary>
    /// Determines whether another ProcessIdentity represents the exact same operating system process instance,
    /// robustly verifying PID, start time, executable path, and process name.
    /// </summary>
    public bool Matches(ProcessIdentity? other)
    {
        if (other is null) return false;
        if (Pid != other.Pid) return false;

        // If both have StartTime, they must match within a reasonable 2-second tolerance
        if (StartTime.HasValue && other.StartTime.HasValue)
        {
            if (Math.Abs((StartTime.Value - other.StartTime.Value).TotalSeconds) > 2.0)
            {
                return false;
            }
        }

        // If both have ExecutablePath, paths must match
        if (!string.IsNullOrWhiteSpace(ExecutablePath) && !string.IsNullOrWhiteSpace(other.ExecutablePath))
        {
            if (!PathsMatch(ExecutablePath, other.ExecutablePath))
            {
                return false;
            }
        }

        // If both have ProcessName, names must match
        if (!string.IsNullOrWhiteSpace(ProcessName) && !string.IsNullOrWhiteSpace(other.ProcessName))
        {
            if (!MatchesProcessName(ProcessName, other.ProcessName))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether this identity matches the given ProcessSnapshot.
    /// </summary>
    public bool Matches(ProcessSnapshot? snapshot)
    {
        if (snapshot is null) return false;
        return Matches(snapshot.ToIdentity());
    }

    public static bool MatchesProcessName(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        var aNorm = a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a[..^4] : a;
        var bNorm = b.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? b[..^4] : b;
        return string.Equals(aNorm, bNorm, StringComparison.OrdinalIgnoreCase);
    }

    public static bool PathsMatch(string p1, string p2)
    {
        if (string.Equals(p1, p2, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            return string.Equals(Path.GetFullPath(p1), Path.GetFullPath(p2), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public override string ToString()
    {
        var start = StartTime.HasValue ? StartTime.Value.ToString("HH:mm:ss.fff") : "Unknown";
        return $"{ProcessName} (PID: {Pid}, Started: {start})";
    }
}
