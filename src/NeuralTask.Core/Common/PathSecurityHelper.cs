using System;
using System.IO;

namespace NeuralTask.Core.Common;

/// <summary>
/// Centralized filesystem path security helper.
/// Guarantees canonical path normalization, environment-variable expansion,
/// and boundary-aware directory containment checks to prevent path-prefix spoofing vulnerabilities
/// (e.g., ensuring "C:\WindowsMalware" is never treated as a child of "C:\Windows").
/// </summary>
public static class PathSecurityHelper
{
    /// <summary>
    /// Normalizes a file or directory path into its canonical, absolute form.
    /// Expands environment variables, strips surrounding quotes, resolves relative segments ('.', '..'),
    /// and strips trailing directory separators (except for root drives).
    /// Returns null if the path is null, empty, whitespace, or structurally invalid.
    /// </summary>
    public static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            var trimmed = path.Trim();

            // Strip surrounding double quotes if present (e.g. from command lines or registry strings)
            if (trimmed.Length >= 2 && trimmed.StartsWith('"') && trimmed.EndsWith('"'))
            {
                trimmed = trimmed[1..^1].Trim();
            }

            if (string.IsNullOrWhiteSpace(trimmed)) return null;

            // Expand environment variables (e.g. %WINDIR%, %SYSTEMROOT%, %USERPROFILE%)
            var expanded = Environment.ExpandEnvironmentVariables(trimmed);

            // Canonicalize path (resolves relative '..', '.', separators, and drive letters)
            var fullPath = Path.GetFullPath(expanded);

            // Trim trailing directory separators unless it is a drive or UNC root (e.g. "C:\" or "\\server\share\")
            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root) && !fullPath.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            return fullPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>
    /// Determines whether <paramref name="candidatePath"/> is contained strictly within <paramref name="parentDirectory"/>
    /// (or optionally equal to it if <paramref name="allowExact"/> is true).
    /// Uses boundary-aware comparison ensuring that path prefixes like "C:\WindowsMalware"
    /// are never falsely matched against "C:\Windows".
    /// </summary>
    public static bool IsChildOf(string? candidatePath, string? parentDirectory, bool allowExact = false)
    {
        var normCandidate = NormalizePath(candidatePath);
        var normParent = NormalizePath(parentDirectory);

        if (normCandidate == null || normParent == null) return false;

        // Exact match check
        if (string.Equals(normCandidate, normParent, StringComparison.OrdinalIgnoreCase))
        {
            return allowExact;
        }

        // Boundary-aware containment: Ensure parent path ends with a directory separator
        var parentWithSeparator = normParent.EndsWith(Path.DirectorySeparatorChar) || normParent.EndsWith(Path.AltDirectorySeparatorChar)
            ? normParent
            : normParent + Path.DirectorySeparatorChar;

        return normCandidate.StartsWith(parentWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks whether <paramref name="path"/> resides in a verified Windows OS system directory
    /// (e.g., System32, SysWOW64, SystemResources, or Windows directory excluding Temp).
    /// Strictly boundary-aware: "C:\WindowsMalware\app.exe" returns false.
    /// </summary>
    public static bool IsSystemDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var sysWow64 = Path.Combine(winDir, "SysWOW64");
        var sysResources = Path.Combine(winDir, "SystemResources");
        var winTemp = Path.Combine(winDir, "Temp");

        // 1. Direct system directories
        if (IsChildOf(path, sysDir, allowExact: false) ||
            IsChildOf(path, sysWow64, allowExact: false) ||
            IsChildOf(path, sysResources, allowExact: false))
        {
            return true;
        }

        // 2. Windows directory (strictly excluding C:\Windows\Temp)
        if (IsChildOf(path, winDir, allowExact: false))
        {
            if (IsChildOf(path, winTemp, allowExact: true))
            {
                return false; // Temp folders inside Windows are user-writable or unsafe
            }
            return true;
        }

        return false;
    }

    /// <summary>
    /// Checks whether <paramref name="path"/> resides within user-space directories
    /// (UserProfile, LocalAppData, Roaming AppData, or Temp).
    /// </summary>
    public static bool IsUserSpacePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var tempPath = Path.GetTempPath();
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var winTemp = Path.Combine(winDir, "Temp");

        if (IsChildOf(path, tempPath, allowExact: false) ||
            IsChildOf(path, winTemp, allowExact: false) ||
            IsChildOf(path, localAppData, allowExact: false) ||
            IsChildOf(path, appData, allowExact: false) ||
            IsChildOf(path, userProfile, allowExact: false))
        {
            return true;
        }

        var normalized = NormalizePath(path);
        if (normalized != null)
        {
            if (normalized.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains(@"\Users\", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks whether <paramref name="path"/> resides in a system or user temporary directory.
    /// </summary>
    public static bool IsTempDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var tempPath = Path.GetTempPath();
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var winTemp = Path.Combine(winDir, "Temp");

        if (IsChildOf(path, tempPath, allowExact: false) ||
            IsChildOf(path, winTemp, allowExact: false))
        {
            return true;
        }

        var normalized = NormalizePath(path);
        if (normalized == null) return false;

        return normalized.Contains(@"\AppData\Local\Temp\", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(@"\AppData\Local\Temp", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(@"\Windows\Temp\", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(@"\Windows\Temp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Checks whether <paramref name="path"/> resides in the user's Downloads directory.
    /// </summary>
    public static bool IsDownloadsDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloadsPath = Path.Combine(userProfile, "Downloads");

        return IsChildOf(path, downloadsPath, allowExact: false);
    }

    /// <summary>
    /// Checks whether <paramref name="path"/> resides in either Local or Roaming AppData directories.
    /// </summary>
    public static bool IsAppDataDirectory(string? path, out bool isLocal, out bool isRoaming)
    {
        isLocal = false;
        isRoaming = false;

        if (string.IsNullOrWhiteSpace(path)) return false;

        var appDataLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDataRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        isLocal = IsChildOf(path, appDataLocal, allowExact: false);
        isRoaming = IsChildOf(path, appDataRoaming, allowExact: false);

        return isLocal || isRoaming;
    }
}
