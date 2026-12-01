namespace NeuralTask.Core.Models;

/// <summary>
/// Provenance of the startup impact score calculation (PRD §8.3 &amp; §11).
/// Explicitly distinguishes authoritative kernel measurements from live sampling estimates
/// and static heuristic estimates.
/// </summary>
public enum StartupScoreOrigin
{
    /// <summary>
    /// Measured directly from high-fidelity ETW kernel boot trace instrumentation.
    /// </summary>
    Measured = 0,

    /// <summary>
    /// Estimated from active process sampling or static binary footprint complexity heuristics.
    /// </summary>
    Estimated = 1,

    /// <summary>
    /// Telemetry and target data are unavailable (e.g. target binary missing or unresolvable).
    /// </summary>
    Unavailable = 2
}

/// <summary>
/// Confidence level of the assigned startup impact score.
/// </summary>
public enum StartupScoreConfidence
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3
}
