using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.FileSystem;
using RoslynMcp.Core.Refactoring.Base;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Refactoring.Inline;

/// <summary>
/// Inlines a method by replacing call sites with the method body and optionally
/// removing the method. Optional <c>allFiles</c> walks every C# document (or the
/// optional single <c>sourceFile</c>) and inlines every eligible method, skipping
/// ineligible methods rather than throwing.
/// </summary>
public sealed class InlineMethodOperation : RefactoringOperationBase<InlineMethodParams>
{
    private static readonly Regex IdentifierPattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.Compiled);

    private static readonly SyntaxAnnotation TargetMethodAnnotation = new("RoslynMcp.InlineMethod.Target");

    /// <summary>
    /// Creates a new inline method operation.
    /// </summary>
    public InlineMethodOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(InlineMethodParams @params) => Validate(@params);

    /// <summary>
    /// Validates inline-method inputs. Internal so tests can exercise rules
    /// without loading a workspace.
    /// </summary>
    internal static void Validate(InlineMethodParams @params)
    {
        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.MethodName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue ||
                @params.CallSiteLocation != null)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with methodName, line, column, or callSiteLocation.");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.MethodName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "methodName is required.");

        var sourceFile = @params.SourceFile!;
        var methodName = @params.MethodName!;

        SourceFilePathHelpers.ValidateSourceFilePath(sourceFile);

        if (!File.Exists(sourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {sourceFile}");

        if (!IdentifierPattern.IsMatch(SyntaxIdentifierValidation.NormalizeIdentifier(methodName)))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, $"'{methodName}' is not a valid method name.");

        if (@params.Line.HasValue && @params.Line < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "line must be >= 1.");

        if (@params.Column.HasValue && @params.Column < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        if (@params.CallSiteLocation != null)
        {
            if (string.IsNullOrWhiteSpace(@params.CallSiteLocation.File))
                throw new RefactoringException(ErrorCodes.MissingRequiredParam, "callSiteLocation.file is required.");

            if (!PathResolver.IsAbsolutePath(@params.CallSiteLocation.File))
                throw new RefactoringException(ErrorCodes.InvalidSourcePath, "callSiteLocation.file must be an absolute path.");

            if (!PathResolver.IsValidCSharpFilePath(@params.CallSiteLocation.File))
                throw new RefactoringException(ErrorCodes.InvalidSourcePath, "callSiteLocation.file must be a .cs file.");

            if (@params.CallSiteLocation.Line < 1)
                throw new RefactoringException(ErrorCodes.InvalidLineNumber, "callSiteLocation.line must be >= 1.");

            if (@params.CallSiteLocation.Column < 1)
                throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "callSiteLocation.column must be >= 1.");
        }
    }

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        InlineMethodParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        var sourceFile = @params.SourceFile!;
        var methodName = @params.MethodName!;

        var document = GetDocumentOrThrow(sourceFile);
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);

        if (root == null || semanticModel == null)
        {
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        }

        var methodSyntax = FindMethodDeclaration(root, @params);
        var methodSymbol = semanticModel.GetDeclaredSymbol(methodSyntax, cancellationToken) as IMethodSymbol
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not resolve method symbol.");

        ValidateInlineable(methodSyntax, methodSymbol, semanticModel, cancellationToken);

        var callSites = await FindCallSitesAsync(methodSymbol, methodSyntax, document, @params, cancellationToken);
        if (callSites.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.NoCallSitesFound,
                $"No call sites found for method '{methodName}'.");
        }

        await ValidateCallSitesAsync(methodSyntax, methodSymbol, callSites, semanticModel, cancellationToken);

        var removeMethod = @params.RemoveMethod && @params.CallSiteLocation == null;
        if (removeMethod && HasNonInvocationSelfReference(methodSyntax, methodSymbol, semanticModel, cancellationToken))
        {
            throw new RefactoringException(
                ErrorCodes.MethodIsRecursive,
                $"Method '{methodSymbol.Name}' refers to itself (method group or nameof) and cannot be removed after inlining.");
        }

        var newSolution = await ApplyInliningAsync(
            document,
            methodSyntax,
            methodSymbol,
            callSites,
            removeMethod,
            cancellationToken);

        if (@params.Preview)
        {
            return await CreatePreviewResultAsync(
                operationId,
                @params,
                document,
                newSolution,
                callSites.Count,
                removeMethod,
                cancellationToken);
        }

        var commitResult = await CommitChangesAsync(newSolution, cancellationToken);

        return RefactoringResult.Succeeded(
            operationId,
            new FileChanges
            {
                FilesModified = commitResult.FilesModified,
                FilesCreated = commitResult.FilesCreated,
                FilesDeleted = commitResult.FilesDeleted
            },
            new Contracts.Models.SymbolInfo
            {
                Name = methodName,
                FullyQualifiedName = methodSymbol.ToDisplayString(),
                Kind = Contracts.Enums.SymbolKind.Method
            },
            callSites.Count,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>InlineConstantOperation.ExecuteAllFilesAsync</c>
    /// / <c>InlineVariableOperation.ExecuteAllFilesAsync</c>) and inlines
    /// every eligible <see cref="MethodDeclarationSyntax"/>. Optional
    /// <c>sourceFile</c> limits via
    /// <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>.
    /// Linked documents that share a physical path are rewritten once and the
    /// same text is applied to every sibling <see cref="DocumentId"/>
    /// (<see cref="PathResolver.GetPathComparisonKey"/>). Ineligible methods
    /// (no body, virtual/override/abstract, interface impl, recursive,
    /// unsupported control flow, no call sites, method-group / foreign-receiver
    /// / side-effect call sites, uneditable / source-generated docs) are
    /// skipped rather than failing the walk. Deterministic <c>SpanStart</c>
    /// order within a file. When every file is a no-op, succeeds with empty
    /// changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        InlineMethodParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        // One physical path may appear as multiple Documents when linked into
        // several projects. Discover methods once per normalized path.
        var documentGroups = AllFilesDocumentHelpers.GroupByLinkedPath(allDocuments);

        var inlinedCountByDoc = new Dictionary<DocumentId, int>();
        var processedMethods = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);

        foreach (var linkedDocuments in documentGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var primary = linkedDocuments.FirstOrDefault(d =>
                d is not SourceGeneratedDocument &&
                DocumentEditableHelpers.IsDocumentEditable(d, Context.Workspace));
            if (primary == null)
                continue;

            while (true)
            {
                var currentDocument = currentSolution.GetDocument(primary.Id);
                if (currentDocument == null ||
                    currentDocument is SourceGeneratedDocument ||
                    !DocumentEditableHelpers.IsDocumentEditable(currentDocument, Context.Workspace))
                {
                    break;
                }

                var root = await currentDocument.GetSyntaxRootAsync(cancellationToken);
                var semanticModel = await currentDocument.GetSemanticModelAsync(cancellationToken);
                if (root == null || semanticModel == null)
                    break;

                Solution? updated = null;
                foreach (var methodSyntax in FindMethodHelpers.CollectMethods(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var methodSymbol = semanticModel.GetDeclaredSymbol(methodSyntax, cancellationToken) as IMethodSymbol;
                    if (methodSymbol == null || !processedMethods.Add(methodSymbol.OriginalDefinition))
                        continue;

                    try
                    {
                        updated = await TryInlineOneAsync(
                            currentDocument,
                            methodSyntax,
                            methodSymbol,
                            @params.RemoveMethod,
                            cancellationToken);
                    }
                    catch (RefactoringException)
                    {
                        // Skip ineligible methods rather than failing the walk.
                        updated = null;
                    }

                    if (updated != null)
                        break;
                }

                if (updated == null)
                    break;

                // Coalesce linked siblings for every physical path whose text
                // changed in this rewrite (declaring file and any call-site files).
                // Prefer a DocumentId that actually changed so an unchanged
                // sorted-first sibling cannot overwrite the rewrite (Codex/Copilot).
                var beforeSolution = currentSolution;
                currentSolution = await AllFilesDocumentHelpers.CoalesceLinkedDocumentTextAsync(
                    beforeSolution,
                    updated,
                    Context.Workspace,
                    cancellationToken);

                inlinedCountByDoc[primary.Id] =
                    inlinedCountByDoc.GetValueOrDefault(primary.Id) + 1;
            }
        }

        var documentsToCompare = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        var allPendingChanges = new List<PendingChange>();
        var anyChanged = false;
        var previewedPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var document in documentsToCompare)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var originalDocument = originalSolution.GetDocument(document.Id);
            var currentDocument = currentSolution.GetDocument(document.Id);
            if (originalDocument == null || currentDocument == null)
                continue;

            var beforeText = await originalDocument.GetTextAsync(cancellationToken);
            var afterText = await currentDocument.GetTextAsync(cancellationToken);
            if (beforeText.ContentEquals(afterText))
                continue;

            if (@params.Preview)
            {
                var pathKey = PathResolver.GetPathComparisonKey(originalDocument.FilePath!);
                if (!previewedPaths.Add(pathKey))
                    continue;

                var originalRoot = await originalDocument.GetSyntaxRootAsync(cancellationToken);
                var currentRoot = await currentDocument.GetSyntaxRootAsync(cancellationToken);
                if (originalRoot == null || currentRoot == null)
                    continue;

                var span = originalRoot.GetLocation().GetLineSpan();
                var inlinedCount = inlinedCountByDoc.GetValueOrDefault(document.Id);
                if (inlinedCount == 0)
                {
                    foreach (var linkedId in documentsToCompare
                        .Where(d => d.FilePath != null &&
                                    PathResolver.GetPathComparisonKey(d.FilePath!) == pathKey)
                        .Select(d => d.Id))
                    {
                        inlinedCount = Math.Max(inlinedCount, inlinedCountByDoc.GetValueOrDefault(linkedId));
                    }
                }

                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = inlinedCount > 0
                        ? BuildAllFilesDescription(inlinedCount)
                        : "Update references of inlined methods",
                    BeforeSnippet = originalRoot.NormalizeWhitespace().ToFullString().Trim(),
                    AfterSnippet = currentRoot.NormalizeWhitespace().ToFullString().Trim(),
                    StartLine = span.StartLinePosition.Line + 1,
                    EndLine = span.EndLinePosition.Line + 1
                });
                continue;
            }

            anyChanged = true;
        }

        if (@params.Preview)
            return RefactoringResult.PreviewResult(operationId, allPendingChanges);

        if (anyChanged)
        {
            var commitResult = await CommitChangesAsync(currentSolution, cancellationToken);
            return RefactoringResult.Succeeded(operationId,
                new FileChanges
                {
                    FilesModified = commitResult.FilesModified,
                    FilesCreated = commitResult.FilesCreated,
                    FilesDeleted = commitResult.FilesDeleted
                },
                null, 0, 0);
        }

        return RefactoringResult.Succeeded(operationId,
            new FileChanges { FilesModified = [], FilesCreated = [], FilesDeleted = [] },
            null, 0, 0);
    }

    /// <summary>
    /// Preview description for a file that inlined
    /// <paramref name="inlinedCount"/> methods.
    /// </summary>
    internal static string BuildAllFilesDescription(int inlinedCount) =>
        inlinedCount == 1
            ? "Inline method"
            : $"Inline {inlinedCount} methods";

    private async Task<Solution?> TryInlineOneAsync(
        Document document,
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        bool removeMethod,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (root == null || semanticModel == null)
            return null;

        // Rematch against the current root (spans may have shifted).
        var currentMethod = RematchMethod(root, methodSyntax) ?? methodSyntax;

        ValidateInlineable(currentMethod, methodSymbol, semanticModel, cancellationToken);

        if (removeMethod && HasNonInvocationSelfReference(currentMethod, methodSymbol, semanticModel, cancellationToken))
            throw new RefactoringException(
                ErrorCodes.MethodIsRecursive,
                $"Method '{methodSymbol.Name}' refers to itself (method group or nameof) and cannot be removed after inlining.");

        var emptyParams = new InlineMethodParams
        {
            SourceFile = document.FilePath,
            MethodName = methodSymbol.Name,
            RemoveMethod = removeMethod
        };

        var callSites = await FindCallSitesAsync(
            methodSymbol,
            currentMethod,
            document,
            emptyParams,
            cancellationToken);
        if (callSites.Count == 0)
            return null;

        await ValidateCallSitesAsync(currentMethod, methodSymbol, callSites, semanticModel, cancellationToken);

        if (!DocumentEditableHelpers.IsDocumentEditable(document, Context.Workspace))
            return null;

        foreach (var site in callSites)
        {
            if (!DocumentEditableHelpers.IsDocumentEditable(site.Document, Context.Workspace))
                return null;
        }

        return await ApplyInliningAsync(
            document,
            currentMethod,
            methodSymbol,
            callSites,
            removeMethod,
            cancellationToken);
    }

    /// <summary>
    /// Matches <paramref name="methodName"/> to a declaration identifier by
    /// <c>ValueText</c> after <see cref="SyntaxIdentifierValidation.NormalizeIdentifier"/>,
    /// so <c>methodName</c> "class" finds <c>void @class()</c> (#3603).
    /// </summary>
    private static bool MethodNameMatches(SyntaxToken identifier, string methodName) =>
        identifier.ValueText == SyntaxIdentifierValidation.NormalizeIdentifier(methodName);

    internal static MethodDeclarationSyntax FindMethodDeclaration(SyntaxNode root, InlineMethodParams @params)
    {
        var methodName = @params.MethodName
            ?? throw new RefactoringException(ErrorCodes.MissingRequiredParam, "methodName is required.");

        var methods = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => MethodNameMatches(m.Identifier, methodName))
            .ToList();

        if (methods.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.MethodNotFound,
                $"Method '{methodName}' not found.");
        }

        // Line is required when more than one method matches, even if
        // column is set. Column without Line is not a source position:
        // FindMethod would substitute each candidate's own start line and
        // could silently pick the shortest equally-aligned overload.
        // When both are set, pick by identifier/declaration span and do
        // not require the declaration to start on `line` (continuation-
        // line identifier).
        if (methods.Count > 1 && !@params.Line.HasValue)
        {
            var lines = methods
                .Select(StartLine)
                .ToList();
            throw new RefactoringException(
                ErrorCodes.SymbolAmbiguous,
                $"Multiple methods named '{methodName}' found. Provide line number. Options: {string.Join(", ", lines)}");
        }

        if (@params.Column.HasValue)
        {
            var covering = FindMethod(root, methodName, @params.Line, @params.Column);
            if (covering == null)
            {
                throw new RefactoringException(
                    ErrorCodes.MethodNotFound,
                    @params.Line.HasValue
                        ? $"Method '{methodName}' not found at line {@params.Line}."
                        : $"Method '{methodName}' not found.");
            }

            return covering;
        }

        // Omitted column keeps today's MethodName + optional Line identifier
        // start-line pick exactly. Do not force column 1. Do not rewrite
        // line-only to covering-span. A single name match with no line is
        // used as-is; line filters identifier start-line; several start-line
        // hits stay SymbolAmbiguous (do not FirstOrDefault the first same-
        // line overload).
        if (methods.Count == 1 && !@params.Line.HasValue)
            return methods[0];

        IEnumerable<MethodDeclarationSyntax> filtered = methods;
        if (@params.Line.HasValue)
        {
            filtered = filtered.Where(m => StartLine(m) == @params.Line.Value);
        }

        var matches = filtered.ToList();
        if (matches.Count == 1)
            return matches[0];

        if (matches.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.MethodNotFound,
                @params.Line.HasValue
                    ? $"Method '{methodName}' not found at line {@params.Line}."
                    : $"Method '{methodName}' not found.");
        }

        var optionLines = matches
            .Select(StartLine)
            .ToList();
        throw new RefactoringException(
            ErrorCodes.SymbolAmbiguous,
            $"Multiple methods named '{methodName}' found. Provide line number. Options: {string.Join(", ", optionLines)}");
    }

    /// <summary>
    /// Finds a method. Omitted <paramref name="column"/> keeps today's
    /// MethodName + optional Line identifier start-line pick (a single name
    /// match with no line is used as-is; line uses identifier start-line
    /// equality; several start-line hits stay ambiguous at the caller). When
    /// set, picks the smallest method whose identifier or declaration span
    /// covers that 1-based column. Do not require the declaration to start
    /// on <paramref name="line"/> when column is set — a split signature may
    /// put the identifier on a continuation line.
    /// </summary>
    internal static MethodDeclarationSyntax? FindMethod(
        SyntaxNode root,
        string methodName,
        int? line,
        int? column)
    {
        var methods = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => MethodNameMatches(m.Identifier, methodName))
            .ToList();

        if (column.HasValue)
        {
            // When column is set, do not require the declaration to start
            // on `line` — a split signature's identifier may live on a
            // continuation line whose declaration span still covers that
            // column. Prefer the identifier hit, then the smallest
            // containing declaration. Do not silently pick the first when
            // a covering node exists elsewhere — scan every candidate,
            // including those that do not start on `line`. If nothing
            // covers this position, keep today's not-found (null).
            return methods
                .Where(m => MethodCoverage.MethodCoversColumn(m, line ?? StartLine(m), column.Value))
                .OrderBy(m => MethodCoverage.IdentifierCoversColumn(m, line ?? StartLine(m), column.Value) ? 0 : 1)
                .ThenBy(m => m.Span.Length)
                .FirstOrDefault();
        }

        if (methods.Count == 1 && !line.HasValue)
            return methods[0];

        if (!line.HasValue)
            return methods.Count == 1 ? methods[0] : null;

        var startLineMatches = methods.Where(m => StartLine(m) == line.Value).ToList();
        return startLineMatches.Count == 1 ? startLineMatches[0] : null;
    }

    private static int StartLine(MethodDeclarationSyntax method) =>
        method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static void ValidateInlineable(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (methodSymbol.IsAbstract || methodSymbol.IsExtern ||
            (methodSyntax.Body == null && methodSyntax.ExpressionBody == null))
        {
            throw new RefactoringException(
                ErrorCodes.MethodHasNoBody,
                $"Method '{methodSymbol.Name}' has no body and cannot be inlined.");
        }

        if (methodSymbol.IsVirtual || methodSymbol.IsOverride || methodSymbol.IsAbstract)
        {
            throw new RefactoringException(
                ErrorCodes.MethodIsVirtual,
                $"Virtual, override, or abstract method '{methodSymbol.Name}' cannot be inlined.");
        }

        if (IsInterfaceImplementation(methodSymbol))
        {
            throw new RefactoringException(
                ErrorCodes.MethodIsVirtual,
                $"Method '{methodSymbol.Name}' implements an interface and cannot be inlined.");
        }

        if (IsRecursive(methodSyntax, methodSymbol, semanticModel, cancellationToken))
        {
            throw new RefactoringException(
                ErrorCodes.MethodIsRecursive,
                $"Recursive method '{methodSymbol.Name}' cannot be inlined.");
        }

        if (HasUnsupportedControlFlow(methodSyntax))
        {
            throw new RefactoringException(
                ErrorCodes.UnresolvableControlFlow,
                $"Method '{methodSymbol.Name}' contains nested return, break, continue, goto, or yield and cannot be inlined.");
        }

        // Inlining pastes only the active branch and drops #if / #else / #endif
        // (and disabled text) in the body, which silently changes other
        // configurations. Leading / trailing trivia on the method itself is
        // ignored so a method wrapped as a whole in #if can still be inlined.
        if (BodyContainsPreprocessorDirectives(methodSyntax))
        {
            throw new RefactoringException(
                ErrorCodes.CannotInlineDirectives,
                $"Method '{methodSymbol.Name}' body contains preprocessor directives and cannot be safely inlined.");
        }

        // A whole-method wrapper with an #else / #elif alternative means another
        // configuration compiles a different implementation; inlining the active
        // one would silently run the wrong branch there.
        if (IsInsideConditionalAlternative(methodSyntax, methodSymbol.Name))
        {
            throw new RefactoringException(
                ErrorCodes.CannotInlineDirectives,
                $"Method '{methodSymbol.Name}' has conditional-compilation alternatives (#else / #elif or a separately guarded alternative) and cannot be safely inlined.");
        }
    }

    /// <summary>
    /// True when the method sits inside an <c>#if</c> group (enclosing its whole
    /// declaration) that also has an <c>#elif</c> or <c>#else</c> branch, or that is
    /// paired with a separately guarded alternative (e.g. <c>#if !DEBUG</c>) whose
    /// disabled text mentions the same method name.
    /// Walks only the directive chain, so files without directives cost nothing.
    /// </summary>
    private static bool IsInsideConditionalAlternative(MethodDeclarationSyntax methodSyntax, string methodName)
    {
        var root = methodSyntax.SyntaxTree.GetRoot();
        if (!root.ContainsDirectives)
            return false;

        var span = methodSyntax.Span;
        var enclosed = false;
        for (var directive = root.GetFirstDirective();
             directive != null && directive.SpanStart < span.Start;
             directive = directive.GetNextDirective())
        {
            if (directive is not IfDirectiveTriviaSyntax ifDirective)
                continue;

            var related = ifDirective.GetRelatedDirectives();
            if (!related.Any(d => d is EndIfDirectiveTriviaSyntax && d.SpanStart >= span.End))
                continue;

            if (related.Any(d => d is ElseDirectiveTriviaSyntax or ElifDirectiveTriviaSyntax))
                return true;

            enclosed = true;
        }

        return enclosed && DisabledTextMentionsMethod(root, methodName);
    }

    /// <summary>
    /// Conservative check for a separately guarded alternative: any inactive
    /// (disabled) region in the file that contains <c>Name(</c> or <c>Name&lt;..&gt;(</c>.
    /// </summary>
    private static bool DisabledTextMentionsMethod(SyntaxNode root, string methodName)
    {
        var pattern = new Regex(
            $@"(?<![\w@]){Regex.Escape(methodName)}\s*(<[^<>()]*>\s*)?\(",
            RegexOptions.CultureInvariant);
        var visited = new HashSet<SyntaxToken>();
        for (var directive = root.GetFirstDirective(); directive != null; directive = directive.GetNextDirective())
        {
            var token = directive.ParentTrivia.Token;
            if (!visited.Add(token))
                continue;

            foreach (var trivia in token.LeadingTrivia)
            {
                if (trivia.IsKind(SyntaxKind.DisabledTextTrivia) && pattern.IsMatch(trivia.ToString()))
                    return true;
            }
        }

        return false;
    }

    private static bool BodyContainsPreprocessorDirectives(MethodDeclarationSyntax methodSyntax)
    {
        if (!methodSyntax.ContainsDirectives)
            return false;

        var span = methodSyntax.Span;
        return methodSyntax.DescendantTrivia(descendIntoTrivia: true).Any(trivia =>
            IsConditionalCompilationTrivia(trivia)
            && trivia.Span.Start >= span.Start
            && trivia.Span.Start < span.End);
    }

    private static bool IsConditionalCompilationTrivia(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.IfDirectiveTrivia)
        || trivia.IsKind(SyntaxKind.ElifDirectiveTrivia)
        || trivia.IsKind(SyntaxKind.ElseDirectiveTrivia)
        || trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia)
        || trivia.IsKind(SyntaxKind.DisabledTextTrivia);

    private static bool HasUnsupportedControlFlow(MethodDeclarationSyntax methodSyntax)
    {
        SyntaxNode? body = methodSyntax.Body ?? (SyntaxNode?)methodSyntax.ExpressionBody;
        if (body == null)
            return false;

        foreach (var node in body.DescendantNodes())
        {
            if (node is YieldStatementSyntax or GotoStatementSyntax
                or BreakStatementSyntax or ContinueStatementSyntax)
            {
                return true;
            }

            if (node is ReturnStatementSyntax returnStatement &&
                methodSyntax.Body != null &&
                returnStatement.Parent != methodSyntax.Body)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInterfaceImplementation(IMethodSymbol method)
    {
        if (method.ExplicitInterfaceImplementations.Length > 0)
            return true;

        var containingType = method.ContainingType;
        if (containingType == null)
            return false;

        foreach (var iface in containingType.AllInterfaces)
        {
            foreach (var member in iface.GetMembers().OfType<IMethodSymbol>())
            {
                var implementation = containingType.FindImplementationForInterfaceMember(member);
                if (SymbolEqualityComparer.Default.Equals(implementation, method))
                    return true;
            }
        }

        return false;
    }

    private static bool IsRecursive(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in methodSyntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var invoked = semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
            if (invoked == null)
                continue;

            if (SymbolEqualityComparer.Default.Equals(invoked.OriginalDefinition, methodSymbol.OriginalDefinition))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when the body, expression body, or a default parameter that would
    /// be substituted names the method without calling it (method group,
    /// <c>nameof</c>, delegate creation, address-of). Pasting that reference
    /// and then deleting the method leaves CS0103 (#2983). Attributes on the
    /// declaration are not walked — they are removed with the method. A name
    /// is a self-reference only when it binds to this method (Symbol or, when
    /// that is null, CandidateSymbols); a qualified <c>nameof(Other.M)</c> or
    /// a shadowed local is not. The declaration identifier is a token, not a
    /// DescendantNode.
    /// </summary>
    private static bool HasNonInvocationSelfReference(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        foreach (var root in GetNonInvocationSelfReferenceRoots(methodSyntax))
        {
            foreach (var name in root.DescendantNodesAndSelf().OfType<NameSyntax>())
            {
                if (IsInvokedName(name))
                    continue;

                // nameof(M) often leaves the argument in CandidateSymbols rather than Symbol.
                var info = semanticModel.GetSymbolInfo(name, cancellationToken);
                var candidates = info.Symbol is null ? info.CandidateSymbols : [info.Symbol];
                if (candidates.OfType<IMethodSymbol>().Any(referenced =>
                        SymbolEqualityComparer.Default.Equals(referenced.OriginalDefinition, methodSymbol.OriginalDefinition)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<SyntaxNode> GetNonInvocationSelfReferenceRoots(MethodDeclarationSyntax methodSyntax)
    {
        if (methodSyntax.Body != null)
            yield return methodSyntax.Body;
        if (methodSyntax.ExpressionBody != null)
            yield return methodSyntax.ExpressionBody;

        foreach (var parameter in methodSyntax.ParameterList.Parameters)
        {
            if (parameter.Default?.Value != null)
                yield return parameter.Default.Value;
        }
    }

    private static bool IsInvokedName(NameSyntax name) =>
        name.Parent is InvocationExpressionSyntax
        || name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } memberAccess
            && memberAccess.Name == name
        || name.Parent is MemberBindingExpressionSyntax { Parent: InvocationExpressionSyntax } memberBinding
            && memberBinding.Name == name;

    private async Task<List<CallSite>> FindCallSitesAsync(
        IMethodSymbol methodSymbol,
        MethodDeclarationSyntax methodSyntax,
        Document declaringDocument,
        InlineMethodParams @params,
        CancellationToken cancellationToken)
    {
        var callSites = new List<CallSite>();
        var seen = new HashSet<(DocumentId Id, int SpanStart, int SpanEnd)>();
        var declaringPathKey = declaringDocument.FilePath != null
            ? PathResolver.GetPathComparisonKey(declaringDocument.FilePath)
            : null;

        await CollectCallSitesForSymbolAsync(
            methodSymbol,
            methodSyntax,
            declaringDocument,
            declaringDocument,
            declaringPathKey,
            @params,
            callSites,
            seen,
            cancellationToken);

        // Linked sibling DocumentIds bind a distinct IMethodSymbol for the same
        // physical declaration. SymbolFinder on the primary symbol misses callers
        // that bind only under those sibling compilations — collect them before
        // coalescing physical text (Codex P1).
        if (declaringPathKey != null)
        {
            foreach (var project in declaringDocument.Project.Solution.Projects)
            {
                foreach (var siblingDoc in project.Documents)
                {
                    if (siblingDoc.Id == declaringDocument.Id || siblingDoc.FilePath == null)
                        continue;
                    if (PathResolver.GetPathComparisonKey(siblingDoc.FilePath) != declaringPathKey)
                        continue;

                    var siblingRoot = await siblingDoc.GetSyntaxRootAsync(cancellationToken);
                    var siblingModel = await siblingDoc.GetSemanticModelAsync(cancellationToken);
                    if (siblingRoot == null || siblingModel == null)
                        continue;

                    var rematched = RematchMethod(siblingRoot, methodSyntax);
                    if (rematched == null)
                        continue;

                    var siblingSymbol = siblingModel.GetDeclaredSymbol(rematched, cancellationToken) as IMethodSymbol;
                    if (siblingSymbol == null)
                        continue;

                    await CollectCallSitesForSymbolAsync(
                        siblingSymbol,
                        rematched,
                        siblingDoc,
                        declaringDocument,
                        declaringPathKey,
                        @params,
                        callSites,
                        seen,
                        cancellationToken);
                }
            }
        }

        return callSites;
    }

    private static async Task CollectCallSitesForSymbolAsync(
        IMethodSymbol methodSymbol,
        MethodDeclarationSyntax methodSyntax,
        Document symbolDeclaringDocument,
        Document primaryDeclaringDocument,
        string? declaringPathKey,
        InlineMethodParams @params,
        List<CallSite> callSites,
        HashSet<(DocumentId Id, int SpanStart, int SpanEnd)> seen,
        CancellationToken cancellationToken)
    {
        var references = await SymbolFinder.FindReferencesAsync(
            methodSymbol,
            symbolDeclaringDocument.Project.Solution,
            cancellationToken);

        foreach (var referencedSymbol in references)
        {
            foreach (var location in referencedSymbol.Locations)
            {
                if (location.Location.Kind != LocationKind.SourceFile)
                    continue;

                var document = location.Document;
                var root = await document.GetSyntaxRootAsync(cancellationToken);
                if (root == null)
                    continue;

                // Linked sibling DocumentIds share the physical path but belong
                // to another compilation. In-file call sites are rewritten only
                // via the primary declaring DocumentId; sibling compilations are
                // consulted for callers in other files (skip the whole declaring
                // path there — primary DocumentId locations bind to the primary
                // symbol and would fail equality against the sibling symbol).
                if (document.FilePath != null &&
                    declaringPathKey != null &&
                    PathResolver.GetPathComparisonKey(document.FilePath) == declaringPathKey)
                {
                    if (symbolDeclaringDocument.Id != primaryDeclaringDocument.Id ||
                        document.Id != primaryDeclaringDocument.Id)
                    {
                        continue;
                    }
                }

                var node = root.FindNode(location.Location.SourceSpan, getInnermostNodeForTie: true);
                if (IsMethodDeclarationReference(
                        node, methodSyntax, symbolDeclaringDocument, document, location.Location))
                    continue;

                // Same-named method declaration identifier (defensive; linked
                // siblings already skipped above).
                if (IsMethodDeclarationIdentifierReference(node, location.Location, methodSymbol.Name))
                    continue;

                var invocation = FindInvokedCall(node, location.Location.SourceSpan);
                if (invocation == null)
                {
                    // A SuppressMessage Target documentation-ID literal is not a use (#3382).
                    if (Signature.SignatureReferenceHelpers.IsSuppressionTargetLiteral(node))
                        continue;

                    // nameof(Ping) as the nameof *operator* binds to the name,
                    // not to a method-group use of this overload. Skip it when
                    // another same-named member remains and is accessible at
                    // this nameof site; otherwise still refuse so nameof does
                    // not become CS0103 / CS0122. A user-defined nameof(...)
                    // method is a real method-group argument and must not be
                    // skipped. #3579
                    var nameofModel = await document.GetSemanticModelAsync(cancellationToken)
                        ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not get semantic model.");
                    if (IsNameOfOperatorArgument(node, nameofModel, cancellationToken) &&
                        HasRemainingSameNameMember(methodSymbol, nameofModel, node, cancellationToken))
                    {
                        continue;
                    }

                    throw new RefactoringException(
                        ErrorCodes.InvalidSelection,
                        $"Method '{methodSymbol.Name}' is used as a method group or non-invocation reference and cannot be inlined.");
                }

                var model = await document.GetSemanticModelAsync(cancellationToken)
                    ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not get semantic model.");
                var invoked = model.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
                if (invoked == null ||
                    !SymbolEqualityComparer.Default.Equals(invoked.OriginalDefinition, methodSymbol.OriginalDefinition))
                {
                    // SymbolFinder can surface callers that bind under a linked
                    // sibling compilation to a distinct IMethodSymbol for the
                    // same physical declaration. Skip those here; the sibling
                    // CollectCallSitesForSymbolAsync pass matches them.
                    if (invoked != null &&
                        declaringPathKey != null &&
                        IsDeclaredOnPath(invoked, declaringPathKey))
                    {
                        continue;
                    }

                    throw new RefactoringException(
                        ErrorCodes.InvalidSelection,
                        $"Method '{methodSymbol.Name}' is used as a method group or non-invocation reference and cannot be inlined.");
                }

                if (document.Id == primaryDeclaringDocument.Id && methodSyntax.Span.Contains(invocation.Span))
                    continue;

                // When collecting from a sibling symbol, also skip recursive
                // invocations under that sibling's rematched declaration span.
                if (document.Id == symbolDeclaringDocument.Id &&
                    symbolDeclaringDocument.Id != primaryDeclaringDocument.Id &&
                    methodSyntax.Span.Contains(invocation.Span))
                {
                    continue;
                }

                if (@params.CallSiteLocation != null &&
                    !MatchesCallSiteLocation(document, invocation, @params.CallSiteLocation))
                {
                    continue;
                }

                var key = (document.Id, invocation.Span.Start, invocation.Span.End);
                if (!seen.Add(key))
                    continue;

                callSites.Add(new CallSite(document, invocation.Span));
            }
        }
    }


    /// <summary>
    /// True when <paramref name="node"/> sits in a <c>nameof(...)</c>
    /// operator argument. Binds with the semantic model so a user-defined
    /// <c>nameof</c> method is not treated as the operator.
    /// </summary>
    private static bool IsNameOfOperatorArgument(
        SyntaxNode node,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetOperation(invocation, cancellationToken) is INameOfOperation)
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="method"/>'s containing type still has another
    /// member of the same name that is accessible at <paramref name="nameofSite"/>,
    /// so a <c>nameof</c> of that name stays valid after this method is removed.
    /// </summary>
    private static bool HasRemainingSameNameMember(
        IMethodSymbol method,
        SemanticModel model,
        SyntaxNode nameofSite,
        CancellationToken cancellationToken)
    {
        var containingType = method.ContainingType;
        if (containingType == null)
            return false;

        var within = GetNameOfContainingType(model, nameofSite, cancellationToken);
        var throughType = GetNameOfThroughType(model, nameofSite, cancellationToken);

        foreach (var member in containingType.GetMembers(method.Name))
        {
            if (SymbolEqualityComparer.Default.Equals(member, method))
                continue;
            if (member.OriginalDefinition is IMethodSymbol other &&
                SymbolEqualityComparer.Default.Equals(other.OriginalDefinition, method.OriginalDefinition))
            {
                continue;
            }

            // throughType captures the protected-instance qualifier rule
            // (CS1540): nameof(C.Ping) / nameof(b.Ping) inside Derived : C
            // cannot see protected Ping() on C. Simple names and this.Ping
            // pass throughType: null. #3579
            if (within != null
                ? model.Compilation.IsSymbolAccessibleWithin(member, within, throughType)
                : model.IsAccessible(nameofSite.Span.Start, member))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The type that encloses the <c>nameof</c> site, used as the
    /// <c>within</c> argument to <see cref="Compilation.IsSymbolAccessibleWithin(ISymbol, ISymbol, ITypeSymbol?)"/>.
    /// </summary>
    private static ISymbol? GetNameOfContainingType(
        SemanticModel model,
        SyntaxNode nameofSite,
        CancellationToken cancellationToken)
    {
        for (var symbol = model.GetEnclosingSymbol(nameofSite.Span.Start, cancellationToken);
             symbol != null;
             symbol = symbol.ContainingSymbol)
        {
            if (symbol is INamedTypeSymbol type)
                return type;
        }

        return null;
    }

    /// <summary>
    /// The receiver type of a qualified <c>nameof</c> argument, or
    /// <see langword="null"/> for a simple name or <c>this.Ping</c> /
    /// <c>base.Ping</c>.
    /// </summary>
    private static ITypeSymbol? GetNameOfThroughType(
        SemanticModel model,
        SyntaxNode nameofSite,
        CancellationToken cancellationToken)
    {
        foreach (var invocation in nameofSite.AncestorsAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetOperation(invocation, cancellationToken) is not INameOfOperation)
                continue;

            if (invocation.ArgumentList.Arguments.Count != 1)
                return null;

            var argument = invocation.ArgumentList.Arguments[0].Expression;
            if (argument is not MemberAccessExpressionSyntax memberAccess)
                return null;

            var receiver = memberAccess.Expression;
            if (receiver is ThisExpressionSyntax or BaseExpressionSyntax)
                return null;

            var type = model.GetTypeInfo(receiver, cancellationToken).Type;
            if (type != null)
                return type;

            return model.GetSymbolInfo(receiver, cancellationToken).Symbol switch
            {
                ITypeSymbol typeSymbol => typeSymbol,
                ILocalSymbol local => local.Type,
                IParameterSymbol parameter => parameter.Type,
                IFieldSymbol field => field.Type,
                IPropertySymbol property => property.Type,
                _ => null
            };
        }

        return null;
    }

    private static bool IsMethodDeclarationIdentifierReference(
    SyntaxNode node,
    Location location,
    string methodName)
    {
        var methodDecl = node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (methodDecl == null || !MethodNameMatches(methodDecl.Identifier, methodName))
            return false;

        return methodDecl.Identifier.Span.Contains(location.SourceSpan) ||
               location.SourceSpan.Contains(methodDecl.Identifier.Span);
    }

    private static bool IsMethodDeclarationReference(
        SyntaxNode node,
        MethodDeclarationSyntax methodSyntax,
        Document declaringDocument,
        Document document,
        Location location)
    {
        if (document.Id != declaringDocument.Id)
            return false;

        if (methodSyntax.Identifier.Span.Contains(location.SourceSpan) ||
            location.SourceSpan.Contains(methodSyntax.Identifier.Span))
        {
            return true;
        }

        return node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>()
            .Any(m => m.Identifier.Span == methodSyntax.Identifier.Span);
    }

    private static InvocationExpressionSyntax? FindInvokedCall(SyntaxNode node, TextSpan referenceSpan)
    {
        var invocation = node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        if (invocation == null)
            return null;

        var invokedName = invocation.Expression switch
        {
            IdentifierNameSyntax identifier => (SyntaxNode)identifier,
            GenericNameSyntax generic => generic,
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name,
            _ => invocation.Expression
        };

        if (invokedName.Span.Contains(referenceSpan) || referenceSpan.Contains(invokedName.Span))
            return invocation;

        return null;
    }

    internal static bool MatchesCallSiteLocation(
        Document document,
        InvocationExpressionSyntax invocation,
        CallSiteLocation location)
    {
        if (PathResolver.NormalizePath(document.FilePath ?? "") != PathResolver.NormalizePath(location.File))
            return false;

        var span = invocation.GetLocation().GetLineSpan();
        return SpanCoverage.SpanCoversColumn(span, location.Line, location.Column);
    }

    private static async Task ValidateCallSitesAsync(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        IReadOnlyList<CallSite> callSites,
        SemanticModel methodModel,
        CancellationToken cancellationToken)
    {
        var usageCounts = CountParameterUsages(methodSyntax, methodSymbol, methodModel, cancellationToken);

        foreach (var site in callSites)
        {
            var root = await site.Document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
            var invocation = RematchInvocation(root, site.Span)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Call site disappeared from document.");
            var model = await site.Document.GetSemanticModelAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not get semantic model.");

            ValidateReceiver(methodSymbol, invocation);
            ValidateAnonymousFunctionResultUse(methodSyntax, methodSymbol, invocation);
            ValidateArgumentEvaluation(methodSyntax, methodSymbol, invocation, model, usageCounts);
        }
    }

    /// <summary>
    /// Refuses a call site whose result is used as the receiver of (), .M, ?., [i] or a
    /// postfix operator (including !) when the inlined result is a lambda or anonymous
    /// method. An anonymous function has no type until it is converted to a delegate, so
    /// Make()() would become (() => 7)() (CS0149) and Make().Invoke() would become
    /// (() => 7).Invoke() (CS0023); parentheses cannot fix that. #3336
    /// </summary>
    private static void ValidateAnonymousFunctionResultUse(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        InvocationExpressionSyntax invocation)
    {
        if (!ReturnsAnonymousFunction(methodSyntax) || !IsReceiverUse(invocation))
            return;

        throw new RefactoringException(
            ErrorCodes.InvalidSelection,
            $"Cannot inline method '{methodSymbol.Name}' at a call site that invokes or accesses a member of its result: the result is a lambda or anonymous method, which cannot be called or dereferenced without a delegate type.");
    }

    private static bool ReturnsAnonymousFunction(MethodDeclarationSyntax methodSyntax)
    {
        var result = methodSyntax.ExpressionBody?.Expression;
        if (result == null &&
            methodSyntax.Body is { Statements.Count: 1 } body &&
            body.Statements[0] is ReturnStatementSyntax singleReturn)
        {
            result = singleReturn.Expression;
        }

        while (result is ParenthesizedExpressionSyntax parenthesized)
            result = parenthesized.Expression;

        return result is AnonymousFunctionExpressionSyntax;
    }

    private static bool IsReceiverUse(ExpressionSyntax expression)
    {
        SyntaxNode current = expression;
        while (current.Parent is ParenthesizedExpressionSyntax parenthesized &&
               parenthesized.Expression == current)
        {
            current = parenthesized;
        }

        return current.Parent switch
        {
            InvocationExpressionSyntax outer => outer.Expression == current,
            MemberAccessExpressionSyntax member => member.Expression == current,
            ConditionalAccessExpressionSyntax conditional => conditional.Expression == current,
            ElementAccessExpressionSyntax element => element.Expression == current,
            PostfixUnaryExpressionSyntax postfix => postfix.Operand == current,
            _ => false
        };
    }

    private static void ValidateReceiver(IMethodSymbol methodSymbol, InvocationExpressionSyntax invocation)
    {
        if (methodSymbol.IsStatic)
            return;

        var receiver = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Expression,
            MemberBindingExpressionSyntax => invocation.Parent,
            _ => null
        };

        if (receiver == null || receiver is ThisExpressionSyntax)
            return;

        throw new RefactoringException(
            ErrorCodes.InvalidSelection,
            $"Cannot inline instance method '{methodSymbol.Name}' at a call site with a different receiver.");
    }

    private static void ValidateArgumentEvaluation(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IReadOnlyDictionary<string, int> usageCounts)
    {
        var arguments = MapArguments(methodSyntax, methodSymbol, invocation, model, CancellationToken.None);
        foreach (var (parameterName, expression) in arguments)
        {
            usageCounts.TryGetValue(parameterName, out var uses);
            var safe = MemberAnalyzer.IsSafeToInline(expression, model);
            if (safe)
                continue;

            if (uses != 1)
            {
                throw new RefactoringException(
                    ErrorCodes.CannotInlineSideEffects,
                    $"Cannot inline method '{methodSymbol.Name}': argument for '{parameterName}' has side effects and is not used exactly once.");
            }
        }
    }

    private static Dictionary<string, ExpressionSyntax> MapArguments(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var arguments = invocation.ArgumentList.Arguments;
        var invocationOperation = GetInvocationOperation(invocation, model, cancellationToken);
        // Prefer the constructed target (Count<T>(1, 2) => T[] is int[]) so
        // expanded params arrays are emitted with a bound element type.
        var constructedMethod = invocationOperation?.TargetMethod ?? methodSymbol;

        for (var i = 0; i < constructedMethod.Parameters.Length; i++)
        {
            var parameter = constructedMethod.Parameters[i];
            ArgumentSyntax? argument = null;

            foreach (var candidate in arguments)
            {
                if (candidate.NameColon != null &&
                    ParameterIdentifierMatches(candidate.NameColon.Name.Identifier, parameter.Name))
                {
                    argument = candidate;
                    break;
                }
            }

            if (parameter.IsParams && argument == null)
            {
                map[parameter.Name] = MapParamsArgument(
                    methodSyntax,
                    constructedMethod,
                    parameter,
                    invocation,
                    arguments,
                    i,
                    invocationOperation,
                    model);
                continue;
            }

            if (argument == null && i < arguments.Count && arguments[i].NameColon == null)
                argument = arguments[i];

            if (argument != null)
            {
                map[parameter.Name] = argument.Expression;
                continue;
            }

            var defaultSyntaxFallback = methodSyntax.ParameterList.Parameters
                .FirstOrDefault(p => ParameterIdentifierMatches(p.Identifier, parameter.Name))?
                .Default?.Value;

            if (defaultSyntaxFallback != null)
                map[parameter.Name] = defaultSyntaxFallback;
        }

        return map;
    }

    /// <summary>
    /// Maps a params parameter from the call site. Uses
    /// <see cref="IArgumentOperation.ArgumentKind"/> so normal form
    /// (<c>Explicit</c>: <c>Sum(null)</c>, <c>Sum([1, 2, 3])</c>, a
    /// <c>string[]</c> passed to <c>params object[]</c>) is passed
    /// through, and expanded form (<c>ParamArray</c>) is wrapped as
    /// <c>new T[] { ... }</c>. Expanded non-array params collections
    /// (<c>ParamCollection</c>) are refused. #3651
    /// </summary>
    private static ExpressionSyntax MapParamsArgument(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        IParameterSymbol parameter,
        InvocationExpressionSyntax invocation,
        SeparatedSyntaxList<ArgumentSyntax> arguments,
        int parameterIndex,
        IInvocationOperation? invocationOperation,
        SemanticModel model)
    {
        var rest = arguments
            .Skip(parameterIndex)
            .Where(candidate => candidate.NameColon == null)
            .ToList();
        var argumentOperation = FindArgumentOperation(invocationOperation, parameter);

        if (argumentOperation == null)
        {
            throw new RefactoringException(
                ErrorCodes.RoslynError,
                $"Could not determine the params argument kind for '{parameter.Name}' at a call site of '{methodSymbol.Name}'.");
        }

        switch (argumentOperation.ArgumentKind)
        {
            case ArgumentKind.Explicit:
                if (rest.Count == 1)
                    return rest[0].Expression;
                if (argumentOperation.Syntax is ArgumentSyntax explicitArgument)
                    return explicitArgument.Expression;
                if (argumentOperation.Syntax is ExpressionSyntax explicitExpression)
                    return explicitExpression;
                throw new RefactoringException(
                    ErrorCodes.RoslynError,
                    $"Could not read the explicit params argument for '{parameter.Name}' at a call site of '{methodSymbol.Name}'.");

            case ArgumentKind.ParamArray:
                return CreateParamsArrayExpression(methodSymbol, parameter, rest, invocation, model);

            case ArgumentKind.DefaultValue:
                var defaultSyntax = methodSyntax.ParameterList.Parameters
                    .FirstOrDefault(p => ParameterIdentifierMatches(p.Identifier, parameter.Name))?
                    .Default?.Value;
                return defaultSyntax ?? CreateParamsArrayExpression(methodSymbol, parameter, [], invocation, model);

            case ArgumentKind.ParamCollection:
                throw CreateUnsupportedParamsCollectionException(methodSymbol, parameter);

            default:
                if (parameter.Type is not IArrayTypeSymbol)
                    throw CreateUnsupportedParamsCollectionException(methodSymbol, parameter);

                return CreateParamsArrayExpression(methodSymbol, parameter, rest, invocation, model);
        }
    }

    private static IInvocationOperation? GetInvocationOperation(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var node = invocation;
        // The rewriter may visit a rematched tree that is not the one
        // this SemanticModel is bound to. Rematch by span before
        // GetOperation, which requires a node from the model's tree.
        if (invocation.SyntaxTree != model.SyntaxTree)
        {
            node = RematchInvocation(model.SyntaxTree.GetRoot(cancellationToken), invocation.Span);
            if (node == null)
                return null;
        }

        return model.GetOperation(node, cancellationToken) as IInvocationOperation;
    }

    private static IArgumentOperation? FindArgumentOperation(
        IInvocationOperation? invocationOperation,
        IParameterSymbol parameter)
    {
        if (invocationOperation == null)
            return null;

        foreach (var argument in invocationOperation.Arguments)
        {
            if (argument.Parameter is not { } candidate)
                continue;

            if (SymbolEqualityComparer.Default.Equals(candidate, parameter) ||
                SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, parameter.OriginalDefinition))
            {
                return argument;
            }
        }

        return invocationOperation.Arguments.FirstOrDefault(
            argument => argument.Parameter is { } candidate &&
                        string.Equals(candidate.Name, parameter.Name, StringComparison.Ordinal));
    }

    private static ExpressionSyntax CreateParamsArrayExpression(
        IMethodSymbol methodSymbol,
        IParameterSymbol parameter,
        IReadOnlyList<ArgumentSyntax> arguments,
        InvocationExpressionSyntax invocation,
        SemanticModel model)
    {
        if (parameter.Type is not IArrayTypeSymbol arrayType)
            throw CreateUnsupportedParamsCollectionException(methodSymbol, parameter);

        var typeText = ToMinimallyQualifiedTypeName(arrayType.ElementType, invocation, model);
        var items = string.Join(", ", arguments.Select(argument => argument.Expression.ToFullString().Trim()));
        var parsed = SyntaxFactory.ParseExpression($"new {typeText}[] {{ {items} }}");
        return parsed.WithoutTrivia();
    }

    private static RefactoringException CreateUnsupportedParamsCollectionException(
        IMethodSymbol methodSymbol,
        IParameterSymbol parameter)
    {
        var typeText = parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return new RefactoringException(
            ErrorCodes.InvalidSelection,
            $"Cannot inline method '{methodSymbol.Name}': expanded params parameter '{parameter.Name}' has a non-array type '{typeText}' and cannot be inlined.");
    }

    private static string ToMinimallyQualifiedTypeName(
        ITypeSymbol type,
        InvocationExpressionSyntax invocation,
        SemanticModel model)
    {
        if (invocation.SyntaxTree == model.SyntaxTree)
            return type.ToMinimalDisplayString(model, invocation.SpanStart);

        return type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }


    /// <summary>
    /// True when a parameter identifier's <c>ValueText</c> matches
    /// <paramref name="parameterName"/> (<see cref="ISymbol.Name"/>)
    /// after <see cref="SyntaxIdentifierValidation.NormalizeIdentifier"/>.
    /// <c>@int</c> has Text <c>@int</c> and ValueText <c>int</c>. #3619
    /// </summary>
    private static bool ParameterIdentifierMatches(SyntaxToken identifier, string parameterName) =>
        SyntaxIdentifierValidation.NormalizeIdentifier(identifier.ValueText) == parameterName;

    private static Dictionary<string, int> CountParameterUsages(
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var counts = methodSymbol.Parameters.ToDictionary(p => p.Name, _ => 0, StringComparer.Ordinal);
        SyntaxNode? body = methodSyntax.Body ?? (SyntaxNode?)methodSyntax.ExpressionBody;
        if (body == null)
            return counts;

        // nameof(x) / nameof(s.Length) become a string literal, so those
        // identifiers are not uses. Counting them would let a side-effecting
        // argument such as Name(Get()) be dropped. #3629
        foreach (var identifier in body.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (IsNameOfOperatorArgument(identifier, model, cancellationToken))
                continue;

            // NameColon labels (Other(x: 1) / Other(x: x)) are argument
            // names, not values, and ParameterSubstituter leaves them
            // in place. Counting them as uses lets Use(Get()) drop Get()
            // when the body is Other(x: 1), and refuses Other(x: x) at
            // Use(Get()) with 3093 because the label and value look like
            // two uses. #3650
            if (identifier.Parent is NameColonSyntax)
                continue;

            var key = SyntaxIdentifierValidation.NormalizeIdentifier(identifier.Identifier.ValueText);
            if (counts.ContainsKey(key))
                counts[key]++;
        }

        return counts;
    }

    private static async Task<Solution> ApplyInliningAsync(
        Document declaringDocument,
        MethodDeclarationSyntax methodSyntax,
        IMethodSymbol methodSymbol,
        IReadOnlyList<CallSite> callSites,
        bool removeMethod,
        CancellationToken cancellationToken)
    {
        var methodModel = await declaringDocument.GetSemanticModelAsync(cancellationToken)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        var solution = declaringDocument.Project.Solution;

        var declaringRoot = await declaringDocument.GetSyntaxRootAsync(cancellationToken)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        var currentMethod = RematchMethod(declaringRoot, methodSyntax)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Method declaration disappeared.");
        declaringRoot = declaringRoot.ReplaceNode(
            currentMethod,
            currentMethod.WithAdditionalAnnotations(TargetMethodAnnotation));
        solution = declaringDocument.WithSyntaxRoot(declaringRoot).Project.Solution;

        var sitesByDocument = callSites.GroupBy(s => s.Document.Id);
        foreach (var group in sitesByDocument)
        {
            var document = solution.GetDocument(group.Key)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Document disappeared from solution.");
            var root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

            var invocations = RematchInvocations(root, group.Select(s => s.Span));
            var siteModel = await document.GetSemanticModelAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
            var rewriter = new InlineCallSiteRewriter(
                invocations, methodSyntax, methodSymbol, methodModel, siteModel, cancellationToken);
            var newRoot = rewriter.Visit(root)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Failed to rewrite call sites.");

            if (removeMethod && document.Id == declaringDocument.Id)
            {
                newRoot = RemoveAnnotatedMethod(newRoot, methodSyntax.Identifier.Text);
            }

            solution = document.WithSyntaxRoot(newRoot).Project.Solution;
        }

        if (removeMethod && callSites.All(s => s.Document.Id != declaringDocument.Id))
        {
            var document = solution.GetDocument(declaringDocument.Id)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Declaring document disappeared from solution.");
            var root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
            var newRoot = RemoveAnnotatedMethod(root, methodSyntax.Identifier.Text);
            solution = document.WithSyntaxRoot(newRoot).Project.Solution;
        }

        return solution;
    }


    private static bool IsDeclaredOnPath(IMethodSymbol method, string pathKey)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            var path = reference.SyntaxTree.FilePath;
            if (path != null && PathResolver.GetPathComparisonKey(path) == pathKey)
                return true;
        }

        return false;
    }

    private static MethodDeclarationSyntax? RematchMethod(SyntaxNode root, MethodDeclarationSyntax original)
    {
        return root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Span == original.Span && m.Identifier.Text == original.Identifier.Text);
    }

    private static List<InvocationExpressionSyntax> RematchInvocations(SyntaxNode root, IEnumerable<TextSpan> spans)
    {
        var spanSet = spans.ToHashSet();
        return root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => spanSet.Contains(invocation.Span))
            .ToList();
    }

    private static InvocationExpressionSyntax? RematchInvocation(SyntaxNode root, TextSpan span)
    {
        return root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(invocation => invocation.Span == span);
    }

    private static SyntaxNode RemoveAnnotatedMethod(SyntaxNode root, string methodName)
    {
        var annotated = root.GetAnnotatedNodes(TargetMethodAnnotation)
            .OfType<MethodDeclarationSyntax>()
            .ToList();

        if (annotated.Count == 1)
        {
            return root.RemoveNode(annotated[0], SyntaxRemoveOptions.KeepDirectives) ?? root;
        }

        var sameName = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => MethodNameMatches(m.Identifier, methodName))
            .ToList();

        if (sameName.Count != 1)
        {
            throw new RefactoringException(
                ErrorCodes.SymbolAmbiguous,
                $"Could not uniquely identify method '{methodName}' to remove after inlining. Provide a line number to select the overload.");
        }

        return root.RemoveNode(sameName[0], SyntaxRemoveOptions.KeepDirectives) ?? root;
    }

    private static async Task<RefactoringResult> CreatePreviewResultAsync(
        Guid operationId,
        InlineMethodParams @params,
        Document originalDocument,
        Solution newSolution,
        int callSiteCount,
        bool removeMethod,
        CancellationToken cancellationToken)
    {
        var pendingChanges = new List<PendingChange>();
        var originalSolution = originalDocument.Project.Solution;

        foreach (var projectChanges in newSolution.GetChanges(originalSolution).GetProjectChanges())
        {
            foreach (var docId in projectChanges.GetChangedDocuments())
            {
                var oldDoc = originalSolution.GetDocument(docId);
                var newDoc = newSolution.GetDocument(docId);
                if (oldDoc?.FilePath == null || newDoc == null)
                    continue;

                var before = await oldDoc.GetTextAsync(cancellationToken);
                var after = await newDoc.GetTextAsync(cancellationToken);
                pendingChanges.Add(new PendingChange
                {
                    File = oldDoc.FilePath,
                    ChangeType = ChangeKind.Modify,
                    Description = $"Inline method '{@params.MethodName!}' ({callSiteCount} call site(s)" +
                                  (removeMethod ? ", method removed" : "") + ")",
                    BeforeSnippet = before.ToString(),
                    AfterSnippet = after.ToString()
                });
            }
        }

        if (pendingChanges.Count == 0)
        {
            pendingChanges.Add(new PendingChange
            {
                File = @params.SourceFile!,
                ChangeType = ChangeKind.Modify,
                Description = $"Inline method '{@params.MethodName!}' ({callSiteCount} call site(s))",
                BeforeSnippet = null,
                AfterSnippet = null
            });
        }

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    private sealed record CallSite(Document Document, TextSpan Span);

    private sealed class InlineCallSiteRewriter : CSharpSyntaxRewriter
    {
        private readonly HashSet<InvocationExpressionSyntax> _targets;
        private readonly MethodDeclarationSyntax _methodSyntax;
        private readonly IMethodSymbol _methodSymbol;
        private readonly SemanticModel _methodModel;
        private readonly SemanticModel _callSiteModel;
        private readonly CancellationToken _cancellationToken;

        public InlineCallSiteRewriter(
            IReadOnlyList<InvocationExpressionSyntax> targets,
            MethodDeclarationSyntax methodSyntax,
            IMethodSymbol methodSymbol,
            SemanticModel methodModel,
            SemanticModel callSiteModel,
            CancellationToken cancellationToken)
        {
            _targets = new HashSet<InvocationExpressionSyntax>(targets);
            _methodSyntax = methodSyntax;
            _methodSymbol = methodSymbol;
            _methodModel = methodModel;
            _callSiteModel = callSiteModel;
            _cancellationToken = cancellationToken;
        }

        public override SyntaxNode? VisitBlock(BlockSyntax node)
        {
            var rewritten = new List<StatementSyntax>();
            var changed = false;

            foreach (var statement in node.Statements)
            {
                if (statement is ExpressionStatementSyntax expressionStatement &&
                    TryGetTargetInvocation(expressionStatement.Expression, out var invocation))
                {
                    var inlined = CreateInlinedStatements(invocation, expressionStatement);
                    rewritten.AddRange(inlined);
                    changed = true;
                    continue;
                }

                var visited = (StatementSyntax?)base.Visit(statement);
                if (visited != null)
                    rewritten.Add(visited);
                if (!ReferenceEquals(visited, statement))
                    changed = true;
            }

            return changed ? node.WithStatements(SyntaxFactory.List(rewritten)) : node;
        }

        public override SyntaxNode? VisitExpressionStatement(ExpressionStatementSyntax node)
        {
            if (!TryGetTargetInvocation(node.Expression, out var invocation))
                return base.VisitExpressionStatement(node);

            // In-block calls are spliced by VisitBlock so multiple statements stay in the caller block.
            if (node.Parent is BlockSyntax)
                return node;

            var inlined = CreateInlinedStatements(invocation, node);
            if (inlined.Count == 0)
                return SyntaxFactory.Block().WithTriviaFrom(node);
            if (inlined.Count == 1)
                return inlined[0];

            return SyntaxFactory.Block(inlined);
        }

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            if (!_targets.Contains(node))
                return base.VisitInvocationExpression(node);

            // Statement-level calls are handled in VisitBlock / VisitExpressionStatement.
            if (node.Parent is ExpressionStatementSyntax)
                return node;

            var expression = CreateInlinedExpression(node);

            // As an invocation target or ?. receiver, a non-primary result such as a ?? b
            // would otherwise bind as a ?? b() / a ?? b?.M(). #3336
            if (node.Parent is InvocationExpressionSyntax outer && outer.Expression == node ||
                node.Parent is ConditionalAccessExpressionSyntax conditional && conditional.Expression == node)
            {
                return ParenthesizeIfNeeded(expression, node.Parent, forceForReceiver: true).WithTriviaFrom(node);
            }

            return ParenthesizeIfNeeded(expression, node.Parent).WithTriviaFrom(node);
        }

        private bool TryGetTargetInvocation(ExpressionSyntax expression, out InvocationExpressionSyntax invocation)
        {
            if (expression is InvocationExpressionSyntax direct && _targets.Contains(direct))
            {
                invocation = direct;
                return true;
            }

            invocation = null!;
            return false;
        }

        private IReadOnlyList<StatementSyntax> CreateInlinedStatements(
            InvocationExpressionSyntax invocation,
            ExpressionStatementSyntax originalStatement)
        {
            var parameterMap = MapArguments(_methodSyntax, _methodSymbol, invocation, _callSiteModel, _cancellationToken);
            var statements = TransformToStatements(parameterMap);

            if (statements.Count == 0)
                return Array.Empty<StatementSyntax>();

            var result = new List<StatementSyntax>(statements.Count);
            for (var i = 0; i < statements.Count; i++)
            {
                var statement = statements[i].NormalizeWhitespace();
                if (i == 0)
                {
                    statement = statement
                        .WithLeadingTrivia(originalStatement.GetLeadingTrivia())
                        .WithTrailingTrivia(originalStatement.GetTrailingTrivia());
                }
                else
                {
                    statement = statement.WithLeadingTrivia(originalStatement.GetLeadingTrivia());
                }

                result.Add(statement);
            }

            return result;
        }

        private ExpressionSyntax CreateInlinedExpression(InvocationExpressionSyntax invocation)
        {
            var parameterMap = MapArguments(_methodSyntax, _methodSymbol, invocation, _callSiteModel, _cancellationToken);
            return TransformToExpression(parameterMap);
        }

        private IReadOnlyList<StatementSyntax> TransformToStatements(
            IReadOnlyDictionary<string, ExpressionSyntax> parameterMap)
        {
            if (_methodSyntax.ExpressionBody != null)
            {
                var expression = Substitute(_methodSyntax.ExpressionBody.Expression, parameterMap);
                return new[] { SyntaxFactory.ExpressionStatement(expression) };
            }

            var body = _methodSyntax.Body
                ?? throw new RefactoringException(ErrorCodes.MethodHasNoBody, "Method has no body.");

            var statements = new List<StatementSyntax>();
            foreach (var statement in body.Statements)
            {
                if (statement is ReturnStatementSyntax returnStatement && returnStatement.Expression == null)
                    continue;

                var substituted = Substitute(statement, parameterMap);
                if (substituted is ReturnStatementSyntax substitutedReturn && substitutedReturn.Expression != null)
                {
                    statements.Add(SyntaxFactory.ExpressionStatement(substitutedReturn.Expression)
                        .WithTriviaFrom(substitutedReturn));
                }
                else
                {
                    statements.Add(substituted);
                }
            }

            return statements;
        }

        private ExpressionSyntax TransformToExpression(
            IReadOnlyDictionary<string, ExpressionSyntax> parameterMap)
        {
            if (_methodSyntax.ExpressionBody != null)
                return Substitute(_methodSyntax.ExpressionBody.Expression, parameterMap);

            var body = _methodSyntax.Body
                ?? throw new RefactoringException(ErrorCodes.MethodHasNoBody, "Method has no body.");

            if (body.Statements.Count == 1 &&
                body.Statements[0] is ReturnStatementSyntax singleReturn &&
                singleReturn.Expression != null)
            {
                return Substitute(singleReturn.Expression, parameterMap);
            }

            throw new RefactoringException(
                ErrorCodes.InvalidSelection,
                $"Cannot inline method '{_methodSymbol.Name}' as an expression; only a return-only or expression-bodied method is supported.");
        }

        private T Substitute<T>(T node, IReadOnlyDictionary<string, ExpressionSyntax> parameterMap)
            where T : SyntaxNode
        {
            var rewriter = new ParameterSubstituter(parameterMap, _methodModel, _cancellationToken);
            return (T)rewriter.Visit(node)!;
        }

        private static ExpressionSyntax ParenthesizeIfNeeded(
            ExpressionSyntax expression,
            SyntaxNode? parent,
            bool forceForReceiver = false)
        {
            if (expression is IdentifierNameSyntax or LiteralExpressionSyntax or ParenthesizedExpressionSyntax
                or InvocationExpressionSyntax or MemberAccessExpressionSyntax)
            {
                return expression;
            }

            if (forceForReceiver)
                return SyntaxFactory.ParenthesizedExpression(expression);

            if (parent is BinaryExpressionSyntax or MemberAccessExpressionSyntax or ConditionalExpressionSyntax
                or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or ElementAccessExpressionSyntax
                or AssignmentExpressionSyntax or CastExpressionSyntax or AwaitExpressionSyntax)
            {
                return SyntaxFactory.ParenthesizedExpression(expression);
            }

            // A bare ?: in an interpolation hole ends at its ':', which starts the format clause (#3127).
            if (parent is InterpolationSyntax && expression is ConditionalExpressionSyntax)
            {
                return SyntaxFactory.ParenthesizedExpression(expression);
            }

            return expression;
        }
    }

    private sealed class ParameterSubstituter : CSharpSyntaxRewriter
    {
        private readonly IReadOnlyDictionary<string, ExpressionSyntax> _parameterMap;
        private readonly SemanticModel _model;
        private readonly CancellationToken _cancellationToken;

        public ParameterSubstituter(
            IReadOnlyDictionary<string, ExpressionSyntax> parameterMap,
            SemanticModel model,
            CancellationToken cancellationToken)
        {
            _parameterMap = parameterMap;
            _model = model;
            _cancellationToken = cancellationToken;
        }

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            // nameof is a compile-time name, not a value. Substituting an
            // argument would leave nameof(3), nameof("hi".Length), or
            // nameof(3.ToString) (CS0182 / CS8082). Bind with INameOfOperation
            // so a user-defined nameof method or @nameof(...) is still a
            // call. #3629
            if (_model.GetOperation(node, _cancellationToken) is INameOfOperation nameOf)
            {
                if (TryGetNameOfParameterLiteral(node, nameOf, out var literal))
                    return literal.WithTriviaFrom(node);

                // nameof(T) on a generic method type parameter would be
                // CS0103 at the call site after the method is removed. #3649
                if (TryGetNameOfMethodTypeParameterLiteral(nameOf, out var typeLiteral))
                    return typeLiteral.WithTriviaFrom(node);

                // nameof(Widget.x) still binds after inlining when x is
                // also a parameter. Do not visit its identifiers: replacing
                // the member name throws InvalidCastException. #3629
                return node;
            }

            return base.VisitInvocationExpression(node);
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            // NameColon labels (Other(x: x)) are argument names, not
            // values. Substituting them produces an illegal name node
            // and surfaces as 4003 RoslynError. #3650
            if (node.Parent is NameColonSyntax)
                return node;

            if (!_parameterMap.TryGetValue(
                    SyntaxIdentifierValidation.NormalizeIdentifier(node.Identifier.ValueText),
                    out var replacement))
                return base.VisitIdentifierName(node);

            var needsParens = node.Parent is BinaryExpressionSyntax or MemberAccessExpressionSyntax
                or ConditionalExpressionSyntax or PrefixUnaryExpressionSyntax
                or ElementAccessExpressionSyntax or AssignmentExpressionSyntax or AwaitExpressionSyntax;

            // A ?: argument pasted into an interpolation hole ({s}) needs parentheses too (#3127).
            var conditionalInHole = node.Parent is InterpolationSyntax && replacement is ConditionalExpressionSyntax;

            if (conditionalInHole || (needsParens && replacement is BinaryExpressionSyntax or ConditionalExpressionSyntax
                or AssignmentExpressionSyntax or PrefixUnaryExpressionSyntax))
            {
                return SyntaxFactory.ParenthesizedExpression(replacement.WithoutTrivia())
                    .WithTriviaFrom(node);
            }

            return replacement.WithoutTrivia().WithTriviaFrom(node);
        }

        private bool TryGetNameOfMethodTypeParameterLiteral(
            INameOfOperation nameOf,
            out LiteralExpressionSyntax literal)
        {
            literal = null!;

            // Walk the nameof argument's syntax rather than ITypeParameter*
            // operations: a type-parameter name binds as ITypeParameterSymbol
            // via GetSymbolInfo.
            ITypeParameterSymbol? typeParameter = null;
            if (nameOf.Argument.Syntax is { } argumentSyntax)
            {
                foreach (var node in argumentSyntax.DescendantNodesAndSelf())
                {
                    if (_model.GetSymbolInfo(node, _cancellationToken).Symbol is ITypeParameterSymbol symbol)
                    {
                        typeParameter = symbol;
                        break;
                    }
                }
            }

            // Only method type parameters leave scope when the method is
            // inlined. Class-level T stays valid at the call site.
            if (typeParameter?.ContainingSymbol is not IMethodSymbol)
                return false;

            var name = nameOf.ConstantValue.HasValue
                ? nameOf.ConstantValue.Value as string
                : typeParameter.Name;
            if (string.IsNullOrEmpty(name))
                return false;

            literal = SyntaxFactory.LiteralExpression(
                SyntaxKind.StringLiteralExpression,
                SyntaxFactory.Literal(name));
            return true;
        }

        private bool TryGetNameOfParameterLiteral(
            InvocationExpressionSyntax node,
            INameOfOperation nameOf,
            out LiteralExpressionSyntax literal)
        {
            literal = null!;
            if (!NameOfArgumentReferencesParameter(nameOf))
                return false;

            var name = nameOf.ConstantValue.HasValue
                ? nameOf.ConstantValue.Value as string
                : GetNameOfFinalIdentifier(node);
            if (string.IsNullOrEmpty(name))
                return false;

            literal = SyntaxFactory.LiteralExpression(
                SyntaxKind.StringLiteralExpression,
                SyntaxFactory.Literal(name));
            return true;
        }

        private bool NameOfArgumentReferencesParameter(INameOfOperation nameOf)
        {
            foreach (var operation in nameOf.Argument.DescendantsAndSelf())
            {
                if (operation is IParameterReferenceOperation parameterRef &&
                    _parameterMap.ContainsKey(
                        SyntaxIdentifierValidation.NormalizeIdentifier(parameterRef.Parameter.Name)))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? GetNameOfFinalIdentifier(InvocationExpressionSyntax node)
        {
            if (node.ArgumentList.Arguments.Count != 1)
                return null;

            return node.ArgumentList.Arguments[0].Expression switch
            {
                IdentifierNameSyntax name =>
                    SyntaxIdentifierValidation.NormalizeIdentifier(name.Identifier.ValueText),
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                _ => null
            };
        }
    }
}
