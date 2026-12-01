using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NeuralTask.Core.Common;
using NeuralTask.Core.Interop;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Interface defining central process termination safety policy in NeuralTask.Core.
/// </summary>
public interface IProcessSafetyPolicy
{
    /// <summary>
    /// Determines whether a process is protected from termination based on its identity.
    /// </summary>
    bool IsProtected(ProcessIdentity identity, out string reason);

    /// <summary>
    /// Determines whether a live Process instance is protected from termination using OS metadata.
    /// </summary>
    bool IsProtected(Process process, out string reason);

    /// <summary>
    /// Checks whether a process is a critical system process (e.g., PID <= 4 or core system subsystem).
    /// </summary>
    bool IsCriticalProcess(int pid, string name, string? executablePath, out string reason);

    /// <summary>
    /// Checks whether a process belongs to Windows OS / system services rather than user applications.
    /// </summary>
    bool IsSystemProcess(int pid, string name, string? executablePath, bool isAccessDenied);
}

/// <summary>
/// Centralized Windows process safety and termination policy.
/// Protects vital kernel and user-mode OS processes while distinguishing legitimate system binaries
/// from rogue or masquerading user-space executables.
/// </summary>
public class ProcessSafetyPolicy : IProcessSafetyPolicy
{
    public static ProcessSafetyPolicy Instance { get; } = new();

    /// <summary>
    /// Critical Windows OS executables whose termination will cause immediate system crash (BSOD),
    /// session disconnection, or critical security subsystem failure.
    /// </summary>
    private static readonly HashSet<string> CriticalSystemProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Registry",
        "Memory Compression",
        "Idle",
        "System Idle Process",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "services.exe",
        "lsass.exe",
        "winlogon.exe",
        "svchost.exe",
        "dwm.exe",
        "fontdrvhost.exe",
        "sihost.exe"
    };

    /// <summary>
    /// Core bootstrap kernel processes that are permanently non-terminable under all circumstances.
    /// </summary>
    private static readonly HashSet<string> CoreBootstrapProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Registry",
        "Memory Compression",
        "Idle",
        "System Idle Process",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "services.exe",
        "lsass.exe",
        "winlogon.exe"
    };

    public bool IsProtected(ProcessIdentity identity, out string reason)
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (identity.Pid <= 0)
        {
            reason = "System Idle process (PID: 0) is a kernel construct and cannot be terminated.";
            return true;
        }

        if (identity.Pid == 4 || string.Equals(identity.ProcessName, "System", StringComparison.OrdinalIgnoreCase))
        {
            reason = "NT Kernel & System (PID: 4) hosts essential kernel threads and cannot be terminated.";
            return true;
        }

        return IsProtectedByMetadata(identity.Pid, identity.ProcessName, identity.ExecutablePath, identity.SessionId, out reason);
    }

    public bool IsProtected(Process process, out string reason)
    {
        ArgumentNullException.ThrowIfNull(process);

        int pid = process.Id;
        string name = process.ProcessName;

        if (pid <= 0)
        {
            reason = "System Idle process (PID: 0) is a kernel construct and cannot be terminated.";
            return true;
        }

        if (pid == 4 || string.Equals(name, "System", StringComparison.OrdinalIgnoreCase))
        {
            reason = "NT Kernel & System (PID: 4) hosts essential kernel threads and cannot be terminated.";
            return true;
        }

        // Live kernel check: IsProcessCritical API
        try
        {
            if (process.Handle != IntPtr.Zero && Win32Native.CheckIsProcessCritical(process.Handle))
            {
                reason = $"Process '{name}' (PID: {pid}) is marked as critical by the Windows kernel (terminating it will cause a Blue Screen bugcheck).";
                return true;
            }
        }
        catch
        {
            // Fall through if handle querying fails
        }

        string? exePath = null;
        try
        {
            exePath = process.MainModule?.FileName;
        }
        catch
        {
            // Suppress module reading exceptions on protected processes
        }

        int? sessionId = null;
        try
        {
            sessionId = process.SessionId;
        }
        catch { }

        return IsProtectedByMetadata(pid, name, exePath, sessionId, out reason);
    }

    public bool IsCriticalProcess(int pid, string name, string? executablePath, out string reason)
    {
        if (pid <= 0)
        {
            reason = "System Idle process";
            return true;
        }

        if (pid == 4 || string.Equals(name, "System", StringComparison.OrdinalIgnoreCase))
        {
            reason = "NT Kernel & System";
            return true;
        }

        var normalizedName = NormalizeExeName(name);

        if (CoreBootstrapProcessNames.Contains(normalizedName))
        {
            // If path is specified and in user-space directory, it is a masquerading rogue process!
            if (!string.IsNullOrWhiteSpace(executablePath) && IsUserSpacePath(executablePath))
            {
                reason = string.Empty;
                return false;
            }

            reason = $"Core system bootstrap process '{normalizedName}'";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    public bool IsSystemProcess(int pid, string name, string? executablePath, bool isAccessDenied)
    {
        if (IsCriticalProcess(pid, name, executablePath, out _))
        {
            return true;
        }

        if (isAccessDenied && pid > 0)
        {
            return true;
        }

        var normalizedName = NormalizeExeName(name);

        // If path is in user-space, it is NOT a system process even if it matches a system name
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            if (IsUserSpacePath(executablePath))
            {
                return false;
            }

            if (IsSystemDirectoryPath(executablePath))
            {
                return true;
            }
        }

        // If path is unavailable, check if name matches known system service host
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            if (CriticalSystemProcessNames.Contains(normalizedName))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProtectedByMetadata(
        int pid,
        string name,
        string? executablePath,
        int? sessionId,
        out string reason)
    {
        var normalizedName = NormalizeExeName(name);

        if (CriticalSystemProcessNames.Contains(normalizedName))
        {
            // Anti-spoofing validation (Task 6):
            // If the executable resides in a user directory (e.g. C:\Users\..., AppData, Temp),
            // it is a rogue binary masquerading as a system process and MUST NOT be protected!
            if (!string.IsNullOrWhiteSpace(executablePath) && IsUserSpacePath(executablePath))
            {
                reason = string.Empty;
                return false; // Allow termination of masquerading user binary
            }

            // If path is verified in Windows system directory or inaccessible on session 0 system service
            if (string.IsNullOrWhiteSpace(executablePath) || IsSystemDirectoryPath(executablePath))
            {
                reason = $"Process '{normalizedName}' (PID: {pid}) is a protected Windows operating system component.";
                return true;
            }
        }

        // Session 0 protected services without accessible executable path
        if (sessionId == 0 && string.IsNullOrWhiteSpace(executablePath) && pid > 0 && pid < 1000)
        {
            reason = $"Process (PID: {pid}) is an essential Session 0 Windows system service.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    public static bool IsSystemDirectoryPath(string path)
    {
        return PathSecurityHelper.IsSystemDirectory(path);
    }

    public static bool IsUserSpacePath(string path)
    {
        return PathSecurityHelper.IsUserSpacePath(path);
    }

    private static string NormalizeExeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : $"{name}.exe";
    }
}
