using System;
using NeuralTask.Theming;

namespace NeuralTask.App.Services;

public record AppSettings(
    ThemeMode Theme = ThemeMode.Dark,
    int RefreshIntervalMs = AppSettings.DefaultRefreshIntervalMs,
    bool IsAmbientAnimationEnabled = true,
    bool IsMinimizeToTrayEnabled = true,
    string TrayIconMetric = "CPU",
    NeuralTask.Core.Services.HeuristicSensitivity HeuristicSensitivity = NeuralTask.Core.Services.HeuristicSensitivity.Conservative,
    int HistoryRetentionMinutes = AppSettings.DefaultHistoryRetentionMinutes,
    bool IsHistoryPersistenceEnabled = false,
    int SchemaVersion = AppSettings.CurrentSchemaVersion
)
{
    public const int CurrentSchemaVersion = 2;

    public const int MinRefreshIntervalMs = 250;
    public const int MaxRefreshIntervalMs = 60_000;
    public const int DefaultRefreshIntervalMs = 1000;

    public const int MinHistoryRetentionMinutes = 1;
    public const int MaxHistoryRetentionMinutes = 120;
    public const int DefaultHistoryRetentionMinutes = 30;
}

public interface ISettingsService
{
    AppSettings CurrentSettings { get; }
    void SaveSettings(AppSettings settings);
    event EventHandler<AppSettings>? SettingsChanged;
}
