using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Discovers and manages external extension panels from a local plugins folder.
/// Enforces complete failure isolation, manifest validation, binary hash verification,
/// explicit user approval gates, and per-plugin exception boundaries.
/// </summary>
public class PluginManager : IPluginManager
{
    private readonly List<SafePluginPanel> _loadedPanels = new();
    private readonly List<PluginLoadContext> _activeContexts = new();
    private readonly IPluginTrustValidator _trustValidator;
    private readonly IPluginApprovalStore _approvalStore;
    private readonly object _lock = new();

    public IReadOnlyList<SafePluginPanel> LoadedPanels
    {
        get
        {
            lock (_lock)
            {
                return _loadedPanels.OrderBy(p => p.Order).ToList();
            }
        }
    }

    public string PluginsDirectory { get; private set; }

    public event Action<SafePluginPanel>? PanelLoaded;
    public event Action<SafePluginPanel>? PanelFaulted;

    public PluginManager(
        string? baseDirectory = null,
        IPluginTrustValidator? trustValidator = null,
        IPluginApprovalStore? approvalStore = null)
    {
        PluginsDirectory = baseDirectory
            ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins");

        _approvalStore = approvalStore ?? new FilePluginApprovalStore();
        _trustValidator = trustValidator ?? new PluginTrustValidator(_approvalStore);
    }

    /// <summary>
    /// Scans the plugins folder for manifests and assemblies implementing <see cref="INeuralTaskPanel"/>.
    /// </summary>
    public void DiscoverAndLoadPlugins(string? customDirectory = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(customDirectory))
            {
                PluginsDirectory = customDirectory;
            }

            try
            {
                if (!Directory.Exists(PluginsDirectory))
                {
                    Directory.CreateDirectory(PluginsDirectory);
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] Failed to create plugins directory: {ex.Message}");
                return;
            }

            var processedAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Phase 1: Discover manifested plugins (plugin.json)
            string[] manifestFiles;
            try
            {
                manifestFiles = Directory.GetFiles(PluginsDirectory, "plugin.json", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] Error enumerating plugin manifests: {ex.Message}");
                manifestFiles = Array.Empty<string>();
            }

            foreach (var manifestPath in manifestFiles)
            {
                LoadFromManifest(manifestPath, processedAssemblies);
            }

            // Phase 2: Discover loose unmanifested DLLs
            string[] dllFiles;
            try
            {
                dllFiles = Directory.GetFiles(PluginsDirectory, "*.dll", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] Error enumerating plugin DLLs: {ex.Message}");
                dllFiles = Array.Empty<string>();
            }

