using System;
using System.Collections.Generic;
using System.Text.Json;
using NeuralTask.Core.Services;
using NeuralTask.Theming;

namespace NeuralTask.App.Services;

/// <summary>
/// Centralized validator, migrator, and field-by-field recovery engine for NeuralTask application settings.
/// Prevents corrupted or malicious JSON settings from crashing application startup or causing unbounded loops.
/// </summary>
public static class SettingsValidator
{
    /// <summary>
    /// Validates an AppSettings instance, clamping numeric bounds and replacing invalid enums or strings with safe defaults.
    /// </summary>
    public static AppSettings ValidateAndSanitize(AppSettings input, out List<string> issues)
    {
        ArgumentNullException.ThrowIfNull(input);
        issues = new List<string>();

        var theme = SanitizeTheme(input.Theme, out bool themeCorrected);
        if (themeCorrected)
        {
            issues.Add($"Theme '{input.Theme}' is invalid. Reset to default '{theme}'.");
        }

        var refreshInterval = SanitizeRefreshInterval(input.RefreshIntervalMs, out bool intervalCorrected);
        if (intervalCorrected)
        {
            issues.Add($"RefreshIntervalMs {input.RefreshIntervalMs} out of valid bounds [{AppSettings.MinRefreshIntervalMs}..{AppSettings.MaxRefreshIntervalMs}]. Reset to default {refreshInterval}.");
        }

        var trayMetric = SanitizeTrayIconMetric(input.TrayIconMetric, out bool metricCorrected);
        if (metricCorrected)
        {
            issues.Add($"TrayIconMetric '{input.TrayIconMetric}' is invalid. Reset to default '{trayMetric}'.");
        }

        var sensitivity = SanitizeHeuristicSensitivity(input.HeuristicSensitivity, out bool sensCorrected);
        if (sensCorrected)
        {
            issues.Add($"HeuristicSensitivity '{input.HeuristicSensitivity}' is invalid. Reset to default '{sensitivity}'.");
        }

        var retention = SanitizeHistoryRetention(input.HistoryRetentionMinutes, out bool retCorrected);
        if (retCorrected)
        {
            issues.Add($"HistoryRetentionMinutes {input.HistoryRetentionMinutes} out of valid bounds [{AppSettings.MinHistoryRetentionMinutes}..{AppSettings.MaxHistoryRetentionMinutes}]. Reset to default {retention}.");
        }

        int schemaVersion = input.SchemaVersion;
        if (schemaVersion < AppSettings.CurrentSchemaVersion)
        {
            issues.Add($"SchemaVersion {schemaVersion} upgraded to current schema version {AppSettings.CurrentSchemaVersion}.");
            schemaVersion = AppSettings.CurrentSchemaVersion;
        }
        else if (schemaVersion > AppSettings.CurrentSchemaVersion)
        {
            issues.Add($"Future SchemaVersion {schemaVersion} clamped to supported version {AppSettings.CurrentSchemaVersion}.");
            schemaVersion = AppSettings.CurrentSchemaVersion;
        }

        return new AppSettings(
            Theme: theme,
            RefreshIntervalMs: refreshInterval,
            IsAmbientAnimationEnabled: input.IsAmbientAnimationEnabled,
            IsMinimizeToTrayEnabled: input.IsMinimizeToTrayEnabled,
            TrayIconMetric: trayMetric,
            HeuristicSensitivity: sensitivity,
            HistoryRetentionMinutes: retention,
            IsHistoryPersistenceEnabled: input.IsHistoryPersistenceEnabled,
            SchemaVersion: schemaVersion
        );
    }

    public static int SanitizeRefreshInterval(int intervalMs, out bool corrected)
    {
        if (intervalMs < AppSettings.MinRefreshIntervalMs || intervalMs > AppSettings.MaxRefreshIntervalMs)
        {
            corrected = true;
            return AppSettings.DefaultRefreshIntervalMs;
        }
        corrected = false;
        return intervalMs;
    }

    public static int SanitizeRefreshInterval(int intervalMs) =>
        SanitizeRefreshInterval(intervalMs, out _);

    public static int SanitizeHistoryRetention(int minutes, out bool corrected)
    {
        if (minutes < AppSettings.MinHistoryRetentionMinutes || minutes > AppSettings.MaxHistoryRetentionMinutes)
        {
            corrected = true;
            return AppSettings.DefaultHistoryRetentionMinutes;
        }
        corrected = false;
        return minutes;
    }

    public static int SanitizeHistoryRetention(int minutes) =>
        SanitizeHistoryRetention(minutes, out _);

    public static ThemeMode SanitizeTheme(ThemeMode theme, out bool corrected)
    {
        if (!Enum.IsDefined(typeof(ThemeMode), theme))
        {
            corrected = true;
            return ThemeMode.Dark;
        }
        corrected = false;
        return theme;
    }

