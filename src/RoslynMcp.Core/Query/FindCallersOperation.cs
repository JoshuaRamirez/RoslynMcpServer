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
/// Finds all callers of a symbol using Roslyn's SymbolFinder.FindCallersAsync(), across the solution
/// (or within one project when <see cref="FindCallersParams.ProjectPath"/> is set), optionally
/// narrowed to call sites in one namespace (<see cref="FindCallersParams.NamespaceFilter"/>),
/// optionally to calling symbols with a given declared accessibility
/// (<see cref="FindCallersParams.AccessibilityFilter"/>), optionally to calling symbols whose
/// simple name contains a substring (<see cref="FindCallersParams.NameFilter"/>), optionally to
/// calling symbols of one symbol kind (<see cref="FindCallersParams.KindFilter"/>), and optionally to
/// static or instance calling symbols (<see cref="FindCallersParams.StaticFilter"/>).
/// </summary>
public sealed class FindCallersOperation : QueryOperationBase<FindCallersParams, FindCallersResult>
{
    /// <inheritdoc />
    public FindCallersOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(FindCallersParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

        SymbolTargetValidator.Validate(@params.Line, @params.Column, @params.SymbolName);

        if (@params.MaxResults.HasValue && @params.MaxResults.Value < 1)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "maxResults must be >= 1.");

