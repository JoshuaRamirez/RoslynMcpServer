using System.Text.Json.Serialization;

namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Result of a go-to-definition query.
/// </summary>
public sealed class GoToDefinitionResult
{
    /// <summary>
    /// Definition locations (may have multiple for partial classes; may be truncated when maxResults is set).
    /// Empty when <see cref="GoToDefinitionParams.Summary"/> is <c>true</c>.
    /// </summary>
    public required IReadOnlyList<DefinitionLocation> Definitions { get; init; }

    /// <summary>
    /// Total count of definition locations found (may exceed Definitions.Count if truncated).
    /// </summary>
    public required int TotalCount { get; init; }

    /// <summary>
    /// Whether Definitions was truncated due to maxResults.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Set only when <see cref="GoToDefinitionParams.Summary"/> is <c>true</c>: one entry per source file
    /// holding a matching definition (excluding metadata definitions), ordered most definitions first,
    /// ties by file path (ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DefinitionFileSummary>? Files { get; init; }

    /// <summary>
    /// Set only when <see cref="GoToDefinitionParams.Summary"/> is <c>true</c>: number of distinct source
    /// files with a matching definition. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FileCount { get; init; }

    /// <summary>
    /// Set only when <see cref="GoToDefinitionParams.Summary"/> is <c>true</c>: number of matching
    /// definitions whose file is the <c>"(metadata)"</c> sentinel. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MetadataCount { get; init; }
}

/// <summary>
/// Count of the definitions reported in one source file (go_to_definition with summary).
/// </summary>
public sealed class DefinitionFileSummary
{
    /// <summary>
    /// File path, as reported in <see cref="DefinitionLocation.File"/>.
    /// </summary>
    public required string File { get; init; }

    /// <summary>
    /// Number of definitions reported in the file.
    /// </summary>
    public required int Count { get; init; }

    /// <summary>
    /// 1-based line of the first definition in the file (in row order).
    /// </summary>
    public required int Line { get; init; }

    /// <summary>
    /// 1-based column of the first definition in the file (in row order).
    /// </summary>
    public required int Column { get; init; }
}
