using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Custom AssemblyLoadContext for in-process dependency isolation of extension plugins.
/// Routes contract and shared framework assemblies to the host context while loading
/// plugin-specific dependencies from the plugin directory.
/// 
/// =========================================================================================
/// SECURITY ARCHITECTURE NOTICE:
/// =========================================================================================
/// AssemblyLoadContext is NOT a security boundary.
/// 
/// While AssemblyLoadContext provides assembly resolution isolation and collectible unloading,
/// all code executed within this context runs IN-PROCESS with the full privileges and security
/// context of the host process (NeuralTask.exe).
/// 
/// In-process plugins can:
///   1. Access and manipulate host process memory.
///   2. Call unmanaged Win32 APIs directly via P/Invoke.
///   3. Reflect over internal host types and private members.
///   4. Trigger fatal crashes or stack overflows that terminate the host process.
/// 
/// Consequently:
///   - Only cryptographically verified (Trusted) or explicitly user-authorized (Approved)
///     plugins may be loaded in-process.
///   - For untrusted, sandboxed, or failure-isolated execution, use the Out-of-Process Plugin
///     Host architecture (see <see cref="IPluginOutOfProcessHost"/> and <see cref="OutOfProcessPluginHost"/>).
/// =========================================================================================
/// </summary>
public class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _pluginDirectory;

    public PluginLoadContext(string pluginPath) : base(isCollectible: true)
    {
        _pluginDirectory = Path.GetDirectoryName(pluginPath)
            ?? throw new ArgumentException("Invalid plugin path", nameof(pluginPath));
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // 1. Shared Contract Assembly: Must share the host's loaded type
        if (string.Equals(assemblyName.Name, "NeuralTask.Contracts", StringComparison.OrdinalIgnoreCase))
        {
            return typeof(INeuralTaskPanel).Assembly;
        }

        // 2. Try loading from plugin directory first
        var localPath = Path.Combine(_pluginDirectory, $"{assemblyName.Name}.dll");
        if (File.Exists(localPath))
        {
            return LoadFromAssemblyPath(localPath);
        }

        // 3. Try loading from host base directory for shared assemblies
        var hostPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"{assemblyName.Name}.dll");
        if (File.Exists(hostPath))
        {
            return LoadFromAssemblyPath(hostPath);
        }

        // 4. Framework / BCL fall back to host Default context
        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var localPath = Path.Combine(_pluginDirectory, $"{unmanagedDllName}.dll");
        if (File.Exists(localPath))
        {
            return LoadUnmanagedDllFromPath(localPath);
        }

        return IntPtr.Zero;
    }
}
