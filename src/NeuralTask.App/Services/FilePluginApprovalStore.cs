using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace NeuralTask.App.Services;

/// <summary>
/// File-backed persistent approval store stored under %LOCALAPPDATA%\NeuralTask\approved_plugins.json.
/// Uses atomic file replacement to prevent file corruption during sudden system shutdowns.
/// </summary>
public class FilePluginApprovalStore : IPluginApprovalStore
{
    private readonly string _filePath;
    private readonly HashSet<string> _approvedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public FilePluginApprovalStore(string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var ntDir = Path.Combine(appData, "NeuralTask");
            Directory.CreateDirectory(ntDir);
            _filePath = Path.Combine(ntDir, "approved_plugins.json");
        }
        else
        {
            _filePath = filePath;
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        Load();
    }

    public bool IsApproved(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return false;
        lock (_lock)
        {
            return _approvedIds.Contains(pluginId.Trim());
        }
    }

    public void Approve(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return;
        lock (_lock)
        {
            if (_approvedIds.Add(pluginId.Trim()))
            {
                Save();
            }
        }
    }

    public void Revoke(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return;
        lock (_lock)
        {
            if (_approvedIds.Remove(pluginId.Trim()))
            {
                Save();
            }
        }
    }

    public IReadOnlySet<string> GetApprovedPluginIds()
    {
        lock (_lock)
        {
            return new HashSet<string>(_approvedIds, StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            _approvedIds.Clear();
            if (!File.Exists(_filePath)) return;

            try
            {
                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json)) return;

                var list = JsonSerializer.Deserialize<List<string>>(json);
                if (list != null)
                {
                    foreach (var id in list)
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            _approvedIds.Add(id.Trim());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FilePluginApprovalStore] Error loading approvals from '{_filePath}': {ex.Message}");
            }
        }
    }

    private void Save()
    {
        lock (_lock)
        {
            try
            {
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var tempPath = $"{_filePath}.tmp";
                var list = new List<string>(_approvedIds);
                var json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true });

                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FilePluginApprovalStore] Error saving approvals to '{_filePath}': {ex.Message}");
            }
        }
    }
}
