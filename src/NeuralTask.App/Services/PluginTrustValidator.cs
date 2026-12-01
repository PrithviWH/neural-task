using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Implementation of <see cref="IPluginTrustValidator"/>.
/// Evaluates manifest integrity, validates SHA-256 assembly hashes, and enforces user approvals.
/// </summary>
public class PluginTrustValidator : IPluginTrustValidator
{
    private readonly IPluginApprovalStore _approvalStore;
    private readonly HashSet<string> _trustedAllowlist;

    public IReadOnlySet<string> TrustedAllowlist => _trustedAllowlist;

    public PluginTrustValidator(
        IPluginApprovalStore? approvalStore = null,
        IEnumerable<string>? trustedAllowlist = null)
    {
        _approvalStore = approvalStore ?? new FilePluginApprovalStore();
        _trustedAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // First-party verified plugins included by default
        _trustedAllowlist.Add("gpu-monitor");

        if (trustedAllowlist != null)
        {
            foreach (var id in trustedAllowlist)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    _trustedAllowlist.Add(id.Trim());
                }
            }
        }
    }

    public PluginTrustEvaluation EvaluateTrust(PluginManifest manifest, string pluginDirectory)
    {
        // 1. Validate manifest schema and bounds
        var manifestResult = PluginManifestValidator.Validate(manifest);
        if (!manifestResult.IsValid)
        {
            return new PluginTrustEvaluation(
                PluginTrustLevel.Unverified,
                CanExecute: false,
                Sha256Hash: null,
                Message: $"Manifest rejected: {manifestResult.ErrorMessage}");
        }

        // 2. Locate entry assembly
        var assemblyPath = Path.Combine(pluginDirectory, manifest.EntryAssembly);
        if (!File.Exists(assemblyPath))
        {
            return new PluginTrustEvaluation(
                PluginTrustLevel.Unverified,
                CanExecute: false,
                Sha256Hash: null,
                Message: $"Entry assembly '{manifest.EntryAssembly}' was not found in plugin directory.");
        }

        // 3. Compute entry assembly SHA-256 hash
        string actualHash;
        try
        {
            actualHash = ComputeAssemblyHash(assemblyPath);
        }
        catch (Exception ex)
        {
            return new PluginTrustEvaluation(
                PluginTrustLevel.Unverified,
                CanExecute: false,
                Sha256Hash: null,
                Message: $"Failed to compute assembly hash: {ex.Message}");
        }

        // 4. Verify binary integrity if ExpectedSha256 is present in manifest
        if (!string.IsNullOrWhiteSpace(manifest.ExpectedSha256))
        {
            if (!string.Equals(actualHash, manifest.ExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new PluginTrustEvaluation(
                    PluginTrustLevel.Tampered,
                    CanExecute: false,
                    Sha256Hash: actualHash,
                    Message: $"Integrity violation: Entry assembly hash mismatch. Expected '{manifest.ExpectedSha256}', computed '{actualHash}'. The binary may have been modified or corrupted.");
            }
        }

        // 5. Check immutable trusted system allowlist
        if (_trustedAllowlist.Contains(manifest.Id))
        {
            return new PluginTrustEvaluation(
                PluginTrustLevel.Trusted,
                CanExecute: true,
                Sha256Hash: actualHash,
                Message: "Plugin is verified on the trusted platform allowlist.");
        }

        // 6. Check explicit user approval store
        if (_approvalStore.IsApproved(manifest.Id))
        {
            return new PluginTrustEvaluation(
                PluginTrustLevel.Approved,
                CanExecute: true,
                Sha256Hash: actualHash,
                Message: "Plugin is explicitly approved by the user.");
        }

        // 7. Otherwise unverified - execution prohibited
        return new PluginTrustEvaluation(
            PluginTrustLevel.Unverified,
            CanExecute: false,
            Sha256Hash: actualHash,
            Message: "Plugin requires explicit user approval before execution.");
    }

    public string ComputeAssemblyHash(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var sha256 = SHA256.Create();
        var bytes = sha256.ComputeHash(stream);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