        if (!File.Exists(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        ResultFileFilter.Validate(@params.CallerFile, "callerFile");

        ProjectPathFilter.Validate(@params.ProjectPath);

        AccessibilityFilterParser.Parse(@params.AccessibilityFilter);

        // Same parsing and InvalidSymbolKind error as search_symbols / get_document_outline /
        // get_symbol_info / find_implementations / get_type_hierarchy kindFilter.
        SymbolKindFilterParser.Parse(@params.KindFilter);
    }

    /// <inheritdoc />
    protected override async Task<QueryResult<FindCallersResult>> ExecuteCoreAsync(
        Guid operationId,
        FindCallersParams @params,
        CancellationToken cancellationToken)
    {
        // Optional projectPath scope (same validation / matching as get_diagnostics, search_symbols and
        // find_references): resolved up front so a project that is not in the workspace fails with
        // SourceNotInWorkspace instead of an empty result. Every target-framework variant of a
        // multi-targeted project shares that path, so all of their ProjectIds are in scope.
        var projectScope = string.IsNullOrWhiteSpace(@params.ProjectPath)
            ? null
            : ProjectPathFilter.SelectProjects(Context.Solution, @params.ProjectPath)
                .Select(project => project.Id)
                .ToHashSet();

        var resolved = await SymbolResolver.ResolveSymbolAsync(
            @params.SourceFile, @params.SymbolName, @params.Line, @params.Column, cancellationToken);

        var symbol = resolved.Symbol;
        var callerResults = await SymbolFinder.FindCallersAsync(symbol, Context.Solution, cancellationToken);

        var callers = new List<CallerInfo>();
        var totalCount = 0;
        var maxResults = @params.MaxResults ?? int.MaxValue;
        // Compare canonical path keys so aliases such as "src/../Caller.cs" still match Roslyn's
        // canonical location paths, and compare those keys with OrdinalIgnoreCase (the documented
        // contract, same as search_symbols / get_diagnostics sourceFile) so paths that differ only
        // by letter case also match, even on case-sensitive volumes.
        var callerFileKey = string.IsNullOrWhiteSpace(@params.CallerFile)
            ? null
            : PathResolver.GetPathComparisonKey(@params.CallerFile);
        var locationKeyCache = callerFileKey == null
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal);

        // Optional namespaceFilter (same normalization / matching as search_symbols /
        // find_implementations / find_references): keep only call sites whose enclosing symbol
        // (member, type, or namespace declaration) lives in the filter namespace or one nested
        // inside it. The target symbol's own namespace is irrelevant. Null when no filter applies.
        var namespaceScope = NamespaceSiteScope.Create(Context, @params.NamespaceFilter);

        // Optional accessibilityFilter / nameFilter / kindFilter / staticFilter on the calling symbol (same
        // ResultSymbolFilter as find_implementations / get_type_hierarchy / get_symbol_info):
        // - accessibilityFilter: exact DeclaredAccessibility match (same values / parsing as search_symbols
        //   accessibilityFilter). Invalid values already rejected in ValidateParams.
        // - nameFilter: simple Name contains the trimmed value, ordinal case-insensitive. Free text, so there is
        //   no validation error.
        // - kindFilter: SymbolKindMapper kind (methods / constructors / lambdas → Method, property bodies →
        //   Property, field initializers → Field or Constant, auto-property / field-like event initializers →
        //   Property / Event after associating the synthesized backing field). Invalid values already
        //   rejected in ValidateParams.
        // - staticFilter: ISymbol.IsStatic equality (find_references / get_diagnostics staticFilter judge sites
        //   differently).
        // Omitted / blank values impose no filter. namespaceFilter is deliberately not passed: find_callers judges
        // it per call-site location via NamespaceSiteScope above, not on the calling symbol's containing
        // namespace. abstractFilter is not a find_callers parameter.
        var callingSymbolFilter = ResultSymbolFilter.Create(
            namespaceFilter: null,
            @params.AccessibilityFilter,
            @params.KindFilter,
            @params.NameFilter,
            @params.StaticFilter,
            abstractFilter: null);

        var genericOverrideFilter = GenericOverrideCallerFilter.Create(symbol);

        var candidates = new List<(Location Location, ISymbol CallingSymbol, string File, int Line, int Column,
            string CallerFullyQualifiedName)>();

        foreach (var caller in callerResults)
        {
            // Accessibility / name / kind / static filters run on the calling symbol before location filters /
            // maxResults so TotalCount / Truncated reflect the filtered set. Exact
            // DeclaredAccessibility match (implicit defaults count; protected internal ≠
            // protected / internal). Name is ISymbol.Name substring (OrdinalIgnoreCase). Kind is
            // SymbolKindMapper.Map equality. Static is ISymbol.IsStatic equality.
            // Associate a synthesized auto-property / field-like event backing field to the
            // declared property or event before kind/accessibility/name/static filters and reporting
            // (CallerName / CallerFullyQualifiedName). Ordinary user-declared fields are unchanged.
            var callingSymbol = DeclaringSiteSymbol.AssociateSynthesizedBackingField(caller.CallingSymbol)
                ?? caller.CallingSymbol;
            if (!callingSymbolFilter.Matches(callingSymbol))
                continue;

            foreach (var location in caller.Locations)
            {
                if (!location.IsInSource) continue;

                // #3427: for an indirect (override-mediated) call site of an override whose overridden
                // chain runs through a constructed generic member, drop sites that bind to a different
                // construction of that generic member. Runs before totalCount so TotalCount / Truncated
                // reflect the filtered set.
                if (!caller.IsDirect
                    && genericOverrideFilter != null
                    && !await genericOverrideFilter.KeepsIndirectSiteAsync(Context.Solution, location, cancellationToken))
                    continue;

                var lineSpan = location.GetLineSpan();

                // Optional callerFile / projectPath / namespaceFilter filters run before maxResults
                // (accessibilityFilter / nameFilter / kindFilter / staticFilter already applied on the calling symbol above) so
                // TotalCount / Truncated reflect the filtered set.
                if (callerFileKey != null)
                {
                    var locationPath = lineSpan.Path;
                    if (!locationKeyCache!.TryGetValue(locationPath, out var locationKey))
                    {
                        locationKey = string.IsNullOrWhiteSpace(locationPath)
                            ? locationPath
                            : PathResolver.GetPathComparisonKey(locationPath);
                        locationKeyCache[locationPath] = locationKey;
                    }

                    if (!string.Equals(locationKey, callerFileKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                // Optional projectPath filter: keep only call sites whose document belongs to a
                // matched project, so a file linked into several projects is reported only for the
                // scoped project's document.
                if (projectScope != null)
                {
                    var documentId = Context.Solution.GetDocumentId(location.SourceTree);
                    if (documentId == null || !projectScope.Contains(documentId.ProjectId))
                        continue;
                }

                if (namespaceScope != null
                    && !await namespaceScope.ContainsAsync(
                        location.SourceTree,
                        Context.Solution.GetDocument(location.SourceTree),
                        location.SourceSpan.Start,
                        cancellationToken))
                    continue;

                totalCount++;
                candidates.Add((location, callingSymbol, lineSpan.Path, lineSpan.StartLinePosition.Line + 1,
                    lineSpan.StartLinePosition.Character + 1, callingSymbol.ToDisplayString()));
            }
        }

        // Collection-expression spread elements bind GetEnumerator / MoveNext / Current with no
        // name token, so SymbolFinder.FindCallersAsync does not report them; add those sites here
        // so the same filters apply. #3428
        foreach (var site in await CollectionSpreadEnumeratorSiteFinder.FindAsync(symbol, Context.Solution, cancellationToken))
        {
            // Same calling symbol Roslyn's FindCallersAsync reports: out of lambdas / anonymous
            // methods to the member, accessors to their property / indexer / event, backing fields
            // to their property / event; the filters judge that symbol.
            var siteCaller = DeclaringSiteSymbol.ResolveCallingSymbol(site.EnclosingSymbol);
            if (siteCaller == null || !callingSymbolFilter.Matches(siteCaller))
                continue;

            var siteLineSpan = site.Location.GetLineSpan();
            var siteFile = site.Document.FilePath ?? siteLineSpan.Path;
            if (candidates.Any(c => c.Line == siteLineSpan.StartLinePosition.Line + 1 &&
                                    c.Column == siteLineSpan.StartLinePosition.Character + 1 &&
                                    string.Equals(c.File, siteFile, StringComparison.Ordinal)))
            {
                continue;
            }

            if (callerFileKey != null &&
                !string.Equals(PathResolver.GetPathComparisonKey(siteFile), callerFileKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (projectScope != null && !projectScope.Contains(site.Document.Id.ProjectId))
                continue;

            if (namespaceScope != null
                && !await namespaceScope.ContainsAsync(
                    site.Location.SourceTree, site.Document, site.Location.SourceSpan.Start, cancellationToken))
                continue;

            totalCount++;
            candidates.Add((site.Location, siteCaller, siteFile, siteLineSpan.StartLinePosition.Line + 1,
                siteLineSpan.StartLinePosition.Character + 1, siteCaller.ToDisplayString()));
        }

        // Implicit DisposeAsync calls from await using and enumerator Dispose calls from foreach are
        // not reported by SymbolFinder.FindCallersAsync; add them here so the same filters apply. #3363
        foreach (var site in await ImplicitDisposeSiteFinder.FindAsync(symbol, Context.Solution, cancellationToken))
        {
            // Same calling-symbol mapping as Roslyn's own callers (accessor -> property / indexer /
            // event, lambda -> enclosing member), so CallerName and the filters match explicit calls.
            var siteCaller = DeclaringSiteSymbol.ResolveCallingSymbol(site.EnclosingSymbol);
            if (siteCaller == null || !callingSymbolFilter.Matches(siteCaller))
                continue;

            var siteLineSpan = site.Location.GetLineSpan();
            var siteFile = site.Document.FilePath ?? siteLineSpan.Path;
            if (candidates.Any(c => c.Line == siteLineSpan.StartLinePosition.Line + 1 &&
                                    c.Column == siteLineSpan.StartLinePosition.Character + 1 &&
                                    string.Equals(c.File, siteFile, StringComparison.Ordinal)))
            {
                continue;
            }

            if (callerFileKey != null &&
                !string.Equals(PathResolver.GetPathComparisonKey(siteFile), callerFileKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (projectScope != null && !projectScope.Contains(site.Document.Id.ProjectId))
                continue;

            if (namespaceScope != null
                && !await namespaceScope.ContainsAsync(
                    site.Location.SourceTree, site.Document, site.Location.SourceSpan.Start, cancellationToken))
                continue;

            totalCount++;
            candidates.Add((site.Location, siteCaller, siteFile, siteLineSpan.StartLinePosition.Line + 1,
                siteLineSpan.StartLinePosition.Character + 1, siteCaller.ToDisplayString()));
        }

        // Implicit op_True / op_False invocations have no token, so SymbolFinder misses them; add the
        // enclosing member of each implicit site as a caller, through the same filters (#3362).
        if (ImplicitTrueFalseOperatorUsages.IsTrueOrFalseOperator(symbol))
        {
            var seen = candidates
                .Select(c => (c.Location.SourceTree, c.Location.SourceSpan))
                .ToHashSet();
            var implicitSiteResolver = new SiteEnclosingSymbolResolver(Context);
            foreach (var (implicitDocument, implicitLocation) in await ImplicitTrueFalseOperatorUsages.FindAsync(
                         symbol, Context.Solution, cancellationToken))
            {
                if (!seen.Add((implicitLocation.SourceTree, implicitLocation.SourceSpan))) continue;

                var enclosing = await implicitSiteResolver.GetEnclosingSymbolAsync(
                    implicitLocation.SourceTree, implicitDocument, implicitLocation.SourceSpan.Start, cancellationToken);
                // Same calling-symbol mapping as Roslyn's own callers and the implicit Dispose sites above
                // (lambda -> enclosing member, accessor incl. event raise -> property / event, backing
                // field -> property / event); local functions stay their own calling symbol.
                var callingSymbol = DeclaringSiteSymbol.ResolveCallingSymbol(enclosing);
                if (callingSymbol == null) continue;
                if (!callingSymbolFilter.Matches(callingSymbol)) continue;

                var lineSpan = implicitLocation.GetLineSpan();
                if (callerFileKey != null)
                {
                    var locationPath = lineSpan.Path;
                    if (!locationKeyCache!.TryGetValue(locationPath, out var locationKey))
                    {
                        locationKey = string.IsNullOrWhiteSpace(locationPath)
                            ? locationPath
                            : PathResolver.GetPathComparisonKey(locationPath);
                        locationKeyCache[locationPath] = locationKey;
                    }

                    if (!string.Equals(locationKey, callerFileKey, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                if (projectScope != null && !projectScope.Contains(implicitDocument.Id.ProjectId))
                    continue;

                if (namespaceScope != null
                    && !await namespaceScope.ContainsAsync(
                        implicitLocation.SourceTree, implicitDocument, implicitLocation.SourceSpan.Start,
                        cancellationToken))
                    continue;

                totalCount++;
                candidates.Add((implicitLocation, callingSymbol, lineSpan.Path, lineSpan.StartLinePosition.Line + 1,
                    lineSpan.StartLinePosition.Character + 1, callingSymbol.ToDisplayString()));
            }
        }

        if (@params.Summary == true)
        {
            // Summary mode: count every matching call site per file without reading snippets; maxResults
            // does not apply. The first call site of a file uses the same order as the row list.
            var files = candidates
                .GroupBy(c => c.File, StringComparer.Ordinal)
                .Select(g =>
                {
                    var first = g
                        .OrderBy(c => c.Line)
                        .ThenBy(c => c.Column)
                        .ThenBy(c => c.CallerFullyQualifiedName, StringComparer.Ordinal)
                        .First();
                    return new CallerFileSummary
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

            return QueryResult<FindCallersResult>.Succeeded(operationId, new FindCallersResult
            {
                SymbolName = symbol.Name,
                FullyQualifiedName = symbol.ToDisplayString(),
                Callers = [],
                TotalCount = totalCount,
                Truncated = false,
                Files = files,
                FileCount = files.Count
            });
        }

        // SymbolFinder.FindCallersAsync makes no ordering promise (the order changes from run to run), so
        // sort every matching call site deterministically before maxResults keeps the first N (#3044):
        // file path (ordinal), then line, then column, then the caller's fully qualified name. Snippets
        // are read only for the returned call sites.
        foreach (var candidate in candidates
            .OrderBy(c => c.File, StringComparer.Ordinal)
            .ThenBy(c => c.Line)
            .ThenBy(c => c.Column)
            .ThenBy(c => c.CallerFullyQualifiedName, StringComparer.Ordinal)
            .Take(maxResults))
        {
            var snippet = await LocationSnippetHelpers.GetLineSnippetAsync(candidate.Location, cancellationToken);

            callers.Add(new CallerInfo
            {
                CallerName = candidate.CallingSymbol.Name,
                CallerFullyQualifiedName = candidate.CallerFullyQualifiedName,
                File = candidate.File,
                Line = candidate.Line,
                Column = candidate.Column,
                Snippet = snippet
            });
        }

        var result = new FindCallersResult
        {
            SymbolName = symbol.Name,
            FullyQualifiedName = symbol.ToDisplayString(),
            Callers = callers,
            TotalCount = totalCount,
            Truncated = totalCount > callers.Count
        };

        return QueryResult<FindCallersResult>.Succeeded(operationId, result);
    }
}
