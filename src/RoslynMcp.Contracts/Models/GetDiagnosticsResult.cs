namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Result of a get_diagnostics query.
/// </summary>
public sealed class GetDiagnosticsResult
{
    /// <summary>
    /// List of diagnostics found (may be truncated when maxResults is set).
    /// </summary>
    public required IReadOnlyList<DiagnosticInfo> Diagnostics { get; init; }

    /// <summary>
    /// Total count of matching diagnostics (may exceed Diagnostics.Count if truncated).
    /// </summary>
    public required int TotalCount { get; init; }

    /// <summary>
    /// Whether the result was truncated due to maxResults.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Zero-based index of the first returned diagnostic within the full matching list (0 unless offset was set).
    /// </summary>
    public int Offset { get; init; }

    /// <summary>
    /// Set when the list was truncated: how many diagnostics were left out and how to get them
    /// (pass a filter, or page with offset). Null when nothing was left out.
    /// </summary>
    public string? Note { get; init; }
}

/// <summary>
/// Information about a single diagnostic.
/// </summary>
public sealed class DiagnosticInfo
{
    /// <summary>
    /// Diagnostic ID (e.g., CS0168).
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Diagnostic message.
    /// </summary>
    public required string Message { get; init; }

    /// <summary>
    /// Severity level (Error, Warning, Info, Hidden).
    /// </summary>
    public required string Severity { get; init; }

    /// <summary>
    /// Source file path.
    /// </summary>
    public string? File { get; init; }

    /// <summary>
    /// 1-based line number.
    /// </summary>
    public int? Line { get; init; }

    /// <summary>
    /// 1-based column number.
    /// </summary>
    public int? Column { get; init; }

    /// <summary>
    /// Diagnostic category.
    /// </summary>
    public string? Category { get; init; }
}
