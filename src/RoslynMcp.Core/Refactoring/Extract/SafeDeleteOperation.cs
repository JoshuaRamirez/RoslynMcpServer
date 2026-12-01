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

namespace RoslynMcp.Core.Refactoring.Extract;

/// <summary>
/// Deletes a selected symbol only when it has no remaining references.
/// Remaining usages are reported as an error with locations; no force-delete
/// or reference cleanup is performed. Optional <c>allFiles</c> walks every
/// C# document (or the optional single <c>sourceFile</c>) and deletes every
/// eligible unused declaration under today's single-site rules, skipping
/// symbols with usages rather than throwing.
/// </summary>
public sealed class SafeDeleteOperation : RefactoringOperationBase<SafeDeleteParams>
{
    /// <summary>
    /// Creates a new safe-delete operation.
    /// </summary>
    public SafeDeleteOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(SafeDeleteParams @params) => Validate(@params);

    /// <summary>
    /// Validates safe-delete parameters. Internal so tests can exercise
    /// input rules without loading a workspace.
    /// </summary>
    internal static void Validate(SafeDeleteParams @params)
    {
        if (@params.AllFiles)
        {
            if (@params.StartLine.HasValue ||
                @params.StartColumn.HasValue ||
                @params.EndLine.HasValue ||
                @params.EndColumn.HasValue ||
                !string.IsNullOrWhiteSpace(@params.SymbolName))
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with startLine, startColumn, endLine, endColumn, or symbolName.");
            }

            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            {
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (!@params.StartLine.HasValue)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "startLine is required.");

        if (!@params.StartColumn.HasValue)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "startColumn is required.");

