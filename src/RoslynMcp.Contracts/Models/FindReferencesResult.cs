using System.Text.Json.Serialization;

namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Result of a find references query.
/// </summary>
public sealed class FindReferencesResult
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
    /// All reference locations found.
    /// </summary>
    public required IReadOnlyList<ReferenceLocationInfo> References { get; init; }

    /// <summary>
    /// Total number of references found (may exceed References.Count if truncated).
    /// </summary>
    public required int TotalCount { get; init; }

    /// <summary>
    /// Whether the result was truncated due to maxResults.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Set only when <see cref="FindReferencesParams.Summary"/> is <c>true</c>: one entry per file over every
    /// matching location, most locations first (ties by file path, ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ReferenceFileSummary>? Files { get; init; }

    /// <summary>
    /// Set only when <see cref="FindReferencesParams.Summary"/> is <c>true</c>: number of distinct files
    /// with a matching location. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FileCount { get; init; }
}

/// <summary>
/// Count of the matching references in one file (find_references with summary).
/// </summary>
public sealed class ReferenceFileSummary
{
    /// <summary>
    /// File path, as reported in <see cref="ReferenceLocationInfo.File"/>.
    /// </summary>
    public required string File { get; init; }

    /// <summary>
    /// Number of matching locations in the file, definitions included.
    /// </summary>
    public required int Count { get; init; }

    /// <summary>
    /// How many of <see cref="Count"/> are definition locations.
    /// </summary>
    public required int DefinitionCount { get; init; }

    /// <summary>
    /// 1-based line of the first matching location in the file.
    /// </summary>
    public required int Line { get; init; }

    /// <summary>
    /// 1-based column of the first matching location in the file.
    /// </summary>
    public required int Column { get; init; }
}
