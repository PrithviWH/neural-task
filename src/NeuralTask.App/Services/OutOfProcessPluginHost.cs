using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NeuralTask.Contracts;

namespace NeuralTask.App.Services;

/// <summary>
/// Experimental scaffolding for out-of-process isolation of extension plugins.
/// Note: The dedicated <c>NeuralTask.PluginHost.exe</c> worker binary is not yet included in the
/// solution; <see cref="IsWorkerHostAvailable"/> reports whether the worker executable is present on disk.
/// 
/// =========================================================================================
/// ARCHITECTURAL AND SECURITY SPECIFICATION:
/// =========================================================================================
/// 1. STABILITY & MEMORY ISOLATION:
///    Out-of-process execution places the plugin inside a separate operating system process.
///    Any unhandled exceptions, native memory access violations, P/Invoke failures, or GDI/handle
///    leaks are confined strictly to the child process. If the child process crashes, the main
///    NeuralTask telemetry HUD remains completely unaffected.
/// 
/// 2. HONEST SECURITY BOUNDARY DISCLOSURE:
///    Standard Windows child processes (e.g. via Process.Start) execute under the caller's user
///    token and ARE NOT automatically sandboxed. A normal child process still retains read/write
///    access to user files and the local network.
///    True cryptographic sandboxing on Windows requires:
///      a. Creating a Restricted Token (SaferComputeTokenFromLevel / CreateRestrictedToken)
///      b. Placing the process inside a Windows Job Object (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE,
///         JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 1, UI restrictions)
///      c. Deploying under an AppContainer profile (CreateAppContainerProfile)
/// 
/// 3. IPC CONTRACT:
///    Communication occurs over a dedicated Named Pipe ("\\\\.\\pipe\\neuraltask-plugin-{id}")
///    or standard I/O using framed JSON messages for telemetry dispatch and lifecycle control.
/// =========================================================================================
/// </summary>
public class OutOfProcessPluginHost : IPluginOutOfProcessHost
{
    private readonly string _workerHostPath;
    private Process? _process;
    private readonly object _lock = new();
    private bool _isDisposed;

    public PluginManifest Manifest { get; }
    public bool IsWorkerHostAvailable => File.Exists(_workerHostPath);
    public bool IsRunning => _process != null && !_process.HasExited;
    public int? ProcessId => IsRunning ? _process?.Id : null;

    public event Action<string>? ErrorReceived;
    public event Action<int>? ProcessExited;

    public OutOfProcessPluginHost(PluginManifest manifest, string? workerHostExecutable = null)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _workerHostPath = workerHostExecutable
            ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NeuralTask.PluginHost.exe");
    }

    public Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            if (IsRunning) return Task.FromResult(true);

            // If the dedicated worker host executable is not present on disk,
            // record failure gracefully without crashing
            if (!File.Exists(_workerHostPath))
            {
                RaiseErrorReceived($"Isolated host worker executable not found at '{_workerHostPath}'.");
                return Task.FromResult(false);
            }

            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = _workerHostPath,
                    Arguments = $"--plugin-id \"{Manifest.Id}\" --assembly \"{Manifest.EntryAssembly}\"",
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };

                _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                _process.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        RaiseErrorReceived(e.Data);
                    }
                };
                _process.Exited += (_, _) =>
                {
                    int exitCode = _process?.ExitCode ?? -1;
                    RaiseProcessExited(exitCode);
                };

                bool started = _process.Start();
                if (started)
                {
                    _process.BeginErrorReadLine();
                }

                return Task.FromResult(started);
            }
            catch (Exception ex)
            {
                RaiseErrorReceived($"Failed to start isolated plugin process: {ex.Message}");
                return Task.FromResult(false);
            }
        }
    }

    public async Task SendTelemetryTickAsync(PluginTelemetryContext context, CancellationToken cancellationToken = default)
    {
        if (!IsRunning || _process == null) return;

        try
        {
            var json = JsonSerializer.Serialize(context);
            var line = $"TELEMETRY {json}";
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RaiseErrorReceived($"Telemetry dispatch to isolated process failed: {ex.Message}");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Process? procToStop;
        lock (_lock)
        {
            procToStop = _process;
            _process = null;
        }

        if (procToStop == null || procToStop.HasExited) return;

        try
        {
            // Send graceful stop command over standard input
            await procToStop.StandardInput.WriteLineAsync("SHUTDOWN".AsMemory(), cancellationToken).ConfigureAwait(false);
            await procToStop.StandardInput.FlushAsync().ConfigureAwait(false);

            // Wait briefly for clean exit
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, cts.Token);

            await procToStop.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch
        {
            // If graceful shutdown times out, terminate the isolated process
            try
            {
                if (!procToStop.HasExited)
                {
                    procToStop.Kill();
                }
            }
            catch
            {
            }
        }
        finally
        {
            procToStop.Dispose();
        }
    }

    private void RaiseErrorReceived(string error)
    {
        var handlers = ErrorReceived?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<string>)handler)(error);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[OutOfProcessPluginHost] Error handler threw: {ex.Message}");
            }
        }
    }

    private void RaiseProcessExited(int exitCode)
    {
        var handlers = ProcessExited?.GetInvocationList();
        if (handlers == null) return;

        foreach (var handler in handlers)
        {
            try
            {
                ((Action<int>)handler)(exitCode);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[OutOfProcessPluginHost] Exit handler threw: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        try
        {
            if (IsRunning && _process != null)
            {
                _process.Kill();
                _process.Dispose();
            }
        }
        catch
        {
        }
    }
}
