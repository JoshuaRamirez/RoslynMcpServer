using System.Text.Json.Serialization;

namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Result of a control flow analysis.
/// </summary>
public sealed class AnalyzeControlFlowResult
{
    /// <summary>
    /// Whether the start point of the region is reachable.
    /// </summary>
    public required bool StartPointReachable { get; init; }

    /// <summary>
    /// Whether the end point of the region is reachable (can fall through).
    /// </summary>
    public required bool EndPointReachable { get; init; }

    /// <summary>
    /// Return statements within the region.
    /// </summary>
    public required IReadOnlyList<ControlFlowStatement> ReturnStatements { get; init; }

    /// <summary>
    /// All exit points from the region (return, break, continue, goto, throw).
    /// </summary>
    public required IReadOnlyList<ControlFlowStatement> ExitPoints { get; init; }

    /// <summary>
    /// Nodes that transfer control into the region from outside (e.g. a labeled
    /// statement that is the target of a <c>goto</c> originating outside the region).
    /// Empty for regions with no external entry points.
    /// </summary>
    public required IReadOnlyList<ControlFlowStatement> EntryPoints { get; init; }

    /// <summary>
    /// Set only when <see cref="AnalyzeControlFlowParams.Summary"/> is <c>true</c>: one entry per kind among the
    /// region's exit points, most exits first (ties by kind name, ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ControlFlowKindSummary>? ExitKinds { get; init; }

    /// <summary>
    /// Set only when <see cref="AnalyzeControlFlowParams.Summary"/> is <c>true</c>: one entry per kind among the
    /// region's entry points, most entries first (ties by kind name, ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ControlFlowKindSummary>? EntryKinds { get; init; }

    /// <summary>
    /// Set only when <see cref="AnalyzeControlFlowParams.Summary"/> is <c>true</c>: number of return statements. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReturnCount { get; init; }

    /// <summary>
    /// Set only when <see cref="AnalyzeControlFlowParams.Summary"/> is <c>true</c>: number of exit points. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ExitCount { get; init; }

    /// <summary>
    /// Set only when <see cref="AnalyzeControlFlowParams.Summary"/> is <c>true</c>: number of entry points. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EntryCount { get; init; }
}

/// <summary>
/// Count of the exit or entry points of one kind (analyze_control_flow with summary).
/// </summary>
public sealed class ControlFlowKindSummary
{
    /// <summary>
    /// Statement kind, as reported in <see cref="ControlFlowStatement.Kind"/>.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Number of exit or entry points of this kind.
    /// </summary>
    public required int Count { get; init; }
}

/// <summary>
/// A control flow statement found in the analyzed region.
/// </summary>
public sealed class ControlFlowStatement
{
    /// <summary>
    /// The kind of statement (Return, Break, Continue, Goto, Throw).
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// 1-based line number.
    /// </summary>
    public required int Line { get; init; }

    /// <summary>
    /// 1-based column number.
    /// </summary>
    public required int Column { get; init; }

    /// <summary>
    /// The statement text.
    /// </summary>
    public string? Text { get; init; }
}
