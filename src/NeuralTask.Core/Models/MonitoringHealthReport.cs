using System;

namespace NeuralTask.Core.Models;

/// <summary>
/// Immutable snapshot describing the live health, staleness, and operational integrity
/// of the process monitoring subsystem.
/// </summary>
public sealed record MonitoringHealthReport(
    MonitoringHealthState State,
    DateTimeOffset? LastSuccessTimestamp,
    DateTimeOffset? LastFailureTimestamp,
    int ConsecutiveFailureCount,
    string? LastErrorCategory,
    bool IsStale,
    string StatusSummary)
{
    public static MonitoringHealthReport CreateInitial() =>
        new(MonitoringHealthState.Starting, null, null, 0, null, false, "Initializing telemetry monitor...");

    public static MonitoringHealthReport CreateStopped() =>
        new(MonitoringHealthState.Stopped, null, null, 0, null, false, "Monitoring stopped");
}
