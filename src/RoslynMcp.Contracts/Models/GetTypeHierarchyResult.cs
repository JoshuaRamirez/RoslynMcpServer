using System.Text.Json.Serialization;

namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Result of a get_type_hierarchy query.
/// </summary>
public sealed class GetTypeHierarchyResult
{
    /// <summary>
    /// The target type name.
    /// </summary>
    public required string TypeName { get; init; }

    /// <summary>
    /// Fully qualified name of the target type.
    /// </summary>
    public required string FullyQualifiedName { get; init; }

    /// <summary>
    /// Kind of the type (Class, Interface, Struct, etc.).
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Base types (ancestors), from immediate parent to System.Object.
    /// </summary>
    public required IReadOnlyList<TypeHierarchyEntry> BaseTypes { get; init; }

    /// <summary>
    /// Derived types (descendants; may be truncated when maxResults is set).
    /// </summary>
    public required IReadOnlyList<TypeHierarchyEntry> DerivedTypes { get; init; }

    /// <summary>
    /// Implemented interfaces.
    /// </summary>
    public required IReadOnlyList<TypeHierarchyEntry> Interfaces { get; init; }

    /// <summary>
    /// Total count of derived types found (may exceed DerivedTypes.Count if truncated).
    /// </summary>
    public required int TotalCount { get; init; }

    /// <summary>
    /// Whether DerivedTypes was truncated due to maxResults.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// Set only when <see cref="GetTypeHierarchyParams.Summary"/> is <c>true</c>: one entry per source file over
    /// every matching derived type, most derived types first (ties by file path, ordinal). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DerivedTypeFileSummary>? Files { get; init; }

    /// <summary>
    /// Set only when <see cref="GetTypeHierarchyParams.Summary"/> is <c>true</c>: number of distinct source
    /// files with a matching derived type. Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? FileCount { get; init; }

    /// <summary>
    /// Set only when <see cref="GetTypeHierarchyParams.Summary"/> is <c>true</c>: number of matching derived
    /// types with no in-source location (metadata derived types). Null otherwise.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MetadataCount { get; init; }
}

/// <summary>
/// Count of the derived types reported in one file (get_type_hierarchy with summary).
/// </summary>
public sealed class DerivedTypeFileSummary
{
    /// <summary>
    /// File path, as reported in <see cref="TypeHierarchyEntry.File"/>.
    /// </summary>
    public required string File { get; init; }

    /// <summary>
    /// Number of derived types reported in the file.
    /// </summary>
    public required int Count { get; init; }

    /// <summary>
    /// 1-based line of the first derived type in the file.
    /// </summary>
    public required int Line { get; init; }
}

/// <summary>
/// An entry in a type hierarchy.
/// </summary>
public sealed class TypeHierarchyEntry
{
    /// <summary>
    /// Type name.
    /// </summary>
    public required string TypeName { get; init; }

    /// <summary>
    /// Fully qualified name.
    /// </summary>
    public required string FullyQualifiedName { get; init; }

    /// <summary>
    /// Kind of the type.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Source file path (null if from metadata).
    /// </summary>
    public string? File { get; init; }

    /// <summary>
    /// 1-based line number (null if from metadata).
    /// </summary>
    public int? Line { get; init; }
}
