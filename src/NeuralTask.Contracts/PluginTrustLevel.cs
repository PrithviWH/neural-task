namespace NeuralTask.Contracts;

/// <summary>
/// Cryptographic and administrative trust status of a NeuralTask extension plugin.
/// </summary>
public enum PluginTrustLevel
{
    /// <summary>
    /// Plugin has been discovered in the plugins directory but has not yet been reviewed or approved
    /// by the user, and is not on the trusted system allowlist. In-process execution is blocked.
    /// </summary>
    Unverified = 0,

    /// <summary>
    /// User has explicitly approved this plugin via the trust management prompt or configuration.
    /// </summary>
    Approved = 1,

    /// <summary>
    /// Plugin is cryptographically signed by a trusted publisher or is registered on the host's
    /// immutable first-party allowlist.
    /// </summary>
    Trusted = 2,

    /// <summary>
    /// Plugin binary SHA-256 hash or signature does not match manifest records.
    /// The plugin is flagged as potentially compromised and execution is strictly prohibited.
    /// </summary>
    Tampered = 3
}
