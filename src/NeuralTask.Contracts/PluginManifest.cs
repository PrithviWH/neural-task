using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace NeuralTask.Contracts;

/// <summary>
/// Immutable manifest describing an extension plugin package.
/// Defined in plugin.json within the plugin's root folder.
/// </summary>
public class PluginManifest
{
    /// <summary>
    /// Unique lowercase identifier for the plugin (e.g. "gpu-monitor").
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Human-readable display name of the plugin.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Semantic version of the plugin (e.g. "1.0.0").
    /// </summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// Publisher or vendor identity (e.g. "NeuralTask Core Team", "Acme Telemetry").
    /// </summary>
    [JsonPropertyName("publisher")]
    public string Publisher { get; set; } = string.Empty;

    /// <summary>
    /// File name of the entry assembly relative to the manifest directory (e.g. "NeuralTask.Plugins.Gpu.dll").
    /// Path traversal outside the plugin root is forbidden.
    /// </summary>
    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = string.Empty;

    /// <summary>
    /// Optional summary or description of the plugin's features.
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>
    /// Declared permission scopes required by the plugin (e.g. "SystemMetrics", "HardwareCounters").
    /// </summary>
    [JsonPropertyName("requiredPermissions")]
    public List<string> RequiredPermissions { get; set; } = new();

    /// <summary>
    /// Minimum compatible NeuralTask host version (e.g. "1.0.0").
    /// </summary>
    [JsonPropertyName("targetNeuralTaskVersion")]
    public string TargetNeuralTaskVersion { get; set; } = "1.0.0";

    /// <summary>
    /// Cryptographic SHA-256 hash (in hexadecimal) of the entry assembly binary to detect modification/tampering.
    /// </summary>
    [JsonPropertyName("expectedSha256")]
    public string? ExpectedSha256 { get; set; }

    /// <summary>
    /// Optional Authenticode certificate thumbprint of the signing publisher.
    /// </summary>
    [JsonPropertyName("signatureThumbprint")]
    public string? SignatureThumbprint { get; set; }

    /// <summary>
    /// Whether this plugin's digital signature has been verified.
    /// </summary>
    [JsonPropertyName("isSigned")]
    public bool IsSigned { get; set; }
}
