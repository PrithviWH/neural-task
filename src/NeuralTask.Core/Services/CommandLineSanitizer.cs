using System;
using System.Text.RegularExpressions;

namespace NeuralTask.Core.Services;

/// <summary>
/// Centralized sanitizer for process command lines (PRD §6.2).
/// Redacts passwords, API tokens, bearer authentication headers, connection strings,
/// and credentials across standard CLI flags and environment assignments.
/// 
/// NOTICE &amp; SECURITY LIMITATION (CWE-312 / CWE-532):
/// Heuristic redaction is performed on best-effort pattern matching across known CLI flag conventions,
/// environment variable assignments, and connection strings. It cannot guarantee detection of
/// proprietary, obfuscated, positional, or arbitrary custom secret formats. Sensitive secrets
/// should ideally be supplied via secure IPC, standard input, or memory-mapped files rather than CLI arguments.
/// </summary>
public partial class CommandLineSanitizer : ICommandLineSanitizer
{
    public const string RedactedMask = "********";

    // 1. Key-Value pairs with delimiter (= or :)
    // Matches: --password=secret, -pwd:secret, PASSWORD=secret, /token=secret, API_KEY="secret with spaces"
    [GeneratedRegex(
        @"(?i)(?<=^|[\s,;])(?<prefix>(?:--?|/)?(?:password|passwd|pwd|token|access[-_]?token|auth[-_]?token|refresh[-_]?token|api[-_]?token|session[-_]?token|bearer|api[-_]?key|apikey|client[-_]?secret|secret|shared[-_]?secret|auth|authorization|credentials?|private[-_]?key|privkey|connection[-_]?string|conn[-_]?str|connstr|pat)[=:])(?<val>""[^""]*""|'[^']*'|[^\s;,]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex KeyValueRegex();

    // 2. Flags separated by whitespace
    // Matches: --password secret, --password "secret with spaces", -token ghp_123, /secret 'spaces'
    [GeneratedRegex(
        @"(?i)(?<=^|[\s,;])(?<prefix>(?:--?|/)(?:password|passwd|pwd|token|access[-_]?token|auth[-_]?token|refresh[-_]?token|api[-_]?token|session[-_]?token|bearer|api[-_]?key|apikey|client[-_]?secret|secret|shared[-_]?secret|auth|authorization|credentials?|private[-_]?key|privkey|connection[-_]?string|conn[-_]?str|connstr|pat)\s+)(?<val>""[^""]*""|'[^']*'|[^\s]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex FlagWithSpaceRegex();

    // 3. Database connection string parameters (Password=... or Pwd=...)
    // Matches: Server=...;Database=...;User Id=...;Password=Secret123;
    [GeneratedRegex(
        @"(?i)(?<prefix>\b(?:password|pwd)[=:])(?<val>""[^""]*""|'[^']*'|[^;\s""]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConnectionStringPasswordRegex();

    // 4. URI user credentials
    // Matches: scheme://user:password@host (including passwords containing '@')
    [GeneratedRegex(
        @"(?<scheme>[a-zA-Z][a-zA-Z0-9+.-]*://)(?<user>[^:\s/@]+):(?<pass>.+?)@(?=[^@/\s:]+(?::\d+)?(?:/|\s|$))",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex UriCredentialsRegex();

    // 5. curl-style -u or --user credentials
    // Matches: curl -u user:password https://...
    [GeneratedRegex(
        @"(?i)(?<prefix>(?:--?user|-u)\s+[^:\s]+:)(?<pass>""[^""]*""|'[^']*'|[^\s]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex CurlUserRegex();

    // 6. Authorization header tokens (Bearer / Basic)
    // Matches: Authorization: Bearer eyJhbGciOi...
    [GeneratedRegex(
        @"(?i)(?<prefix>authorization:\s*(?:bearer|basic)\s+)(?<token>""[^""]*""|'[^']*'|[^\s""]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex AuthorizationHeaderRegex();

    /// <summary>
    /// Statically sanitizes the raw command line string.
    /// </summary>
    public static string Sanitize(string? rawCommandLine, string fallback = "—")
    {
        if (string.IsNullOrEmpty(rawCommandLine))
        {
            return rawCommandLine ?? fallback;
        }

        if (string.IsNullOrWhiteSpace(rawCommandLine))
        {
            return rawCommandLine;
        }

        try
        {
            string sanitized = rawCommandLine;

            // 1. Sanitize flags with whitespace: --password "secret with spaces" -> --password ********
            sanitized = FlagWithSpaceRegex().Replace(sanitized, m => m.Groups["prefix"].Value + RedactedMask);

            // 2. Sanitize key-value pairs: --password=secret -> --password=********
            sanitized = KeyValueRegex().Replace(sanitized, m => m.Groups["prefix"].Value + RedactedMask);

            // 3. Sanitize connection string passwords: Password=secret; -> Password=********;
            sanitized = ConnectionStringPasswordRegex().Replace(sanitized, m => m.Groups["prefix"].Value + RedactedMask);

            // 4. Sanitize URI user credentials: postgres://user:pass@host -> postgres://user:********@host
            sanitized = UriCredentialsRegex().Replace(sanitized, m => $"{m.Groups["scheme"].Value}{m.Groups["user"].Value}:{RedactedMask}@");

            // 5. Sanitize curl-style credentials: curl -u user:pass -> curl -u user:********
            sanitized = CurlUserRegex().Replace(sanitized, m => m.Groups["prefix"].Value + RedactedMask);

            // 6. Sanitize authorization header tokens: Authorization: Bearer <token> -> Authorization: Bearer ********
            sanitized = AuthorizationHeaderRegex().Replace(sanitized, m => m.Groups["prefix"].Value + RedactedMask);

            return sanitized;
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail-safe conservative masking if regex evaluation times out
            return "[Command Line Redacted // Analysis Timeout]";
        }
    }

    string ICommandLineSanitizer.Sanitize(string? rawCommandLine, string fallback) =>
        Sanitize(rawCommandLine, fallback);
}
