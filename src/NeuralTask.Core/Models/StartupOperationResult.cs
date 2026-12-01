using System;

namespace NeuralTask.Core.Models;

/// <summary>
/// Status codes representing the outcome of a startup-entry enable/disable mutation.
/// </summary>
public enum StartupOperationStatus
{
    Success,
    AlreadyInDesiredState,
    UnsupportedOperation,
    AccessDenied,
    FileNotFound,
    InvalidPath,
    RegistryError,
    Failed
}

/// <summary>
/// Structured result returned from startup-entry enable/disable operations,
/// providing unambiguous success/failure semantics, typed status, and human-readable feedback.
/// </summary>
public sealed record StartupOperationResult(
    bool Success,
    StartupOperationStatus Status,
    string Message)
{
    public static StartupOperationResult Succeeded(string message) =>
        new(true, StartupOperationStatus.Success, message);

    public static StartupOperationResult Unchanged(string message) =>
        new(false, StartupOperationStatus.AlreadyInDesiredState, message);

    public static StartupOperationResult Unsupported(string message) =>
        new(false, StartupOperationStatus.UnsupportedOperation, message);

    public static StartupOperationResult Denied(string message) =>
        new(false, StartupOperationStatus.AccessDenied, message);

    public static StartupOperationResult NotFound(string message) =>
        new(false, StartupOperationStatus.FileNotFound, message);

    public static StartupOperationResult Invalid(string message) =>
        new(false, StartupOperationStatus.InvalidPath, message);

    public static StartupOperationResult Failure(string message) =>
        new(false, StartupOperationStatus.Failed, message);
}