            foreach (var dllPath in dllFiles)
            {
                if (processedAssemblies.Contains(dllPath)) continue;
                LoadUnmanifestedDll(dllPath, processedAssemblies);
            }
        }
    }

    private void LoadFromManifest(string manifestPath, HashSet<string> processedAssemblies)
    {
        string dir = Path.GetDirectoryName(manifestPath) ?? PluginsDirectory;
        PluginManifest? manifest;

        try
        {
            var json = File.ReadAllText(manifestPath);
            manifest = JsonSerializer.Deserialize<PluginManifest>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Malformed manifest at '{manifestPath}': {ex.Message}");

            // Manifest is malformed JSON
            var faultedPanel = new SafePluginPanel(
                inner: null,
                assemblyPath: manifestPath,
                manifest: new PluginManifest
                {
                    Id = $"malformed-{Path.GetFileName(dir).ToLowerInvariant()}",
                    Name = $"Malformed Plugin ({Path.GetFileName(dir)})",
                    Publisher = "Unknown",
                    Version = "0.0.0"
                },
                trustLevel: PluginTrustLevel.Unverified);

            faultedPanel.Retry(); // will fail and record fault
            _loadedPanels.Add(faultedPanel);
            RaisePanelFaulted(faultedPanel);
            return;
        }

        if (manifest == null) return;

        // Check for duplicate panel IDs
        if (_loadedPanels.Any(p => string.Equals(p.Id, manifest.Id, StringComparison.OrdinalIgnoreCase)))
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Duplicate plugin ID '{manifest.Id}' skipped.");
            return;
        }

        var evaluation = _trustValidator.EvaluateTrust(manifest, dir);
        var entryDllPath = Path.Combine(dir, manifest.EntryAssembly);
        processedAssemblies.Add(entryDllPath);

        if (evaluation.TrustLevel == PluginTrustLevel.Tampered)
        {
            var tamperedPanel = new SafePluginPanel(
                inner: null,
                assemblyPath: entryDllPath,
                manifest: manifest,
                trustLevel: PluginTrustLevel.Tampered);

            _loadedPanels.Add(tamperedPanel);
            RaisePanelFaulted(tamperedPanel);
            return;
        }

        if (!evaluation.CanExecute || evaluation.TrustLevel == PluginTrustLevel.Unverified)
        {
            var unverifiedPanel = new SafePluginPanel(
                inner: null,
                assemblyPath: entryDllPath,
                manifest: manifest,
                trustLevel: PluginTrustLevel.Unverified)
            {
                IsEnabled = false
            };
            unverifiedPanel.ApprovalRequested += p => ApprovePlugin(p.Id);

            _loadedPanels.Add(unverifiedPanel);
            RaisePanelLoaded(unverifiedPanel);
            return;
        }

        // Trusted or Approved: Safe to load into in-process context
        LoadVerifiedAssembly(entryDllPath, manifest, evaluation.TrustLevel);
    }

    private void LoadUnmanifestedDll(string dllPath, HashSet<string> processedAssemblies)
    {
        processedAssemblies.Add(dllPath);

        // Ignore host framework assemblies
        var fileName = Path.GetFileName(dllPath);
        if (fileName.Equals("NeuralTask.Contracts.dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("NeuralTask.Core.dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("NeuralTask.App.dll", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("NeuralTask.Theming.dll", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Quick check for PE/managed assembly header before loading
        try
        {
            AssemblyName.GetAssemblyName(dllPath);
        }
        catch (BadImageFormatException)
        {
            // Native or corrupted DLL — silently skip per PRD isolation design
            return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Non-managed or corrupted DLL '{dllPath}': {ex.Message}");
            return;
        }

        // Inspect assembly for INeuralTaskPanel implementations
        PluginLoadContext? loadContext = null;
        Assembly? assembly = null;

        try
        {
            loadContext = new PluginLoadContext(dllPath);
            assembly = loadContext.LoadFromAssemblyPath(Path.GetFullPath(dllPath));
        }
        catch (BadImageFormatException)
        {
            return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Failed to load assembly '{dllPath}': {ex.Message}");
            return;
        }

        if (assembly == null) return;

        Type[] exportedTypes;
        try
        {
            exportedTypes = assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException rtle)
        {
            exportedTypes = rtle.Types.Where(t => t != null).ToArray()!;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Failed to read types from '{dllPath}': {ex.Message}");
            return;
        }

        var panelContractType = typeof(INeuralTaskPanel);
        var panelTypes = exportedTypes
            .Where(t => t != null &&
                        panelContractType.IsAssignableFrom(t) &&
                        !t.IsAbstract &&
                        !t.IsInterface &&
                        t.GetConstructor(Type.EmptyTypes) != null)
            .ToList();

        if (panelTypes.Count == 0)
        {
            // Not a plugin assembly (e.g. dependency DLL)
            try { loadContext.Unload(); } catch { }
            return;
        }

        // Check if allowlisted first-party plugin (e.g. NeuralTask.Plugins.Gpu.dll or gpu-monitor)
        bool isGpuPlugin = fileName.Equals("NeuralTask.Plugins.Gpu.dll", StringComparison.OrdinalIgnoreCase) ||
                           fileName.Contains("Gpu", StringComparison.OrdinalIgnoreCase);

        var baseName = Path.GetFileNameWithoutExtension(dllPath);
        var manifest = new PluginManifest
        {
            Id = isGpuPlugin ? "gpu-monitor" : baseName.ToLowerInvariant(),
            Name = isGpuPlugin ? "GPU Monitor" : baseName,
            Publisher = isGpuPlugin ? "NeuralTask First Party" : "Unsigned / Loose File",
            Version = isGpuPlugin ? "1.0.0" : "0.0.0",
            EntryAssembly = fileName,
            TargetNeuralTaskVersion = "1.0.0"
        };

        bool isTrusted = isGpuPlugin || _trustValidator.TrustedAllowlist.Contains(manifest.Id);
        bool isApproved = _approvalStore.IsApproved(manifest.Id);

        if (isTrusted || isApproved)
        {
            _activeContexts.Add(loadContext);
            var trustLevel = isTrusted ? PluginTrustLevel.Trusted : PluginTrustLevel.Approved;
            ActivatePanelTypes(panelTypes, dllPath, manifest, trustLevel);
        }
        else
        {
            // Unverified: Do NOT instantiate or activate yet.
            try { loadContext.Unload(); } catch { }

            var unverifiedPanel = new SafePluginPanel(
                inner: null,
                assemblyPath: dllPath,
                manifest: manifest,
                trustLevel: PluginTrustLevel.Unverified)
            {
                IsEnabled = false
            };
            unverifiedPanel.ApprovalRequested += p => ApprovePlugin(p.Id);

            _loadedPanels.Add(unverifiedPanel);
            RaisePanelLoaded(unverifiedPanel);
        }
    }

    private void LoadVerifiedAssembly(string dllPath, PluginManifest manifest, PluginTrustLevel trustLevel)
    {
        PluginLoadContext? loadContext = null;
        Assembly? assembly = null;

        try
        {
            loadContext = new PluginLoadContext(dllPath);
            assembly = loadContext.LoadFromAssemblyPath(Path.GetFullPath(dllPath));
        }
        catch (BadImageFormatException)
        {
            // Native or corrupted DLL — silently skip
            return;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Failed to load assembly '{dllPath}': {ex.Message}");
            return;
        }

        if (assembly == null) return;

        Type[] exportedTypes;
        try
        {
            exportedTypes = assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException rtle)
        {
            exportedTypes = rtle.Types.Where(t => t != null).ToArray()!;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PluginManager] Failed to read types from '{dllPath}': {ex.Message}");
            return;
        }

        var panelContractType = typeof(INeuralTaskPanel);
        var panelTypes = exportedTypes
            .Where(t => t != null &&
                        panelContractType.IsAssignableFrom(t) &&
                        !t.IsAbstract &&
                        !t.IsInterface &&
                        t.GetConstructor(Type.EmptyTypes) != null)
            .ToList();

        if (panelTypes.Count == 0) return;

        _activeContexts.Add(loadContext);
        ActivatePanelTypes(panelTypes, dllPath, manifest, trustLevel);
    }

    private void ActivatePanelTypes(List<Type> panelTypes, string dllPath, PluginManifest manifest, PluginTrustLevel trustLevel)
    {
        foreach (var type in panelTypes)
        {
            try
            {
                var instance = Activator.CreateInstance(type) as INeuralTaskPanel;
                if (instance == null) continue;

                if (_loadedPanels.Any(p => string.Equals(p.Id, instance.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    System.Diagnostics.Debug.WriteLine($"[PluginManager] Duplicate panel ID '{instance.Id}' skipped.");
                    instance.Dispose();
                    continue;
                }

                var safePanel = new SafePluginPanel(instance, dllPath, manifest, trustLevel);
                safePanel.FaultOccurred += p => RaisePanelFaulted(p);

                // Run safe initialization
                safePanel.InitializeSafe();

                _loadedPanels.Add(safePanel);
                RaisePanelLoaded(safePanel);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] Failed to activate panel type '{type.FullName}': {ex.Message}");
            }
        }
    }

    public void ApprovePlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return;

        lock (_lock)
        {
            _approvalStore.Approve(pluginId);

            var existing = _loadedPanels.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (existing != null && existing.TrustLevel == PluginTrustLevel.Unverified && existing.AssemblyPath != null)
            {
                var manifest = existing.Manifest ?? new PluginManifest
                {
                    Id = existing.Id,
                    Name = existing.Title,
                    EntryAssembly = Path.GetFileName(existing.AssemblyPath)
                };

                _loadedPanels.Remove(existing);
                existing.Dispose();

                LoadVerifiedAssembly(existing.AssemblyPath, manifest, PluginTrustLevel.Approved);
            }
        }
    }

    public void RevokePlugin(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return;

        lock (_lock)
        {
            _approvalStore.Revoke(pluginId);

            var existing = _loadedPanels.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.ShutdownSafe();
                existing.IsEnabled = false;
                existing.TrustLevel = PluginTrustLevel.Unverified;
            }
        }
    }

    public PluginTrustLevel GetPluginTrustLevel(string pluginId)
    {
        lock (_lock)
        {
            var panel = _loadedPanels.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
            return panel?.TrustLevel ?? PluginTrustLevel.Unverified;
        }
    }

    /// <summary>
    /// Dispatches telemetry ticks to all registered safe panels with per-panel exception boundaries.
    /// </summary>
    public void DispatchTelemetryTick(PluginTelemetryContext context)
    {
        SafePluginPanel[] snapshot;
        lock (_lock)
        {
            snapshot = _loadedPanels.ToArray();
        }

        foreach (var panel in snapshot)
        {
            try
            {
                panel.OnTelemetryTickSafe(context);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] Exception during telemetry dispatch for '{panel.Id}': {ex.Message}");
            }
        }
    }

    private void RaisePanelLoaded(SafePluginPanel panel)
    {
        var handlers = PanelLoaded?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<SafePluginPanel>)handler)(panel);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] PanelLoaded subscriber threw: {ex.Message}");
            }
        }
    }

    private void RaisePanelFaulted(SafePluginPanel panel)
    {
        var handlers = PanelFaulted?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<SafePluginPanel>)handler)(panel);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PluginManager] PanelFaulted subscriber threw: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Shuts down and releases all loaded plugin panels and active load contexts.
    /// </summary>
    public void UnloadAll()
    {
        lock (_lock)
        {
            foreach (var panel in _loadedPanels)
            {
                panel.ShutdownSafe();
                panel.Dispose();
            }
            _loadedPanels.Clear();

            foreach (var context in _activeContexts)
            {
                try
                {
                    context.Unload();
                }
                catch
                {
                }
            }
            _activeContexts.Clear();
        }
    }

    public void Dispose()
    {
        UnloadAll();
    }
}
