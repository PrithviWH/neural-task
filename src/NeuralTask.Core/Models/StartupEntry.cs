using System;

namespace NeuralTask.Core.Models;

/// <summary>
/// Explicit categorization of startup-entry mechanisms across Windows NT.
/// </summary>
public enum StartupSourceType
{
    RegistryRunLocalMachine,
    RegistryRunCurrentUser,
    StartupFolderLocalMachine,
    StartupFolderCurrentUser,
    ScheduledTask,
    OtherUnsupported,

    // Backward compatibility aliases
    StartupFolderUser = StartupFolderCurrentUser,
    StartupFolderCommon = StartupFolderLocalMachine
}

/// <summary>
/// Represents an enumerated Windows startup entry across Registry, Startup folders, and WMI providers.
/// Explicitly separates target binary paths, containing directories, registry keys, and arguments.
/// </summary>
public class StartupEntry
{
    public string Id { get; }
    public string Name { get; }
    public string Command { get; set; }
    public string? TargetPath { get; set; }
    public string? ExecutablePath
    {
        get => TargetPath;
        set => TargetPath = value;
    }
    public string Location { get; set; }
    public string? ContainingDirectory { get; set; }
    public string? RegistryKeyPath { get; set; }
    public string? FilePath { get; set; }
    public StartupSourceType SourceType { get; set; }
    public bool IsEnabled { get; set; }
    public bool Is32BitRegistry { get; set; }
    public string? Arguments { get; set; }
    public int? AssociatedPid { get; set; }
    public StartupScoreBreakdown? Score { get; set; }

    public StartupEntry(
        string id,
        string name,
        string command,
        string? executablePath,
        string location,
        StartupSourceType sourceType,
        bool isEnabled,
        int? associatedPid = null,
        StartupScoreBreakdown? score = null,
        string? filePath = null,
        string? containingDirectory = null,
        string? registryKeyPath = null,
        string? arguments = null,
        bool is32BitRegistry = false)
    {
        Id = id;
        Name = name;
        Command = command;
        TargetPath = executablePath;
        Location = location;
        SourceType = sourceType;
        IsEnabled = isEnabled;
        AssociatedPid = associatedPid;
        Score = score;
        ContainingDirectory = containingDirectory;
        RegistryKeyPath = registryKeyPath;
        Arguments = arguments;
        Is32BitRegistry = is32BitRegistry;

        // Auto-assign FilePath for Startup folder entries if not explicitly provided
        FilePath = filePath ?? ((sourceType == StartupSourceType.StartupFolderCurrentUser || sourceType == StartupSourceType.StartupFolderLocalMachine) ? (!string.IsNullOrEmpty(command) ? command : location) : null);
    }
}
