using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace NeuralTask.App.Services;

public class JsonSettingsService : ISettingsService
{
    private readonly string _filePath;
    private AppSettings _currentSettings;
    private readonly object _lock = new();

    public AppSettings CurrentSettings
    {
        get
        {
            lock (_lock)
            {
                return _currentSettings;
            }
        }
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public JsonSettingsService(string? customPath = null)
    {
        if (customPath != null)
        {
            _filePath = customPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(appData, "NeuralTask");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "settings.json");
        }

        _currentSettings = LoadSettings();
    }

    private AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var fileInfo = new FileInfo(_filePath);
                if (fileInfo.Length == 0)
                {
                    Trace.TraceInformation("Settings file is empty (0 bytes). Recovering with default settings.");
                    return new AppSettings();
                }

                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    Trace.TraceInformation("Settings file contains only whitespace. Recovering with default settings.");
                    return new AppSettings();
                }

                var settings = SettingsValidator.DeserializeAndRecover(
                    json,
                    out var recoveryActions,
                    out bool requiresBackup);

                if (requiresBackup)
                {
                    BackupCorruptedFile(_filePath, string.Join("; ", recoveryActions));
                }

                foreach (var action in recoveryActions)
                {
                    Trace.TraceWarning($"[Settings Recovery] {action}");
                }

                return settings;
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Critical error reading settings file '{_filePath}'. Recovering with default settings: {ex.Message}");
            BackupCorruptedFile(_filePath, ex.Message);
        }

        return new AppSettings();
    }

    private static void BackupCorruptedFile(string filePath, string reason)
    {
        try
        {
            if (!File.Exists(filePath)) return;

            var standardBackupPath = $"{filePath}.bak";
            File.Copy(filePath, standardBackupPath, overwrite: true);

            var dir = Path.GetDirectoryName(filePath);
            var fileName = Path.GetFileName(filePath);
            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");

            if (!string.IsNullOrEmpty(dir))
            {
                var timestampedPath = Path.Combine(dir, $"{fileName}.corrupted_{timestamp}.bak");
                File.Copy(filePath, timestampedPath, overwrite: true);
            }

            Trace.TraceWarning($"Corrupted or incompatible settings file backed up to '{standardBackupPath}'. Reason: {reason}");
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Failed to create backup of corrupted settings file: {ex.Message}");
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var sanitized = SettingsValidator.ValidateAndSanitize(settings, out var validationIssues);
        foreach (var issue in validationIssues)
        {
            Trace.TraceWarning($"[Settings PreSave] {issue}");
        }

        lock (_lock)
        {
            _currentSettings = sanitized;
            try
            {
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var tempPath = $"{_filePath}.tmp";
                var json = JsonSerializer.Serialize(sanitized, new JsonSerializerOptions { WriteIndented = true });

                // Atomic write to prevent file corruption (GEMINI.md & SEC-04)
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Failed to persist application settings to '{_filePath}': {ex.Message}");
            }
        }

        SettingsChanged?.Invoke(this, _currentSettings);
    }
}
