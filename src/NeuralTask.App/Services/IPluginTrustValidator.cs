using System.Collections.Generic;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Result of evaluating the cryptographic and administrative trust of a plugin package.
/// </summary>
public record PluginTrustEvaluation(
    PluginTrustLevel TrustLevel,
    bool CanExecute,
    string? Sha256Hash,
    string? Message);

/// <summary>
/// Service contract for validating plugin manifests, verifying assembly integrity hashes,
/// and assessing trust against allowlists and user approval stores.
/// </summary>
public interface IPluginTrustValidator
{
    /// <summary>
    /// Set of plugin identifiers officially trusted by the host platform without requiring separate user approval.
    /// </summary>
    IReadOnlySet<string> TrustedAllowlist { get; }

    /// <summary>
    /// Evaluates the trust status of a plugin based on its manifest, binary hash, and approval records.
    /// </summary>
    PluginTrustEvaluation EvaluateTrust(PluginManifest manifest, string pluginDirectory);

    /// <summary>
    /// Computes the cryptographic SHA-256 hash of the specified assembly file in lowercase hexadecimal.
    /// </summary>
    string ComputeAssemblyHash(string assemblyPath);
}
