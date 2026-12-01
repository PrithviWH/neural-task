using System.Collections.Generic;

namespace NeuralTask.App.Services;

/// <summary>
/// Persistent store managing user-approved plugin identities.
/// Enforces explicit user consent before untrusted external plugins execute.
/// </summary>
public interface IPluginApprovalStore
{
    /// <summary>
    /// Checks whether the user has explicitly approved the specified plugin.
    /// </summary>
    bool IsApproved(string pluginId);

    /// <summary>
    /// Records user approval for the specified plugin.
    /// </summary>
    void Approve(string pluginId);

    /// <summary>
    /// Revokes approval for the specified plugin.
    /// </summary>
    void Revoke(string pluginId);

    /// <summary>
    /// Retrieves all currently approved plugin identifiers.
    /// </summary>
    IReadOnlySet<string> GetApprovedPluginIds();
}
