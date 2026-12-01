using System;
using System.Text;
using NeuralTask.Core.Services;

namespace NeuralTask.Core.Models;

/// <summary>
/// Structured telemetry report for a process (PRD §6.2 - Feature 2.3).
/// Formatted cleanly for pasting into chat messages, issue trackers, and bug reports.
/// Always redacts sensitive command-line arguments (passwords, tokens, credentials) before output.
/// </summary>
public record ProcessReport
{
    public int Pid { get; init; }
    public string Name { get; init; }
    public int ParentPid { get; init; }
    public string? ExecutablePath { get; init; }
    public string? CommandLine { get; init; }
    public string Sha256Hash { get; init; }
    public string SignerInfo { get; init; }
    public double CpuPercent { get; init; }
    public long RamBytes { get; init; }
    public double IoBytesPerSec { get; init; }
    public DateTimeOffset? StartTime { get; init; }
    public string FormattedText { get; init; }

    public ProcessReport(
        int Pid,
        string Name,
        int ParentPid,
        string? ExecutablePath,
        string? CommandLine,
        string Sha256Hash,
        string SignerInfo,
        double CpuPercent,
        long RamBytes,
        double IoBytesPerSec,
        DateTimeOffset? StartTime,
        string FormattedText)
    {
        this.Pid = Pid;
        this.Name = Name;
        this.ParentPid = ParentPid;
        this.ExecutablePath = ExecutablePath;
        // Centralized sanitization: raw command lines are NEVER preserved in reports
        this.CommandLine = CommandLineSanitizer.Sanitize(CommandLine, "[Unavailable // Access Denied]");
        this.Sha256Hash = Sha256Hash;
        this.SignerInfo = SignerInfo;
        this.CpuPercent = CpuPercent;
        this.RamBytes = RamBytes;
        this.IoBytesPerSec = IoBytesPerSec;
        this.StartTime = StartTime;
        this.FormattedText = FormattedText;
    }

    public static string FormatReport(
        int pid,
        string name,
        int parentPid,
        string? executablePath,
        string? commandLine,
        string sha256Hash,
        string signerInfo,
        double cpuPercent,
        long ramBytes,
        double ioBytesPerSec,
        DateTimeOffset? startTime)
    {
        var sanitizedCommandLine = CommandLineSanitizer.Sanitize(commandLine, "[Unavailable // Access Denied]");

        var sb = new StringBuilder(1024);
        sb.AppendLine("================================================================================");
        sb.AppendLine("NEURALTASK // PROCESS TELEMETRY REPORT");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"Process Name : {name}");
        sb.AppendLine($"PID          : {pid}");
        sb.AppendLine($"Parent PID   : {parentPid}");
        sb.AppendLine($"Executable   : {executablePath ?? "[Unavailable // Access Denied]"}");
        sb.AppendLine($"Command Line : {sanitizedCommandLine}");
        sb.AppendLine($"SHA-256 Hash : {sha256Hash}");
        sb.AppendLine($"Signer Info  : {signerInfo}");
        sb.AppendLine($"CPU Usage    : {cpuPercent:0.00}%");
        sb.AppendLine($"Memory (RAM) : {ramBytes / (1024.0 * 1024.0):0.0} MB ({ramBytes:N0} bytes)");
        sb.AppendLine($"Process I/O  : {FormatBytesRate(ioBytesPerSec)}");
        sb.AppendLine("Network Rate : [Unavailable // Requires ETW / NDIS Filter]");
        sb.AppendLine($"Start Time   : {(startTime.HasValue ? startTime.Value.ToString("yyyy-MM-dd HH:mm:ss 'UTC'zzz") : "[Unavailable]")}");
        sb.AppendLine($"Report Date  : {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss 'UTC'}");
        sb.AppendLine("================================================================================");
        return sb.ToString();
    }

    private static string FormatBytesRate(double bytesPerSec)
    {
        if (bytesPerSec <= 0) return "—";
        if (bytesPerSec < 1024) return $"{bytesPerSec:0.0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024.0:0.0} KB/s";
        return $"{bytesPerSec / (1024.0 * 1024.0):0.0} MB/s";
    }
}
