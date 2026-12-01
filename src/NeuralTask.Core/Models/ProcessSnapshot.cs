using System;

namespace NeuralTask.Core.Models;

/// <summary>
/// Immutable snapshot of an operating system process at a point in time.
/// </summary>
public record ProcessSnapshot(
    int Pid,
    string Name,
    int ParentPid,
    double CpuPercent,
    long RamBytes,
    double DiskBytesPerSec,
    double? NetworkBytesPerSec = null,
    DateTimeOffset? StartTime = null,
    string? ExecutablePath = null,
    bool IsAccessDenied = false,
    int HandleCount = 0
)
{
    public ProcessIdentity Identity => ToIdentity();

    public ProcessIdentity ToIdentity() => ProcessIdentity.FromSnapshot(this);

    public bool Matches(ProcessSnapshot? other) => other is not null && ToIdentity().Matches(other.ToIdentity());

    public bool Matches(ProcessIdentity? identity) => identity is not null && ToIdentity().Matches(identity);
}