        if (!@params.EndLine.HasValue)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "endLine is required.");

        if (!@params.EndColumn.HasValue)
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "endColumn is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

        if (@params.StartLine.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "startLine must be >= 1.");

        if (@params.StartColumn.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "startColumn must be >= 1.");

        if (@params.EndLine.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "endLine must be >= 1.");

        if (@params.EndColumn.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "endColumn must be >= 1.");

        if (@params.EndLine.Value < @params.StartLine.Value ||
            (@params.EndLine.Value == @params.StartLine.Value && @params.EndColumn.Value <= @params.StartColumn.Value))
            throw new RefactoringException(ErrorCodes.InvalidSelectionRange, "End must be after start.");

        if (!File.Exists(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");
    }

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        SafeDeleteParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        var document = GetDocumentOrThrow(@params.SourceFile!);
        DocumentEditableHelpers.ValidateDocumentIsEditable(document, Context.Workspace);

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (root == null || semanticModel == null)
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

        var sourceText = await document.GetTextAsync(cancellationToken);
        var span = GetSelectionSpan(sourceText, @params);
        var symbol = ResolveSelectedSymbol(
            root, semanticModel, span, @params, cancellationToken);

        symbol = NormalizeDeletableSymbol(symbol);
        ValidateSymbolCanBeDeleted(symbol);

        var declarationDocuments = await GetDeclarationDocumentsAsync(symbol, cancellationToken);
        foreach (var declarationDocument in declarationDocuments)
            DocumentEditableHelpers.ValidateDocumentIsEditable(declarationDocument, Context.Workspace);

        var usages = await FindUsagesAsync(symbol, cancellationToken);
        if (!CanSafelyDelete(usages))
            throw CreateHasUsagesException(symbol, usages);

        var plan = await BuildPlanAsync(symbol, cancellationToken);
        if (@params.Preview)
            return CreatePreviewResult(operationId, plan);

        var newSolution = await ApplyPlanAsync(Context.Solution, plan, cancellationToken);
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
                Name = symbol.Name,
                FullyQualifiedName = symbol.ToDisplayString(),
                Kind = SymbolKindMapper.Map(symbol)
            },
            0,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>ExtractMethodOperation.ExecuteAllFilesAsync</c>
    /// / <c>MakeStaticOperation.ExecuteAllFilesAsync</c> /
    /// <c>InlineConstantOperation.ExecuteAllFilesAsync</c>) and deletes
    /// every eligible unused <c>private</c> (or local) declaration under
    /// today's single-site rules. Public / protected / internal symbols are
    /// skipped in bulk (single-site can still delete them) so solution-local
    /// allFiles cannot wipe public API that simply has no in-solution callers.
    /// Optional <c>sourceFile</c> limits the walk to that one file. Symbols
    /// with remaining usages, uneditable / source-generated docs, linked
    /// multi-views, and otherwise ineligible declarations are
    /// skipped rather than failing the walk. Declarations are considered in
    /// descending <c>SpanStart</c> order so nested / later members are
    /// deleted before outer types; each successful delete re-resolves the
    /// document (and the walk repeats while progress is made) so cascading
    /// unused symbols unlock. When every declaration is a no-op, succeeds
    /// with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        SafeDeleteParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!, rejectMissingPathCasingMismatch: true);

        var documentGroups = AllFilesDocumentHelpers.GroupByLinkedPath(allDocuments);
        var deletedCountByDoc = new Dictionary<DocumentId, int>();

        // Revisit after later deletions unlock newly-unused symbols (e.g. a
        // helper only referenced by another unused member deleted earlier).
        bool madeProgress;
        do
        {
            madeProgress = false;
            foreach (var linkedDocuments in documentGroups)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Linked multi-project views of the same path can diverge under
                // preprocessor symbols / references; skip rather than coalescing
                // a delete that only one compilation can honor (same contract as
                // pull_members_up / push_members_down / extract_base_class allFiles).
                if (linkedDocuments.Count > 1)
                    continue;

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
                    foreach (var declaration in CollectDeletableDeclarations(root))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            updated = await TryDeleteOneAsync(
                                currentDocument,
                                declaration,
                                semanticModel,
                                currentSolution,
                                cancellationToken);
                        }
                        catch (RefactoringException)
                        {
                            updated = null;
                        }

                        if (updated != null)
                            break;
                    }

                    if (updated == null)
                        break;

                    var beforeSolution = currentSolution;
                    currentSolution = await AllFilesDocumentHelpers.CoalesceLinkedDocumentTextAsync(
                        beforeSolution,
                        updated,
                        Context.Workspace,
                        cancellationToken);

                    deletedCountByDoc[primary.Id] =
                        deletedCountByDoc.GetValueOrDefault(primary.Id) + 1;
                    madeProgress = true;
                }
            }
        }
        while (madeProgress);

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
                var deletedCount = deletedCountByDoc.GetValueOrDefault(document.Id);
                if (deletedCount == 0)
                {
                    foreach (var linkedId in documentsToCompare
                        .Where(d => d.FilePath != null &&
                                    PathResolver.GetPathComparisonKey(d.FilePath!) == pathKey)
                        .Select(d => d.Id))
                    {
                        deletedCount = Math.Max(deletedCount, deletedCountByDoc.GetValueOrDefault(linkedId));
                    }
                }

                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = deletedCount > 0
                        ? BuildAllFilesDescription(deletedCount)
                        : "Update after safe-deleting unused symbols",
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
    /// Preview description for a file that safe-deleted
    /// <paramref name="deletedCount"/> unused symbols.
    /// </summary>
    internal static string BuildAllFilesDescription(int deletedCount) =>
        deletedCount == 1
            ? "Safe-delete unused symbol"
            : $"Safe-delete {deletedCount} unused symbols";

    /// <summary>
    /// Collects every declaration node that single-site safe-delete can
    /// remove (methods, properties, events, fields, locals, types, enums,
    /// delegates, enum members, local functions, constructors, destructors,
    /// operators, indexers) in descending <c>SpanStart</c> then span-length
    /// order so nested / later members are considered before outer types.
    /// <see cref="TryDeleteOneAsync"/> further restricts bulk deletes to
    /// private / local symbols via <see cref="IsAllFilesDeletableAccessibility"/>.
    /// </summary>
    internal static IReadOnlyList<SyntaxNode> CollectDeletableDeclarations(SyntaxNode root) =>
        root.DescendantNodes()
            .Where(IsDeletableDeclarationNode)
            .Where(IsSafeForAllFilesBulkDelete)
            .OrderByDescending(node => node.SpanStart)
            .ThenByDescending(node => node.Span.Length)
            .ToList();

    private static bool IsDeletableDeclarationNode(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax => true,
        PropertyDeclarationSyntax => true,
        IndexerDeclarationSyntax => true,
        EventDeclarationSyntax => true,
        OperatorDeclarationSyntax => true,
        ConversionOperatorDeclarationSyntax => true,
        // Static constructors are runtime-invoked with no source refs; never
        // collect them. Instance constructors are collected here but rejected
        // by IsSafeForAllFilesBulkDelete (would synthesize a public ctor).
        ConstructorDeclarationSyntax constructor when
            !constructor.Modifiers.Any(SyntaxKind.StaticKeyword) => true,
        DestructorDeclarationSyntax => true,
        TypeDeclarationSyntax => true,
        EnumDeclarationSyntax => true,
        DelegateDeclarationSyntax => true,
        EnumMemberDeclarationSyntax => true,
        LocalFunctionStatementSyntax => true,
        VariableDeclaratorSyntax declarator when IsDeletableVariableDeclarator(declarator) => true,
        _ => false
    };

    /// <summary>
    /// Field / event-field declarators, and ordinary locals — but not
    /// <c>using var</c> / <c>await using var</c>, whose acquisition+disposal
    /// is the behavior even when the variable is unreferenced (Codex P1).
    /// </summary>
    private static bool IsDeletableVariableDeclarator(VariableDeclaratorSyntax declarator)
    {
        if (declarator.Parent is not VariableDeclarationSyntax variableDeclaration)
            return false;

        return variableDeclaration.Parent switch
        {
            FieldDeclarationSyntax or EventFieldDeclarationSyntax => true,
            LocalDeclarationStatementSyntax local => local.UsingKeyword == default,
            _ => false
        };
    }

    /// <summary>
    /// Extra allFiles bulk guards (Codex P1): skip constructors (removing the
    /// only private ctor would synthesize a public one), enum members (would
    /// renumber later implicit values), types, indexers/operators, and
    /// fields / locals / properties whose initializers may have side effects.
    /// </summary>
    internal static bool IsSafeForAllFilesBulkDelete(SyntaxNode node) => node switch
    {
        ConstructorDeclarationSyntax => false,
        DestructorDeclarationSyntax => false,
        OperatorDeclarationSyntax => false,
        ConversionOperatorDeclarationSyntax => false,
        EnumMemberDeclarationSyntax => false,
        TypeDeclarationSyntax => false,
        EnumDeclarationSyntax => false,
        DelegateDeclarationSyntax => false,
        IndexerDeclarationSyntax => false,
        PropertyDeclarationSyntax property =>
            property.Initializer == null || IsPureInitializer(property.Initializer.Value),
        VariableDeclaratorSyntax declarator =>
            declarator.Initializer == null || IsPureInitializer(declarator.Initializer.Value),
        _ => true
    };

    /// <summary>
    /// Literal / default / typeof / nameof-shaped initializers are treated as
    /// pure for bulk safe-delete; anything else is assumed potentially
    /// effectful and skipped.
    /// </summary>
    internal static bool IsPureInitializer(ExpressionSyntax expression)
    {
        expression = ParenthesizedExpressionHelpers.SkipParentheses(expression);

        if (expression is LiteralExpressionSyntax or DefaultExpressionSyntax or TypeOfExpressionSyntax)
            return true;

        if (expression is InvocationExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.Text: "nameof" }
            })
        {
            return true;
        }

        return false;
    }

    private async Task<Solution?> TryDeleteOneAsync(
        Document document,
        SyntaxNode declaration,
        SemanticModel semanticModel,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var declared = semanticModel.GetDeclaredSymbol(declaration, cancellationToken);
        if (declared == null)
            return null;

        var symbol = NormalizeDeletableSymbol(declared);
        if (!IsAllFilesDeletableAccessibility(symbol))
            return null;

        if (symbol is IMethodSymbol method &&
            await IsApplicationEntryPointCandidateAsync(document, method, cancellationToken))
        {
            return null;
        }

        try
        {
            ValidateSymbolCanBeDeleted(symbol);
        }
        catch (RefactoringException)
        {
            return null;
        }

        var declarationDocuments = await GetDeclarationDocumentsAsync(symbol, solution, cancellationToken);
        if (declarationDocuments.Any(declarationDocument =>
                !DocumentEditableHelpers.IsDocumentEditable(declarationDocument, Context.Workspace)))
        {
            return null;
        }

        var usages = await FindUsagesAsync(symbol, solution, cancellationToken);
        if (!CanSafelyDelete(usages))
            return null;

        var plan = await BuildPlanAsync(symbol, cancellationToken);
        return await ApplyPlanAsync(solution, plan, cancellationToken);
    }

    private static bool IsAllFilesDeletableAccessibility(ISymbol symbol) =>
        symbol.DeclaredAccessibility is Accessibility.Private or Accessibility.NotApplicable;

    /// <summary>
    /// True for the compilation entry point, or a static <c>Main</c> with an
    /// entry-point-legal signature when the host project has no recorded entry
    /// point (class-library TempWorkspace). Same shape as
    /// <c>ChangeSignatureOperation.IsApplicationEntryPointCandidate</c> /
    /// <c>ConvertToAsyncOperation</c> (Codex P1 / CS5001).
    /// </summary>
    private static async Task<bool> IsApplicationEntryPointCandidateAsync(
        Document document,
        IMethodSymbol method,
        CancellationToken cancellationToken)
    {
        var compilation = await document.Project.GetCompilationAsync(cancellationToken);
        if (compilation == null)
            return false;

        var entryPoint = compilation.GetEntryPoint(cancellationToken);
        if (entryPoint != null &&
            SymbolEqualityComparer.Default.Equals(entryPoint, method))
        {
            return true;
        }

        if (!method.IsStatic ||
            !string.Equals(method.Name, "Main", StringComparison.Ordinal) ||
            method.Parameters.Length > 1)
        {
            return false;
        }

        if (method.Parameters.Length == 1)
        {
            var parameterType = method.Parameters[0].Type;
            var isStringArray = parameterType is IArrayTypeSymbol
            {
                ElementType.SpecialType: SpecialType.System_String
            };
            var isReadOnlySpanOfString =
                parameterType is INamedTypeSymbol
                {
                    Name: "ReadOnlySpan",
                    TypeArguments: [{ SpecialType: SpecialType.System_String }]
                };
            if (!isStringArray && !isReadOnlySpanOfString)
                return false;
        }

        return method.ReturnsVoid ||
               method.ReturnType.SpecialType is SpecialType.System_Int32 ||
               method.ReturnType.Name is "Task" or "ValueTask";
    }

    internal static TextSpan GetSelectionSpan(SourceText sourceText, SafeDeleteParams @params)
    {
        var span = SyntaxLineHelpers.GetSelectionSpan(
            sourceText,
            @params.StartLine!.Value,
            @params.StartColumn!.Value,
            @params.EndLine!.Value,
            @params.EndColumn!.Value);

        if (span.IsEmpty)
            throw new RefactoringException(ErrorCodes.InvalidSelectionRange, "End must be after start.");

        return span;
    }


    private static ISymbol ResolveSelectedSymbol(
        SyntaxNode root,
        SemanticModel semanticModel,
        TextSpan span,
        SafeDeleteParams @params,
        CancellationToken cancellationToken)
    {
        var token = root.FindToken(span.Start);
        if (token.Span.OverlapsWith(span) || span.OverlapsWith(token.Span))
        {
            var tokenNode = token.Parent;
            if (tokenNode != null)
            {
                var declaredOnToken = semanticModel.GetDeclaredSymbol(tokenNode, cancellationToken);
                if (declaredOnToken != null && IdentifierOverlaps(tokenNode, span))
                    return SymbolSelectionHelpers.ConfirmSymbolName(declaredOnToken, @params.SymbolName);

                // Prefer a conversion / operator / indexer declaration when
                // the token is implicit/explicit/operator/this or the
                // conversion's target type, including a named type such as
                // @class. GetSymbolInfo on that identifier would otherwise
                // resolve the type, not the conversion. #945
                var operatorLike = TryResolveOperatorLikeDeclaration(
                    token, span, semanticModel, @params, cancellationToken);
                if (operatorLike != null)
                    return operatorLike;

                if (token.IsKind(SyntaxKind.IdentifierToken))
                {
                    var tokenSymbol = semanticModel.GetSymbolInfo(tokenNode, cancellationToken).Symbol;
                    if (tokenSymbol != null)
                        return SymbolSelectionHelpers.ConfirmSymbolName(tokenSymbol, @params.SymbolName);
                }
            }
        }

        var node = root.FindNode(span, getInnermostNodeForTie: true);
        var declared = semanticModel.GetDeclaredSymbol(node, cancellationToken);
        if (declared != null && IdentifierOverlaps(node, span))
            return SymbolSelectionHelpers.ConfirmSymbolName(declared, @params.SymbolName);

        throw new RefactoringException(
            ErrorCodes.SymbolNotFound,
            "No symbol found at the specified selection.");
    }

    private static bool IdentifierOverlaps(SyntaxNode node, TextSpan span)
    {
        var identifier = GetDeclarationIdentifier(node);
        return identifier != null &&
            (identifier.Value.Span.OverlapsWith(span) || span.OverlapsWith(identifier.Value.Span));
    }

    private static SyntaxToken? GetDeclarationIdentifier(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method => method.Identifier,
        PropertyDeclarationSyntax property => property.Identifier,
        EventDeclarationSyntax @event => @event.Identifier,
        VariableDeclaratorSyntax variable => variable.Identifier,
        TypeDeclarationSyntax type => type.Identifier,
        EnumDeclarationSyntax @enum => @enum.Identifier,
        DelegateDeclarationSyntax @delegate => @delegate.Identifier,
        EnumMemberDeclarationSyntax member => member.Identifier,
        ParameterSyntax parameter => parameter.Identifier,
        LocalFunctionStatementSyntax localFunction => localFunction.Identifier,
        ConstructorDeclarationSyntax constructor => constructor.Identifier,
        DestructorDeclarationSyntax destructor => destructor.Identifier,
        CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier,
        ForEachStatementSyntax forEach => forEach.Identifier,
        SingleVariableDesignationSyntax designation => designation.Identifier,
        LabeledStatementSyntax labeled => labeled.Identifier,
        OperatorDeclarationSyntax @operator => @operator.OperatorToken,
        ConversionOperatorDeclarationSyntax conversion => conversion.Type.GetLastToken(),
        IndexerDeclarationSyntax indexer => indexer.ThisKeyword,
        _ => null
    };

    private static ISymbol? TryResolveOperatorLikeDeclaration(
        SyntaxToken token,
        TextSpan span,
        SemanticModel semanticModel,
        SafeDeleteParams @params,
        CancellationToken cancellationToken)
    {
        for (var current = token.Parent; current != null; current = current.Parent)
        {
            switch (current)
            {
                case ConversionOperatorDeclarationSyntax conversion
                    when IsConversionSelectorToken(token, conversion, span):
                    {
                        var declared = semanticModel.GetDeclaredSymbol(conversion, cancellationToken);
                        return declared == null
                            ? null
                            : SymbolSelectionHelpers.ConfirmSymbolName(declared, @params.SymbolName);
                    }
                case OperatorDeclarationSyntax operatorDecl
                    when IsOperatorSelectorToken(token, operatorDecl):
                    {
                        var declared = semanticModel.GetDeclaredSymbol(operatorDecl, cancellationToken);
                        return declared == null
                            ? null
                            : SymbolSelectionHelpers.ConfirmSymbolName(declared, @params.SymbolName);
                    }
                case IndexerDeclarationSyntax indexer
                    when token.IsKind(SyntaxKind.ThisKeyword) || token == indexer.ThisKeyword:
                    {
                        var declared = semanticModel.GetDeclaredSymbol(indexer, cancellationToken);
                        return declared == null
                            ? null
                            : SymbolSelectionHelpers.ConfirmSymbolName(declared, @params.SymbolName);
                    }
            }
        }

        return null;
    }

    private static bool IsConversionSelectorToken(
        SyntaxToken token,
        ConversionOperatorDeclarationSyntax conversion,
        TextSpan span)
    {
        return token.IsKind(SyntaxKind.ImplicitKeyword)
            || token.IsKind(SyntaxKind.ExplicitKeyword)
            || token.IsKind(SyntaxKind.OperatorKeyword)
            || conversion.Type.Span.Contains(token.Span)
            || conversion.Type.Span.OverlapsWith(span)
            || span.OverlapsWith(conversion.Type.Span);
    }

    private static bool IsOperatorSelectorToken(
        SyntaxToken token,
        OperatorDeclarationSyntax operatorDecl)
    {
        return token.IsKind(SyntaxKind.OperatorKeyword)
            || token == operatorDecl.OperatorToken
            || operatorDecl.OperatorToken.Span.OverlapsWith(token.Span);
    }

    private static ISymbol NormalizeDeletableSymbol(ISymbol symbol)
    {
        symbol = symbol.OriginalDefinition;

        if (symbol is IMethodSymbol { AssociatedSymbol: { } associated } &&
            associated.Kind is Microsoft.CodeAnalysis.SymbolKind.Property or Microsoft.CodeAnalysis.SymbolKind.Event)
        {
            return associated.OriginalDefinition;
        }

        return symbol;
    }

    private static void ValidateSymbolCanBeDeleted(ISymbol symbol)
    {
        if (symbol.Kind is Microsoft.CodeAnalysis.SymbolKind.Namespace
            or Microsoft.CodeAnalysis.SymbolKind.NetModule
            or Microsoft.CodeAnalysis.SymbolKind.Assembly)
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSymbolKind,
                $"Symbol '{symbol.Name}' cannot be safe-deleted.");
        }

        if (symbol is IParameterSymbol or ITypeParameterSymbol)
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSymbolKind,
                $"Symbol '{symbol.Name}' cannot be safe-deleted without changing a signature.");
        }

        if (!symbol.Locations.Any(location => location.IsInSource))
        {
            throw new RefactoringException(
                ErrorCodes.DocumentNotEditable,
                $"Symbol '{symbol.Name}' is not in an editable document.");
        }
    }

    private async Task<IReadOnlyList<Document>> GetDeclarationDocumentsAsync(
        ISymbol symbol,
        CancellationToken cancellationToken) =>
        await GetDeclarationDocumentsAsync(symbol, Context.Solution, cancellationToken);

    private async Task<IReadOnlyList<Document>> GetDeclarationDocumentsAsync(
        ISymbol symbol,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var documents = new List<Document>();
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var syntax = await reference.GetSyntaxAsync(cancellationToken);
            var document = solution.GetDocument(syntax.SyntaxTree);
            if (document == null)
            {
                throw new RefactoringException(
                    ErrorCodes.DocumentNotEditable,
                    $"Declaration of '{symbol.Name}' is not in an editable document.");
            }

            documents.Add(document);
        }

        if (documents.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.DocumentNotEditable,
                $"Symbol '{symbol.Name}' is not in an editable document.");
        }

        return documents;
    }

    private async Task<IReadOnlyList<UsageLocation>> FindUsagesAsync(
        ISymbol symbol,
        CancellationToken cancellationToken) =>
        await FindUsagesAsync(symbol, Context.Solution, cancellationToken);

    private async Task<IReadOnlyList<UsageLocation>> FindUsagesAsync(
        ISymbol symbol,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var references = await SymbolFinder.FindReferencesAsync(
            symbol, solution, cancellationToken);
        var usages = new List<UsageLocation>();

        foreach (var referencedSymbol in references)
        {
            foreach (var location in referencedSymbol.Locations)
            {
                if (location.Document == null || !location.Location.IsInSource)
                    continue;

                if (SymbolSelectionHelpers.IsDefinitionLocation(referencedSymbol.Definition, location.Location))
                    continue;

                var lineSpan = location.Location.GetLineSpan();
                usages.Add(new UsageLocation(
                    location.Document.FilePath ?? lineSpan.Path,
                    lineSpan.StartLinePosition.Line + 1,
                    lineSpan.StartLinePosition.Character + 1,
                    GetSnippet(location.Location)));
            }
        }

        usages.AddRange(await FindImplicitConversionUsagesAsync(symbol, solution, usages, cancellationToken));
        usages.AddRange(FindContractObligations(symbol));
        usages.AddRange(await FindInterfaceImplementationsAsync(symbol, solution, cancellationToken));
        return usages;
    }

    /// <summary>
    /// Implicit user-defined conversions are not reported by
    /// <c>SymbolFinder.FindReferencesAsync</c>. Walk expressions for
    /// <c>IConversionOperation</c> / <c>SemanticModel.GetConversion</c>
    /// whose operator is the target (OriginalDefinition) so a used
    /// <c>implicit operator</c> is refused as in-use (3119), like an
    /// explicit cast. Also covers <c>foreach</c> element conversions
    /// (<c>GetForEachStatementInfo.ElementConversion</c>), conversions
    /// inside deconstruction <c>foreach</c> and deconstruction assignments
    /// (<c>GetDeconstructionInfo</c>, including nested tuple elements),
    /// and the (possibly lifted) conversion on
    /// <c>ICoalesceOperation.ValueConversion</c>.
    /// #945
    /// </summary>
    private static async Task<IReadOnlyList<UsageLocation>> FindImplicitConversionUsagesAsync(
        ISymbol symbol,
        Solution solution,
        IReadOnlyList<UsageLocation> existing,
        CancellationToken cancellationToken)
    {
        if (symbol is not IMethodSymbol { MethodKind: MethodKind.Conversion } conversion)
            return [];

        var target = conversion.OriginalDefinition;
        var declarationSpans = conversion.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax().FullSpan)
            .ToList();
        var seen = existing
            .Select(usage => (usage.File, usage.Line, usage.Column))
            .ToHashSet();
        var usages = new List<UsageLocation>();

        foreach (var document in solution.Projects.SelectMany(project => project.Documents))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || model == null)
                continue;

            foreach (var expression in root.DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (declarationSpans.Any(span => span.Contains(expression.Span)))
                    continue;

                if (!ConversionOperatorMatches(model, expression, target, cancellationToken))
                    continue;

                TryAddUsage(document, expression, seen, usages);
            }

            // foreach element conversions, deconstruction conversions, and
            // ?? ValueConversion are not parent IConversionOperation nodes
            // of the collection / left operand. #945
            foreach (var statement in root.DescendantNodes().OfType<CommonForEachStatementSyntax>())
            {
                if (declarationSpans.Any(span => span.Contains(statement.Span)))
                    continue;

                var info = model.GetForEachStatementInfo(statement);
                if (IsTargetConversionMethod(info.ElementConversion.MethodSymbol, target))
                {
                    TryAddUsage(document, statement, seen, usages);
                    continue;
                }

                if (statement is ForEachVariableStatementSyntax variableForeach &&
                    DeconstructionUsesTarget(model.GetDeconstructionInfo(variableForeach), target))
                {
                    TryAddUsage(document, statement, seen, usages);
                }
            }

            foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (declarationSpans.Any(span => span.Contains(assignment.Span)))
                    continue;

                if (!DeconstructionUsesTarget(model.GetDeconstructionInfo(assignment), target))
                    continue;

                TryAddUsage(document, assignment, seen, usages);
            }
        }

        return usages;
    }

    private static void TryAddUsage(
        Document document,
        SyntaxNode node,
        HashSet<(string File, int Line, int Column)> seen,
        List<UsageLocation> usages)
    {
        var location = node.GetLocation();
        if (!location.IsInSource)
            return;

        var lineSpan = location.GetLineSpan();
        var key = (
            document.FilePath ?? lineSpan.Path,
            lineSpan.StartLinePosition.Line + 1,
            lineSpan.StartLinePosition.Character + 1);
        if (!seen.Add(key))
            return;

        usages.Add(new UsageLocation(
            key.Item1,
            key.Item2,
            key.Item3,
            GetSnippet(location)));
    }

    private static bool ConversionOperatorMatches(
        SemanticModel model,
        ExpressionSyntax expression,
        ISymbol target,
        CancellationToken cancellationToken)
    {
        if (IsTargetConversionMethod(model.GetConversion(expression, cancellationToken).MethodSymbol, target))
            return true;

        for (var operation = model.GetOperation(expression, cancellationToken);
             operation != null;
             operation = operation.Parent)
        {
            if (operation is IConversionOperation conversion &&
                IsTargetConversionMethod(conversion.OperatorMethod, target))
            {
                return true;
            }

            // `c ?? 1L` stores the Cell→long (possibly lifted) conversion
            // on ICoalesceOperation.ValueConversion, not as a parent
            // IConversionOperation of `c`. #945
            if (operation is ICoalesceOperation coalesce &&
                IsTargetConversionMethod(coalesce.ValueConversion.MethodSymbol, target))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTargetConversionMethod(IMethodSymbol? method, ISymbol target)
    {
        return method != null &&
               SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, target);
    }

    /// <summary>
    /// True when any conversion in a deconstruction tree (including
    /// nested tuple elements) is the target operator.
    /// </summary>
    private static bool DeconstructionUsesTarget(DeconstructionInfo info, ISymbol target)
    {
        if (IsTargetConversionMethod(info.Conversion?.MethodSymbol, target))
            return true;

        if (info.Nested.IsDefaultOrEmpty)
            return false;

        foreach (var nested in info.Nested)
        {
            if (DeconstructionUsesTarget(nested, target))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Downward obligations when the selected symbol is an interface member:
    /// explicit (and implicit) implementations that <c>FindReferencesAsync</c>
    /// does not report, so deleting the member would leave CS0539 (#2965).
    /// </summary>
    private static async Task<IReadOnlyList<UsageLocation>> FindInterfaceImplementationsAsync(
        ISymbol symbol,
        Solution solution,
        CancellationToken cancellationToken)
    {
        if (symbol.ContainingType?.TypeKind != TypeKind.Interface)
            return [];

        if (symbol is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
            return [];

        var implementations = await SymbolFinder.FindImplementationsAsync(
            symbol, solution, cancellationToken: cancellationToken);
        return implementations
            .Select(implementation => ToContractUsage(implementation, "implements"))
            .ToList();
    }

    private static IReadOnlyList<UsageLocation> FindContractObligations(ISymbol symbol)
    {
        var obligations = new List<UsageLocation>();

        switch (symbol)
        {
            case IMethodSymbol method:
                AddOverrideObligation(obligations, method.OverriddenMethod, method.IsOverride);
                AddExplicitImplementations(obligations, method.ExplicitInterfaceImplementations);
                AddImplicitInterfaceImplementations(obligations, method);
                break;
            case IPropertySymbol property:
                AddOverrideObligation(obligations, property.OverriddenProperty, property.IsOverride);
                AddExplicitImplementations(obligations, property.ExplicitInterfaceImplementations);
                AddImplicitInterfaceImplementations(obligations, property);
                break;
            case IEventSymbol @event:
                AddOverrideObligation(obligations, @event.OverriddenEvent, @event.IsOverride);
                AddExplicitImplementations(obligations, @event.ExplicitInterfaceImplementations);
                AddImplicitInterfaceImplementations(obligations, @event);
                break;
        }

        return obligations;
    }

    private static void AddOverrideObligation(List<UsageLocation> usages, ISymbol? overridden, bool isOverride)
    {
        if (!isOverride || overridden == null)
            return;

        usages.Add(ToContractUsage(overridden, "overrides"));
    }

    private static void AddExplicitImplementations(List<UsageLocation> usages, IEnumerable<ISymbol> implementations)
    {
        foreach (var implemented in implementations)
            usages.Add(ToContractUsage(implemented, "implements"));
    }

    private static void AddImplicitInterfaceImplementations(List<UsageLocation> usages, ISymbol symbol)
    {
        if (symbol.ContainingType == null)
            return;

        foreach (var iface in symbol.ContainingType.AllInterfaces)
        {
            foreach (var member in iface.GetMembers(symbol.Name))
            {
                var implementation = symbol.ContainingType.FindImplementationForInterfaceMember(member);
                if (implementation == null)
                    continue;

                if (!SymbolEqualityComparer.Default.Equals(implementation, symbol) &&
                    !SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, symbol.OriginalDefinition))
                {
                    continue;
                }

                usages.Add(ToContractUsage(member, "implements"));
            }
        }
    }

    private static UsageLocation ToContractUsage(ISymbol contractMember, string relation)
    {
        var location = contractMember.Locations.FirstOrDefault(candidate => candidate.IsInSource);
        var display = contractMember.ToDisplayString();
        if (location == null)
        {
            return new UsageLocation(
                contractMember.ContainingType?.ToDisplayString() ?? display,
                0,
                0,
                $"{relation} {display}");
        }

        var lineSpan = location.GetLineSpan();
        return new UsageLocation(
            lineSpan.Path,
            lineSpan.StartLinePosition.Line + 1,
            lineSpan.StartLinePosition.Character + 1,
            $"{relation} {display}");
    }

    private static bool CanSafelyDelete(IReadOnlyList<UsageLocation> usages) => usages.Count == 0;

    private static string? GetSnippet(Location location)
    {
        if (location.SourceTree == null)
            return null;

        var text = location.SourceTree.GetText();
        var line = location.GetLineSpan().StartLinePosition.Line;
        if (line < 0 || line >= text.Lines.Count)
            return null;

        return text.Lines[line].ToString().Trim();
    }

    private static RefactoringException CreateHasUsagesException(
        ISymbol symbol,
        IReadOnlyList<UsageLocation> usages)
    {
        var locations = usages
            .Select(usage => new Dictionary<string, object>
            {
                ["file"] = usage.File,
                ["line"] = usage.Line,
                ["column"] = usage.Column,
                ["snippet"] = usage.Snippet ?? string.Empty
            })
            .ToList();

        return new RefactoringException(
            ErrorCodes.MemberHasUsages,
            $"Cannot safely delete '{symbol.Name}' because it has {usages.Count} remaining reference(s).",
            new Dictionary<string, object>
            {
                ["symbolName"] = symbol.Name,
                ["usageCount"] = usages.Count,
                ["locations"] = locations
            },
            ["Remove or update the remaining references, then retry."]);
    }

    private static async Task<DeletePlan> BuildPlanAsync(ISymbol symbol, CancellationToken cancellationToken)
    {
        var removals = new List<NodeRemoval>();
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var syntax = await reference.GetSyntaxAsync(cancellationToken);
            var removable = GetRemovableNode(syntax);
            removals.Add(new NodeRemoval(removable.SyntaxTree, removable.Span, removable.ToFullString().Trim()));
        }

        if (removals.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.RoslynError,
                $"Could not locate a declaration to delete for '{symbol.Name}'.");
        }

        return new DeletePlan(symbol.Name, symbol.ToDisplayString(), SymbolKindMapper.Map(symbol), removals);
    }

    private static SyntaxNode GetRemovableNode(SyntaxNode declaration)
    {
        if (declaration is VariableDeclaratorSyntax declarator &&
            declarator.Parent is VariableDeclarationSyntax variableDeclaration &&
            variableDeclaration.Parent is FieldDeclarationSyntax or EventFieldDeclarationSyntax
                or LocalDeclarationStatementSyntax)
        {
            return variableDeclaration.Variables.Count == 1
                ? variableDeclaration.Parent
                : declarator;
        }

        if (declaration is MemberDeclarationSyntax member)
            return member;

        if (declaration is LocalFunctionStatementSyntax localFunction)
            return localFunction;

        var name = GetDeclarationIdentifier(declaration)?.Text ?? declaration.Kind().ToString();
        throw new RefactoringException(
            ErrorCodes.InvalidSymbolKind,
            $"Declaration '{name}' is not a form that can be safely deleted.");
    }

    private static async Task<Solution> ApplyPlanAsync(
        Solution solution,
        DeletePlan plan,
        CancellationToken cancellationToken)
    {
        foreach (var group in plan.Removals.GroupBy(removal => removal.SyntaxTree))
        {
            var document = solution.GetDocument(group.Key)
                ?? throw new RefactoringException(
                    ErrorCodes.DocumentNotEditable,
                    "A declaration document is no longer in the workspace.");

            var root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

            var nodes = group
                .Select(removal => root.DescendantNodesAndSelf()
                    .FirstOrDefault(node => node.Span == removal.Span)
                    ?? GetRemovableNode(root.FindNode(removal.Span, getInnermostNodeForTie: true)))
                .Distinct()
                .ToList();

            var newRoot = root.RemoveNodes(nodes, SyntaxRemoveOptions.KeepNoTrivia)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Deleting the symbol produced an empty document root.");

            solution = document.WithSyntaxRoot(newRoot).Project.Solution;
        }

        return solution;
    }

    private static RefactoringResult CreatePreviewResult(Guid operationId, DeletePlan plan)
    {
        var pendingChanges = plan.Removals
            .Select(removal => new PendingChange
            {
                File = removal.SyntaxTree.FilePath ?? string.Empty,
                ChangeType = ChangeKind.Modify,
                Description = $"Delete unused {plan.Kind.ToString().ToLowerInvariant()} '{plan.Name}'",
                BeforeSnippet = removal.Text,
                AfterSnippet = "// (removed)"
            })
            .ToList();

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    private sealed record UsageLocation(string File, int Line, int Column, string? Snippet);

    private sealed record NodeRemoval(SyntaxTree SyntaxTree, TextSpan Span, string Text);

    private sealed record DeletePlan(
        string Name,
        string FullyQualifiedName,
        Contracts.Enums.SymbolKind Kind,
        IReadOnlyList<NodeRemoval> Removals);
}