    public static HeuristicSensitivity SanitizeHeuristicSensitivity(HeuristicSensitivity sensitivity, out bool corrected)
    {
        if (!Enum.IsDefined(typeof(HeuristicSensitivity), sensitivity))
        {
            corrected = true;
            return HeuristicSensitivity.Conservative;
        }
        corrected = false;
        return sensitivity;
    }

    public static string SanitizeTrayIconMetric(string? metric, out bool corrected)
    {
        if (string.Equals(metric, "CPU", StringComparison.OrdinalIgnoreCase))
        {
            corrected = false;
            return "CPU";
        }
        if (string.Equals(metric, "RAM", StringComparison.OrdinalIgnoreCase))
        {
            corrected = false;
            return "RAM";
        }
        corrected = true;
        return "CPU";
    }

    /// <summary>
    /// Performs field-by-field JSON deserialization and recovery.
    /// Preserves all valid fields while replacing invalid fields with defaults.
    /// Handles empty files, invalid JSON syntax, unknown fields, unknown enums, and schema migrations.
    /// </summary>
    public static AppSettings DeserializeAndRecover(
        string? json,
        out List<string> recoveryActions,
        out bool requiresBackup)
    {
        recoveryActions = new List<string>();
        requiresBackup = false;

        if (string.IsNullOrWhiteSpace(json))
        {
            recoveryActions.Add("Settings content is empty or whitespace. Falling back to default settings.");
            return new AppSettings();
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            recoveryActions.Add($"Malformed JSON syntax detected: {ex.Message}. Creating backup and falling back to default settings.");
            requiresBackup = true;
            return new AppSettings();
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                recoveryActions.Add("JSON root element is not an object. Creating backup and falling back to default settings.");
                requiresBackup = true;
                return new AppSettings();
            }

            // 1. Schema version and migration detection
            int schemaVersion = AppSettings.CurrentSchemaVersion;
            if (root.TryGetProperty("SchemaVersion", out var versionProp) &&
                versionProp.ValueKind == JsonValueKind.Number &&
                versionProp.TryGetInt32(out var fileVersion))
            {
                if (fileVersion < AppSettings.CurrentSchemaVersion)
                {
                    recoveryActions.Add($"Migrating settings from schema v{fileVersion} to v{AppSettings.CurrentSchemaVersion}.");
                    schemaVersion = AppSettings.CurrentSchemaVersion;
                }
                else if (fileVersion > AppSettings.CurrentSchemaVersion)
                {
                    recoveryActions.Add($"Future unsupported schema v{fileVersion} detected (supported: v{AppSettings.CurrentSchemaVersion}). Creating backup, salvaging valid settings, and resetting schema version.");
                    requiresBackup = true;
                    schemaVersion = AppSettings.CurrentSchemaVersion;
                }
                else
                {
                    schemaVersion = fileVersion;
                }
            }
            else
            {
                recoveryActions.Add($"Legacy unversioned settings detected. Migrating to schema v{AppSettings.CurrentSchemaVersion}.");
                schemaVersion = AppSettings.CurrentSchemaVersion;
            }

            // 2. Theme (String or Integer)
            ThemeMode theme = ThemeMode.Dark;
            if (root.TryGetProperty("Theme", out var themeProp))
            {
                if (themeProp.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<ThemeMode>(themeProp.GetString(), ignoreCase: true, out var parsedTheme) &&
                    Enum.IsDefined(typeof(ThemeMode), parsedTheme))
                {
                    theme = parsedTheme;
                }
                else if (themeProp.ValueKind == JsonValueKind.Number &&
                         themeProp.TryGetInt32(out var themeInt) &&
                         Enum.IsDefined(typeof(ThemeMode), (ThemeMode)themeInt))
                {
                    theme = (ThemeMode)themeInt;
                }
                else
                {
                    recoveryActions.Add($"Invalid or unknown enum value for 'Theme' ('{themeProp}'). Reset to default '{theme}'.");
                }
            }

            // 3. RefreshIntervalMs
            int refreshIntervalMs = AppSettings.DefaultRefreshIntervalMs;
            if (root.TryGetProperty("RefreshIntervalMs", out var intervalProp))
            {
                if (intervalProp.ValueKind == JsonValueKind.Number && intervalProp.TryGetInt32(out var intervalVal))
                {
                    if (intervalVal >= AppSettings.MinRefreshIntervalMs && intervalVal <= AppSettings.MaxRefreshIntervalMs)
                    {
                        refreshIntervalMs = intervalVal;
                    }
                    else
                    {
                        recoveryActions.Add($"'RefreshIntervalMs' value {intervalVal} out of allowed bounds [{AppSettings.MinRefreshIntervalMs}..{AppSettings.MaxRefreshIntervalMs}]. Reset to default {AppSettings.DefaultRefreshIntervalMs}.");
                    }
                }
                else
                {
                    recoveryActions.Add($"Invalid data type for 'RefreshIntervalMs'. Reset to default {AppSettings.DefaultRefreshIntervalMs}.");
                }
            }

            // 4. IsAmbientAnimationEnabled
            bool isAmbient = true;
            if (root.TryGetProperty("IsAmbientAnimationEnabled", out var ambientProp))
            {
                if (ambientProp.ValueKind == JsonValueKind.True || ambientProp.ValueKind == JsonValueKind.False)
                {
                    isAmbient = ambientProp.GetBoolean();
                }
                else
                {
                    recoveryActions.Add("Invalid data type for 'IsAmbientAnimationEnabled'. Reset to default true.");
                }
            }

            // 5. IsMinimizeToTrayEnabled
            bool isMinimize = true;
            if (root.TryGetProperty("IsMinimizeToTrayEnabled", out var minProp))
            {
                if (minProp.ValueKind == JsonValueKind.True || minProp.ValueKind == JsonValueKind.False)
                {
                    isMinimize = minProp.GetBoolean();
                }
                else
                {
                    recoveryActions.Add("Invalid data type for 'IsMinimizeToTrayEnabled'. Reset to default true.");
                }
            }

            // 6. TrayIconMetric
            string trayMetric = "CPU";
            if (root.TryGetProperty("TrayIconMetric", out var metricProp))
            {
                if (metricProp.ValueKind == JsonValueKind.String)
                {
                    var metricStr = metricProp.GetString();
                    if (metricStr != null && (string.Equals(metricStr, "CPU", StringComparison.OrdinalIgnoreCase) ||
                                              string.Equals(metricStr, "RAM", StringComparison.OrdinalIgnoreCase)))
                    {
                        trayMetric = metricStr.ToUpperInvariant();
                    }
                    else
                    {
                        recoveryActions.Add($"Invalid value for 'TrayIconMetric' ('{metricStr}'). Reset to default 'CPU'.");
                    }
                }
                else
                {
                    recoveryActions.Add("Invalid data type for 'TrayIconMetric'. Reset to default 'CPU'.");
                }
            }

            // 7. HeuristicSensitivity
            HeuristicSensitivity sensitivity = HeuristicSensitivity.Conservative;
            if (root.TryGetProperty("HeuristicSensitivity", out var sensProp))
            {
                if (sensProp.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<HeuristicSensitivity>(sensProp.GetString(), ignoreCase: true, out var parsedSens) &&
                    Enum.IsDefined(typeof(HeuristicSensitivity), parsedSens))
                {
                    sensitivity = parsedSens;
                }
                else if (sensProp.ValueKind == JsonValueKind.Number &&
                         sensProp.TryGetInt32(out var sensInt) &&
                         Enum.IsDefined(typeof(HeuristicSensitivity), (HeuristicSensitivity)sensInt))
                {
                    sensitivity = (HeuristicSensitivity)sensInt;
                }
                else
                {
                    recoveryActions.Add($"Invalid or unknown enum value for 'HeuristicSensitivity' ('{sensProp}'). Reset to default '{sensitivity}'.");
                }
            }

            // 8. HistoryRetentionMinutes
            int retentionMinutes = AppSettings.DefaultHistoryRetentionMinutes;
            if (root.TryGetProperty("HistoryRetentionMinutes", out var retProp))
            {
                if (retProp.ValueKind == JsonValueKind.Number && retProp.TryGetInt32(out var retVal))
                {
                    if (retVal >= AppSettings.MinHistoryRetentionMinutes && retVal <= AppSettings.MaxHistoryRetentionMinutes)
                    {
                        retentionMinutes = retVal;
                    }
                    else
                    {
                        recoveryActions.Add($"'HistoryRetentionMinutes' value {retVal} out of allowed bounds [{AppSettings.MinHistoryRetentionMinutes}..{AppSettings.MaxHistoryRetentionMinutes}]. Reset to default {AppSettings.DefaultHistoryRetentionMinutes}.");
                    }
                }
                else
                {
                    recoveryActions.Add($"Invalid data type for 'HistoryRetentionMinutes'. Reset to default {AppSettings.DefaultHistoryRetentionMinutes}.");
                }
            }

            // 9. IsHistoryPersistenceEnabled
            bool isHistoryPersistence = false;
            if (root.TryGetProperty("IsHistoryPersistenceEnabled", out var histPersistProp))
            {
                if (histPersistProp.ValueKind == JsonValueKind.True || histPersistProp.ValueKind == JsonValueKind.False)
                {
                    isHistoryPersistence = histPersistProp.GetBoolean();
                }
                else
                {
                    recoveryActions.Add("Invalid data type for 'IsHistoryPersistenceEnabled'. Reset to default false.");
                }
            }

            return new AppSettings(
                Theme: theme,
                RefreshIntervalMs: refreshIntervalMs,
                IsAmbientAnimationEnabled: isAmbient,
                IsMinimizeToTrayEnabled: isMinimize,
                TrayIconMetric: trayMetric,
                HeuristicSensitivity: sensitivity,
                HistoryRetentionMinutes: retentionMinutes,
                IsHistoryPersistenceEnabled: isHistoryPersistence,
                SchemaVersion: schemaVersion
            );
        }
    }
}
