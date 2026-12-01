using System;
using System.IO;
using NeuralTask.Core.Common;

namespace NeuralTask.Core.Models;

/// <summary>
/// Immutable, normalized file identity model used for secure caching of file hashes and Authenticode signatures.
/// Incorporates file path normalization, file size, last modified timestamp, and creation timestamp
/// to prevent stale cache hits when binaries are modified, overwritten, or replaced in-place.
/// </summary>
public sealed record FileIdentity
{
    /// <summary>
    /// Fully qualified, normalized absolute path to the file.
    /// </summary>
    public string NormalizedFullPath { get; }

    /// <summary>
    /// Exact file length in bytes at the time identity was sampled.
    /// </summary>
    public long FileSizeBytes { get; }

    /// <summary>
    /// Coordinated Universal Time (UTC) timestamp of the last write operation.
    /// </summary>
    public DateTime LastWriteTimeUtc { get; }

    /// <summary>
    /// Coordinated Universal Time (UTC) timestamp when the file was created.
    /// Crucial for detecting in-place binary replacements where timestamps may be manipulated.
    /// </summary>
    public DateTime CreationTimeUtc { get; }

    public FileIdentity(string fullPath, long fileSizeBytes, DateTime lastWriteTimeUtc, DateTime creationTimeUtc)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            throw new ArgumentException("File path cannot be null or whitespace.", nameof(fullPath));
        }

        var normalized = PathSecurityHelper.NormalizePath(fullPath);
        if (normalized == null)
        {
            throw new ArgumentException("File path is invalid.", nameof(fullPath));
        }

        NormalizedFullPath = normalized;
        FileSizeBytes = fileSizeBytes;
        LastWriteTimeUtc = lastWriteTimeUtc;
        CreationTimeUtc = creationTimeUtc;
    }

    /// <summary>
    /// Safely attempts to construct a <see cref="FileIdentity"/> from the given file path.
    /// Returns null if the file does not exist or access is restricted.
    /// </summary>
    public static FileIdentity? FromPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;

        try
        {
            var fullPath = PathSecurityHelper.NormalizePath(filePath);
            if (fullPath == null) return null;

            var fi = new FileInfo(fullPath);
            if (!fi.Exists) return null;

            return new FileIdentity(fi.FullName, fi.Length, fi.LastWriteTimeUtc, fi.CreationTimeUtc);
        }
        catch
        {
            return null;
        }
    }

    public bool Equals(FileIdentity? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        return string.Equals(NormalizedFullPath, other.NormalizedFullPath, StringComparison.OrdinalIgnoreCase) &&
               FileSizeBytes == other.FileSizeBytes &&
               LastWriteTimeUtc == other.LastWriteTimeUtc &&
               CreationTimeUtc == other.CreationTimeUtc;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(NormalizedFullPath),
            FileSizeBytes,
            LastWriteTimeUtc,
            CreationTimeUtc);
    }

    public override string ToString()
    {
        return $"{NormalizedFullPath} ({FileSizeBytes} bytes, Modified: {LastWriteTimeUtc:O}, Created: {CreationTimeUtc:O})";
    }
}
