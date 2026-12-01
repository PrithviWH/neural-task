namespace NeuralTask.Core.Services;

/// <summary>
/// Service interface for redacting sensitive credentials and flags from process command lines.
/// </summary>
public interface ICommandLineSanitizer
{
    /// <summary>
    /// Sanitizes the provided raw command-line string, masking sensitive flags and credentials.
    /// </summary>
    string Sanitize(string? rawCommandLine, string fallback = "—");
}
