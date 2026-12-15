using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query.Base;
using RoslynMcp.Core.Query.Utilities;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Query;

/// <summary>
/// Searches for symbols by name pattern across all projects in the solution (or one project when
/// <see cref="SearchSymbolsParams.ProjectPath"/> is set), optionally restricted by kind, file, namespace,
/// declared accessibility, static / instance, abstract / non-abstract, and sealed / unsealed.
/// Uses Roslyn's Compilation.GetSymbolsWithName for efficient symbol lookup.
/// </summary>
public sealed class SearchSymbolsOperation : QueryOperationBase<SearchSymbolsParams, SearchSymbolsResult>
{
    /// <summary>
    /// Kinds <c>search_symbols</c> can return. <c>Compilation.GetSymbolsWithName</c>
    /// never yields locals or parameters, so <c>Local</c> / <c>Parameter</c> are rejected instead of
    /// silently matching nothing (#3195).
    /// </summary>
    private static readonly Contracts.Enums.SymbolKind[] SearchableKinds = System.Enum
        .GetValues<Contracts.Enums.SymbolKind>()
        .Where(k => k is not (Contracts.Enums.SymbolKind.Local or Contracts.Enums.SymbolKind.Parameter))
        .ToArray();

    /// <inheritdoc />
    public SearchSymbolsOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(SearchSymbolsParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.Query))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "query is required.");

        if (@params.MaxResults.HasValue && @params.MaxResults.Value < 1)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "maxResults must be >= 1.");

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
        {
            SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

            if (!File.Exists(@params.SourceFile))
                throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");
        }

        ProjectPathFilter.Validate(@params.ProjectPath);

        AccessibilityFilterParser.Parse(@params.AccessibilityFilter);
        SymbolKindFilterParser.ParseAllowed(@params.KindFilter, SearchableKinds);
    }

    /// <inheritdoc />
    protected override async Task<QueryResult<SearchSymbolsResult>> ExecuteCoreAsync(
        Guid operationId,
        SearchSymbolsParams @params,
        CancellationToken cancellationToken)
    {
        var query = @params.Query;
        var maxResults = @params.MaxResults ?? 50;
        var kindFilter = SymbolKindFilterParser.ParseAllowed(@params.KindFilter, SearchableKinds);
        var nameComparison = @params.CaseSensitive == true
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
        var exactMatch = @params.ExactMatch == true;

        // kindFilter / namespaceFilter / accessibilityFilter / staticFilter / abstractFilter / sealedFilter, applied to each
        // found symbol before maxResults so TotalCount / Truncated reflect them (the query is the only name
        // filter, so no nameFilter).
        var resultFilter = ResultSymbolFilter.Create(
            @params.NamespaceFilter,
            @params.AccessibilityFilter,
            @params.KindFilter,
            nameFilter: null,
            @params.StaticFilter,
            @params.AbstractFilter,
            @params.SealedFilter);

        var entries = new List<SymbolSearchEntry>();
        var totalCount = 0;
        var summary = @params.Summary == true;
        var kindCounts = new Dictionary<Contracts.Enums.SymbolKind, int>();

        // Fully qualified names already counted. The same symbol can appear in several compilations
        // (every target-framework variant of a multi-targeted project, or a file linked into more than
        // one project); tracking them independently of the capped entries keeps TotalCount / Truncated
        // counting each distinct symbol once even after maxResults fills the output list.
        var seenFullyQualifiedNames = new HashSet<string>(StringComparer.Ordinal);

        // Determine the SymbolFilter based on kindFilter
        var symbolFilter = kindFilter.HasValue
            ? GetSymbolFilter(kindFilter.Value)
            : SymbolFilter.All;

        // projectPath (when set) restricts the search to that project's compilations. GetSymbolsWithName
        // only returns symbols declared in a compilation's own sources, so this scopes results to
        // declarations in that project, applied before maxResults like the other filters.
        foreach (var project in ProjectPathFilter.SelectProjects(Context.Solution, @params.ProjectPath))
        {
            var compilation = await project.GetCompilationAsync(cancellationToken);
            if (compilation == null) continue;

            // Use GetSymbolsWithName with a substring predicate, or whole-name equality when
            // exactMatch is set (case-sensitive when requested). The predicate is the only name
            // filter, so TotalCount / Truncated below reflect the comparison-specific match set.
            var symbols = compilation.GetSymbolsWithName(
                name => exactMatch
                    ? string.Equals(name, query, nameComparison)
                    : name.Contains(query, nameComparison),
                symbolFilter,
                cancellationToken);

            foreach (var symbol in symbols)
            {
                // Skip compiler-generated symbols
                if (symbol.IsImplicitlyDeclared) continue;
                if (!symbol.CanBeReferencedByName) continue;

                // Apply kind / namespace / accessibility (declared, so implicit defaults count; exact match) /
                // static (const fields and enum members count as static) / abstract (interfaces and body-less
                // interface members count as abstract, static classes do not) / sealed (structs, enums, delegates and
                // sealed override members count as sealed; static classes and struct members do not) filters.
                // Namespaces have no modifiers (Roslyn reports them as Public), so they never match an
                // accessibility, static, abstract or sealed filter.
                if (!resultFilter.Matches(symbol) ||
                    (symbol is INamespaceSymbol && resultFilter.ConstrainsModifiers))
                    continue;

                var fqn = symbol.ToDisplayString();

                Location? location;
                if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                {
                    // Match any in-source declaration (partial types/methods may declare
                    // across files). FirstOrDefault on Locations alone would miss a later part.
                    location = symbol.Locations.FirstOrDefault(l =>
                        l.IsInSource &&
                        string.Equals(
                            l.GetLineSpan().Path,
                            @params.SourceFile,
                            StringComparison.OrdinalIgnoreCase));
                    if (location == null) continue;
                }
                else
                {
                    location = null;
                }

                // Skip duplicates (same symbol can appear in multiple compilations); checked after the
                // sourceFile filter so only symbols that qualify are recorded as seen.
                if (!seenFullyQualifiedNames.Add(fqn)) continue;

                totalCount++;

                if (summary)
                {
                    // Summary mode: count per kind, build no rows (maxResults does not apply).
                    var kind = SymbolKindMapper.Map(symbol);
                    kindCounts[kind] = kindCounts.GetValueOrDefault(kind) + 1;
                    continue;
                }

                if (entries.Count < maxResults)
                {
                    // Prefer the sourceFile-matching location when filtering; otherwise first in-source.
                    location ??= symbol.Locations.FirstOrDefault(l => l.IsInSource);
                    if (location == null) continue;

                    var lineSpan = location.GetLineSpan();
                    entries.Add(new SymbolSearchEntry
                    {
                        Name = symbol.Name,
                        FullyQualifiedName = fqn,
                        Kind = SymbolKindMapper.Map(symbol),
                        File = lineSpan.Path,
                        Line = lineSpan.StartLinePosition.Line + 1,
                        Column = lineSpan.StartLinePosition.Character + 1,
                        ContainerName = GetContainerName(symbol)
                    });
                }
            }
        }

        if (summary)
        {
            var kinds = kindCounts
                .Select(kv => new SymbolKindSummary { Kind = kv.Key, Count = kv.Value })
                .OrderByDescending(k => k.Count)
                .ThenBy(k => k.Kind.ToString(), StringComparer.Ordinal)
                .ToList();

            return QueryResult<SearchSymbolsResult>.Succeeded(operationId, new SearchSymbolsResult
            {
                Query = query,
                Symbols = [],
                TotalCount = totalCount,
                Truncated = false,
                Kinds = kinds,
                KindCount = kinds.Count
            });
        }

        var result = new SearchSymbolsResult
        {
            Query = query,
            Symbols = entries,
            TotalCount = totalCount,
            Truncated = totalCount > entries.Count
        };

        return QueryResult<SearchSymbolsResult>.Succeeded(operationId, result);
    }

    private static SymbolFilter GetSymbolFilter(Contracts.Enums.SymbolKind kind)
    {
        return kind switch
        {
            Contracts.Enums.SymbolKind.Class or
            Contracts.Enums.SymbolKind.Struct or
            Contracts.Enums.SymbolKind.Interface or
            Contracts.Enums.SymbolKind.Enum or
            Contracts.Enums.SymbolKind.Record or
            Contracts.Enums.SymbolKind.Delegate => SymbolFilter.Type,
            Contracts.Enums.SymbolKind.Namespace => SymbolFilter.Namespace,
            _ => SymbolFilter.Member
        };
    }

    /// <summary>
    /// The containing type's name, or the containing namespace when there is no containing type.
    /// A member of a C# 14 <c>extension(...)</c> block is contained by the compiler's nameless
    /// extension grouping type (Name ""), so the declaring static class is reported instead; an empty
    /// name used to be returned for every extension-block member (#3047).
    /// </summary>
    private static string? GetContainerName(ISymbol symbol)
    {
        var containingType = symbol.ContainingType;
        while (containingType is { Name.Length: 0, ContainingType: not null })
            containingType = containingType.ContainingType;

        return containingType?.Name ?? symbol.ContainingNamespace?.ToDisplayString();
    }
}
