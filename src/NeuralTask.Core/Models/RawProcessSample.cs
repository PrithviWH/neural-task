using System;

namespace NeuralTask.Core.Models;

/// <summary>
/// Low-level raw metrics captured directly from the OS or a mock source before delta calculation.
/// </summary>
/// <param name="Pid">Process identifier.</param>
/// <param name="Name">Process executable name.</param>
/// <param name="ParentPid">Parent process identifier.</param>
/// <param name="KernelTimeTicks">Cumulative CPU kernel-mode execution ticks.</param>
/// <param name="UserTimeTicks">Cumulative CPU user-mode execution ticks.</param>
/// <param name="WorkingSetBytes">Current physical RAM working set size in bytes.</param>
/// <param name="ReadTransferBytes">Cumulative bytes transferred in read operations (disk/storage I/O).</param>
/// <param name="WriteTransferBytes">Cumulative bytes transferred in write operations (disk/storage I/O).</param>
/// <param name="OtherTransferBytes">
/// Cumulative bytes transferred in non-read/non-write I/O operations (such as IOCTL control codes,
/// named pipe commands, and socket control handles).
/// Note: This Win32 counter does NOT measure network transfer bandwidth and must never be labeled as network traffic.
/// </param>
/// <param name="StartTime">Process start timestamp.</param>
/// <param name="ExecutablePath">Resolved full executable file path.</param>
/// <param name="IsAccessDenied">Whether query access to the process was restricted.</param>
/// <param name="HandleCount">Total open operating system handle count.</param>
public record RawProcessSample(
    int Pid,
    string Name,
    int ParentPid,
    long KernelTimeTicks,
    long UserTimeTicks,
    long WorkingSetBytes,
    ulong ReadTransferBytes,
    ulong WriteTransferBytes,
    ulong OtherTransferBytes,
    DateTimeOffset? StartTime,
    string? ExecutablePath,
    bool IsAccessDenied,
    int HandleCount = 0
);
