namespace NeuralTask.Core.Models;

/// <summary>
/// Operational health status of the kernel telemetry monitoring loop.
/// </summary>
public enum MonitoringHealthState
{
    /// <summary>
    /// Service is initializing or waiting for its initial sampling pass.
    /// </summary>
    Starting = 0,

    /// <summary>
    /// Sampling is operating nominally with regular, fresh telemetry updates.
    /// </summary>
    Healthy = 1,

    /// <summary>
    /// Sampling has experienced transient failures or telemetry updates are delayed/stale, but retry loops are active.
    /// </summary>
    Degraded = 2,

    /// <summary>
    /// Repeated consecutive sampling failures or prolonged unavailability. Telemetry is offline.
    /// </summary>
    Offline = 3,

    /// <summary>
    /// Monitoring service has been explicitly stopped or disposed.
    /// </summary>
    Stopped = 4
}
