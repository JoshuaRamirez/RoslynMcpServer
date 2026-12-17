using System.Text.Json.Serialization;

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

    /// <summary>
    /// Set only when <see cref="GetDiagnosticsParams.Summary"/> is <c>true</c>: one entry per diagnostic ID
    /// over every matching diagnostic, most frequent first (ties by ID, ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DiagnosticIdSummary>? Summary { get; init; }

    /// <summary>
    /// Set only when <see cref="GetDiagnosticsParams.Summary"/> is <c>true</c>: how many matching
    /// diagnostics have each severity. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DiagnosticSeverityCounts? SeverityCounts { get; init; }
}

/// <summary>
/// Count of the matching diagnostics that share one diagnostic ID (get_diagnostics with summary).
/// </summary>
public sealed class DiagnosticIdSummary
{
    /// <summary>
    /// Diagnostic ID (e.g., CS0168).
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Most severe severity among this ID's matching diagnostics (Error, Warning, Info, Hidden).
    /// </summary>
    public required string Severity { get; init; }

    /// <summary>
    /// Number of matching diagnostics with this ID.
    /// </summary>
    public required int Count { get; init; }

    /// <summary>
    /// Number of distinct source files those diagnostics are in (diagnostics with no source location
    /// are not counted here).
    /// </summary>
    public required int FileCount { get; init; }

    /// <summary>
    /// Message of the first matching diagnostic with this ID, as an example.
    /// </summary>
    public required string Message { get; init; }

    /// <summary>
    /// Source file of that first diagnostic (null when it has no source location).
    /// </summary>
    public string? File { get; init; }

    /// <summary>
    /// 1-based line of that first diagnostic (null when it has no source location).
    /// </summary>
    public int? Line { get; init; }

    /// <summary>
    /// 1-based column of that first diagnostic (null when it has no source location).
    /// </summary>
    public int? Column { get; init; }
}

/// <summary>
/// Number of matching diagnostics per severity (get_diagnostics with summary).
/// </summary>
public sealed class DiagnosticSeverityCounts
{
    /// <summary>Errors.</summary>
    public int Error { get; init; }

    /// <summary>Warnings.</summary>
    public int Warning { get; init; }

    /// <summary>Info diagnostics.</summary>
    public int Info { get; init; }

    /// <summary>Hidden diagnostics.</summary>
    public int Hidden { get; init; }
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
