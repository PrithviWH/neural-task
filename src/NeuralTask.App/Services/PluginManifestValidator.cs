using System;
using System.IO;
using System.Text.RegularExpressions;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Validates <see cref="PluginManifest"/> integrity and schema rules.
/// Rejects malformed, incomplete, or hazardous plugin manifests.
/// </summary>
public static class PluginManifestValidator
{
    private static readonly Regex PluginIdRegex = new("^[a-z0-9-_]{2,64}$", RegexOptions.Compiled);
    private static readonly Regex SemVerRegex = new(@"^\d+\.\d+(\.\d+)?(-[a-zA-Z0-9.]+)?$", RegexOptions.Compiled);

    public record ValidationResult(bool IsValid, string? ErrorMessage)
    {
        public static ValidationResult Success() => new(true, null);
        public static ValidationResult Fail(string error) => new(false, error);
    }

    /// <summary>
    /// Validates all required fields and invariants of a <see cref="PluginManifest"/>.
    /// </summary>
    public static ValidationResult Validate(PluginManifest? manifest)
    {
        if (manifest == null)
        {
            return ValidationResult.Fail("Manifest cannot be null.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Id))
        {
            return ValidationResult.Fail("Plugin manifest 'id' is required.");
        }

        if (!PluginIdRegex.IsMatch(manifest.Id))
        {
            return ValidationResult.Fail($"Plugin 'id' '{manifest.Id}' is invalid. Must be 2-64 lowercase alphanumeric, dash, or underscore characters.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            return ValidationResult.Fail("Plugin manifest 'name' is required.");
        }

        if (manifest.Name.Length > 100)
        {
            return ValidationResult.Fail("Plugin 'name' exceeds maximum length of 100 characters.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Version))
        {
            return ValidationResult.Fail("Plugin manifest 'version' is required.");
        }

        if (!SemVerRegex.IsMatch(manifest.Version))
        {
            return ValidationResult.Fail($"Plugin version '{manifest.Version}' does not follow semantic versioning.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Publisher))
        {
            return ValidationResult.Fail("Plugin manifest 'publisher' is required.");
        }

        if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
        {
            return ValidationResult.Fail("Plugin manifest 'entryAssembly' is required.");
        }

        if (!manifest.EntryAssembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Fail($"Plugin entry assembly '{manifest.EntryAssembly}' must end with .dll extension.");
        }

        // Prevent path traversal
        if (manifest.EntryAssembly.Contains("..") ||
            manifest.EntryAssembly.Contains('/') ||
            manifest.EntryAssembly.Contains('\\') ||
            Path.IsPathRooted(manifest.EntryAssembly))
        {
            return ValidationResult.Fail($"Plugin entry assembly '{manifest.EntryAssembly}' contains illegal path characters or attempts directory traversal.");
        }

        if (string.IsNullOrWhiteSpace(manifest.TargetNeuralTaskVersion))
        {
            return ValidationResult.Fail("Plugin manifest 'targetNeuralTaskVersion' is required.");
        }

        return ValidationResult.Success();
    }
}
