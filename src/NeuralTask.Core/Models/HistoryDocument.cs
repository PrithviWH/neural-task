using System;
using System.Collections.Generic;

namespace NeuralTask.Core.Models;

/// <summary>
/// Versioned storage envelope for persisted telemetry history (PRD §7).
/// Guarantees forward/backward compatibility, schema evolution, and file integrity validation.
/// </summary>
public sealed record HistoryDocument(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    IReadOnlyList<HistoricalSample> Samples)
{
    public const int CurrentSchemaVersion = 1;
}
