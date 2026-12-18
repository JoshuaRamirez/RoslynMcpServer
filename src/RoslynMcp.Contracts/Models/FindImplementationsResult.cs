using System.Text.Json.Serialization;

namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Result of a find implementations query.
/// </summary>
public sealed class FindImplementationsResult
{
    /// <summary>
    /// Name of the symbol that was searched.
    /// </summary>
    public required string SymbolName { get; init; }

    /// <summary>
    /// Fully qualified name of the symbol.
    /// </summary>
    public required string FullyQualifiedName { get; init; }

    /// <summary>
    /// All implementations found.
    /// </summary>
    public required IReadOnlyList<ImplementationInfo> Implementations { get; init; }

    /// <summary>
    /// Total count found (may exceed list if truncated).
    /// </summary>
    public required int TotalCount { get; init; }

    /// <summary>
    /// Whether the result was truncated.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Set only when <see cref="FindImplementationsParams.Summary"/> is <c>true</c>: one entry per source file over
    /// every listed implementation, most implementations first (ties by file path, ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ImplementationFileSummary>? Files { get; init; }

    /// <summary>
    /// Set only when <see cref="FindImplementationsParams.Summary"/> is <c>true</c>: number of distinct source
    /// files with an implementation. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FileCount { get; init; }

    /// <summary>
    /// Set only when <see cref="FindImplementationsParams.Summary"/> is <c>true</c>: number of matching
    /// implementations with no in-source location (metadata implementers, counted in <c>TotalCount</c> but not
    /// listed). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MetadataCount { get; init; }
}

/// <summary>
/// Count of the implementations reported in one file (find_implementations with summary).
/// </summary>
public sealed class ImplementationFileSummary
{
    /// <summary>
    /// File path, as reported in <see cref="ImplementationInfo.File"/>.
    /// </summary>
    public required string File { get; init; }

    /// <summary>
    /// Number of implementations reported in the file.
    /// </summary>
    public required int Count { get; init; }

    /// <summary>
    /// 1-based line of the first implementation in the file.
    /// </summary>
    public required int Line { get; init; }

    /// <summary>
    /// 1-based column of the first implementation in the file.
    /// </summary>
    public required int Column { get; init; }
}
