using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Core.Common;
using NeuralTask.Core.Interop;
using NeuralTask.Core.Models;

namespace NeuralTask.Core.Services;

/// <summary>
/// Service for generating structured process telemetry reports (PRD §6.2 - Feature 2.3).
/// Computes SHA-256 hashes asynchronously with bounded, thread-safe LRU caching keyed by
/// immutable <see cref="FileIdentity"/> to prevent stale cache hits on modified binaries.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class ProcessInfoService : IProcessInfoService
{
    public static readonly ProcessInfoService Instance = new();

    public const int DefaultCacheCapacity = 500;
    private readonly ISignatureVerifier _signatureVerifier;
    private readonly BoundedLruCache<FileIdentity, string> _hashCache;
    private readonly BoundedLruCache<FileIdentity, string> _signerCache;
    private readonly ConcurrentDictionary<FileIdentity, Task<string>> _pendingHashComputations = new();

    public int HashCacheCount => _hashCache.Count;
    public int SignerCacheCount => _signerCache.Count;

    private const int ProcessCommandLineInformation = 60;

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        IntPtr processInformation,
        int processInformationLength,
        out int returnLength);

    public ProcessInfoService(ISignatureVerifier? signatureVerifier = null, int cacheCapacity = DefaultCacheCapacity)
    {
        _signatureVerifier = signatureVerifier ?? AuthenticodeSignatureVerifier.Instance;
        _hashCache = new BoundedLruCache<FileIdentity, string>(cacheCapacity, EqualityComparer<FileIdentity>.Default, TimeSpan.FromHours(1));
        _signerCache = new BoundedLruCache<FileIdentity, string>(cacheCapacity, EqualityComparer<FileIdentity>.Default, TimeSpan.FromHours(1));
    }

    public async Task<ProcessReport> GenerateReportAsync(ProcessSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));

        string? cmdLine;
        string hash;
        string signer;

        if (snapshot.Pid <= 4 || snapshot.IsAccessDenied || string.IsNullOrWhiteSpace(snapshot.ExecutablePath))
        {
            cmdLine = "[Protected System Process // Access Denied]";
            hash = "[Protected System Process // Access Denied]";
            signer = snapshot.Pid <= 4
                ? "Microsoft Windows NT Kernel"
                : "Protected System Process (Access Denied)";
        }
        else
        {
            // 1. Query Command Line (Native NT API with WMI fallback)
            cmdLine = GetCommandLine(snapshot.Pid);

            // 2. Compute SHA-256 Hash asynchronously (never blocks caller)
            hash = await ComputeFileHashAsync(snapshot.ExecutablePath, cancellationToken).ConfigureAwait(false);

            // 3. Extract Signer Details
            signer = GetSignerInfo(snapshot.ExecutablePath);
        }

        // Apply centralized command-line sanitization (PRD §6.2)
        string sanitizedCmdLine = CommandLineSanitizer.Sanitize(cmdLine);

        string formatted = ProcessReport.FormatReport(
            pid: snapshot.Pid,
            name: snapshot.Name,
            parentPid: snapshot.ParentPid,
            executablePath: snapshot.ExecutablePath,
            commandLine: sanitizedCmdLine,
            sha256Hash: hash,
            signerInfo: signer,
            cpuPercent: snapshot.CpuPercent,
            ramBytes: snapshot.RamBytes,
            ioBytesPerSec: snapshot.DiskBytesPerSec,
            startTime: snapshot.StartTime
        );

        return new ProcessReport(
            Pid: snapshot.Pid,
            Name: snapshot.Name,
            ParentPid: snapshot.ParentPid,
            ExecutablePath: snapshot.ExecutablePath,
            CommandLine: sanitizedCmdLine,
            Sha256Hash: hash,
            SignerInfo: signer,
            CpuPercent: snapshot.CpuPercent,
            RamBytes: snapshot.RamBytes,
            IoBytesPerSec: snapshot.DiskBytesPerSec,
            StartTime: snapshot.StartTime,
            FormattedText: formatted
        );
    }

    public async Task<string> ComputeFileHashAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return "[Unavailable]";
        }

        var identity = FileIdentity.FromPath(filePath);
        if (identity == null)
        {
            return File.Exists(filePath) ? "[Access Denied]" : "[File Not Found]";
        }

        if (_hashCache.TryGetValue(identity, out var cached) && cached != null)
        {
            return cached;
        }

        // Deduplicate concurrent hash calculations for the same FileIdentity
        Task<string> computationTask = _pendingHashComputations.GetOrAdd(identity, id => Task.Run(async () =>
        {
            try
            {
                if (!File.Exists(id.NormalizedFullPath))
                {
                    return "[File Not Found]";
                }

                await using var stream = new FileStream(
                    id.NormalizedFullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 128 * 1024,
                    useAsync: true);

                byte[] hashBytes = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                string hashString = Convert.ToHexString(hashBytes).ToLowerInvariant();

                _hashCache.Set(id, hashString);
                return hashString;
            }
            catch (UnauthorizedAccessException)
            {
                return "[Access Denied]";
            }
            catch (IOException)
            {
                return "[Locked by another process]";
            }
            catch (Exception ex)
            {
                return $"[Error: {ex.Message}]";
            }
            finally
            {
                _pendingHashComputations.TryRemove(id, out _);
            }
        }, cancellationToken));

        return await computationTask.ConfigureAwait(false);
    }

    public string? GetCommandLine(int pid)
    {
        if (pid <= 4) return "[System Process]";

        // 1. Attempt fast Native NtQueryInformationProcess (Class 60) using SafeProcessHandle
        using var hProcess = Win32Native.OpenProcessSafe(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        var activeHandle = hProcess;
        Microsoft.Win32.SafeHandles.SafeProcessHandle? fallbackHandle = null;
        if (activeHandle.IsInvalid)
        {
            fallbackHandle = Win32Native.OpenProcessSafe(Win32Native.PROCESS_QUERY_INFORMATION, false, pid);
            activeHandle = fallbackHandle;
        }

        try
        {
            if (!activeHandle.IsInvalid)
            {
                try
                {
                    IntPtr rawHandle = activeHandle.DangerousGetHandle();
                    // Query required buffer size
                    NtQueryInformationProcess(rawHandle, ProcessCommandLineInformation, IntPtr.Zero, 0, out int returnLength);

                    if (returnLength > 0)
                    {
                        IntPtr pBuffer = Marshal.AllocHGlobal(returnLength);
                        try
                        {
                            int ntStatus = NtQueryInformationProcess(rawHandle, ProcessCommandLineInformation, pBuffer, returnLength, out _);
                            if (ntStatus == 0) // STATUS_SUCCESS
                            {
                                var unicodeString = Marshal.PtrToStructure<UNICODE_STRING>(pBuffer);
                                if (unicodeString.Length > 0 && unicodeString.Buffer != IntPtr.Zero)
                                {
                                    string cmd = Marshal.PtrToStringUni(unicodeString.Buffer, unicodeString.Length / 2);
                                    if (!string.IsNullOrWhiteSpace(cmd))
                                    {
                                        return cmd;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(pBuffer);
                        }
                    }
                }
                catch
                {
                    // Fall through to WMI
                }
            }
        }
        finally
        {
            fallbackHandle?.Dispose();
        }

        // 2. Fallback to WMI query (with deterministic COM RCW disposal)
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    var cmd = obj["CommandLine"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        return cmd;
                    }
                }
            }
        }
        catch
        {
            // Suppress WMI errors
        }

        return "[Unavailable // Access Denied]";
    }

    public string GetSignerInfo(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return "[Unavailable / Protected Process]";
        }

        var identity = FileIdentity.FromPath(executablePath);
        if (identity != null && _signerCache.TryGetValue(identity, out var cachedSigner) && cachedSigner != null)
        {
            return cachedSigner;
        }

        string result;
        try
        {
            if (!File.Exists(executablePath))
            {
                return "[File Not Found]";
            }

            // 1. Attempt reading embedded Authenticode Certificate
            using var cert = X509Certificate.CreateFromSignedFile(executablePath);
            if (cert != null)
            {
                using var cert2 = new X509Certificate2(cert);
                string subject = cert2.GetNameInfo(X509NameType.SimpleName, false);
                string issuer = cert2.GetNameInfo(X509NameType.SimpleName, true);

                var status = _signatureVerifier.VerifySignature(executablePath);
                result = status switch
                {
                    SignatureStatus.Signed => $"{subject} (Verified Authenticode - {issuer})",
                    SignatureStatus.InvalidOrRevoked => $"{subject} (INVALID / REVOKED CERTIFICATE)",
                    _ => $"{subject} (Untrusted Root / Self-Signed)"
                };
            }
            else
            {
                result = "Unsigned binary";
            }
        }
        catch (CryptographicException)
        {
            // Binary does not contain an embedded signature.
            // Check if catalog-signed Windows OS system component using real Authenticode & Catalog verification.
            // Strictly avoids path prefix checking (SEC-01) per GEMINI.md security rules.
            var status = _signatureVerifier.VerifySignature(executablePath);
            result = status switch
            {
                SignatureStatus.Signed => "Microsoft Windows Component (Catalog Signed)",
                SignatureStatus.InvalidOrRevoked => "Catalog Signed Component (INVALID / REVOKED CERTIFICATE)",
                _ => "Unsigned binary"
            };
        }
        catch
        {
            result = "Unsigned binary";
        }

        if (identity != null && !result.StartsWith("["))
        {
            _signerCache.Set(identity, result);
        }

        return result;
    }

    public void InvalidateCache(string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            _hashCache.Clear();
            _signerCache.Clear();
        }
        else
        {
            var identity = FileIdentity.FromPath(filePath);
            if (identity != null)
            {
                _hashCache.Remove(identity);
                _signerCache.Remove(identity);
            }
        }
    }
}
