using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.FileSystem;
using RoslynMcp.Core.Query.Base;
using RoslynMcp.Core.Query.Utilities;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Query;

/// <summary>
/// Navigates to a symbol's definition. Resolves a symbol at a given position or by name,
/// then returns its definition location(s). Handles partial classes with multiple locations.
/// Definitions can be restricted to one file (<see cref="GoToDefinitionParams.DefinitionFile"/>)
/// and/or one project (<see cref="GoToDefinitionParams.ProjectPath"/>).
/// </summary>
public sealed class GoToDefinitionOperation : QueryOperationBase<GoToDefinitionParams, GoToDefinitionResult>
{
    private const string MetadataFileSentinel = "(metadata)";

    /// <inheritdoc />
    public GoToDefinitionOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(GoToDefinitionParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

        if (@params.MaxResults.HasValue && @params.MaxResults.Value < 1)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "maxResults must be >= 1.");

        if (!File.Exists(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        SymbolTargetValidator.Validate(@params.Line, @params.Column, @params.SymbolName);

        ResultFileFilter.Validate(@params.DefinitionFile, "definitionFile");

        ProjectPathFilter.Validate(@params.ProjectPath);
    }

    /// <inheritdoc />
    protected override async Task<QueryResult<GoToDefinitionResult>> ExecuteCoreAsync(
        Guid operationId,
        GoToDefinitionParams @params,
        CancellationToken cancellationToken)
    {
        // Optional projectPath scope (same validation / matching as get_diagnostics, search_symbols,
        // find_references, find_callers, find_implementations and get_type_hierarchy): resolved up
        // front so a project that is not in the workspace fails with SourceNotInWorkspace instead of
        // an empty result. Every target-framework variant of a multi-targeted project shares that
        // path, so all of their ProjectIds are in scope.
        var scopedProjects = string.IsNullOrWhiteSpace(@params.ProjectPath)
            ? null
            : ProjectPathFilter.SelectProjects(Context.Solution, @params.ProjectPath);
        var projectScope = scopedProjects?
            .Select(project => project.Id)
            .ToHashSet();

        var resolved = await SymbolResolver.ResolveSymbolAsync(
            @params.SourceFile, @params.SymbolName, @params.Line, @params.Column, cancellationToken);

        var symbol = resolved.Symbol;
        var definitions = new List<DefinitionLocation>();

        // Optional definitionFile filter: compare canonical path keys so aliases such as
        // "src/../Customer.cs" still match Roslyn's canonical location paths, and compare those
        // keys with OrdinalIgnoreCase (the documented contract, same as get_type_hierarchy
        // derivedFile / find_implementations implementationFile / find_references referenceFile /
        // find_callers callerFile) so paths that differ only by letter case also match, even on
        // case-sensitive volumes.
        var definitionFileKey = string.IsNullOrWhiteSpace(@params.DefinitionFile)
            ? null
            : PathResolver.GetPathComparisonKey(@params.DefinitionFile);

        // GetPathComparisonKey walks the filesystem, so cache keys by raw location path when
        // many declarations share a file (same as the peer per-file filters).
        var locationKeyCache = definitionFileKey == null
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal);

        // With a filter, the candidate set also covers the other half of a partial method /
        // property / event: Roslyn models the defining declaration and the implementation as
        // distinct linked symbols, so symbol.Locations alone never reaches the other part's
        // file. Without a definitionFile filter the reported set is unchanged (projectPath alone
        // does not widen it: every part of a partial member lives in the same project, so the
        // resolved half's own locations are scoped as-is).
        var candidateLocations = definitionFileKey == null
            ? symbol.Locations.Where(l => l.IsInSource)
            : GetLocationsIncludingPartialParts(symbol);

        foreach (var location in candidateLocations)
        {
            var lineSpan = location.GetLineSpan();

            // Filters run before maxResults so TotalCount / Truncated reflect the filtered set.
            // A location must satisfy both definitionFile and projectPath when both are set.
            if (projectScope != null &&
                !await IsInScopedProjectAsync(location, projectScope, scopedProjects!, cancellationToken))
                continue;

            if (definitionFileKey != null)
            {
                var locationPath = lineSpan.Path;
                if (string.IsNullOrWhiteSpace(locationPath))
                    continue;

                if (!locationKeyCache!.TryGetValue(locationPath, out var locationKey))
                {
                    locationKey = PathResolver.GetPathComparisonKey(locationPath);
                    locationKeyCache[locationPath] = locationKey;
                }

                if (!string.Equals(locationKey, definitionFileKey, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            definitions.Add(new DefinitionLocation
            {
                File = lineSpan.Path,
                Line = lineSpan.StartLinePosition.Line + 1,
                Column = lineSpan.StartLinePosition.Character + 1,
                SymbolName = symbol.Name,
                FullyQualifiedName = symbol.ToDisplayString(),
                Kind = SymbolKindMapper.Map(symbol),
                Signature = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
            });
        }

        if (definitions.Count == 0 && definitionFileKey == null && projectScope == null)
        {
            // Symbol exists but is from metadata (external assembly). Metadata definitions have
            // no file and no project document, so they are excluded when definitionFile or
            // projectPath is set.
            definitions.Add(new DefinitionLocation
            {
                File = MetadataFileSentinel,
                Line = 0,
                Column = 0,
                SymbolName = symbol.Name,
                FullyQualifiedName = symbol.ToDisplayString(),
                Kind = SymbolKindMapper.Map(symbol),
                Signature = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
            });
        }

        var totalCount = definitions.Count;

        if (@params.Summary == true)
        {
            // Summary mode: count every matching definition per source file; maxResults does not apply.
            // The first definition of a file uses the same order as the row list. The "(metadata)"
            // sentinel is excluded from Files and counted in MetadataCount so sum(Files[].Count) +
            // MetadataCount == TotalCount.
            var files = definitions
                .Where(d => !string.Equals(d.File, MetadataFileSentinel, StringComparison.Ordinal))
                .GroupBy(d => d.File, StringComparer.Ordinal)
                .Select(g =>
                {
                    var first = g.First();
                    return new DefinitionFileSummary
                    {
                        File = g.Key,
                        Count = g.Count(),
                        Line = first.Line,
                        Column = first.Column
                    };
                })
                .OrderByDescending(f => f.Count)
                .ThenBy(f => f.File, StringComparer.Ordinal)
                .ToList();

            var metadataCount = definitions.Count(d =>
                string.Equals(d.File, MetadataFileSentinel, StringComparison.Ordinal));

            return QueryResult<GoToDefinitionResult>.Succeeded(operationId, new GoToDefinitionResult
            {
                Definitions = [],
                TotalCount = totalCount,
                Truncated = false,
                Files = files,
                FileCount = files.Count,
                MetadataCount = metadataCount
            });
        }

        IReadOnlyList<DefinitionLocation> returnedDefinitions = definitions;
        if (@params.MaxResults.HasValue && definitions.Count > @params.MaxResults.Value)
        {
            returnedDefinitions = definitions.Take(@params.MaxResults.Value).ToList();
        }

        var result = new GoToDefinitionResult
        {
            Definitions = returnedDefinitions,
            TotalCount = totalCount,
            Truncated = totalCount > returnedDefinitions.Count
        };
        return QueryResult<GoToDefinitionResult>.Succeeded(operationId, result);
    }

    /// <summary>
    /// True when <paramref name="location"/>'s syntax tree belongs to a project in
    /// <paramref name="projectScope"/>: either a regular document of that project, or a
    /// source-generated tree in that project's compilation (generator output such as a
    /// <c>[GeneratedRegex]</c> partial part is not a regular document, so
    /// <see cref="Solution.GetDocumentId(SyntaxTree)"/> does not map it). False for locations
    /// without a syntax tree.
    /// </summary>
    private async Task<bool> IsInScopedProjectAsync(
        Location location,
        IReadOnlySet<ProjectId> projectScope,
        IReadOnlyList<Project> scopedProjects,
        CancellationToken cancellationToken)
    {
        var tree = location.SourceTree;
        if (tree == null)
            return false;

        var documentId = Context.Solution.GetDocumentId(tree);
        if (documentId != null)
            return projectScope.Contains(documentId.ProjectId);

        // Not a regular document: accept it only when a scoped project's compilation (which
        // includes that project's generator output) contains this exact tree, so generated parts
        // of other projects stay excluded. Compilations are cached by the workspace, and the
        // symbol's locations come from those same compilations.
        foreach (var project in scopedProjects)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken);
            if (compilation != null && compilation.ContainsSyntaxTree(tree))
                return true;
        }

        return false;
    }

    /// <summary>
    /// In-source locations of <paramref name="symbol"/> plus those of its linked partial parts
    /// (partial method definition / implementation, including partial constructors, and partial
    /// property / event definition / implementation), deduplicated, with the resolved symbol's
    /// own locations first.
    /// </summary>
    private static IEnumerable<Location> GetLocationsIncludingPartialParts(ISymbol symbol)
    {
        IEnumerable<ISymbol> parts = symbol switch
        {
            IMethodSymbol method => PartialMethodHelpers.GetPartialMethodParts(method),
            IPropertySymbol property => new ISymbol?[]
            {
                property,
                property.PartialDefinitionPart,
                property.PartialImplementationPart
            }.OfType<ISymbol>(),
            IEventSymbol @event => new ISymbol?[]
            {
                @event,
                @event.PartialDefinitionPart,
                @event.PartialImplementationPart
            }.OfType<ISymbol>(),
            _ => [symbol]
        };

        return parts
            .SelectMany(part => part.Locations)
            .Where(l => l.IsInSource)
            .Distinct();
    }
}
