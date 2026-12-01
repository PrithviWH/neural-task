using System;
using System.Threading;
using System.Threading.Tasks;

namespace NeuralTask.Contracts;

/// <summary>
/// Service contract for hosting extension plugins out-of-process.
/// Provides physical process boundary isolation so plugin crashes, native access violations,
/// or resource exhaustion cannot destabilize the main NeuralTask monitoring host.
/// </summary>
public interface IPluginOutOfProcessHost : IDisposable
{
    /// <summary>
    /// Manifest metadata of the plugin hosted by this process.
    /// </summary>
    PluginManifest Manifest { get; }

    /// <summary>
    /// Whether the isolated host process is currently running.
    /// </summary>
    bool IsRunning { get; }

    /// <summary>
    /// Operating system Process Identifier (PID) of the isolated worker process.
    /// </summary>
    int? ProcessId { get; }

    /// <summary>
    /// Raised when an error line or exception is received from the isolated host worker.
    /// </summary>
    event Action<string>? ErrorReceived;

    /// <summary>
    /// Raised when the isolated process exits or terminates.
    /// </summary>
    event Action<int>? ProcessExited;

    /// <summary>
    /// Launches the out-of-process worker process and establishes an IPC communication channel.
    /// </summary>
    Task<bool> StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a periodic telemetry snapshot to the isolated plugin process over IPC.
    /// </summary>
    Task SendTelemetryTickAsync(PluginTelemetryContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gracefully requests termination of the isolated worker process.
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}
