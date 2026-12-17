using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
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
/// Finds all references to a symbol across the solution (or within one project when
/// <see cref="FindReferencesParams.ProjectPath"/> is set), optionally narrowed to reference sites in one
/// namespace (<see cref="FindReferencesParams.NamespaceFilter"/>), optionally to reference sites
/// whose enclosing symbol has a given declared accessibility
/// (<see cref="FindReferencesParams.AccessibilityFilter"/>), optionally to reference sites whose
/// enclosing symbol's simple name contains a substring (<see cref="FindReferencesParams.NameFilter"/>),
/// optionally to reference sites whose enclosing symbol has one symbol kind
/// (<see cref="FindReferencesParams.KindFilter"/>), and optionally to static or instance reference
/// sites (<see cref="FindReferencesParams.StaticFilter"/>).
/// Delegates to Roslyn's SymbolFinder.FindReferencesAsync.
/// </summary>
public sealed class FindReferencesOperation : QueryOperationBase<FindReferencesParams, FindReferencesResult>
{
    /// <inheritdoc />
    public FindReferencesOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(FindReferencesParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

        if (!File.Exists(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        SymbolTargetValidator.Validate(@params.Line, @params.Column, @params.SymbolName);

        if (@params.MaxResults.HasValue && @params.MaxResults.Value < 1)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "maxResults must be >= 1.");

        ResultFileFilter.Validate(@params.ReferenceFile, "referenceFile");

        ProjectPathFilter.Validate(@params.ProjectPath);

        AccessibilityFilterParser.Parse(@params.AccessibilityFilter);

        // Same parsing and InvalidSymbolKind error as search_symbols / get_document_outline /
        // get_symbol_info / find_implementations / get_type_hierarchy / find_callers kindFilter.
        SymbolKindFilterParser.Parse(@params.KindFilter);
    }

    /// <inheritdoc />
    protected override async Task<QueryResult<FindReferencesResult>> ExecuteCoreAsync(
        Guid operationId,
        FindReferencesParams @params,
        CancellationToken cancellationToken)
    {
        // Optional projectPath scope (same validation / matching as get_diagnostics and search_symbols):
        // resolved up front so a project that is not in the workspace fails with SourceNotInWorkspace
        // instead of an empty result. Every target-framework variant of a multi-targeted project
        // shares that path, so all of their ProjectIds are in scope.
        var projectScope = string.IsNullOrWhiteSpace(@params.ProjectPath)
            ? null
            : ProjectPathFilter.SelectProjects(Context.Solution, @params.ProjectPath)
                .Select(project => project.Id)
                .ToHashSet();

        // Resolve the symbol
        var resolved = await SymbolResolver.ResolveSymbolAsync(
            @params.SourceFile, @params.SymbolName, @params.Line, @params.Column, cancellationToken);

        var symbol = resolved.Symbol;

        // Find all references via Roslyn
        var referencedSymbols = (await SymbolFinder.FindReferencesAsync(
            symbol, Context.Solution, cancellationToken)).ToList();

        var locations = new List<ReferenceLocationInfo>();
        var totalCount = 0;
        var maxResults = @params.MaxResults ?? int.MaxValue;
        var includeDeclaration = @params.IncludeDeclaration ?? true;
        // Optional referenceFile filter: compare canonical path keys so aliases such as
        // "src/../Consumer.cs" still match Roslyn's canonical location paths, and compare those
        // keys with OrdinalIgnoreCase (the documented contract, same as find_callers callerFile /
        // search_symbols sourceFile) so paths that differ only by letter case also match, even on
        // case-sensitive volumes. Definition locations (includeDeclaration) are filtered the same
        // way: the declaration is only reported when it is located in referenceFile.
        var referenceFileKey = string.IsNullOrWhiteSpace(@params.ReferenceFile)
            ? null
            : PathResolver.GetPathComparisonKey(@params.ReferenceFile);
        var locationKeyCache = referenceFileKey == null
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal);

        bool IsInReferenceFile(string? locationPath)
        {
            if (referenceFileKey == null) return true;
            if (string.IsNullOrWhiteSpace(locationPath)) return false;

            if (!locationKeyCache!.TryGetValue(locationPath, out var locationKey))
            {
                locationKey = PathResolver.GetPathComparisonKey(locationPath);
                locationKeyCache[locationPath] = locationKey;
            }

            return string.Equals(locationKey, referenceFileKey, StringComparison.OrdinalIgnoreCase);
        }

        // Optional projectPath filter: keep only locations whose document belongs to a matched project.
        bool IsInProjectScope(DocumentId? documentId) =>
            projectScope == null || (documentId != null && projectScope.Contains(documentId.ProjectId));

        // All site filters share one resolver so each file is bound at most once.
        var siteResolver = new SiteEnclosingSymbolResolver(Context);

        // Optional namespaceFilter (same normalization / matching as search_symbols and
        // find_implementations): keep only locations whose reference site, i.e. the symbol enclosing
        // the location (member, type, or namespace declaration), lives in the filter namespace or one
        // nested inside it. The target symbol's own namespace is irrelevant (it is the same for every
        // reference). Null when no filter applies.
        var namespaceScope = NamespaceSiteScope.Create(Context, @params.NamespaceFilter, siteResolver);

        // Optional accessibilityFilter / nameFilter / kindFilter / staticFilter (same values / parsing as
        // search_symbols / find_callers / get_diagnostics): keep only locations whose site symbol matches
        // every set filter (exact DeclaredAccessibility; simple Name containing the trimmed value, ordinal
        // case-insensitive; SymbolKindMapper kind — methods / constructors / accessors → Method, field
        // initializers → Field or Constant, auto-property / field-like event initializers → Property / Event
        // (the synthesized backing field is associated to the declared member), property definitions →
        // Property; IsStatic). For a usage the
        // site is the member / type / namespace enclosing it (the same enclosing-symbol notion
        // namespaceFilter uses, not the target symbol); for a definition location it is the declared
        // symbol itself (see <see cref="DeclaringSiteSymbol"/>). Namespace-level sites (using aliases, a
        // top-level type's base list, top-level statements, a namespace's own declaration) never match a
        // set filter. Omitted / blank values impose no filter. Invalid values already rejected in
        // ValidateParams.
        var siteSymbolFilter = SiteSymbolFilter.Create(
            @params.AccessibilityFilter, @params.NameFilter, @params.KindFilter, @params.StaticFilter);

        // FindReferences returns a property/event and its synthesized backing field as separate
        // entries. After associating the field to the declared member, both definition locations
        // share the same source span and would be reported twice. Skip the backing-field
        // definition when the associated member is already in the result set.
        var referencedDefinitions = referencedSymbols
            .Select(s => s.Definition)
            .ToHashSet(SymbolEqualityComparer.Default);

        var candidates = new List<(Location Location, string File, int Line, int Column, bool IsDefinition)>();

        foreach (var referencedSymbol in referencedSymbols)
        {
            // Every definition location of this entry declares the same symbol, so its accessibility /
            // name site is computed once.
            var definitionSiteSymbol = DeclaringSiteSymbol.Resolve(referencedSymbol.Definition);

            // Add the definition itself (skipped entirely when includeDeclaration is false, and
            // skipped for a synthesized backing field whose associated property or event is already
            // listed — that member's definition is the same source span).
            var includeThisDefinition = includeDeclaration
                && (DeclaringSiteSymbol.AssociateSynthesizedBackingField(referencedSymbol.Definition)
                        is not { } associatedDefinition
                    || SymbolEqualityComparer.Default.Equals(associatedDefinition, referencedSymbol.Definition)
                    || !referencedDefinitions.Contains(associatedDefinition));
            var definitionLocations = includeThisDefinition
                ? referencedSymbol.Definition.Locations.Where(l => l.IsInSource)
                : Enumerable.Empty<Location>();
            foreach (var defLocation in definitionLocations)
            {
                var lineSpan = defLocation.GetLineSpan();

                // Optional referenceFile / projectPath / namespaceFilter / accessibilityFilter /
                // nameFilter / kindFilter / staticFilter filters run before maxResults so TotalCount / Truncated
                // reflect the filtered set.
                if (!IsInReferenceFile(lineSpan.Path)) continue;
                if (projectScope != null && !IsInProjectScope(Context.Solution.GetDocumentId(defLocation.SourceTree))) continue;
                if (namespaceScope != null
                    && !await namespaceScope.ContainsAsync(
                        defLocation.SourceTree, Context.Solution.GetDocument(defLocation.SourceTree), defLocation.SourceSpan.Start,
                        cancellationToken))
                    continue;
                if (!siteSymbolFilter.Matches(definitionSiteSymbol)) continue;

                totalCount++;
                candidates.Add((defLocation, lineSpan.Path, lineSpan.StartLinePosition.Line + 1,
                    lineSpan.StartLinePosition.Character + 1, IsDefinition: true));
            }

            // Add each reference
            foreach (var refLocation in referencedSymbol.Locations)
            {
                if (refLocation.Document == null) continue;

                var span = refLocation.Location.GetLineSpan();
                var file = refLocation.Document.FilePath ?? span.Path;

                // Same filters as definition locations, applied to the reported File path and the
                // reference's own document.
                if (!IsInReferenceFile(file)) continue;
                if (!IsInProjectScope(refLocation.Document.Id)) continue;
                if (namespaceScope != null
                    && !await namespaceScope.ContainsAsync(
                        refLocation.Location.SourceTree, refLocation.Document, refLocation.Location.SourceSpan.Start,
                        cancellationToken))
                    continue;
                if (siteSymbolFilter.IsActive
                    && !siteSymbolFilter.Matches(DeclaringSiteSymbol.Resolve(await siteResolver.GetEnclosingSymbolAsync(
                        refLocation.Location.SourceTree, refLocation.Document, refLocation.Location.SourceSpan.Start,
                        cancellationToken))))
                    continue;

                totalCount++;
                candidates.Add((refLocation.Location, file, span.StartLinePosition.Line + 1,
                    span.StartLinePosition.Character + 1, IsDefinition: false));
            }
        }

        // Collection-expression spread elements bind GetEnumerator / MoveNext / Current with no
        // name token, so SymbolFinder.FindReferencesAsync does not report them; add those sites
        // here so the same filters apply. #3428
        foreach (var site in await CollectionSpreadEnumeratorSiteFinder.FindAsync(symbol, Context.Solution, cancellationToken))
        {
            var siteLineSpan = site.Location.GetLineSpan();
            var siteFile = site.Document.FilePath ?? siteLineSpan.Path;
            var siteLine = siteLineSpan.StartLinePosition.Line + 1;
            var siteColumn = siteLineSpan.StartLinePosition.Character + 1;
            if (candidates.Any(c => c.Line == siteLine && c.Column == siteColumn &&
                                    string.Equals(c.File, siteFile, StringComparison.Ordinal)))
            {
                continue;
            }

            if (!IsInReferenceFile(siteFile)) continue;
            if (!IsInProjectScope(site.Document.Id)) continue;
            if (namespaceScope != null
                && !await namespaceScope.ContainsAsync(
                    site.Location.SourceTree, site.Document, site.Location.SourceSpan.Start, cancellationToken))
                continue;
            if (siteSymbolFilter.IsActive
                && !siteSymbolFilter.Matches(DeclaringSiteSymbol.Resolve(await siteResolver.GetEnclosingSymbolAsync(
                    site.Location.SourceTree, site.Document, site.Location.SourceSpan.Start, cancellationToken))))
                continue;

            totalCount++;
            candidates.Add((site.Location, siteFile, siteLine, siteColumn, IsDefinition: false));
        }

        // Implicit DisposeAsync references from await using and enumerator Dispose references from
        // foreach are not reported by SymbolFinder.FindReferencesAsync; add them here so the same
        // filters apply. #3363
        foreach (var site in await ImplicitDisposeSiteFinder.FindAsync(symbol, Context.Solution, cancellationToken))
        {
            var siteLineSpan = site.Location.GetLineSpan();
            var siteFile = site.Document.FilePath ?? siteLineSpan.Path;
            var siteLine = siteLineSpan.StartLinePosition.Line + 1;
            var siteColumn = siteLineSpan.StartLinePosition.Character + 1;
            if (candidates.Any(c => c.Line == siteLine && c.Column == siteColumn &&
                                    string.Equals(c.File, siteFile, StringComparison.Ordinal)))
            {
                continue;
            }

            if (!IsInReferenceFile(siteFile)) continue;
            if (!IsInProjectScope(site.Document.Id)) continue;
            if (namespaceScope != null
                && !await namespaceScope.ContainsAsync(
                    site.Location.SourceTree, site.Document, site.Location.SourceSpan.Start, cancellationToken))
                continue;
            if (siteSymbolFilter.IsActive
                && !siteSymbolFilter.Matches(DeclaringSiteSymbol.Resolve(await siteResolver.GetEnclosingSymbolAsync(
                    site.Location.SourceTree, site.Document, site.Location.SourceSpan.Start, cancellationToken))))
                continue;

            totalCount++;
            candidates.Add((site.Location, siteFile, siteLine, siteColumn, IsDefinition: false));
        }

        // Implicit op_True / op_False invocations have no token, so SymbolFinder misses them; add them
        // through the same referenceFile / projectPath / site filters (#3362).
        if (ImplicitTrueFalseOperatorUsages.IsTrueOrFalseOperator(symbol))
        {
            var seen = candidates
                .Select(c => (c.Location.SourceTree, c.Location.SourceSpan))
                .ToHashSet();
            foreach (var (implicitDocument, implicitLocation) in await ImplicitTrueFalseOperatorUsages.FindAsync(
                         symbol, Context.Solution, cancellationToken))
            {
                if (!seen.Add((implicitLocation.SourceTree, implicitLocation.SourceSpan))) continue;

                var span = implicitLocation.GetLineSpan();
                var file = implicitDocument.FilePath ?? span.Path;
                if (!IsInReferenceFile(file)) continue;
                if (!IsInProjectScope(implicitDocument.Id)) continue;
                if (namespaceScope != null
                    && !await namespaceScope.ContainsAsync(
                        implicitLocation.SourceTree, implicitDocument, implicitLocation.SourceSpan.Start,
                        cancellationToken))
                    continue;
                if (siteSymbolFilter.IsActive
                    && !siteSymbolFilter.Matches(DeclaringSiteSymbol.Resolve(await siteResolver.GetEnclosingSymbolAsync(
                        implicitLocation.SourceTree, implicitDocument, implicitLocation.SourceSpan.Start,
                        cancellationToken))))
                    continue;

                totalCount++;
                candidates.Add((implicitLocation, file, span.StartLinePosition.Line + 1,
                    span.StartLinePosition.Character + 1, IsDefinition: false));
            }
        }

        // SymbolFinder.FindReferencesAsync makes no ordering promise (the order changes from run to run),
        // so sort every matching location deterministically before maxResults keeps the first N (#3043):
        // file path (ordinal), then line, then column, a definition before a reference at the same
        // position. Snippets are read only for the returned locations.
        if (@params.Summary == true)
        {
            // Summary mode: count every matching location per file; maxResults does not apply and no
            // snippets are read. The first location of a file uses the same order as the row list.
            var files = candidates
                .GroupBy(c => c.File, StringComparer.Ordinal)
                .Select(g =>
                {
                    var first = g.OrderBy(c => c.Line).ThenBy(c => c.Column).ThenBy(c => c.IsDefinition ? 0 : 1).First();
                    return new ReferenceFileSummary
                    {
                        File = g.Key,
                        Count = g.Count(),
                        DefinitionCount = g.Count(c => c.IsDefinition),
                        Line = first.Line,
                        Column = first.Column
                    };
                })
                .OrderByDescending(f => f.Count)
                .ThenBy(f => f.File, StringComparer.Ordinal)
                .ToList();

            return QueryResult<FindReferencesResult>.Succeeded(operationId, new FindReferencesResult
            {
                SymbolName = symbol.Name,
                FullyQualifiedName = symbol.ToDisplayString(),
                References = [],
                TotalCount = totalCount,
                Truncated = false,
                Files = files,
                FileCount = files.Count
            });
        }

        foreach (var candidate in candidates
            .OrderBy(c => c.File, StringComparer.Ordinal)
            .ThenBy(c => c.Line)
            .ThenBy(c => c.Column)
            .ThenBy(c => c.IsDefinition ? 0 : 1)
            .Take(maxResults))
        {
            var snippet = await LocationSnippetHelpers.GetLineSnippetAsync(candidate.Location, cancellationToken);

            locations.Add(new ReferenceLocationInfo
            {
                File = candidate.File,
                Line = candidate.Line,
                Column = candidate.Column,
                ContextSnippet = snippet,
                IsWriteAccess = false,
                IsDefinition = candidate.IsDefinition
            });
        }

        var result = new FindReferencesResult
        {
            SymbolName = symbol.Name,
            FullyQualifiedName = symbol.ToDisplayString(),
            References = locations,
            TotalCount = totalCount,
            Truncated = totalCount > locations.Count
        };

        return QueryResult<FindReferencesResult>.Succeeded(operationId, result);
    }
}
