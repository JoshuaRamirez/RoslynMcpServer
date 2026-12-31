using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.FileSystem;
using RoslynMcp.Core.Refactoring.Base;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Refactoring.Signature;

/// <summary>
/// Changes a method's return type and updates return statements, overrides,
/// and interface implementations when the conversion is safe.
/// Optional <c>allFiles</c> walks every C# document (or the optional single
/// <c>sourceFile</c>) and changes the return type of every eligible method
/// whose current return type can safely become <c>newReturnType</c>, skipping
/// ineligible methods rather than throwing.
/// </summary>
public sealed class ChangeReturnTypeOperation : RefactoringOperationBase<ChangeReturnTypeParams>
{
    // Per-syntax-tree index of member invocations by name, reused across bulk
    // return-type candidates so each tree is walked once per pass. Weak keys
    // let superseded trees (each rewrite replaces the document root) be
    // collected instead of retaining every intermediate tree and its
    // invocation lists until the request completes.
    private readonly ConditionalWeakTable<SyntaxTree, Dictionary<string, List<InvocationExpressionSyntax>>> _lateBoundInvocationIndex =
        new();

    /// <summary>
    /// Creates a new change return type operation.
    /// </summary>
    public ChangeReturnTypeOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(ChangeReturnTypeParams @params) => Validate(@params);

    /// <summary>
    /// Validates change-return-type inputs. Internal so tests can exercise rules
    /// without loading a workspace.
    /// </summary>
    internal static void Validate(ChangeReturnTypeParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.NewReturnType))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "newReturnType is required.");

        if (!IsValidReturnType(@params.NewReturnType))
        {
            throw new RefactoringException(
                ErrorCodes.InvalidReturnType,
                $"'{@params.NewReturnType}' is not a valid C# return type.");
        }

        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.MethodName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with methodName, line, or column.");
            }

            // Optional sourceFile still must be an absolute .cs path when set
            // (ChangeSignature allFiles / Copilot).
            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.MethodName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "methodName is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

        if (!File.Exists(@params.SourceFile!))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "Line number must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "Column number must be >= 1.");
    }


    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        ChangeReturnTypeParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        var sourceFile = @params.SourceFile!;
        var methodName = @params.MethodName!;

        var document = GetDocumentOrThrow(sourceFile);
        DocumentEditableHelpers.ValidateDocumentIsEditable(document, Context.Workspace);

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (root == null || semanticModel == null)
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

        var methodDecl = FindMethodHelpers.FindMethodDeclaration(root, methodName, @params.Line, @params.Column);
        var methodSymbol = semanticModel.GetDeclaredSymbol(methodDecl, cancellationToken)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not resolve method symbol.");

        var newReturnType = ResolveReturnType(semanticModel, methodDecl, @params.NewReturnType)
            ?? throw new RefactoringException(
                ErrorCodes.InvalidReturnType,
                $"'{@params.NewReturnType}' is not a valid C# return type.");

        if (TypeEquivalenceHelpers.TypesEquivalent(methodSymbol.ReturnType, newReturnType))
        {
            throw new RefactoringException(
                ErrorCodes.SameLocation,
                $"New return type '{@params.NewReturnType}' is the same as the current return type.");
        }

        ValidateNotAsyncOrTaskLike(methodSymbol, newReturnType);

        var solution = document.Project.Solution;

        var contractMethods = await GetRelatedMethodsAsync(
            methodSymbol,
            updateOverrides: true,
            updateImplementations: true,
            solution,
            cancellationToken);
        ValidateUneditableContracts(contractMethods, newReturnType, semanticModel.Compilation);

        var relatedMethods = (await GetRelatedMethodsAsync(
                methodSymbol,
                @params.UpdateOverrides,
                @params.UpdateImplementations,
                solution,
                cancellationToken))
            .Where(SignatureOverrideHelpers.HasSourceDeclaration)
            .ToList();

        foreach (var related in relatedMethods)
        {
            ValidateNotAsyncOrTaskLike(related, newReturnType);
            ValidateNoOverloadCollision(related, newReturnType);
        }

        var declarationTargets = await CollectDeclarationTargetsAsync(
            relatedMethods,
            newReturnType,
            @params.ConvertReturnStatements,
            solution,
            cancellationToken);

        foreach (var target in declarationTargets)
            DocumentEditableHelpers.ValidateDocumentIsEditable(target.Document, Context.Workspace);

        await ValidateReferencesAsync(relatedMethods, newReturnType, solution, cancellationToken);

        var newSolution = await ApplyChangesAsync(
            document,
            declarationTargets,
            cancellationToken);

        if (@params.Preview)
        {
            return await CreatePreviewResultAsync(
                operationId,
                @params,
                document,
                newSolution,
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
            declarationTargets.Sum(t => t.ReturnSpans.Count),
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>ChangeSignatureOperation.ExecuteAllFilesAsync</c>)
    /// and changes return types to <paramref name="params"/>.NewReturnType for
    /// every eligible <see cref="MethodDeclarationSyntax"/>. Optional
    /// <c>sourceFile</c> limits via <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>.
    /// Linked documents that share a physical path are rewritten once and the
    /// same text is applied to every sibling <see cref="DocumentId"/> via
    /// <see cref="AllFilesDocumentHelpers.CoalesceLinkedDocumentTextAsync"/>
    /// only when every editable sibling can honor an identical rewrite; divergent
    /// linked views (conditional compilation / project-specific aliases) are
    /// skipped rather than overwriting (ExtractConstant / Copilot).
    /// Methods that fail existing single-site safety checks (SameLocation,
    /// async/Task-like, incompatible returns, uneditable contracts, overload
    /// collisions, iterators, unsupported call sites), uneditable /
    /// source-generated docs, and otherwise inapplicable methods are skipped
    /// rather than failing the walk. Deterministic <c>SpanStart</c> order
    /// within a file. When every file is a no-op, succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        ChangeReturnTypeParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        var documentGroups = AllFilesDocumentHelpers.GroupByLinkedPath(allDocuments);

        var changedCountByDoc = new Dictionary<DocumentId, int>();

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
                foreach (var methodDecl in FindMethodHelpers.CollectMethods(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        updated = await TryChangeOneAsync(
                            currentDocument,
                            semanticModel,
                            methodDecl,
                            @params,
                            cancellationToken);
                    }
                    catch (RefactoringException)
                    {
                        // Skip ineligible methods rather than failing the walk.
                        updated = null;
                    }

                    if (updated != null &&
                        !await LinkedViewsCanHonorRewriteAsync(
                            linkedDocuments,
                            currentDocument,
                            methodDecl,
                            @params,
                            currentSolution,
                            updated,
                            cancellationToken))
                    {
                        // Sibling linked project cannot accept the same rewrite
                        // (overload collision / divergent text under aliases) —
                        // skip-not-throw rather than copying invalid text (Copilot).
                        updated = null;
                        continue;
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

                changedCountByDoc[primary.Id] =
                    changedCountByDoc.GetValueOrDefault(primary.Id) + 1;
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
                var changedCount = changedCountByDoc.GetValueOrDefault(document.Id);
                if (changedCount == 0)
                {
                    foreach (var linkedId in documentsToCompare
                        .Where(d => d.FilePath != null &&
                                    PathResolver.GetPathComparisonKey(d.FilePath!) == pathKey)
                        .Select(d => d.Id))
                    {
                        changedCount = Math.Max(changedCount, changedCountByDoc.GetValueOrDefault(linkedId));
                    }
                }

                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = changedCount > 0
                        ? BuildAllFilesDescription(changedCount)
                        : "Update related return type declarations",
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
    /// Preview description for a file that changed
    /// <paramref name="changedCount"/> method return types.
    /// </summary>
    internal static string BuildAllFilesDescription(int changedCount) =>
        changedCount == 1
            ? "Change return type"
            : $"Change {changedCount} return types";

    private async Task<Solution?> TryChangeOneAsync(
        Document document,
        SemanticModel semanticModel,
        MethodDeclarationSyntax methodDecl,
        ChangeReturnTypeParams @params,
        CancellationToken cancellationToken)
    {
        var methodSymbol = semanticModel.GetDeclaredSymbol(methodDecl, cancellationToken);
        if (methodSymbol == null)
            return null;

        if (!DocumentEditableHelpers.IsDocumentEditable(document, Context.Workspace))
            return null;

        var newReturnType = ResolveReturnType(semanticModel, methodDecl, @params.NewReturnType);
        if (newReturnType == null)
            return null;

        if (TypeEquivalenceHelpers.TypesEquivalent(methodSymbol.ReturnType, newReturnType))
            return null;

        ValidateNotAsyncOrTaskLike(methodSymbol, newReturnType);

        // Use the document's solution (allFiles currentSolution), not Context.Solution,
        // so DeclaringSyntaxReferences resolve after prior bulk rewrites (ChangeSignature peer).
        var solution = document.Project.Solution;

        var contractMethods = await GetRelatedMethodsAsync(
            methodSymbol,
            updateOverrides: true,
            updateImplementations: true,
            solution,
            cancellationToken);
        ValidateUneditableContracts(contractMethods, newReturnType, semanticModel.Compilation);

        var relatedMethods = (await GetRelatedMethodsAsync(
                methodSymbol,
                @params.UpdateOverrides,
                @params.UpdateImplementations,
                solution,
                cancellationToken))
            .Where(SignatureOverrideHelpers.HasSourceDeclaration)
            .ToList();

        foreach (var related in relatedMethods)
        {
            ValidateNotAsyncOrTaskLike(related, newReturnType);
            ValidateNoOverloadCollision(related, newReturnType);
        }

        var declarationTargets = await CollectDeclarationTargetsAsync(
            relatedMethods,
            newReturnType,
            @params.ConvertReturnStatements,
            solution,
            cancellationToken);

        foreach (var target in declarationTargets)
        {
            if (!DocumentEditableHelpers.IsDocumentEditable(target.Document, Context.Workspace))
                return null;
        }

        await ValidateReferencesAsync(relatedMethods, newReturnType, solution, cancellationToken);

        var beforeText = await document.GetTextAsync(cancellationToken);
        var newSolution = await ApplyChangesAsync(
            document,
            declarationTargets,
            cancellationToken);

        var afterDocument = newSolution.GetDocument(document.Id);
        if (afterDocument == null)
            return null;

        var afterText = await afterDocument.GetTextAsync(cancellationToken);
        if (beforeText.ContentEquals(afterText))
        {
            // Declaring file unchanged but related declarations may have
            // changed — keep the solution if any document differs.
            var anyDiff = false;
            foreach (var project in newSolution.Projects)
            {
                foreach (var doc in project.Documents)
                {
                    var originalDoc = document.Project.Solution.GetDocument(doc.Id);
                    if (originalDoc == null)
                        continue;
                    var before = await originalDoc.GetTextAsync(cancellationToken);
                    var after = await doc.GetTextAsync(cancellationToken);
                    if (!before.ContentEquals(after))
                    {
                        anyDiff = true;
                        break;
                    }
                }

                if (anyDiff)
                    break;
            }

            if (!anyDiff)
                return null;
        }

        return newSolution;
    }

    internal static bool IsValidReturnType(string type)
    {
        if (string.IsNullOrWhiteSpace(type))
            return false;

        var remainder = type.Trim();
        if (remainder == "void")
            return true;

        var parsed = SyntaxFactory.ParseTypeName(type);
        if (parsed.ContainsDiagnostics || parsed.IsMissing)
            return false;

        if (NonReturningMethodHelpers.IsVoidReturn(parsed))
        {
            return true;
        }

        var written = parsed.ToString();
        if (!string.Equals(written.Trim(), remainder, StringComparison.Ordinal))
        {
            // ParseTypeName is permissive; reject leftovers such as "int int".
            if (remainder.Length > written.Trim().Length)
                return false;
        }

        return parsed is not IdentifierNameSyntax identifier || !identifier.IsMissing;
    }

    internal static ITypeSymbol? ResolveReturnType(
        SemanticModel semanticModel,
        MethodDeclarationSyntax method,
        string newReturnType)
    {
        var trimmed = newReturnType.Trim();
        if (trimmed == "void")
            return semanticModel.Compilation.GetSpecialType(SpecialType.System_Void);

        var parsed = SyntaxFactory.ParseTypeName(newReturnType);
        if (parsed.ContainsDiagnostics || parsed.IsMissing)
            return null;

        if (NonReturningMethodHelpers.IsVoidReturn(parsed))
        {
            return semanticModel.Compilation.GetSpecialType(SpecialType.System_Void);
        }

        var speculative = semanticModel.GetSpeculativeTypeInfo(
            method.ReturnType.SpanStart,
            parsed,
            SpeculativeBindingOption.BindAsTypeOrNamespace);

        if (speculative.Type != null && speculative.Type.TypeKind != TypeKind.Error)
            return speculative.Type;

        return semanticModel.Compilation.GetTypeByMetadataName(trimmed);
    }

    internal static void ValidateNoOverloadCollision(IMethodSymbol method, ITypeSymbol newReturnType)
    {
        foreach (var candidate in SiblingOverloadCollisionHelpers.EnumerateSameShapeSiblings(
                     method,
                     method.Parameters.Length))
        {
            if (!TypeEquivalenceHelpers.ParameterListsMatch(method.Parameters, candidate.Parameters))
                continue;
            if (!TypeEquivalenceHelpers.TypesEquivalent(candidate.ReturnType, newReturnType))
                continue;

            throw new RefactoringException(
                ErrorCodes.SignatureMatchesOverload,
                $"Changing the return type of '{method.Name}' would match an existing overload.");
        }
    }

    private async Task<List<IMethodSymbol>> GetRelatedMethodsAsync(
        IMethodSymbol method,
        bool updateOverrides,
        bool updateImplementations,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var results = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default) { method };

        if (updateOverrides)
        {
            var current = method;
            while (current.OverriddenMethod != null)
            {
                results.Add(current.OverriddenMethod);
                current = current.OverriddenMethod;
            }

            foreach (var symbol in results.ToList())
            {
                var overrides = await SymbolFinder.FindOverridesAsync(
                    symbol, solution, cancellationToken: cancellationToken);
                foreach (var ov in overrides.OfType<IMethodSymbol>())
                    results.Add(ov);
            }
        }

        if (updateImplementations)
        {
            foreach (var candidate in results.ToList())
            {
                if (candidate.ContainingType.TypeKind == TypeKind.Interface)
                {
                    var implementations = await SymbolFinder.FindImplementationsAsync(
                        candidate, solution, cancellationToken: cancellationToken);
                    foreach (var impl in implementations.OfType<IMethodSymbol>())
                        results.Add(impl);
                    continue;
                }

                foreach (var iface in candidate.ContainingType.AllInterfaces)
                {
                    foreach (var ifaceMethod in iface.GetMembers(candidate.Name).OfType<IMethodSymbol>())
                    {
                        var impl = candidate.ContainingType.FindImplementationForInterfaceMember(ifaceMethod);
                        if (impl is not IMethodSymbol implMethod ||
                            !SignatureOverrideHelpers.ShareOverrideRoot(implMethod, candidate))
                        {
                            continue;
                        }

                        results.Add(ifaceMethod);
                        var otherImpls = await SymbolFinder.FindImplementationsAsync(
                            ifaceMethod,
                            solution,
                            cancellationToken: cancellationToken);
                        foreach (var other in otherImpls.OfType<IMethodSymbol>())
                            results.Add(other);
                    }
                }
            }
        }

        return results.ToList();
    }

    internal static void ValidateNotAsyncOrTaskLike(IMethodSymbol method, ITypeSymbol newReturnType)
    {
        if (!method.IsAsync && !IsTaskLike(method.ReturnType) && !IsTaskLike(newReturnType))
            return;

        throw new RefactoringException(
            ErrorCodes.AsyncReturnTypeUnsupported,
            "change_return_type does not support async methods or Task/ValueTask return types.");
    }

    internal static bool IsTaskLike(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
            return false;

        var definition = named.OriginalDefinition;
        if (definition.ContainingNamespace?.ToDisplayString() != "System.Threading.Tasks")
            return false;

        return definition.Name is "Task" or "ValueTask";
    }

    internal static void ValidateUneditableContracts(
        IEnumerable<IMethodSymbol> methods,
        ITypeSymbol newReturnType,
        Compilation compilation)
    {
        foreach (var method in methods)
        {
            if (SignatureOverrideHelpers.HasSourceDeclaration(method))
                continue;

            if (IsCompatibleWithUneditableContract(method.ReturnType, newReturnType, compilation))
                continue;

            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                $"Changing the return type of '{method.Name}' would break an uneditable override or interface contract.");
        }
    }

    internal static bool IsCompatibleWithUneditableContract(
        ITypeSymbol contractReturn,
        ITypeSymbol newReturn,
        Compilation compilation)
    {
        if (TypeEquivalenceHelpers.TypesEquivalent(contractReturn, newReturn))
            return true;

        if (!newReturn.IsReferenceType || !contractReturn.IsReferenceType)
            return false;

        var conversion = compilation.ClassifyConversion(newReturn, contractReturn);
        return conversion.Exists && conversion.IsImplicit && (conversion.IsIdentity || conversion.IsReference);
    }

    private async Task<List<DeclarationTarget>> CollectDeclarationTargetsAsync(
        IReadOnlyList<IMethodSymbol> methods,
        ITypeSymbol newReturnType,
        bool convertReturnStatements,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var targets = new List<DeclarationTarget>();

        foreach (var method in methods)
        {
            foreach (var syntaxRef in method.DeclaringSyntaxReferences)
            {
                if (await syntaxRef.GetSyntaxAsync(cancellationToken) is not MethodDeclarationSyntax declaration)
                {
                    throw new RefactoringException(
                        ErrorCodes.InvalidSelection,
                        $"Method '{method.Name}' is an unsupported target for change_return_type.");
                }

                var document = solution.GetDocument(syntaxRef.SyntaxTree)
                    ?? throw new RefactoringException(
                        ErrorCodes.DocumentNotEditable,
                        $"Could not locate the document for method '{method.Name}'.");

                var model = await document.GetSemanticModelAsync(cancellationToken)
                    ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

                if (IsIterator(declaration))
                {
                    throw new RefactoringException(
                        ErrorCodes.ContainsYield,
                        $"Method '{method.Name}' is an iterator; yield return types cannot be converted by change_return_type.");
                }

                var plan = AnalyzeReturnConversion(
                    declaration,
                    model,
                    method.ReturnType,
                    newReturnType,
                    convertReturnStatements);

                targets.Add(new DeclarationTarget(
                    document,
                    declaration.Span,
                    plan.ReturnSpans,
                    plan.Kind,
                    plan.AddTerminalDefault,
                    plan.ConvertExpressionBodyToBlock,
                    ContextValidTypeHelpers.ToContextValidTypeName(newReturnType, model, declaration.ReturnType.SpanStart)));
            }
        }

        if (targets.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSelection,
                "The selected method is an unsupported target for change_return_type.");
        }

        return targets;
    }

    internal static ReturnRewritePlan AnalyzeReturnConversion(
        MethodDeclarationSyntax declaration,
        SemanticModel model,
        ITypeSymbol currentReturnType,
        ITypeSymbol newReturnType,
        bool convertReturnStatements)
    {
        var currentIsVoid = IsVoid(currentReturnType, declaration.ReturnType);
        var newIsVoid = IsVoid(newReturnType);
        var returns = CollectReturnStatements(declaration);

        if (declaration.Body == null && declaration.ExpressionBody == null)
            return ReturnRewritePlan.DeclarationOnly;

        if (declaration.ExpressionBody != null)
        {
            return AnalyzeExpressionBody(
                declaration,
                model,
                currentIsVoid,
                newIsVoid,
                newReturnType,
                convertReturnStatements);
        }

        if (!currentIsVoid && !newIsVoid)
        {
            foreach (var ret in returns)
                EnsureReturnCompatible(ret, model, newReturnType, convertReturnStatements);

            return ReturnRewritePlan.DeclarationOnly;
        }

        if (!currentIsVoid && newIsVoid)
        {
            if (!convertReturnStatements && returns.Any(r => r.Expression != null))
            {
                throw new RefactoringException(
                    ErrorCodes.CannotConvertReturn,
                    "Return statements cannot be converted to void because convertReturnStatements is false.");
            }

            return new ReturnRewritePlan(
                ReturnRewriteKind.StripReturnExpressions,
                returns.Select(r => r.Span).ToList(),
                AddTerminalDefault: false,
                ConvertExpressionBodyToBlock: false);
        }

        if (!convertReturnStatements)
        {
            throw new RefactoringException(
                ErrorCodes.CannotConvertReturn,
                "Return statements cannot be converted from void because convertReturnStatements is false.");
        }

        var addTerminal = false;
        if (declaration.Body != null)
        {
            var flow = model.AnalyzeControlFlow(declaration.Body);
            addTerminal = flow is not { Succeeded: true, EndPointIsReachable: false };
        }

        return new ReturnRewritePlan(
            ReturnRewriteKind.AddDefaultReturns,
            returns.Select(r => r.Span).ToList(),
            addTerminal,
            ConvertExpressionBodyToBlock: false);
    }

    private static ReturnRewritePlan AnalyzeExpressionBody(
        MethodDeclarationSyntax declaration,
        SemanticModel model,
        bool currentIsVoid,
        bool newIsVoid,
        ITypeSymbol newReturnType,
        bool convertReturnStatements)
    {
        var expression = declaration.ExpressionBody!.Expression;
        if (expression is ThrowExpressionSyntax)
            return ReturnRewritePlan.DeclarationOnly;

        if (!currentIsVoid && !newIsVoid)
        {
            EnsureExpressionCompatible(expression, model, newReturnType);
            return ReturnRewritePlan.DeclarationOnly;
        }

        if (!currentIsVoid && newIsVoid)
        {
            if (!convertReturnStatements)
            {
                throw new RefactoringException(
                    ErrorCodes.CannotConvertReturn,
                    "Expression-bodied return cannot be converted to void because convertReturnStatements is false.");
            }

            return new ReturnRewritePlan(
                ReturnRewriteKind.StripReturnExpressions,
                Array.Empty<TextSpan>(),
                AddTerminalDefault: false,
                ConvertExpressionBodyToBlock: true);
        }

        if (!convertReturnStatements)
        {
            throw new RefactoringException(
                ErrorCodes.CannotConvertReturn,
                "Expression-bodied void method cannot gain a return value because convertReturnStatements is false.");
        }

        return new ReturnRewritePlan(
            ReturnRewriteKind.AddDefaultReturns,
            Array.Empty<TextSpan>(),
            AddTerminalDefault: false,
            ConvertExpressionBodyToBlock: true);
    }

    private static void EnsureReturnCompatible(
        ReturnStatementSyntax ret,
        SemanticModel model,
        ITypeSymbol newReturnType,
        bool convertReturnStatements)
    {
        if (ret.Expression == null)
        {
            if (!convertReturnStatements)
            {
                throw new RefactoringException(
                    ErrorCodes.CannotConvertReturn,
                    "A value-less return cannot be converted to the new return type.");
            }

            return;
        }

        if (ret.Expression is ThrowExpressionSyntax)
            return;

        EnsureExpressionCompatible(ret.Expression, model, newReturnType);
    }

    private static void EnsureExpressionCompatible(
        ExpressionSyntax expression,
        SemanticModel model,
        ITypeSymbol newReturnType)
    {
        // A default literal converts to any non-void type, including a type parameter.
        if (expression.IsKind(SyntaxKind.DefaultLiteralExpression) &&
            newReturnType.SpecialType != SpecialType.System_Void)
        {
            return;
        }

        var conversion = model.ClassifyConversion(expression, newReturnType);
        if (conversion.Exists && conversion.IsImplicit)
            return;

        throw new RefactoringException(
            ErrorCodes.ReturnTypeIncompatible,
            "New return type is not compatible with existing return statements.");
    }

    internal static IReadOnlyList<ReturnStatementSyntax> CollectReturnStatements(MethodDeclarationSyntax declaration)
    {
        if (declaration.Body == null)
            return Array.Empty<ReturnStatementSyntax>();

        return declaration.Body.DescendantNodes()
            .OfType<ReturnStatementSyntax>()
            .Where(r => !IsInNestedFunction(r, declaration))
            .ToList();
    }

    internal static bool IsVoid(ITypeSymbol type, TypeSyntax? syntax = null)
    {
        if (type.SpecialType == SpecialType.System_Void)
            return true;

        if (syntax is not null && NonReturningMethodHelpers.IsVoidReturn(syntax))
        {
            return true;
        }

        return type.ToDisplayString() == "void";
    }

    private static bool IsInNestedFunction(SyntaxNode node, MethodDeclarationSyntax method)
    {
        for (var current = node.Parent; current != null && current != method; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Validates that every editable linked sibling can apply an equivalent
    /// return-type rewrite for the same method before shared text is
    /// coalesced. Returns false (caller skips) when any sibling cannot honor
    /// the rewrite or would produce divergent text (ExtractConstant / Copilot).
    /// </summary>
    private async Task<bool> LinkedViewsCanHonorRewriteAsync(
        IReadOnlyList<Document> linkedDocuments,
        Document primary,
        MethodDeclarationSyntax primaryMethod,
        ChangeReturnTypeParams bulkParams,
        Solution beforeSolution,
        Solution afterPrimary,
        CancellationToken cancellationToken)
    {
        if (linkedDocuments.Count <= 1)
            return true;

        var primaryAfter = afterPrimary.GetDocument(primary.Id);
        if (primaryAfter == null)
            return false;
        var primaryText = await primaryAfter.GetTextAsync(cancellationToken);

        foreach (var linked in linkedDocuments)
        {
            if (linked.Id == primary.Id)
                continue;

            var sibling = beforeSolution.GetDocument(linked.Id) ?? linked;
            if (sibling is SourceGeneratedDocument)
                continue;
            if (!DocumentEditableHelpers.IsDocumentEditable(sibling, Context.Workspace))
                continue;

            var root = await sibling.GetSyntaxRootAsync(cancellationToken);
            var model = await sibling.GetSemanticModelAsync(cancellationToken);
            if (root == null || model == null)
                return false;

            var rematched = MethodRematchHelpers.RematchMethod(root, primaryMethod);
            if (rematched == null)
                return false;

            Solution? siblingUpdated;
            try
            {
                siblingUpdated = await TryChangeOneAsync(
                    sibling,
                    model,
                    rematched,
                    bulkParams,
                    cancellationToken);
            }
            catch (RefactoringException)
            {
                return false;
            }

            if (siblingUpdated == null)
                return false;

            var siblingDoc = siblingUpdated.GetDocument(sibling.Id);
            if (siblingDoc == null)
                return false;
            var siblingText = await siblingDoc.GetTextAsync(cancellationToken);
            if (!primaryText.ContentEquals(siblingText))
                return false;
        }

        return true;
    }

    private async Task ValidateReferencesAsync(
        IReadOnlyList<IMethodSymbol> methods,
        ITypeSymbol newReturnType,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var checkedLateBoundNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in methods)
        {
            if (!seen.Add(method))
                continue;

            if (checkedLateBoundNames.Add(method.Name))
            {
                // A dynamic instance receiver cannot bind to a static target, so
                // only instance targets need the receiver-only dynamic scan.
                var sameNameMethods = methods
                    .Where(m => string.Equals(m.Name, method.Name, StringComparison.Ordinal) &&
                                !m.IsStatic &&
                                !m.ContainingType.IsRefLikeType &&
                                m.ContainingType.TypeKind != TypeKind.Interface)
                    .ToList();
                if (sameNameMethods.Count > 0)
                    await ValidateLateBoundDynamicCallSitesAsync(sameNameMethods, solution, cancellationToken);
            }

            await ValidateReferencesForSymbolAsync(method, newReturnType, solution, cancellationToken);

            // Linked sibling DocumentIds bind a distinct IMethodSymbol for the
            // same physical declaration. FindReferences on the primary symbol
            // misses callers that bind only under those sibling compilations
            // (ChangeSignature / IntroduceParameter / Copilot).
            foreach (var siblingSymbol in await CollectLinkedSiblingMethodSymbolsAsync(
                method, solution, cancellationToken))
            {
                if (!seen.Add(siblingSymbol))
                    continue;
                await ValidateReferencesForSymbolAsync(
                    siblingSymbol, newReturnType, solution, cancellationToken);
            }
        }
    }

    private static async Task<IReadOnlyList<IMethodSymbol>> CollectLinkedSiblingMethodSymbolsAsync(
        IMethodSymbol method,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var siblings = new List<IMethodSymbol>();

        foreach (var syntaxRef in method.DeclaringSyntaxReferences)
        {
            if (await syntaxRef.GetSyntaxAsync(cancellationToken) is not MethodDeclarationSyntax methodSyntax)
                continue;

            var declaringDocument = solution.GetDocument(syntaxRef.SyntaxTree);
            if (declaringDocument?.FilePath == null)
                continue;

            var declaringPathKey = PathResolver.GetPathComparisonKey(declaringDocument.FilePath);

            foreach (var project in solution.Projects)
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

                    var rematched = MethodRematchHelpers.RematchMethod(siblingRoot, methodSyntax);
                    if (rematched == null)
                        continue;

                    var siblingSymbol = siblingModel.GetDeclaredSymbol(rematched, cancellationToken) as IMethodSymbol;
                    if (siblingSymbol != null)
                        siblings.Add(siblingSymbol);
                }
            }
        }

        return siblings;
    }

    private async Task ValidateReferencesForSymbolAsync(
        IMethodSymbol method,
        ITypeSymbol newReturnType,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var references = await SymbolFinder.FindReferencesAsync(method, solution, cancellationToken);
        foreach (var referenced in references)
        {
            foreach (var location in referenced.Locations)
            {
                if (location.Location.Kind != LocationKind.SourceFile)
                    continue;

                var document = solution.GetDocument(location.Document.Id) ?? location.Document;
                var root = await document.GetSyntaxRootAsync(cancellationToken);
                if (root == null)
                    continue;

                var node = root.FindNode(location.Location.SourceSpan, getInnermostNodeForTie: true);
                if (SignatureReferenceHelpers.IsDeclarationName(node, location.Location.SourceSpan))
                    continue;

                var model = await document.GetSemanticModelAsync(cancellationToken)
                    ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

                var invocation = node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
                if (invocation != null && SignatureReferenceHelpers.IsInvokedMethodName(invocation, location.Location.SourceSpan))
                {
                    ValidateInvocationResultContext(invocation, newReturnType, model);
                    continue;
                }

                if (SignatureReferenceHelpers.IsSuppressionTargetLiteral(node))
                    continue;

                if (SignatureReferenceHelpers.IsNameOfArgument(node))
                    continue;

                if (MethodGroupStillCompatible(node, newReturnType, model))
                    continue;

                throw new RefactoringException(
                    ErrorCodes.UnsupportedCallSite,
                    $"Method '{method.Name}' is used as a method group or other unsupported reference and cannot be updated automatically.");
            }
        }
    }

    internal Dictionary<string, List<InvocationExpressionSyntax>> GetLateBoundInvocationIndex(SyntaxNode root)
    {
        var tree = root.SyntaxTree;
        if (_lateBoundInvocationIndex.TryGetValue(tree, out var cached))
            return cached;

        var index = new Dictionary<string, List<InvocationExpressionSyntax>>(StringComparer.Ordinal);
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = invocation.Expression switch
            {
                MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
                MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier.ValueText,
                _ => null
            };
            if (name == null)
                continue;
            if (!index.TryGetValue(name, out var invocations))
            {
                invocations = new List<InvocationExpressionSyntax>();
                index[name] = invocations;
            }
            invocations.Add(invocation);
        }
        _lateBoundInvocationIndex.Add(tree, index);
        return index;
    }

    private async Task ValidateLateBoundDynamicCallSitesAsync(
        IReadOnlyList<IMethodSymbol> methods,
        Solution solution,
        CancellationToken cancellationToken)
    {
        if (methods.Count == 0)
            return;

        var methodName = methods[0].Name;

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (document is SourceGeneratedDocument)
                    continue;

                var root = await document.GetSyntaxRootAsync(cancellationToken);
                if (root == null)
                    continue;

                if (!GetLateBoundInvocationIndex(root).TryGetValue(methodName, out var candidateInvocations))
                    continue;

                SemanticModel? model = null;
                foreach (var invocation in candidateInvocations)
                {
                    ITypeSymbol? receiverType;
                    if (invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
                        string.Equals(memberAccess.Name.Identifier.ValueText, methodName, StringComparison.Ordinal))
                    {
                        model ??= await document.GetSemanticModelAsync(cancellationToken);
                        if (model == null)
                            break;
                        receiverType = model.GetTypeInfo(memberAccess.Expression, cancellationToken).Type;
                    }
                    else if (invocation.Expression is MemberBindingExpressionSyntax memberBinding &&
                        string.Equals(memberBinding.Name.Identifier.ValueText, methodName, StringComparison.Ordinal))
                    {
                        var conditional = invocation.Ancestors()
                            .OfType<ConditionalAccessExpressionSyntax>()
                            .FirstOrDefault(c => c.WhenNotNull.Contains(invocation));
                        if (conditional == null)
                            continue;

                        model ??= await document.GetSemanticModelAsync(cancellationToken);
                        if (model == null)
                            break;
                        receiverType = model.GetTypeInfo(conditional.Expression, cancellationToken).Type;
                    }
                    else
                    {
                        continue;
                    }

                    if (receiverType?.TypeKind != TypeKind.Dynamic)
                        continue;

                    if (IsUnusedInvocation(invocation, model))
                        continue;

                    if (IsProvablyInapplicableOverload(invocation, methods, model))
                        continue;

                    var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    var file = document.FilePath ?? document.Name;
                    throw new RefactoringException(
                        ErrorCodes.ReturnTypeIncompatible,
                        $"New return type is not compatible with the late-bound call site on a dynamic receiver at {file}:{line}.");
                }
            }
        }
    }

    internal static void ValidateInvocationResultContext(
        InvocationExpressionSyntax invocation,
        ITypeSymbol newReturnType,
        SemanticModel model)
    {
        var effectiveReturnType = SubstituteInvocationReturnType(
            newReturnType,
            invocation,
            model);
        var dynamicallyBound = IsDynamicallyBound(invocation, model);
        if (!dynamicallyBound)
            ValidateConditionalAccessResultType(invocation, effectiveReturnType);

        if (IsExpressionStatementInvocation(invocation))
            return;

        var discardedBody = UnwrapConditionalAccess(invocation);
        if ((discardedBody.Parent is LambdaExpressionSyntax ||
             discardedBody.Parent is ArrowExpressionClauseSyntax ||
             (discardedBody is ExpressionSyntax forListExpression &&
              discardedBody.Parent is ForStatementSyntax forStatement &&
              (forStatement.Initializers.Contains(forListExpression) ||
               forStatement.Incrementors.Contains(forListExpression)))) &&
            IsDiscardedExpressionContext(discardedBody, model))
        {
            // Discarding a call result inside an expression tree does not lift
            // the expression-tree type restrictions: a ref-like return type
            // such as Span<T> cannot appear in an expression tree (CS8640).
            if (IsExpressionTreeDiscardWithUnsupportedType(discardedBody, effectiveReturnType, model))
            {
                throw new RefactoringException(
                    ErrorCodes.ReturnTypeIncompatible,
                    "New return type is not compatible with an invocation result context.");
            }
            return;
        }

        if (IsDeconstructionDiscard(invocation, model))
        {
            // A tuple element must still produce a value even when its target
            // is a discard, so a void return cannot satisfy it, and the new
            // return type must be admissible as a ValueTuple type argument
            // (ref-like types such as Span<T>, pointers and void are not).
            if (effectiveReturnType.SpecialType != SpecialType.System_Void &&
                IsTupleElementCompatible(effectiveReturnType))
                return;
            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                "New return type is not compatible with an invocation result context.");
        }

        var discardAssignment = FindDiscardAssignment(invocation, model);
        if (discardAssignment != null)
        {
            // A discard assignment must still receive a value; only widening
            // (non-void) return types are safe there.
            if (discardAssignment.Parent is { } discardParent &&
                UnwrapParentheses(discardParent) is ExpressionStatementSyntax)
            {
                if (effectiveReturnType.SpecialType != SpecialType.System_Void)
                    return;
                throw new RefactoringException(
                    ErrorCodes.ReturnTypeIncompatible,
                    "New return type is not compatible with an invocation result context.");
            }
            if (IsDiscardedExpressionContext(discardAssignment, model))
            {
                if (effectiveReturnType.SpecialType != SpecialType.System_Void)
                    return;
                throw new RefactoringException(
                    ErrorCodes.ReturnTypeIncompatible,
                    "New return type is not compatible with an invocation result context.");
            }
        }

        // An inferred `var` initializer still consumes the assignment result, so a
        // void return cannot satisfy it even though the type is inferred.
        if (effectiveReturnType.SpecialType == SpecialType.System_Void &&
            ((discardAssignment == null && IsVarInferredAssignment(invocation)) ||
             (discardAssignment != null && IsVarInferredDiscardAssignment(discardAssignment))))
        {
            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                "New return type is not compatible with an invocation result context.");
        }

        // A conditional access lifts a non-nullable value result to Nullable<T>.
        // The lifted type is what the consumer actually sees, including resource
        // declarations and patterns below.
        var resultType = dynamicallyBound
            ? effectiveReturnType
            : LiftConditionalAccessResultType(invocation, effectiveReturnType, model);

        // A resource declaration (`using var` / `await using var` / `using (...)`) 
        // keeps its disposal requirement even when the local's type is inferred,
        // so it is not covered by the unconditional inference allowance. The
        // inferred local is re-typed to the new return type, so validate the new
        // type's disposal contract instead of converting it back to the old type.
        var resourceKind = ResourceDeclarationKind.None;
        if (discardAssignment == null && IsVarInferredAssignment(invocation))
        {
            resourceKind = GetResourceDeclarationKind(UnwrapConditionalAccess(invocation));
            if (resourceKind == ResourceDeclarationKind.None)
                return;
        }
        else if (discardAssignment != null &&
                 IsVarInferredDiscardAssignment(discardAssignment))
        {
            resourceKind = GetResourceDeclarationKind(UnwrapParentheses(discardAssignment));
            if (resourceKind == ResourceDeclarationKind.None)
                return;
        }

        if (resourceKind != ResourceDeclarationKind.None)
        {
            if (IsDisposableResource(
                    resultType,
                    resourceKind == ResourceDeclarationKind.AwaitUsing,
                    invocation,
                    model))
                return;

            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                "New return type is not compatible with an invocation result context.");
        }

        // A conditional access lifts a non-nullable value result to Nullable<T>,
        // so the consumer must accept the lifted type, not the bare return type.
        // When it did lift, read the target type from the conditional access
        // itself: the invocation's converted type is still the old unlifted one.
        // A dynamically bound call keeps its dynamic result through a
        // conditional access, so the static return type is not lifted there.
        var conditionalAccess = UnwrapConditionalAccess(invocation) as ConditionalAccessExpressionSyntax;
        SyntaxNode targetExpression = discardAssignment != null ? discardAssignment : invocation;
        if (discardAssignment == null && conditionalAccess != null)
        {
            // Even when the result is not lifted (for example a dynamic return
            // type), the consumer's conversion applies to the conditional access.
            targetExpression = conditionalAccess;
        }

        // A type pattern examines the value at run time and does not convert
        // the operand to its old type, so the old converted type is not a
        // constraint there. Only accept the pattern when the new result type
        // can still be handled by the pattern.
        if (IsTypePatternTestContext(targetExpression, resultType, model))
            return;

        var converted = model.GetTypeInfo(targetExpression).ConvertedType;
        if (converted == null || converted.TypeKind == TypeKind.Error)
            return;

        if (resultType.TypeKind == TypeKind.Dynamic)
        {
            // An implicitly typed array (`new[] { Get() }`) is re-inferred from
            // the new element type, so a dynamic result becomes dynamic[] with
            // no conversion back to the old element type, unless an enclosing
            // fixed consumer requires the old element type.
            if (IsImplicitlyTypedArrayElement(invocation))
                return;

            // A tuple element in an implicitly typed tuple (`var t = (Get(), 0)`)
            // is re-inferred too, so the result becomes (dynamic, int) with no
            // conversion back to the old element type.
            if (IsImplicitlyTypedTupleElement(invocation))
                return;

            // An element of an implicitly typed deconstruction declaration
            // (`var (value, other) = (Get(), 0)`) is also re-inferred.
            if (IsImplicitlyTypedDeconstructionElement(invocation))
                return;

            // A result arm of a switch expression used to infer a `var`
            // local is re-inferred too: a dynamic arm makes the switch
            // expression dynamic with no conversion back to the old type.
            if (IsImplicitlyTypedSwitchExpressionArm(invocation))
                return;

            // An operand of a conditional expression used to infer a `var`
            // local is re-inferred: a dynamic operand makes the conditional
            // expression dynamic with no conversion back to the old type.
            if (IsImplicitlyTypedConditionalOperand(invocation))
                return;

            // An operand of a null-coalescing expression used to infer a `var`
            // local is re-inferred: a dynamic operand makes the coalescing
            // expression dynamic with no conversion back to the old type.
            if (IsImplicitlyTypedNullCoalescingOperand(invocation))
                return;

            // An anonymous-object member initializer is inferred from its
            // expression, so a dynamic result becomes a dynamic property with
            // no conversion back to the old member type.
            if (IsAnonymousObjectMemberInitializer(invocation))
                return;

            // A naturally typed lambda (`var f = () => Get();`) has no fixed
            // return target, so its return type is inferred from the rewritten
            // body instead of requiring a conversion back to the old type.
            if (IsNaturallyTypedLambdaBody(invocation, resultType, model))
                return;

            // A lock operand is consumed as an object reference, so a dynamic
            // result is still a valid reference-typed lock expression.
            if (IsLockOperand(invocation))
                return;

            // A dynamic source only converts safely when the target is object or
            // dynamic (an identity conversion); any other target invokes the
            // runtime binder, so reject it.
            if (converted.SpecialType == SpecialType.System_Object ||
                converted.TypeKind == TypeKind.Dynamic)
            {
                return;
            }

            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                "New return type is not compatible with an invocation result context.");
        }

        var conversion = model.Compilation.ClassifyConversion(resultType, converted);
        if (conversion.Exists && conversion.IsImplicit && !conversion.IsDynamic)
            return;

        throw new RefactoringException(
            ErrorCodes.ReturnTypeIncompatible,
            "New return type is not compatible with an invocation result context.");
    }

    private static bool IsTypePatternTestContext(
        SyntaxNode expression,
        ITypeSymbol resultType,
        SemanticModel model)
    {
        var node = UnwrapParentheses(expression);
        // A void result cannot be examined by a type test or a pattern.
        if (resultType.SpecialType == SpecialType.System_Void)
            return false;

        // C# prohibits pattern matching and type tests on pointer operands.
        if (resultType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            return false;

        if (node.Parent is BinaryExpressionSyntax isType &&
            isType.IsKind(SyntaxKind.IsExpression) &&
            isType.Left == node &&
            isType.Right is TypeSyntax isTypeSyntax)
        {
            return PatternTypeCompatible(isTypeSyntax, resultType, model);
        }

        if (node.Parent is BinaryExpressionSyntax asExpression &&
            asExpression.IsKind(SyntaxKind.AsExpression) &&
            asExpression.Left == node &&
            asExpression.Right is TypeSyntax asTypeSyntax)
        {
            // `x as T` performs a static type test like `x is T` and does not
            // convert the operand to its old type, so the old converted type is
            // not a constraint there either.
            return PatternTypeCompatible(asTypeSyntax, resultType, model);
        }

        if (node.Parent is SwitchExpressionSyntax switchExpression &&
            switchExpression.GoverningExpression == node)
        {
            // A switch expression examines its governing expression with each
            // arm pattern like `is`, so the old converted type is not a
            // constraint and each arm pattern must still accept the new type.
            // Guards that consume re-inferred pattern variables must also keep
            // compiling after those variable types change.
            var oldInputType = model.GetTypeInfo(switchExpression.GoverningExpression).Type;
            return switchExpression.Arms.All(arm =>
                       PatternAcceptsType(arm.Pattern, resultType, model) &&
                       SwitchGuardAcceptsType(
                           arm.Pattern,
                           arm.WhenClause,
                           oldInputType,
                           resultType,
                           model) &&
                       SwitchConsumedNodesAcceptType(
                           arm.Pattern,
                           new SyntaxNode[] { arm.Expression },
                           oldInputType,
                           resultType,
                           model)) &&
                   !HasDuplicateSwitchArmConstants(switchExpression, resultType, model);
        }

        if (node.Parent is SwitchStatementSyntax switchStatement &&
            switchStatement.Expression == node)
        {
            // A switch statement tests its governing expression with each
            // case pattern instead of converting it to the old type.
            var seenSwitchConstants = new HashSet<string>(StringComparer.Ordinal);
            var oldSwitchInputType = model.GetTypeInfo(switchStatement.Expression).Type;
            foreach (var section in switchStatement.Sections)
            {
                foreach (var label in section.Labels)
                {
                    if (label is CasePatternSwitchLabelSyntax patternLabel &&
                        (!PatternAcceptsType(patternLabel.Pattern, resultType, model) ||
                         !SwitchGuardAcceptsType(
                             patternLabel.Pattern,
                             patternLabel.WhenClause,
                             oldSwitchInputType,
                             resultType,
                             model) ||
                         !SwitchConsumedNodesAcceptType(
                             patternLabel.Pattern,
                             section.Statements,
                             oldSwitchInputType,
                             resultType,
                             model)))
                    {
                        return false;
                    }
                    if (label is CaseSwitchLabelSyntax valueLabel)
                    {
                        if (!CaseLabelAcceptsType(valueLabel, resultType, model))
                        {
                            return false;
                        }
                        var key = ConvertedSwitchConstantKey(valueLabel.Value, resultType, model);
                        if (key != null && !seenSwitchConstants.Add(key))
                        {
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        if (node.Parent is not IsPatternExpressionSyntax isPattern ||
            isPattern.Expression != node)
        {
            return false;
        }

        // Pattern variables introduced by an `is` pattern are re-inferred when
        // the tested type changes. Consumers of those variables must still
        // compile with the new variable types, just like switch guards and
        // arm bodies.
        var oldIsInputType = model.GetTypeInfo(isPattern.Expression).Type;
        return PatternAcceptsType(isPattern.Pattern, resultType, model) &&
               SwitchConsumedNodesAcceptType(
                   isPattern.Pattern,
                   new SyntaxNode[] { GetPatternConsumerScope(isPattern) },
                   oldIsInputType,
                   resultType,
                   model);
    }

    private static SyntaxNode GetPatternConsumerScope(SyntaxNode node)
    {
        // A pattern variable stays in scope for the whole enclosing block or
        // switch section, including statements after the declaring statement or
        // after a local initializer, so prefer that scope wherever it sits.
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is BlockSyntax or SwitchSectionSyntax)
                return ancestor;
        }
        // Fall back to the enclosing expression clause or initializer when no
        // block encloses the pattern.
        foreach (var ancestor in node.Ancestors())
        {
            if (ancestor is ArrowExpressionClauseSyntax or EqualsValueClauseSyntax)
                return ancestor;
        }
        return node.SyntaxTree.GetRoot();
    }

    private static bool HasDuplicateSwitchArmConstants(
        SwitchExpressionSyntax switchExpression,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arm in switchExpression.Arms)
        {
            var constants = new List<ExpressionSyntax>();
            CollectSwitchConstantExpressions(arm.Pattern, constants);
            foreach (var expression in constants)
            {
                var key = ConvertedSwitchConstantKey(expression, inputType, model);
                if (key != null && !seen.Add(key))
                    return true;
            }
        }
        return false;
    }

    private static void CollectSwitchConstantExpressions(
        PatternSyntax pattern,
        List<ExpressionSyntax> constants)
    {
        switch (pattern)
        {
            case ConstantPatternSyntax constant:
                constants.Add(constant.Expression);
                break;
            case ParenthesizedPatternSyntax parenthesized:
                CollectSwitchConstantExpressions(parenthesized.Pattern, constants);
                break;
            case BinaryPatternSyntax binary when binary.IsKind(SyntaxKind.OrPattern):
                if (binary.Left is not null)
                    CollectSwitchConstantExpressions(binary.Left, constants);
                if (binary.Right is not null)
                    CollectSwitchConstantExpressions(binary.Right, constants);
                break;
        }
    }

    // A constant pattern converted to a new floating-point input type can collide
    // with another arm (for example 16777216 and 16777217 both convert to
    // 16777216f), making the later label unreachable (CS8510).
    private static string? ConvertedSwitchConstantKey(
        ExpressionSyntax expression,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        var target = UnwrapNullableType(inputType);
        if (target.SpecialType != SpecialType.System_Single &&
            target.SpecialType != SpecialType.System_Double)
        {
            return null;
        }
        var constant = model.GetConstantValue(expression);
        if (!constant.HasValue || constant.Value is null)
            return null;
        try
        {
            if (target.SpecialType == SpecialType.System_Single)
            {
                var value = System.Convert.ToSingle(constant.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (float.IsNaN(value))
                    return null;
                if (value == 0f)
                    value = 0f;
                return "f:" + BitConverter.SingleToInt32Bits(value)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                var value = System.Convert.ToDouble(constant.Value, System.Globalization.CultureInfo.InvariantCulture);
                if (double.IsNaN(value))
                    return null;
                if (value == 0d)
                    value = 0d;
                return "d:" + BitConverter.DoubleToInt64Bits(value)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool PatternAcceptsType(
        PatternSyntax pattern,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        if (inputType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            return false;
        if (inputType.TypeKind == TypeKind.Dynamic)
        {
            // A dynamic input accepts type and constant patterns, but a recursive
            // property or positional subpattern is still bound statically against
            // the (dynamic) input type, so validate it with the static rules.
            switch (pattern)
            {
                case ParenthesizedPatternSyntax dynamicParenthesized:
                    return PatternAcceptsType(dynamicParenthesized.Pattern, inputType, model);
                case UnaryPatternSyntax dynamicUnary when dynamicUnary.Pattern is not null:
                    return PatternAcceptsType(dynamicUnary.Pattern, inputType, model);
                case BinaryPatternSyntax dynamicBinary
                    when dynamicBinary.Left is not null && dynamicBinary.Right is not null:
                    if (!PatternAcceptsType(dynamicBinary.Left, inputType, model))
                        return false;
                    var dynamicRightType = IsAndPattern(dynamicBinary)
                        ? NarrowedInputType(dynamicBinary.Left, inputType, model)
                        : inputType;
                    return PatternAcceptsType(dynamicBinary.Right, dynamicRightType, model);
                case RecursivePatternSyntax dynamicRecursive:
                    return RecursivePatternAcceptsType(dynamicRecursive, inputType, model);
                case ListPatternSyntax:
                    // C# prohibits list patterns on a dynamic input because
                    // length and indexer binding must be static.
                    return false;
                default:
                    return true;
            }
        }

        switch (pattern)
        {
            case DeclarationPatternSyntax declaration:
                return PatternTypeCompatible(declaration.Type, inputType, model);
            case TypePatternSyntax typePattern:
                return PatternTypeCompatible(typePattern.Type, inputType, model);
            case ParenthesizedPatternSyntax parenthesized:
                return PatternAcceptsType(parenthesized.Pattern, inputType, model);
            case UnaryPatternSyntax unary when unary.Pattern is not null:
                return PatternAcceptsType(unary.Pattern, inputType, model);
            case BinaryPatternSyntax binary:
                if (binary.Left is null || binary.Right is null)
                    return false;
                if (!PatternAcceptsType(binary.Left, inputType, model))
                    return false;
                var binaryRightType = IsAndPattern(binary)
                    ? NarrowedInputType(binary.Left, inputType, model)
                    : inputType;
                return PatternAcceptsType(binary.Right, binaryRightType, model);
            case RecursivePatternSyntax recursive:
                return RecursivePatternAcceptsType(recursive, inputType, model);
            case RelationalPatternSyntax relational:
                return RelationalPatternAcceptsType(relational, inputType, model);
            case ConstantPatternSyntax constant:
                return ConstantPatternAcceptsType(constant, inputType, model);
            case VarPatternSyntax:
            case DiscardPatternSyntax:
                return true;
            default:
                return false;
        }
    }

    // A switch guard that consumes pattern variables must still bind when the
    // governing type changes and the pattern variables are re-inferred. Compare
    // the old variable types with the types the new input type would infer; a
    // changed type rejects the rewrite rather than emit an uncompilable guard.
    private static bool SwitchGuardAcceptsType(
        PatternSyntax pattern,
        WhenClauseSyntax? whenClause,
        ITypeSymbol? oldInputType,
        ITypeSymbol newInputType,
        SemanticModel model)
    {
        if (whenClause == null || oldInputType == null)
            return true;
        if (SymbolEqualityComparer.Default.Equals(oldInputType, newInputType))
            return true;
        var oldTypes = new Dictionary<ISymbol, ITypeSymbol?>(SymbolEqualityComparer.Default);
        foreach (var designation in pattern.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>())
        {
            if (model.GetDeclaredSymbol(designation) is ILocalSymbol local)
                oldTypes[local] = local.Type;
        }
        if (oldTypes.Count == 0)
            return true;
        var referenced = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var identifier in whenClause.Condition.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (model.GetSymbolInfo(identifier).Symbol is { } symbol && oldTypes.ContainsKey(symbol))
                referenced.Add(symbol);
        }
        if (referenced.Count == 0)
            return true;
        var newTypes = new Dictionary<ISymbol, ITypeSymbol?>(SymbolEqualityComparer.Default);
        CollectNewPatternVariableTypes(pattern, newInputType, model, newTypes);
        foreach (var symbol in referenced)
        {
            if (!newTypes.TryGetValue(symbol, out var newType) || newType == null)
                return false;
            if (!SymbolEqualityComparer.Default.Equals(oldTypes[symbol], newType))
                return false;
        }
        return true;
    }

    private static bool IsLockOperand(SyntaxNode expression)
    {
        var node = UnwrapParentheses(expression);
        return node.Parent is LockStatementSyntax lockStatement &&
               lockStatement.Expression == node;
    }

    // A switch arm expression or switch-section statement can consume a
    // pattern variable whose inferred type changes with the governing type.
    // Reject the rewrite when such a consumed variable no longer has the same
    // type, because operators and members in the body were bound to the old one.
    private static bool SwitchConsumedNodesAcceptType(
        PatternSyntax pattern,
        IEnumerable<SyntaxNode> consumedNodes,
        ITypeSymbol? oldInputType,
        ITypeSymbol newInputType,
        SemanticModel model)
    {
        if (oldInputType == null)
            return true;
        if (SymbolEqualityComparer.Default.Equals(oldInputType, newInputType))
            return true;
        var oldTypes = new Dictionary<ISymbol, ITypeSymbol?>(SymbolEqualityComparer.Default);
        foreach (var designation in pattern.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>())
        {
            if (model.GetDeclaredSymbol(designation) is ILocalSymbol local)
                oldTypes[local] = local.Type;
        }
        if (oldTypes.Count == 0)
            return true;
        var referenced = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var node in consumedNodes)
        {
            foreach (var identifier in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (model.GetSymbolInfo(identifier).Symbol is { } symbol && oldTypes.ContainsKey(symbol))
                    referenced.Add(symbol);
            }
        }
        if (referenced.Count == 0)
            return true;
        var newTypes = new Dictionary<ISymbol, ITypeSymbol?>(SymbolEqualityComparer.Default);
        CollectNewPatternVariableTypes(pattern, newInputType, model, newTypes);
        foreach (var symbol in referenced)
        {
            if (!newTypes.TryGetValue(symbol, out var newType) || newType == null)
                return false;
            if (!SymbolEqualityComparer.Default.Equals(oldTypes[symbol], newType))
                return false;
        }
        return true;
    }

    private static void CollectNewPatternVariableTypes(
        PatternSyntax pattern,
        ITypeSymbol inputType,
        SemanticModel model,
        Dictionary<ISymbol, ITypeSymbol?> types)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax parenthesized:
                CollectNewPatternVariableTypes(parenthesized.Pattern, inputType, model, types);
                return;
            case UnaryPatternSyntax unary when unary.Pattern is not null:
                CollectNewPatternVariableTypes(unary.Pattern, inputType, model, types);
                return;
            case BinaryPatternSyntax binary when binary.Left is not null && binary.Right is not null:
                CollectNewPatternVariableTypes(binary.Left, inputType, model, types);
                var rightType = IsAndPattern(binary)
                    ? NarrowedInputType(binary.Left, inputType, model)
                    : inputType;
                CollectNewPatternVariableTypes(binary.Right, rightType, model, types);
                return;
            case VarPatternSyntax varPattern:
                RecordNewDesignationTypes(varPattern.Designation, inputType, model, types);
                return;
            case DeclarationPatternSyntax declaration:
                var declared = ResolvePatternType(declaration.Type, model);
                RecordNewDesignationTypes(declaration.Designation, declared ?? inputType, model, types);
                return;
            case RecursivePatternSyntax recursive:
                var effectiveType = inputType;
                if (recursive.Type != null)
                {
                    var declaredType = ResolvePatternType(recursive.Type, model);
                    if (declaredType != null)
                        effectiveType = declaredType;
                }
                else
                {
                    effectiveType = UnwrapNullableType(effectiveType);
                }
                if (recursive.Designation != null)
                    RecordNewDesignationTypes(recursive.Designation, effectiveType, model, types);
                if (recursive.PropertyPatternClause != null)
                {
                    foreach (var subpattern in recursive.PropertyPatternClause.Subpatterns)
                    {
                        var path = GetPatternMemberPath(subpattern);
                        var memberType = path == null
                            ? null
                            : GetPatternMemberType(effectiveType, path, subpattern.SpanStart, model);
                        if (memberType == null)
                        {
                            MarkDesignationsUnknown(subpattern.Pattern, model, types);
                            continue;
                        }
                        CollectNewPatternVariableTypes(subpattern.Pattern, memberType, model, types);
                    }
                }
                if (recursive.PositionalPatternClause != null)
                {
                    var subpatterns = recursive.PositionalPatternClause.Subpatterns;
                    var elementTypes = GetPositionalPatternElementTypes(
                        effectiveType,
                        subpatterns.Count,
                        recursive.PositionalPatternClause.SpanStart,
                        model);
                    for (var i = 0; i < subpatterns.Count; i++)
                    {
                        if (elementTypes == null)
                        {
                            MarkDesignationsUnknown(subpatterns[i].Pattern, model, types);
                            continue;
                        }
                        CollectNewPatternVariableTypes(subpatterns[i].Pattern, elementTypes[i].Type, model, types);
                    }
                }
                return;
            default:
                MarkDesignationsUnknown(pattern, model, types);
                return;
        }
    }

    private static void RecordNewDesignationTypes(
        VariableDesignationSyntax? designation,
        ITypeSymbol? type,
        SemanticModel model,
        Dictionary<ISymbol, ITypeSymbol?> types)
    {
        if (designation == null)
            return;
        if (designation is SingleVariableDesignationSyntax single)
        {
            if (model.GetDeclaredSymbol(single) is { } symbol)
                types[symbol] = type;
            return;
        }
        MarkDesignationsUnknown(designation, model, types);
    }

    private static void MarkDesignationsUnknown(
        SyntaxNode node,
        SemanticModel model,
        Dictionary<ISymbol, ITypeSymbol?> types)
    {
        foreach (var single in node.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>())
        {
            if (model.GetDeclaredSymbol(single) is { } symbol && !types.ContainsKey(symbol))
                types[symbol] = null;
        }
    }

    private static bool IsAndPattern(BinaryPatternSyntax binary) =>
        binary.IsKind(SyntaxKind.AndPattern);

    private static ITypeSymbol NarrowedInputType(
        PatternSyntax pattern,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax parenthesized:
                return NarrowedInputType(parenthesized.Pattern, inputType, model);
            case TypePatternSyntax typePattern:
                {
                    var declared = ResolvePatternType(typePattern.Type, model);
                    return declared != null && declared.TypeKind != TypeKind.Error ? declared : inputType;
                }
            case DeclarationPatternSyntax declaration:
                {
                    var declared = ResolvePatternType(declaration.Type, model);
                    return declared != null && declared.TypeKind != TypeKind.Error ? declared : inputType;
                }
            case RecursivePatternSyntax recursive when recursive.Type != null:
                {
                    var declared = ResolvePatternType(recursive.Type, model);
                    return declared != null && declared.TypeKind != TypeKind.Error ? declared : inputType;
                }
            case BinaryPatternSyntax binary when binary.Left is not null && binary.Right is not null && IsAndPattern(binary):
                return NarrowedInputType(binary.Right, NarrowedInputType(binary.Left, inputType, model), model);
            default:
                return inputType;
        }
    }

    private static ITypeSymbol? ResolvePatternType(TypeSyntax syntax, SemanticModel model)
    {
        var info = model.GetTypeInfo(syntax);
        if (info.Type != null && info.Type.TypeKind != TypeKind.Error)
            return info.Type;
        if (info.ConvertedType != null && info.ConvertedType.TypeKind != TypeKind.Error)
            return info.ConvertedType;
        if (model.GetSymbolInfo(syntax).Symbol is ITypeSymbol symbol && symbol.TypeKind != TypeKind.Error)
            return symbol;
        if (syntax is PredefinedTypeSyntax predefined)
        {
            var specialType = predefined.Keyword.Kind() switch
            {
                SyntaxKind.ObjectKeyword => SpecialType.System_Object,
                SyntaxKind.BoolKeyword => SpecialType.System_Boolean,
                SyntaxKind.CharKeyword => SpecialType.System_Char,
                SyntaxKind.SByteKeyword => SpecialType.System_SByte,
                SyntaxKind.ByteKeyword => SpecialType.System_Byte,
                SyntaxKind.ShortKeyword => SpecialType.System_Int16,
                SyntaxKind.UShortKeyword => SpecialType.System_UInt16,
                SyntaxKind.IntKeyword => SpecialType.System_Int32,
                SyntaxKind.UIntKeyword => SpecialType.System_UInt32,
                SyntaxKind.LongKeyword => SpecialType.System_Int64,
                SyntaxKind.ULongKeyword => SpecialType.System_UInt64,
                SyntaxKind.DecimalKeyword => SpecialType.System_Decimal,
                SyntaxKind.FloatKeyword => SpecialType.System_Single,
                SyntaxKind.DoubleKeyword => SpecialType.System_Double,
                SyntaxKind.StringKeyword => SpecialType.System_String,
                _ => SpecialType.None
            };
            if (specialType != SpecialType.None)
                return model.Compilation.GetSpecialType(specialType);
        }
        return null;
    }

    private static bool PatternTypeCompatible(
        TypeSyntax typeSyntax,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        var patternType = model.GetTypeInfo(typeSyntax).Type;
        if (patternType == null || patternType.TypeKind == TypeKind.Error)
            return true;
        if (patternType.TypeKind == TypeKind.Dynamic)
            return true;
        if (inputType.TypeKind == TypeKind.Dynamic)
            return true;

        // A declaration or type pattern does not convert the input value. A
        // nullable input unwraps to its underlying type, but numeric, enum and
        // other explicit conversions are not performed by the pattern matcher
        // (the compiler reports CS8121 instead).
        if (inputType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            inputType is INamedTypeSymbol nullable &&
            nullable.TypeArguments.Length == 1 &&
            SymbolEqualityComparer.Default.Equals(nullable.TypeArguments[0], patternType))
        {
            return true;
        }

        var conversion = model.Compilation.ClassifyConversion(inputType, patternType);
        if (!conversion.Exists)
            return false;
        return conversion.IsIdentity ||
               conversion.IsReference ||
               conversion.IsBoxing ||
               conversion.IsUnboxing;
    }

    private static bool ConstantPatternAcceptsType(
        ConstantPatternSyntax constant,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        var expression = constant.Expression;
        if (expression.IsKind(SyntaxKind.DefaultLiteralExpression))
            return true;

        if (expression.IsKind(SyntaxKind.NullLiteralExpression))
            return NullPatternAcceptsType(inputType);

        var expressionType = model.GetTypeInfo(expression).Type;
        if (expressionType == null || expressionType.TypeKind == TypeKind.Error)
            return true;

        return PatternConstantConvertible(expression, expressionType, inputType, model);
    }

    private static bool RelationalPatternAcceptsType(
        RelationalPatternSyntax relational,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        if (!SupportsRelationalPatterns(UnwrapNullableType(inputType)))
            return false;

        var expression = relational.Expression;
        if (expression.IsKind(SyntaxKind.DefaultLiteralExpression))
            return true;

        var expressionType = model.GetTypeInfo(expression).Type;
        if (expressionType == null || expressionType.TypeKind == TypeKind.Error)
            return true;

        return PatternConstantConvertible(expression, expressionType, inputType, model);
    }

    private static bool PatternConstantConvertible(
        ExpressionSyntax expression,
        ITypeSymbol constantType,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        // The constant must be implicitly convertible to the replacement input
        // type. Nullable inputs accept the constant through the nullable
        // conversion; object and interface inputs accept it through boxing or a
        // reference conversion. Numeric narrowing only works when the constant
        // value fits the target type (implicit constant conversion).
        // A pattern constant is never converted with a user-defined operator, so
        // a user-defined conversion cannot make the constant pattern compile.
        var conversion = model.Compilation.ClassifyConversion(constantType, inputType);
        if (conversion.Exists &&
            !conversion.IsUserDefined &&
            (conversion.IsIdentity || conversion.IsImplicit ||
             conversion.IsBoxing || conversion.IsReference))
        {
            return true;
        }

        if (!conversion.Exists && !constantType.IsValueType)
            return false;

        var expressionConversion = model.ClassifyConversion(expression, inputType);
        return expressionConversion.Exists &&
               expressionConversion.IsImplicit &&
               !expressionConversion.IsUserDefined;
    }

    private static bool NullPatternAcceptsType(ITypeSymbol inputType)
    {
        if (inputType.TypeKind == TypeKind.TypeParameter)
        {
            // An unconstrained type parameter accepts null, but a struct
            // constraint makes the type parameter a non-nullable value type.
            return inputType is ITypeParameterSymbol typeParameter && !typeParameter.IsValueType;
        }
        if (inputType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return true;
        return inputType.IsReferenceType;
    }

    private static bool CaseLabelAcceptsType(
        CaseSwitchLabelSyntax label,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        if (inputType.TypeKind == TypeKind.Dynamic)
            return true;

        var expression = label.Value;
        if (expression.IsKind(SyntaxKind.DefaultLiteralExpression))
            return true;

        if (expression.IsKind(SyntaxKind.NullLiteralExpression))
            return NullPatternAcceptsType(inputType);

        var expressionType = model.GetTypeInfo(expression).Type;
        if (expressionType == null || expressionType.TypeKind == TypeKind.Error)
            return true;

        // An ordinary `case value:` label is a constant pattern over the
        // governing expression, so the value must be implicitly convertible to
        // the replacement input type without a user-defined operator.
        return PatternConstantConvertible(expression, expressionType, inputType, model);
    }

    private static bool SupportsRelationalPatterns(ITypeSymbol type)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_SByte:
            case SpecialType.System_Byte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
            case SpecialType.System_Char:
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
                return true;
            default:
                return false;
        }
    }

    private static ITypeSymbol UnwrapNullableType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named &&
            named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            named.TypeArguments.Length == 1)
        {
            return named.TypeArguments[0];
        }
        return type;
    }

    private static bool RecursivePatternAcceptsType(
        RecursivePatternSyntax recursive,
        ITypeSymbol inputType,
        SemanticModel model)
    {
        var effectiveType = inputType;
        if (recursive.Type != null)
        {
            if (!PatternTypeCompatible(recursive.Type, inputType, model))
                return false;
            var declared = model.GetTypeInfo(recursive.Type).Type;
            if (declared != null && declared.TypeKind != TypeKind.Error)
                effectiveType = declared;
        }
        else
        {
            // An untyped recursive pattern unwraps a nullable input before
            // resolving member and positional subpatterns: C# matches the
            // underlying value, not the Nullable<T> wrapper's own members.
            effectiveType = UnwrapNullableType(effectiveType);
        }

        if (recursive.PropertyPatternClause != null)
        {
            foreach (var subpattern in recursive.PropertyPatternClause.Subpatterns)
            {
                var path = GetPatternMemberPath(subpattern);
                if (path == null)
                    return false;
                var memberType = GetPatternMemberType(effectiveType, path, subpattern.SpanStart, model);
                if (memberType == null)
                    return false;
                if (!PatternAcceptsType(subpattern.Pattern, memberType, model))
                    return false;
            }
        }

        if (recursive.PositionalPatternClause != null)
        {
            var subpatterns = recursive.PositionalPatternClause.Subpatterns;
            if (effectiveType.TypeKind == TypeKind.Dynamic)
            {
                // A positional pattern on a dynamic input can use the runtime
                // ITuple fallback instead of a statically resolved Deconstruct,
                // so the subpatterns are bound at run time.
                foreach (var subpattern in subpatterns)
                {
                    if (subpattern.NameColon != null ||
                        !PatternAcceptsType(subpattern.Pattern, effectiveType, model))
                    {
                        return false;
                    }
                }
                return true;
            }
            var elementTypes = GetPositionalPatternElementTypes(
                effectiveType,
                subpatterns.Count,
                recursive.PositionalPatternClause.SpanStart,
                model);
            if (elementTypes == null)
                return false;
            for (var i = 0; i < subpatterns.Count; i++)
            {
                // A named positional subpattern must use the tuple element or
                // Deconstruct parameter name at that position; the pattern is
                // not rebound when the input type changes.
                if (subpatterns[i].NameColon != null &&
                    !string.Equals(
                        subpatterns[i].NameColon!.Name.Identifier.ValueText,
                        elementTypes[i].Name,
                        StringComparison.Ordinal))
                {
                    return false;
                }
                if (!PatternAcceptsType(subpatterns[i].Pattern, elementTypes[i].Type, model))
                    return false;
            }
        }

        return true;
    }

    private static List<string>? GetPatternMemberPath(SubpatternSyntax subpattern)
    {
        if (subpattern.NameColon != null)
            return new List<string> { subpattern.NameColon.Name.Identifier.ValueText };

        if (subpattern.ExpressionColon?.Expression is not { } expression)
            return null;

        var names = new List<string>();
        SyntaxNode node = expression;
        while (node is ParenthesizedExpressionSyntax paren)
            node = paren.Expression;
        while (node is MemberAccessExpressionSyntax access)
        {
            names.Insert(0, access.Name.Identifier.ValueText);
            node = access.Expression;
            while (node is ParenthesizedExpressionSyntax innerParen)
                node = innerParen.Expression;
        }
        if (node is IdentifierNameSyntax identifier)
        {
            names.Insert(0, identifier.Identifier.ValueText);
            return names;
        }
        return null;
    }

    private static ITypeSymbol? GetPatternMemberType(
        ITypeSymbol type,
        IReadOnlyList<string> path,
        int position,
        SemanticModel model)
    {
        var current = type;
        foreach (var name in path)
        {
            // The compiler unwraps a nullable receiver before resolving a property-pattern member, so
            // `Child.HasValue` on `int? Child` resolves `HasValue` on `int`, not on `Nullable<int>`.
            current = FindPatternMemberType(UnwrapNullableType(current), name, position, model);
            if (current == null)
                return null;
        }
        return current;
    }

    private static ITypeSymbol? FindPatternMemberType(
        ITypeSymbol type,
        string name,
        int position,
        SemanticModel model)
    {
        var within = GetAccessibilityWithin(model, position);
        // An interface (or a type parameter with several constraints) can
        // inherit the same member name from more than one parent. Resolve the
        // complete visible member set: a member declared in a more derived
        // interface hides base declarations, and two unrelated declarations
        // make the lookup ambiguous.
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Interface } ||
            type is ITypeParameterSymbol)
        {
            var declaringTypes = new List<ITypeSymbol>();
            CollectPatternMemberDeclaringTypes(type, declaringTypes, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
            var members = new List<(ISymbol Symbol, ITypeSymbol Declaring)>();
            foreach (var declaring in declaringTypes)
            {
                foreach (var member in declaring.GetMembers(name))
                {
                    if (member.IsImplicitlyDeclared)
                        continue;
                    if (members.Any(m => SymbolEqualityComparer.Default.Equals(m.Symbol, member)))
                        continue;
                    members.Add((member, declaring));
                }
            }

            // Name hiding applies before member kind or staticness is checked,
            // so a hiding declaration that cannot be used by a property pattern
            // rejects the lookup instead of falling back to a base member.
            var visible = members
                .Where(candidate => !members.Any(other =>
                    !SymbolEqualityComparer.Default.Equals(other.Symbol, candidate.Symbol) &&
                    HidesPatternMember(other.Declaring, candidate.Declaring)))
                .ToList();
            if (visible.Count != 1)
                return null;
            var single = visible[0].Symbol;
            if (single.IsStatic)
                return null;
            return GetAccessiblePatternMemberType(single, within, type, model);
        }

        // A class or struct has single inheritance: the first accessible
        // declaration found while walking the base chain hides the rest.
        // Interface members are visible only through an interface input or a
        // type-parameter constraint. A class that implements an interface
        // (explicitly or not) does not surface those members to a property
        // pattern on the class itself.
        for (var current = type; current != null; current = GetPatternMemberBaseType(current))
        {
            var declarations = current.GetMembers(name)
                .Where(member => !member.IsImplicitlyDeclared)
                .ToList();
            if (declarations.Count == 0)
                continue;
            // The first declaration found in the base chain hides every base
            // declaration even when it is static, a method, or unusable by a
            // property pattern, so the lookup is rejected in that case.
            ITypeSymbol? foundType = null;
            foreach (var member in declarations)
            {
                if (member.IsStatic)
                    return null;
                var memberType = GetAccessiblePatternMemberType(member, within, type, model);
                if (memberType == null)
                    return null;
                if (foundType != null)
                    return null;
                foundType = memberType;
            }
            return foundType;
        }
        return null;
    }

    private static ITypeSymbol? GetPatternMemberBaseType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
            return named.BaseType;
        return null;
    }

    private static void CollectPatternMemberDeclaringTypes(
        ITypeSymbol type,
        List<ITypeSymbol> target,
        HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type))
            return;
        target.Add(type);
        if (type is INamedTypeSymbol named)
        {
            if (named.BaseType != null)
                CollectPatternMemberDeclaringTypes(named.BaseType, target, visited);
            foreach (var iface in named.AllInterfaces)
                CollectPatternMemberDeclaringTypes(iface, target, visited);
        }
        else if (type is ITypeParameterSymbol typeParameter)
        {
            foreach (var constraint in typeParameter.ConstraintTypes)
                CollectPatternMemberDeclaringTypes(constraint, target, visited);
        }
    }

    private static bool HidesPatternMember(ITypeSymbol derived, ITypeSymbol hidden)
    {
        if (SymbolEqualityComparer.Default.Equals(derived, hidden))
            return false;
        if (derived is not INamedTypeSymbol named)
            return false;
        foreach (var iface in named.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, hidden))
                return true;
        }
        for (var baseType = named.BaseType; baseType != null; baseType = baseType.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(baseType, hidden))
                return true;
        }
        return false;
    }

    private static ITypeSymbol? GetAccessiblePatternMemberType(
        ISymbol member,
        ISymbol? within,
        ITypeSymbol receiverType,
        SemanticModel model)
    {
        switch (member)
        {
            case IPropertySymbol property:
                // A property pattern reads the member through its getter,
                // so a write-only or inaccessible getter cannot match.
                if (property.GetMethod == null)
                    return null;
                // A protected member is accessible only through a receiver of
                // the pattern input type, not through an unrelated derived type.
                if (within != null &&
                    (!model.Compilation.IsSymbolAccessibleWithin(property, within, receiverType) ||
                     !model.Compilation.IsSymbolAccessibleWithin(property.GetMethod, within, receiverType)))
                {
                    return null;
                }
                return property.Type;
            case IFieldSymbol field:
                if (within != null &&
                    !model.Compilation.IsSymbolAccessibleWithin(field, within, receiverType))
                {
                    return null;
                }
                return field.Type;
            default:
                return null;
        }
    }

    private static ISymbol? GetAccessibilityWithin(SemanticModel model, int position)
    {
        var enclosing = model.GetEnclosingSymbol(position);
        return enclosing switch
        {
            INamedTypeSymbol type => type,
            IAssemblySymbol assembly => assembly,
            _ => enclosing?.ContainingType ?? (ISymbol?)enclosing?.ContainingAssembly
        };
    }

    private static List<(ITypeSymbol Type, string Name)>? GetPositionalPatternElementTypes(
        ITypeSymbol type,
        int count,
        int position,
        SemanticModel model)
    {
        if (type is INamedTypeSymbol { IsTupleType: true } tuple)
        {
            if (tuple.TupleElements.Length != count)
                return null;
            return tuple.TupleElements.Select(e => (e.Type, e.Name)).ToList();
        }

        var within = GetAccessibilityWithin(model, position);
        var candidates = new List<IMethodSymbol>();
        var hiddenByNonMethod = false;
        CollectDeconstructMethods(type, position, model, candidates, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), ref hiddenByNonMethod);
        if (hiddenByNonMethod)
            return null;
        // A derived static method still hides a base instance method with the
        // same signature. C# member lookup selects the hiding static
        // declaration (which cannot serve a positional pattern) instead of
        // falling back to the base instance method, so resolve hiding and
        // deduplication before filtering static candidates.
        var selected = new List<IMethodSymbol>();
        foreach (var method in candidates)
        {
            if (selected.Any(existing =>
                SymbolEqualityComparer.Default.Equals(existing, method) ||
                (HasSameDeconstructSignature(existing, method) && HidesDeconstructMethod(existing, method))))
                continue;
            selected.Add(method);
        }

        var applicable = new List<IMethodSymbol>();
        foreach (var method in selected)
        {
            if (method.IsStatic)
                continue;
            // The positional pattern supplies no inputs from which to infer
            // type arguments, so a generic Deconstruct cannot be bound.
            if (method.TypeParameters.Length > 0)
                continue;
            // The positional pattern binds only a Deconstruct method that is
            // accessible from the pattern site.
            if (within != null && !model.Compilation.IsSymbolAccessibleWithin(method, within, type))
                continue;
            if (method.Parameters.Length != count)
                continue;
            if (!method.Parameters.All(p => p.RefKind == RefKind.Out))
                continue;
            applicable.Add(method);
        }

        // Member hiding and overload selection happen before the return shape
        // is validated: a selected Deconstruct that does not return void cannot
        // fall back to a hidden base method.
        // Two different applicable Deconstruct overloads make the implicit
        // call ambiguous (CS0121), so only a unique method is accepted.
        if (applicable.Count > 0)
        {
            if (applicable.Count != 1 || !applicable[0].ReturnsVoid)
                return null;
            return applicable[0].Parameters.Select(p => (p.Type, p.Name)).ToList();
        }

        var extensionCandidates = new List<IMethodSymbol>();
        foreach (var symbol in model.LookupSymbols(position, name: "Deconstruct", includeReducedExtensionMethods: true))
        {
            if (symbol is not IMethodSymbol method || !method.IsExtensionMethod)
                continue;
            var offset = 0;
            ITypeSymbol? receiverType;
            if (method.ReceiverType != null)
            {
                receiverType = method.ReceiverType;
            }
            else
            {
                if (method.Parameters.Length < 1)
                    continue;
                receiverType = method.Parameters[0].Type;
                offset = 1;
            }
            if (receiverType == null)
                continue;
            if (method.TypeParameters.Length > 0)
                continue;
            if (within != null && !model.Compilation.IsSymbolAccessibleWithin(method, within, type))
                continue;
            var conversion = model.Compilation.ClassifyConversion(type, receiverType);
            if (!conversion.Exists || !(conversion.IsImplicit || conversion.IsIdentity))
                continue;
            if (method.Parameters.Length - offset != count)
                continue;
            if (!method.Parameters.Skip(offset).All(p => p.RefKind == RefKind.Out))
                continue;
            if (extensionCandidates.Any(existing => SymbolEqualityComparer.Default.Equals(existing, method)))
                continue;
            extensionCandidates.Add(method);
        }

        if (extensionCandidates.Count != 1 || !extensionCandidates[0].ReturnsVoid)
            return null;
        var extension = extensionCandidates[0];
        var extensionOffset = extension.ReceiverType != null ? 0 : 1;
        return extension.Parameters.Skip(extensionOffset).Select(p => (p.Type, p.Name)).ToList();
    }

    private static bool HidesDeconstructMethod(IMethodSymbol existing, IMethodSymbol method)
    {
        for (var overridden = method.OverriddenMethod; overridden != null; overridden = overridden.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(overridden, existing))
                return true;
        }
        for (var overridden = existing.OverriddenMethod; overridden != null; overridden = overridden.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(overridden, method))
                return true;
        }
        return HidesPatternMember(method.ContainingType, existing.ContainingType) ||
               HidesPatternMember(existing.ContainingType, method.ContainingType);
    }

    private static bool HasSameDeconstructSignature(IMethodSymbol first, IMethodSymbol second)
    {
        if (first.Parameters.Length != second.Parameters.Length)
            return false;
        for (var i = 0; i < first.Parameters.Length; i++)
        {
            if (first.Parameters[i].RefKind != second.Parameters[i].RefKind)
                return false;
            if (!SymbolEqualityComparer.Default.Equals(first.Parameters[i].Type, second.Parameters[i].Type))
                return false;
        }
        return true;
    }

    private static void CollectDeconstructMethods(
        ITypeSymbol type,
        int position,
        SemanticModel model,
        List<IMethodSymbol> methods,
        HashSet<ITypeSymbol> visited,
        ref bool hiddenByNonMethod)
    {
        if (!visited.Add(type))
            return;
        var hadMethods = methods.Count;
        var sawNonMethod = false;
        foreach (var member in type.GetMembers("Deconstruct"))
        {
            if (member is IMethodSymbol method)
                methods.Add(method);
            else
                sawNonMethod = true;
        }
        if (sawNonMethod)
        {
            // A property, field or other non-method member named Deconstruct
            // stops member lookup before any base method can be selected.
            if (methods.Count == hadMethods)
                hiddenByNonMethod = true;
            return;
        }
        if (type is INamedTypeSymbol named)
        {
            if (named.BaseType != null)
                CollectDeconstructMethods(named.BaseType, position, model, methods, visited, ref hiddenByNonMethod);
            if (named.TypeKind == TypeKind.Interface)
            {
                foreach (var iface in named.AllInterfaces)
                    CollectDeconstructMethods(iface, position, model, methods, visited, ref hiddenByNonMethod);
            }
        }
        else if (type is ITypeParameterSymbol typeParameter)
        {
            foreach (var constraint in typeParameter.ConstraintTypes)
                CollectDeconstructMethods(constraint, position, model, methods, visited, ref hiddenByNonMethod);
        }
    }

    private static bool IsImplicitlyTypedArrayElement(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        while (node.Parent is InitializerExpressionSyntax initializer &&
               initializer.IsKind(SyntaxKind.ArrayInitializerExpression))
        {
            if (initializer.Parent is ImplicitArrayCreationExpressionSyntax array)
            {
                SyntaxNode current = array;
                while (true)
                {
                    var unwrapped = UnwrapParentheses(current);
                    if (unwrapped != current)
                    {
                        current = unwrapped;
                        continue;
                    }
                    if (current.Parent is PostfixUnaryExpressionSyntax suppress &&
                        suppress.IsKind(SyntaxKind.SuppressNullableWarningExpression))
                    {
                        current = suppress;
                        continue;
                    }
                    break;
                }
                // The array is re-inferred only when its consumer is an
                // implicitly typed local; an explicit target keeps the old
                // element type and cannot accept a dynamic[] result.
                return current.Parent is EqualsValueClauseSyntax equals &&
                       equals.Value == current &&
                       equals.Parent is VariableDeclaratorSyntax declarator &&
                       declarator.Initializer == equals &&
                       declarator.Parent is VariableDeclarationSyntax declaration &&
                       declaration.Type.IsVar;
            }
            // Advance one initializer level at a time so a multidimensional
            // initializer (`new[,] { { Get() } }`) reaches the outer array.
            node = initializer;
        }
        return false;
    }

    private static bool IsNaturallyTypedLambdaBody(
        InvocationExpressionSyntax invocation,
        ITypeSymbol resultType,
        SemanticModel model)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        if (node.Parent is ReturnStatementSyntax returnStatement)
        {
            // A return statement can live in a block-bodied lambda, possibly
            // nested in a statement inside it. Find the owning lambda, but stop
            // at a method, local function, or anonymous method so a return in
            // the enclosing method never counts as a lambda return.
            SyntaxNode? current = returnStatement;
            while (current != null && current is not LambdaExpressionSyntax)
            {
                if (current is BaseMethodDeclarationSyntax
                    or LocalFunctionStatementSyntax
                    or AnonymousMethodExpressionSyntax)
                {
                    return false;
                }
                current = current.Parent;
            }
            if (current is not LambdaExpressionSyntax blockLambda)
                return false;
            if (blockLambda is ParenthesizedLambdaExpressionSyntax { ReturnType: not null })
                return false;
            if (blockLambda.ExpressionBody != null)
                return false;
            return IsVarDeclaredLambda(blockLambda) || IsOutputInferredLambdaArgument(blockLambda, resultType, model);
        }
        while (node.Parent is ParenthesizedExpressionSyntax)
            node = node.Parent!;
        if (node.Parent is SelectClauseSyntax selectClause && selectClause.Expression == node)
        {
            // A query projection is compiled to a Select call whose selector
            // return type is output-inferred, so a dynamic projection makes
            // the query result IEnumerable<dynamic>.
            return true;
        }
        if (node.Parent is not LambdaExpressionSyntax lambda)
            return false;
        if (lambda is ParenthesizedLambdaExpressionSyntax { ReturnType: not null })
            return false;
        if (node is ExpressionSyntax expression &&
            lambda.ExpressionBody != null &&
            UnwrapParentheses(lambda.ExpressionBody) != UnwrapParentheses(expression))
        {
            return false;
        }
        return IsVarDeclaredLambda(lambda) || IsOutputInferredLambdaArgument(lambda, resultType, model);
    }

    // A lambda argument to a generic method can infer the method's return type
    // parameter from the lambda body (for example `Select(_ => Get())`). In
    // that position a dynamic body produces a dynamic result type argument
    // instead of converting back to the old return type.
    private static bool IsOutputInferredLambdaArgument(
        LambdaExpressionSyntax lambda,
        ITypeSymbol resultType,
        SemanticModel model)
    {
        var unwrapped = UnwrapParentheses(lambda);
        if (unwrapped.Parent is not ArgumentSyntax argument ||
            argument.Parent is not ArgumentListSyntax argumentList ||
            argumentList.Parent is not InvocationExpressionSyntax invocation)
        {
            return false;
        }
        // An explicit type argument list fixes the method type arguments and
        // turns the lambda return into a conversion target.
        if (invocation.Expression is GenericNameSyntax genericName &&
            genericName.TypeArgumentList.Arguments.Count > 0)
        {
            return false;
        }
        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
            memberAccess.Name is GenericNameSyntax memberGeneric &&
            memberGeneric.TypeArgumentList.Arguments.Count > 0)
        {
            return false;
        }
        if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
            return false;
        var original = method.ReducedFrom != null
            ? method.ReducedFrom.OriginalDefinition
            : method.OriginalDefinition;
        if (original.TypeParameters.Length == 0)
            return false;
        var argumentIndex = argumentList.Arguments.IndexOf(argument);
        if (argumentIndex < 0)
            return false;
        var parameterIndex = argumentIndex + (method.ReducedFrom != null ? 1 : 0);
        if (parameterIndex < 0 || parameterIndex >= original.Parameters.Length)
            return false;
        var parameterType = original.Parameters[parameterIndex].Type;
        if (parameterType is not INamedTypeSymbol delegateType)
            return false;
        // Queryable operators take Expression<Func<...>> instead of a delegate.
        // The expression tree exposes the same output-inferred return type
        // parameter, and a static call in the selector stays representable.
        if (delegateType.Arity == 1 &&
            delegateType.Name == "Expression" &&
            delegateType.ContainingNamespace?.ToDisplayString() == "System.Linq.Expressions")
        {
            if (delegateType.TypeArguments[0] is not INamedTypeSymbol expressionDelegate)
                return false;
            delegateType = expressionDelegate;
        }
        if (delegateType.TypeKind != TypeKind.Delegate)
            return false;
        var invoke = delegateType.DelegateInvokeMethod;
        if (invoke == null)
            return false;
        if (invoke.ReturnType is not ITypeParameterSymbol returnTypeParameter ||
            returnTypeParameter.TypeParameterKind != TypeParameterKind.Method ||
            returnTypeParameter.Ordinal < 0 ||
            returnTypeParameter.Ordinal >= original.TypeParameters.Length)
        {
            return false;
        }
        return SatisfiesTypeParameterConstraints(returnTypeParameter, resultType, model);
    }

    private static bool SatisfiesTypeParameterConstraints(
        ITypeParameterSymbol typeParameter,
        ITypeSymbol inferredType,
        SemanticModel model)
    {
        // Type arguments from output inference are checked against the
        // enclosing method's constraints. A dynamic type argument behaves
        // like object there, so it fails value-type constraints.
        var candidate = inferredType.TypeKind == TypeKind.Dynamic
            ? model.Compilation.GetSpecialType(SpecialType.System_Object)
            : inferredType;
        if (typeParameter.HasReferenceTypeConstraint && candidate.IsValueType)
            return false;
        if (typeParameter.HasValueTypeConstraint && !candidate.IsValueType)
            return false;
        if (typeParameter.HasUnmanagedTypeConstraint &&
            (!candidate.IsValueType || candidate.IsRefLikeType))
            return false;
        foreach (var constraint in typeParameter.ConstraintTypes)
        {
            // A self-referential constraint such as `where U : IComparable<U>`
            // must be checked with the inferred type argument in place of U.
            var effectiveConstraint = SubstituteTypeParameter(constraint, typeParameter, inferredType, model);
            if (effectiveConstraint == null)
                return false;
            var conversion = model.Compilation.ClassifyConversion(candidate, effectiveConstraint);
            if (!conversion.Exists || !(conversion.IsImplicit || conversion.IsIdentity))
                return false;
        }
        return true;
    }

    private static ITypeSymbol? SubstituteTypeParameter(
        ITypeSymbol type,
        ITypeParameterSymbol typeParameter,
        ITypeSymbol replacement,
        SemanticModel model)
    {
        if (type is ITypeParameterSymbol candidate)
        {
            return SymbolEqualityComparer.Default.Equals(candidate, typeParameter)
                ? replacement
                : type;
        }
        if (type is IArrayTypeSymbol array)
        {
            var element = SubstituteTypeParameter(array.ElementType, typeParameter, replacement, model);
            if (element == null)
                return null;
            return model.Compilation.CreateArrayTypeSymbol(element, array.Rank);
        }
        if (type is IPointerTypeSymbol pointer)
        {
            var pointed = SubstituteTypeParameter(pointer.PointedAtType, typeParameter, replacement, model);
            if (pointed == null || pointed.IsRefLikeType)
                return null;
            return model.Compilation.CreatePointerTypeSymbol(pointed);
        }
        if (type is INamedTypeSymbol named && named.TypeArguments.Length > 0)
        {
            var arguments = new ITypeSymbol[named.TypeArguments.Length];
            var changed = false;
            for (var i = 0; i < arguments.Length; i++)
            {
                var argument = SubstituteTypeParameter(named.TypeArguments[i], typeParameter, replacement, model);
                if (argument == null)
                    return null;
                if (!SymbolEqualityComparer.Default.Equals(argument, named.TypeArguments[i]))
                    changed = true;
                arguments[i] = argument;
            }
            if (!changed)
                return named;
            try
            {
                return named.OriginalDefinition.Construct(arguments);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        return type;
    }

    private static bool IsVarDeclaredLambda(LambdaExpressionSyntax lambda)
    {
        var unwrappedLambda = UnwrapParentheses(lambda);
        return unwrappedLambda.Parent is EqualsValueClauseSyntax equals &&
               equals.Value == unwrappedLambda &&
               equals.Parent is VariableDeclaratorSyntax declarator &&
               declarator.Initializer == equals &&
               declarator.Parent is VariableDeclarationSyntax declaration &&
               declaration.Type.IsVar;
    }

    private static bool IsImplicitlyTypedTupleElement(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        while (node.Parent is ArgumentSyntax argument &&
               argument.Parent is TupleExpressionSyntax tuple)
        {
            if (tuple.Parent is EqualsValueClauseSyntax equals &&
                equals.Parent is VariableDeclaratorSyntax declarator &&
                declarator.Parent is VariableDeclarationSyntax declaration &&
                declaration.Type.IsVar)
            {
                return true;
            }
            node = tuple;
        }
        return false;
    }

    private static bool IsImplicitlyTypedDeconstructionElement(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        var tupleIndices = new List<int>();
        while (node.Parent is ArgumentSyntax argument &&
               argument.Parent is TupleExpressionSyntax tuple)
        {
            tupleIndices.Add(tuple.Arguments.IndexOf(argument));
            node = tuple;
        }

        if (node is not TupleExpressionSyntax topTuple ||
            topTuple.Parent is not AssignmentExpressionSyntax assignment ||
            assignment.Right != topTuple ||
            !assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            return false;
        }

        var target = UnwrapParentheses(assignment.Left);
        if (target is DeclarationExpressionSyntax declaration && declaration.Type.IsVar)
        {
            // A nested designation (for example `var ((x, y), z) = (Get(), 0)`)
            // cannot deconstruct a dynamic element at that position: C# rejects
            // that with CS8133 instead of re-inferring the nested designation.
            if (declaration.Designation is not ParenthesizedVariableDesignationSyntax designation)
                return false;

            VariableDesignationSyntax current = designation;
            foreach (var index in tupleIndices.AsEnumerable().Reverse())
            {
                if (current is not ParenthesizedVariableDesignationSyntax parent ||
                    index < 0 || index >= parent.Variables.Count)
                {
                    return false;
                }
                current = parent.Variables[index];
            }

            return current is SingleVariableDesignationSyntax or DiscardDesignationSyntax;
        }

        foreach (var index in tupleIndices.AsEnumerable().Reverse())
        {
            if (target is not TupleExpressionSyntax targetTuple ||
                index < 0 || index >= targetTuple.Arguments.Count)
            {
                return false;
            }
            target = UnwrapParentheses(targetTuple.Arguments[index].Expression);
            if (target is DeclarationExpressionSyntax elementDeclaration)
                return elementDeclaration.Type.IsVar;
        }

        return target is DeclarationExpressionSyntax remainingDeclaration &&
               remainingDeclaration.Type.IsVar;
    }

    private static bool IsImplicitlyTypedSwitchExpressionArm(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        while (true)
        {
            if (node.Parent is ConditionalExpressionSyntax conditional &&
                (conditional.WhenTrue == node || conditional.WhenFalse == node))
            {
                node = UnwrapParentheses(conditional);
                continue;
            }
            if (node.Parent is BinaryExpressionSyntax coalesce &&
                coalesce.IsKind(SyntaxKind.CoalesceExpression) &&
                (coalesce.Left == node || coalesce.Right == node))
            {
                node = UnwrapParentheses(coalesce);
                continue;
            }
            break;
        }

        if (node.Parent is not SwitchExpressionArmSyntax arm || arm.Expression != node)
            return false;
        if (arm.Parent is not SwitchExpressionSyntax switchExpression)
            return false;

        node = UnwrapParentheses(switchExpression);
        while (true)
        {
            if (node.Parent is ConditionalExpressionSyntax outerConditional &&
                (outerConditional.WhenTrue == node || outerConditional.WhenFalse == node))
            {
                node = UnwrapParentheses(outerConditional);
                continue;
            }
            if (node.Parent is BinaryExpressionSyntax outerCoalesce &&
                outerCoalesce.IsKind(SyntaxKind.CoalesceExpression) &&
                (outerCoalesce.Left == node || outerCoalesce.Right == node))
            {
                node = UnwrapParentheses(outerCoalesce);
                continue;
            }
            break;
        }

        return node.Parent is EqualsValueClauseSyntax equals &&
               equals.Value == node &&
               equals.Parent is VariableDeclaratorSyntax declarator &&
               declarator.Initializer == equals &&
               declarator.Parent is VariableDeclarationSyntax declaration &&
               declaration.Type.IsVar;
    }

    private static bool IsImplicitlyTypedConditionalOperand(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        while (node.Parent is ConditionalExpressionSyntax conditional &&
               (conditional.WhenTrue == node || conditional.WhenFalse == node))
        {
            var unwrapped = UnwrapParentheses(conditional);
            if (unwrapped.Parent is EqualsValueClauseSyntax equals &&
                equals.Value == unwrapped &&
                equals.Parent is VariableDeclaratorSyntax declarator &&
                declarator.Parent is VariableDeclarationSyntax declaration &&
                declaration.Type.IsVar)
            {
                return true;
            }
            node = unwrapped;
        }
        return false;
    }

    private static bool IsImplicitlyTypedNullCoalescingOperand(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        while (node.Parent is BinaryExpressionSyntax coalesce &&
               coalesce.IsKind(SyntaxKind.CoalesceExpression) &&
               (coalesce.Left == node || coalesce.Right == node))
        {
            var unwrapped = UnwrapParentheses(coalesce);
            if (unwrapped.Parent is EqualsValueClauseSyntax equals &&
                equals.Value == unwrapped &&
                equals.Parent is VariableDeclaratorSyntax declarator &&
                declarator.Parent is VariableDeclarationSyntax declaration &&
                declaration.Type.IsVar)
            {
                return true;
            }
            node = unwrapped;
        }
        return false;
    }

    private static bool IsAnonymousObjectMemberInitializer(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = UnwrapConditionalAccess(invocation);
        while (true)
        {
            if (node.Parent is ParenthesizedExpressionSyntax paren && paren.Expression == node)
            {
                node = paren;
                continue;
            }
            if (node.Parent is PostfixUnaryExpressionSyntax suppress &&
                suppress.IsKind(SyntaxKind.SuppressNullableWarningExpression) &&
                suppress.Operand == node)
            {
                node = suppress;
                continue;
            }
            break;
        }
        return node.Parent is AnonymousObjectMemberDeclaratorSyntax declarator &&
               declarator.Expression == node &&
               declarator.Parent is AnonymousObjectCreationExpressionSyntax;
    }

    private static bool IsVarInferredDiscardAssignment(AssignmentExpressionSyntax assignment)
    {
        return UnwrapParentheses(assignment).Parent is EqualsValueClauseSyntax equals &&
               equals.Parent is VariableDeclaratorSyntax declarator &&
               declarator.Parent is VariableDeclarationSyntax declaration &&
               declaration.Type.IsVar;
    }

    private enum ResourceDeclarationKind
    {
        None,
        Using,
        AwaitUsing
    }

    private static ResourceDeclarationKind GetResourceDeclarationKind(SyntaxNode expression)
    {
        // The resource declaration is still inferred through transparent
        // wrappers such as parentheses and null-forgiving operators, so climb
        // out of them before reading the declaration.
        var node = UnwrapParentheses(expression);
        while (true)
        {
            if (node.Parent is ParenthesizedExpressionSyntax paren && paren.Expression == node)
            {
                node = paren;
                continue;
            }
            if (node.Parent is PostfixUnaryExpressionSyntax suppress &&
                suppress.IsKind(SyntaxKind.SuppressNullableWarningExpression) &&
                suppress.Operand == node)
            {
                node = suppress;
                continue;
            }
            break;
        }
        if (node.Parent is not EqualsValueClauseSyntax equals ||
            equals.Parent is not VariableDeclaratorSyntax declarator ||
            declarator.Parent is not VariableDeclarationSyntax declaration)
        {
            return ResourceDeclarationKind.None;
        }

        return declaration.Parent switch
        {
            LocalDeclarationStatementSyntax local when
                local.UsingKeyword.IsKind(SyntaxKind.UsingKeyword) =>
                local.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                    ? ResourceDeclarationKind.AwaitUsing
                    : ResourceDeclarationKind.Using,
            UsingStatementSyntax usingStatement when usingStatement.Declaration == declaration =>
                usingStatement.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                    ? ResourceDeclarationKind.AwaitUsing
                    : ResourceDeclarationKind.Using,
            _ => ResourceDeclarationKind.None
        };
    }

    private static bool IsDisposableResource(
        ITypeSymbol type,
        bool isAsync,
        SyntaxNode site,
        SemanticModel model)
    {
        if (type.TypeKind is TypeKind.Dynamic or TypeKind.Error)
            return true;

        var compilation = model.Compilation;
        var disposableType = compilation.GetTypeByMetadataName(
            isAsync ? "System.IAsyncDisposable" : "System.IDisposable");
        var hasDisposableConversion = false;
        if (disposableType != null)
        {
            var conversion = compilation.ClassifyConversion(type, disposableType);
            hasDisposableConversion = conversion.Exists && conversion.IsImplicit;
            if (!isAsync && hasDisposableConversion)
                return true;
        }

        var enclosing = model.GetEnclosingSymbol(site.SpanStart);
        var withinType = enclosing as INamedTypeSymbol ?? enclosing?.ContainingType;
        var methodName = isAsync ? "DisposeAsync" : "Dispose";
        var patternFound = false;
        var patternMethods = FindZeroArgumentMethods(type, methodName, withinType, compilation);
        // Two unrelated inherited interfaces can each declare DisposeAsync/Dispose with the
        // same signature. Each is a distinct callable member, so the implicit call is ambiguous.
        if (patternMethods.Count > 1)
            return false;

        foreach (var method in patternMethods)
        {
            patternFound = true;
            if (isAsync)
            {
                // Async disposal resolves the accessible instance pattern before
                // falling back to IAsyncDisposable, so a bad pattern method cannot
                // be hidden by an explicit interface implementation.
                if (IsAwaitableType(method.ReturnType, withinType, site.SpanStart, model))
                    return true;
            }
            else if (method.ReturnsVoid && type.IsRefLikeType)
            {
                // Pattern-based synchronous disposal only applies to ref-like
                // resources; ordinary classes and structs must convert to
                // IDisposable (checked above).
                return true;
            }
        }

        if (isAsync && !patternFound && hasDisposableConversion)
            return true;

        return false;
    }

    private static string ParameterSignature(IMethodSymbol method)
    {
        return string.Join(
            ",",
            method.Parameters.Select(parameter => $"{parameter.RefKind}:{parameter.Type.ToDisplayString()}"));
    }

    private static string MethodHidingSignature(IMethodSymbol method)
    {
        return $"{method.Arity}:{ParameterSignature(method)}";
    }

    private static bool IsZeroArgumentApplicable(IMethodSymbol method)
    {
        if (method.IsStatic || method.Arity != 0)
            return false;
        // A trailing `params` parameter can be supplied in expanded form with
        // no arguments, so the method is applicable to a zero-argument call.
        return method.Parameters.All(parameter => parameter.IsOptional || parameter.IsParams);
    }

    private static void AddBestZeroArgumentOverload(List<IMethodSymbol> applicable, List<IMethodSymbol> results)
    {
        if (applicable.Count == 0)
            return;
        // A method that binds without default arguments is better than one that
        // must substitute optional parameters (C# better-function-member rule).
        var parameterless = applicable.Where(method => method.Parameters.Length == 0).ToList();
        if (parameterless.Count == 1)
        {
            results.Add(parameterless[0]);
            return;
        }
        // At equal parameter counts a non-generic method is better than a generic one.
        var nonGeneric = applicable.Where(method => !method.IsGenericMethod).ToList();
        if (nonGeneric.Count == 1 && applicable.Any(method => method.IsGenericMethod))
        {
            results.Add(nonGeneric[0]);
            return;
        }
        // More than one surviving candidate stays visible so callers can treat
        // the zero-argument binding as ambiguous.
        results.AddRange(applicable);
    }

    private static List<IMethodSymbol> FindZeroArgumentMethods(
        ITypeSymbol type,
        string name,
        INamedTypeSymbol? withinType,
        Compilation compilation)
    {
        var results = new List<IMethodSymbol>();
        CollectZeroArgumentMethods(type, name, withinType, compilation, results);

        var distinct = new List<IMethodSymbol>();
        foreach (var method in results)
        {
            if (!distinct.Any(existing => SymbolEqualityComparer.Default.Equals(existing, method)))
                distinct.Add(method);
        }
        return distinct;
    }

    private static void CollectZeroArgumentMethods(
        ITypeSymbol type,
        string name,
        INamedTypeSymbol? withinType,
        Compilation compilation,
        List<IMethodSymbol> results)
    {
        if (type.TypeKind is TypeKind.Error or TypeKind.Dynamic)
            return;

        if (type is ITypeParameterSymbol typeParameter)
        {
            // Members of a type parameter come from its constraint types. C#
            // lookup gives a class constraint precedence over interface
            // constraints, so a matching class-constraint member hides the
            // same-name interface members instead of making the call ambiguous.
            var classResults = new List<IMethodSymbol>();
            foreach (var constraint in typeParameter.ConstraintTypes)
            {
                if (constraint.TypeKind == TypeKind.Interface)
                    continue;
                CollectZeroArgumentMethods(constraint, name, withinType, compilation, classResults);
            }
            if (classResults.Count > 0)
            {
                results.AddRange(classResults);
                return;
            }
            foreach (var constraint in typeParameter.ConstraintTypes)
            {
                if (constraint.TypeKind != TypeKind.Interface)
                    continue;
                CollectZeroArgumentMethods(constraint, name, withinType, compilation, results);
            }
            return;
        }

        if (type.TypeKind != TypeKind.Interface)
        {
            // Normal member lookup on a class or struct: the most derived
            // declaring type with an applicable member wins over base types,
            // and optional-parameter overloads compete with parameterless ones.
            var hiddenSignatures = new HashSet<string>(StringComparer.Ordinal);
            for (var current = type; current != null; current = current.BaseType)
            {
                var members = current.GetMembers(name);
                if (members.Length == 0)
                    continue;
                // A field, property or other non-method member hides every
                // base member with the same name in C# member lookup.
                if (members.Any(member => member is not IMethodSymbol))
                    return;
                var methods = members.OfType<IMethodSymbol>().ToList();
                var level = methods
                    .Where(method =>
                        IsZeroArgumentApplicable(method) &&
                        !hiddenSignatures.Contains(MethodHidingSignature(method)) &&
                        IsAccessibleWithin(method, withinType, compilation, type))
                    .ToList();
                if (level.Count > 0)
                {
                    AddBestZeroArgumentOverload(level, results);
                    return;
                }
                // A method declared at this level hides base methods with the
                // same signature even when it is static, generic or otherwise
                // not applicable to the await/using pattern.
                foreach (var method in methods)
                    hiddenSignatures.Add(MethodHidingSignature(method));
            }
            return;
        }

        var interfaceType = (INamedTypeSymbol)type;
        var declaredSignatures = new HashSet<string>(StringComparer.Ordinal);
        var interfaceCandidates = new List<IMethodSymbol>();
        foreach (var member in interfaceType.GetMembers(name))
        {
            if (member is not IMethodSymbol method || !IsZeroArgumentApplicable(method))
                continue;
            if (!IsAccessibleWithin(method, withinType, compilation, type))
                continue;
            var signature = ParameterSignature(method);
            if (!declaredSignatures.Add(signature))
                continue;
            interfaceCandidates.Add(method);
        }

        var inheritedInterfaces = interfaceType.AllInterfaces;
        foreach (var inherited in inheritedInterfaces)
        {
            foreach (var member in inherited.GetMembers(name))
            {
                if (member is not IMethodSymbol method || !IsZeroArgumentApplicable(method))
                    continue;
                if (!IsAccessibleWithin(method, withinType, compilation, type))
                    continue;
                var signature = ParameterSignature(method);
                // Members declared by the interface itself or a base class hide inherited ones.
                if (declaredSignatures.Contains(signature))
                    continue;
                // A base interface member is hidden only by a more derived interface that
                // declares the same signature; identical members from unrelated parent
                // interfaces are distinct and must both survive so ambiguity is visible.
                var hiddenByDerived = false;
                foreach (var possibleDerived in inheritedInterfaces)
                {
                    if (SymbolEqualityComparer.Default.Equals(possibleDerived, inherited))
                        continue;
                    if (!possibleDerived.AllInterfaces.Any(baseInterface =>
                            SymbolEqualityComparer.Default.Equals(baseInterface, inherited)))
                        continue;
                    if (possibleDerived.GetMembers(name)
                        .OfType<IMethodSymbol>()
                        .Any(candidate => candidate.Arity == 0 && ParameterSignature(candidate) == signature))
                    {
                        hiddenByDerived = true;
                        break;
                    }
                }
                if (!hiddenByDerived)
                    interfaceCandidates.Add(method);
            }
        }
        AddBestZeroArgumentOverload(interfaceCandidates, results);
    }

    private static bool IsAccessibleWithin(
        ISymbol symbol,
        INamedTypeSymbol? withinType,
        Compilation compilation,
        ITypeSymbol? throughType = null)
    {
        if (withinType != null)
            return IsAccessibleFromType(symbol, withinType, compilation, throughType);

        return symbol.DeclaredAccessibility is Accessibility.Public or
            Accessibility.Internal or Accessibility.ProtectedOrInternal;
    }

    private static bool IsAwaitableType(
        ITypeSymbol type,
        INamedTypeSymbol? withinType,
        int position,
        SemanticModel model)
    {
        if (type.TypeKind is TypeKind.Dynamic or TypeKind.Error)
            return true;

        var compilation = model.Compilation;
        var instanceAwaiters = FindZeroArgumentMethods(type, "GetAwaiter", withinType, compilation);
        // Distinct instance GetAwaiter members (for example from two unrelated
        // inherited interfaces) make the await pattern ambiguous; one valid
        // candidate is not enough.
        if (instanceAwaiters.Count > 1)
            return false;
        var getAwaiter = instanceAwaiters.FirstOrDefault();
        if (getAwaiter == null && type is INamespaceOrTypeSymbol container)
        {
            // The await pattern accepts a GetAwaiter extension method in scope;
            // resolve ambiguous overload sets instead of taking the first candidate.
            var extensionCandidates = model.LookupSymbols(position, container, "GetAwaiter", includeReducedExtensionMethods: true)
                .OfType<IMethodSymbol>()
                .Where(method =>
                    method.MethodKind == MethodKind.ReducedExtension &&
                    method.Parameters.Length == 0 &&
                    HasInferableExtensionTypeArguments(method) &&
                    ExtensionReceiverCanBeTemporary(method) &&
                    IsAccessibleWithin(method, withinType, compilation))
                .ToList();
            getAwaiter = ResolveExtensionGetAwaiter(type, extensionCandidates, compilation);
        }
        if (getAwaiter == null)
            return false;

        var awaiterType = getAwaiter.ReturnType;
        // A dynamic awaited expression is allowed, but a statically selected
        // GetAwaiter method must return a type that satisfies the compile-time
        // awaiter pattern; dynamic does not satisfy its member requirements.
        if (awaiterType.TypeKind == TypeKind.Dynamic)
            return false;
        if (awaiterType.TypeKind == TypeKind.Error)
            return true;

        var notifyCompletion = compilation.GetTypeByMetadataName(
            "System.Runtime.CompilerServices.INotifyCompletion");
        if (notifyCompletion != null)
        {
            var conversion = compilation.ClassifyConversion(awaiterType, notifyCompletion);
            if (!conversion.Exists || !conversion.IsImplicit)
                return false;
        }

        var hasIsCompleted = HasAccessibleIsCompletedProperty(awaiterType, withinType, compilation);
        var getResultMethods = FindZeroArgumentMethods(awaiterType, "GetResult", withinType, compilation);
        // Two unrelated inherited interface GetResult declarations make the
        // implicit await result call ambiguous; require a unique candidate.
        if (getResultMethods.Count != 1)
            return false;

        return hasIsCompleted;
    }

    private static bool HasAccessibleIsCompletedProperty(
        ITypeSymbol awaiterType,
        INamedTypeSymbol? withinType,
        Compilation compilation)
    {
        bool IsValid(IPropertySymbol property) =>
            !property.IsStatic &&
            property.Parameters.Length == 0 &&
            property.Type.SpecialType == SpecialType.System_Boolean &&
            property.GetMethod != null &&
            IsAccessibleWithin(property.GetMethod, withinType, compilation, awaiterType);

        if (awaiterType is ITypeParameterSymbol typeParameter)
        {
            // A type parameter's members come from its constraint types. C#
            // lookup gives a class constraint precedence over interface
            // constraints.
            var classProperties = new List<IPropertySymbol>();
            var classInvalid = false;
            foreach (var constraint in typeParameter.ConstraintTypes)
            {
                if (constraint.TypeKind == TypeKind.Interface)
                    continue;
                CollectClassIsCompleted(constraint, IsValid, classProperties, ref classInvalid);
            }
            if (classProperties.Count > 0 || classInvalid)
                return !classInvalid && classProperties.Count == 1;

            var interfaceProperties = new List<IPropertySymbol>();
            var interfaceInvalid = false;
            foreach (var constraint in typeParameter.ConstraintTypes)
            {
                if (constraint.TypeKind != TypeKind.Interface)
                    continue;
                CollectInterfaceIsCompleted(
                    (INamedTypeSymbol)constraint, IsValid, interfaceProperties, ref interfaceInvalid);
            }
            return !interfaceInvalid && interfaceProperties.Count == 1;
        }

        if (awaiterType is INamedTypeSymbol namedAwaiter && namedAwaiter.TypeKind == TypeKind.Interface)
        {
            // An interface awaiter inherits IsCompleted from its base interfaces,
            // because the interface itself has no BaseType chain. Two unrelated
            // inherited declarations make the await pattern ambiguous.
            var interfaceProperties = new List<IPropertySymbol>();
            var interfaceInvalid = false;
            CollectInterfaceIsCompleted(namedAwaiter, IsValid, interfaceProperties, ref interfaceInvalid);
            return !interfaceInvalid && interfaceProperties.Count == 1;
        }

        for (var currentAwaiter = awaiterType; currentAwaiter != null; currentAwaiter = currentAwaiter.BaseType)
        {
            var members = currentAwaiter.GetMembers("IsCompleted");
            if (members.Length == 0)
                continue;
            var matches = members.OfType<IPropertySymbol>().Where(IsValid).ToList();
            return matches.Count == 1;
        }
        return false;
    }

    private static void CollectClassIsCompleted(
        ITypeSymbol type,
        Func<IPropertySymbol, bool> isValid,
        List<IPropertySymbol> results,
        ref bool hasInvalid)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var members = current.GetMembers("IsCompleted");
            if (members.Length == 0)
                continue;
            foreach (var member in members)
            {
                if (member is IPropertySymbol property && isValid(property))
                    results.Add(property);
                else
                    hasInvalid = true;
            }
            return;
        }
    }

    private static void CollectInterfaceIsCompleted(
        INamedTypeSymbol interfaceType,
        Func<IPropertySymbol, bool> isValid,
        List<IPropertySymbol> results,
        ref bool hasInvalid)
    {
        var interfaceLevels = new List<INamedTypeSymbol> { interfaceType };
        interfaceLevels.AddRange(interfaceType.AllInterfaces);
        foreach (var level in interfaceLevels)
        {
            var members = level.GetMembers("IsCompleted");
            if (members.Length == 0)
                continue;
            // A more derived interface that declares IsCompleted hides a base
            // interface declaration of the same name.
            var hiddenByDerived = interfaceLevels.Any(other =>
                !SymbolEqualityComparer.Default.Equals(other, level) &&
                other.AllInterfaces.Any(baseInterface =>
                    SymbolEqualityComparer.Default.Equals(baseInterface, level)) &&
                other.GetMembers("IsCompleted").Length > 0);
            if (hiddenByDerived)
                continue;
            foreach (var member in members)
            {
                if (member is IPropertySymbol property && isValid(property))
                {
                    // The same declaration can be reached through more than one
                    // constraint traversal (for example ILeft and IRight both
                    // inheriting ICompletion), so collect it only once.
                    if (!results.Any(existing => SymbolEqualityComparer.Default.Equals(existing, property)))
                        results.Add(property);
                }
                else
                    hasInvalid = true;
            }
        }
    }

    private static bool ExtensionReceiverCanBeTemporary(IMethodSymbol method)
    {
        var receiverParameter = (method.ReducedFrom ?? method).Parameters.FirstOrDefault();
        if (receiverParameter == null)
            return false;
        // An awaited disposal result is a temporary, so it cannot bind a writable `ref` receiver.
        return receiverParameter.RefKind != RefKind.Ref && receiverParameter.RefKind != RefKind.Out;
    }

    private static IMethodSymbol? ResolveExtensionGetAwaiter(
        ITypeSymbol receiverType,
        List<IMethodSymbol> candidates,
        Compilation compilation)
    {
        if (candidates.Count == 0)
            return null;
        if (candidates.Count == 1)
            return candidates[0];

        ITypeSymbol? ReceiverParameterType(IMethodSymbol method) =>
            method.ReducedFrom != null
                ? method.ReceiverType
                : (method.ReducedFrom ?? method).Parameters.FirstOrDefault()?.Type;

        var applicable = candidates
            .Where(method =>
            {
                var receiverParameterType = ReceiverParameterType(method);
                if (receiverParameterType == null)
                    return false;
                var conversion = compilation.ClassifyConversion(receiverType, receiverParameterType);
                return conversion.Exists && conversion.IsImplicit;
            })
            .ToList();
        if (applicable.Count == 0)
            return null;
        if (applicable.Count == 1)
            return applicable[0];

        IMethodSymbol? best = null;
        foreach (var candidate in applicable)
        {
            var candidateType = ReceiverParameterType(candidate)!;
            var strictlyBetter = true;
            foreach (var other in applicable)
            {
                if (SymbolEqualityComparer.Default.Equals(candidate, other))
                    continue;
                var otherType = ReceiverParameterType(other)!;
                if (SymbolEqualityComparer.Default.Equals(candidateType, otherType))
                {
                    // Equal receiver types after substitution can still be
                    // ordered by overload tie-breakers: a non-generic method
                    // wins over an otherwise equivalent generic method.
                    if (candidate.IsGenericMethod && !other.IsGenericMethod)
                    {
                        strictlyBetter = false;
                        break;
                    }
                    if (!candidate.IsGenericMethod && other.IsGenericMethod)
                        continue;
                    strictlyBetter = false;
                    break;
                }
                var candidateToOther = compilation.ClassifyConversion(candidateType, otherType);
                var otherToCandidate = compilation.ClassifyConversion(otherType, candidateType);
                var candidateIsMoreSpecific =
                    candidateToOther.Exists && candidateToOther.IsImplicit &&
                    !(otherToCandidate.Exists && otherToCandidate.IsImplicit);
                if (!candidateIsMoreSpecific)
                {
                    strictlyBetter = false;
                    break;
                }
            }
            if (strictlyBetter)
            {
                if (best != null)
                    return null;
                best = candidate;
            }
        }
        return best;
    }

    private static bool HasInferableExtensionTypeArguments(IMethodSymbol method)
    {
        var original = method.ReducedFrom ?? method;
        if (original.TypeParameters.Length == 0)
            return true;

        var receiverType = original.Parameters.Length > 0 ? original.Parameters[0].Type : null;
        return receiverType != null &&
               original.TypeParameters.All(typeParameter =>
                   ContainsTypeParameter(receiverType, typeParameter));
    }

    private static bool ContainsTypeParameter(ITypeSymbol type, ITypeParameterSymbol target)
    {
        return type switch
        {
            ITypeParameterSymbol typeParameter =>
                SymbolEqualityComparer.Default.Equals(typeParameter, target),
            IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType, target),
            IPointerTypeSymbol pointer => ContainsTypeParameter(pointer.PointedAtType, target),
            INamedTypeSymbol named => named.TypeArguments.Any(argument =>
                ContainsTypeParameter(argument, target)),
            _ => false
        };
    }

    private static bool IsTupleElementCompatible(ITypeSymbol type)
    {
        if (type.SpecialType is SpecialType.System_Void
            or SpecialType.System_TypedReference
            or SpecialType.System_ArgIterator
            or SpecialType.System_RuntimeArgumentHandle)
        {
            return false;
        }

        if (type.IsRefLikeType ||
            type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
        {
            return false;
        }

        // Only the tuple element itself must be admissible as a ValueTuple
        // type argument. Nested type arguments of an ordinary type (for
        // example `Holder<Span<int>>` where `Holder<T>` allows ref structs)
        // are legal in a ValueTuple element and are not checked recursively.
        if (type is ITypeParameterSymbol typeParameter && typeParameter.AllowsRefLikeType)
            return false;

        return true;
    }

    private static ITypeSymbol LiftConditionalAccessResultType(
        InvocationExpressionSyntax invocation,
        ITypeSymbol returnType,
        SemanticModel model)
    {
        if (invocation.Parent is not ConditionalAccessExpressionSyntax conditional ||
            conditional.WhenNotNull != invocation)
        {
            return returnType;
        }

        if (!returnType.IsValueType ||
            returnType.SpecialType == SpecialType.System_Void ||
            returnType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return returnType;
        }

        var nullable = model.Compilation.GetSpecialType(SpecialType.System_Nullable_T);
        return nullable.Construct(returnType);
    }

    private static ITypeSymbol SubstituteInvocationReturnType(
        ITypeSymbol returnType,
        InvocationExpressionSyntax invocation,
        SemanticModel model)
    {
        if (returnType is not ITypeParameterSymbol typeParameter)
            return returnType;

        if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
            return returnType;

        if (typeParameter.TypeParameterKind == TypeParameterKind.Method)
        {
            var methodTypeParameters = method.OriginalDefinition.TypeParameters;
            for (var i = 0; i < methodTypeParameters.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(methodTypeParameters[i], typeParameter) &&
                    i < method.TypeArguments.Length)
                {
                    return method.TypeArguments[i];
                }
            }
        }
        else if (typeParameter.TypeParameterKind == TypeParameterKind.Type)
        {
            // Walk enclosing types so a type parameter declared on an outer type
            // is substituted through a constructed nested type (Outer<string>.Inner).
            for (var containingType = method.ContainingType;
                 containingType != null;
                 containingType = containingType.ContainingType)
            {
                var containingTypeParameters = containingType.OriginalDefinition.TypeParameters;
                for (var i = 0; i < containingTypeParameters.Length; i++)
                {
                    if (SymbolEqualityComparer.Default.Equals(containingTypeParameters[i], typeParameter) &&
                        i < containingType.TypeArguments.Length)
                    {
                        return containingType.TypeArguments[i];
                    }
                }
            }
        }

        return returnType;
    }

    private static bool IsDynamicallyBound(InvocationExpressionSyntax invocation, SemanticModel model)
    {
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (model.GetTypeInfo(argument.Expression).Type?.TypeKind == TypeKind.Dynamic)
                return true;
        }

        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
            model.GetTypeInfo(memberAccess.Expression).Type?.TypeKind == TypeKind.Dynamic)
        {
            return true;
        }

        if (invocation.Expression is MemberBindingExpressionSyntax)
        {
            var conditional = invocation.Ancestors()
                .OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(c => c.WhenNotNull.Contains(invocation));
            if (conditional != null &&
                model.GetTypeInfo(conditional.Expression).Type?.TypeKind == TypeKind.Dynamic)
            {
                return true;
            }
        }

        return false;
    }

    private static void ValidateConditionalAccessResultType(
        InvocationExpressionSyntax invocation,
        ITypeSymbol newReturnType)
    {
        if (invocation.Parent is not ConditionalAccessExpressionSyntax conditional ||
            conditional.WhenNotNull != invocation)
        {
            return;
        }

        if (newReturnType.SpecialType == SpecialType.System_Void || newReturnType.IsReferenceType)
            return;

        if (newReturnType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return;

        // A conditional access lifts a non-nullable value result to Nullable<T>.
        // Ref-like types, pointers and function pointers cannot be made nullable.
        if (newReturnType.IsRefLikeType ||
            newReturnType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
        {
            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                "New return type cannot be lifted by a conditional access expression.");
        }

        // An unconstrained type parameter is not known to be a value or
        // reference type, so the compiler cannot make it nullable for `?.`.
        // A type parameter that allows ref structs cannot be made nullable
        // either, even when it has a value-type constraint.
        if (newReturnType is ITypeParameterSymbol typeParameter &&
            (typeParameter.AllowsRefLikeType ||
             (!typeParameter.HasReferenceTypeConstraint &&
              !typeParameter.HasValueTypeConstraint)))
        {
            throw new RefactoringException(
                ErrorCodes.ReturnTypeIncompatible,
                "New return type cannot be lifted by a conditional access expression.");
        }
    }

    internal static bool IsUnusedInvocation(InvocationExpressionSyntax invocation, SemanticModel? model = null)
    {
        return IsExpressionStatementInvocation(invocation) ||
               IsDiscardAssignment(invocation, model) ||
               IsDiscardedExpressionContext(UnwrapConditionalAccess(invocation), model);
    }

    private static bool IsDiscardedExpressionContext(SyntaxNode expression, SemanticModel? model)
    {
        if (model == null)
            return false;

        expression = UnwrapParentheses(expression);

        if (IsDeconstructionDiscard(expression, model))
            return true;

        if (expression is ExpressionSyntax forExpression &&
            expression.Parent is ForStatementSyntax forStatement &&
            (forStatement.Initializers.Contains(forExpression) ||
             forStatement.Incrementors.Contains(forExpression)))
        {
            return true;
        }

        if (expression.Parent is LambdaExpressionSyntax lambda)
            return IsVoidDelegateLambda(lambda, model);

        if (expression.Parent is ArrowExpressionClauseSyntax arrow)
            return IsDiscardedArrowContext(arrow, model);

        return false;
    }

    private static bool IsDiscardedArrowContext(ArrowExpressionClauseSyntax arrow, SemanticModel model)
    {
        if (arrow.Parent is ConstructorDeclarationSyntax or DestructorDeclarationSyntax)
            return true;

        ISymbol? symbol = arrow.Parent switch
        {
            MethodDeclarationSyntax method => model.GetDeclaredSymbol(method),
            LocalFunctionStatementSyntax localFunction => model.GetDeclaredSymbol(localFunction),
            AccessorDeclarationSyntax accessor => model.GetDeclaredSymbol(accessor),
            _ => null
        };
        return symbol is IMethodSymbol methodSymbol &&
               (methodSymbol.ReturnsVoid ||
                (methodSymbol.IsAsync && IsNonGenericTaskLike(methodSymbol.ReturnType)));
    }

    private static bool IsDeconstructionDiscard(SyntaxNode expression, SemanticModel model)
    {
        var target = FindDeconstructionTarget(expression);
        if (target == null)
            return false;

        while (target is ParenthesizedExpressionSyntax parenthesized)
            target = parenthesized.Expression;

        if (target is not IdentifierNameSyntax identifier || identifier.Identifier.ValueText != "_")
            return false;

        if (model.GetSymbolInfo(identifier).Symbol is not (null or IDiscardSymbol))
            return false;

        // Only bypass result-context validation when the deconstruction
        // assignment's own result is discarded or its type is inferred from
        // the result. When it is consumed (`(int, int) pair = ((_, _) = (Get(), 0));`)
        // the tuple element type is fixed by the consumer.
        var assignment = FindEnclosingDeconstructionAssignment(expression);
        return assignment != null && IsDeconstructionAssignmentResultDiscarded(assignment, model);
    }

    private static AssignmentExpressionSyntax? FindEnclosingDeconstructionAssignment(SyntaxNode valueNode)
    {
        valueNode = UnwrapParentheses(valueNode);
        if (valueNode.Parent is not ArgumentSyntax valueArgument ||
            valueArgument.Parent is not TupleExpressionSyntax valueTuple)
        {
            return null;
        }

        if (valueTuple.Parent is AssignmentExpressionSyntax assignment && assignment.Right == valueTuple)
            return assignment;

        if (valueTuple.Parent is ArgumentSyntax)
            return FindEnclosingDeconstructionAssignment(valueTuple);

        return null;
    }

    private static bool IsDeconstructionAssignmentResultDiscarded(
        AssignmentExpressionSyntax assignment,
        SemanticModel model)
    {
        SyntaxNode node = assignment;
        while (true)
        {
            node = UnwrapParentheses(node);
            if (node.Parent is ExpressionStatementSyntax)
                return true;

            if (node is ExpressionSyntax forExpression &&
                node.Parent is ForStatementSyntax forStatement &&
                (forStatement.Initializers.Contains(forExpression) ||
                 forStatement.Incrementors.Contains(forExpression)))
            {
                return true;
            }

            if (node.Parent is LambdaExpressionSyntax lambda)
                return IsVoidDelegateLambda(lambda, model);

            if (node.Parent is ArrowExpressionClauseSyntax arrow)
                return IsDiscardedArrowContext(arrow, model);

            if (node.Parent is AssignmentExpressionSyntax outer &&
                outer.Right != null &&
                UnwrapParentheses(outer.Right) == node)
            {
                // `_ = ((_, _) = (Get(), 0));` discards the tuple, but
                // `x = ((_, _) = (Get(), 0));` is constrained by `x`.
                if (outer.Left is IdentifierNameSyntax outerIdentifier &&
                    outerIdentifier.Identifier.ValueText == "_" &&
                    model.GetSymbolInfo(outerIdentifier).Symbol is null or IDiscardSymbol)
                {
                    node = outer;
                    continue;
                }

                return false;
            }

            if (node.Parent is EqualsValueClauseSyntax equals &&
                equals.Parent is VariableDeclaratorSyntax declarator &&
                declarator.Parent is VariableDeclarationSyntax declaration)
            {
                // `var x = ((_, _) = (Get(), 0));` infers the type from the result.
                return declaration.Type.IsVar;
            }

            return false;
        }
    }

    private static SyntaxNode? FindDeconstructionTarget(SyntaxNode valueNode)
    {
        valueNode = UnwrapParentheses(valueNode);
        if (valueNode.Parent is not ArgumentSyntax valueArgument ||
            valueArgument.Parent is not TupleExpressionSyntax valueTuple)
        {
            return null;
        }

        SyntaxNode? targetContainer = null;
        if (valueTuple.Parent is AssignmentExpressionSyntax assignment && assignment.Right == valueTuple)
            targetContainer = assignment.Left;
        else if (valueTuple.Parent is ArgumentSyntax &&
                 FindDeconstructionTarget(valueTuple) is { } outerTarget)
            targetContainer = outerTarget;

        if (targetContainer == null)
            return null;

        while (targetContainer is ParenthesizedExpressionSyntax parenthesized)
            targetContainer = parenthesized.Expression;

        if (targetContainer is not TupleExpressionSyntax targetTuple)
            return null;

        var index = valueTuple.Arguments.IndexOf(valueArgument);
        if (index < 0 || index >= targetTuple.Arguments.Count)
            return null;

        return targetTuple.Arguments[index].Expression;
    }

    private static bool IsExpressionTreeLambda(LambdaExpressionSyntax lambda, SemanticModel model)
    {
        var convertedType = model.GetTypeInfo(lambda).ConvertedType;
        return convertedType is INamedTypeSymbol expressionType &&
               expressionType.Arity == 1 &&
               expressionType.Name == "Expression" &&
               expressionType.ContainingNamespace?.ToDisplayString() == "System.Linq.Expressions";
    }

    private static bool IsExpressionTreeDiscardWithUnsupportedType(
        SyntaxNode expression,
        ITypeSymbol returnType,
        SemanticModel model)
    {
        expression = UnwrapParentheses(expression);
        if (expression.Parent is not LambdaExpressionSyntax lambda)
            return false;
        if (!IsExpressionTreeLambda(lambda, model))
            return false;
        return !IsExpressionTreeRepresentableType(returnType);
    }

    private static bool IsExpressionTreeRepresentableType(ITypeSymbol type)
    {
        if (type.SpecialType is SpecialType.System_Void
            or SpecialType.System_TypedReference
            or SpecialType.System_ArgIterator
            or SpecialType.System_RuntimeArgumentHandle)
        {
            return type.SpecialType == SpecialType.System_Void;
        }
        if (type.IsRefLikeType ||
            type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
            return false;
        if (type is ITypeParameterSymbol typeParameter && typeParameter.AllowsRefLikeType)
            return false;
        return true;
    }

    private static bool IsVoidDelegateLambda(LambdaExpressionSyntax lambda, SemanticModel model)
    {
        var convertedType = model.GetTypeInfo(lambda).ConvertedType;
        if (convertedType is INamedTypeSymbol expressionType &&
            expressionType.Arity == 1 &&
            expressionType.Name == "Expression" &&
            expressionType.ContainingNamespace?.ToDisplayString() == "System.Linq.Expressions")
        {
            // An expression-tree lambda still discards its body the same way
            // the wrapped delegate does; Expression<TDelegate> itself has no
            // DelegateInvokeMethod.
            convertedType = expressionType.TypeArguments[0];
        }

        if (convertedType is not INamedTypeSymbol
            {
                DelegateInvokeMethod: { } invoke
            })
        {
            return false;
        }

        if (invoke.ReturnsVoid)
            return true;

        return lambda.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword) &&
               IsNonGenericTaskLike(invoke.ReturnType);
    }

    private static bool IsNonGenericTaskLike(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || named.Arity != 0)
            return false;
        if (named.Name is not ("Task" or "ValueTask"))
            return false;
        var ns = named.ContainingNamespace?.ToDisplayString();
        return ns is "System.Threading.Tasks";
    }

    private static SyntaxNode UnwrapParentheses(SyntaxNode node)
    {
        while (node.Parent is ParenthesizedExpressionSyntax paren && paren.Expression == node)
            node = paren;
        return node;
    }

    internal static bool IsExpressionStatementInvocation(InvocationExpressionSyntax invocation)
    {
        return UnwrapParentheses(UnwrapConditionalAccess(invocation)).Parent is ExpressionStatementSyntax;
    }

    internal static bool IsDiscardAssignment(InvocationExpressionSyntax invocation, SemanticModel? model = null)
    {
        var assignment = FindDiscardAssignment(invocation, model);
        if (assignment == null)
            return false;

        // The assignment itself can be consumed as a value, for example
        // `int? x = (_ = c?.Get());`; only bypass validation when its result
        // is also discarded.
        if (UnwrapParentheses(assignment).Parent is ExpressionStatementSyntax)
            return true;
        return IsDiscardedExpressionContext(assignment, model);
    }

    internal static AssignmentExpressionSyntax? FindDiscardAssignment(
        InvocationExpressionSyntax invocation,
        SemanticModel? model = null)
    {
        if (UnwrapParentheses(UnwrapConditionalAccess(invocation)).Parent is not AssignmentExpressionSyntax assignment ||
            assignment.Left is not IdentifierNameSyntax identifier ||
            identifier.Identifier.ValueText != "_")
        {
            return null;
        }

        // `_` can be a real local or field; only an unbound underscore or a
        // discard symbol is a discard.
        if (model != null && model.GetSymbolInfo(identifier).Symbol is not (null or IDiscardSymbol))
            return null;

        // Follow chains such as `_ = (_ = Get());` so the outer discard is the
        // consumer that validation sees.
        while (true)
        {
            var outerNode = UnwrapParentheses(assignment);
            if (outerNode.Parent is not AssignmentExpressionSyntax outer ||
                !ReferenceEquals(outer.Right, outerNode) ||
                outer.Left is not IdentifierNameSyntax outerIdentifier ||
                outerIdentifier.Identifier.ValueText != "_")
            {
                break;
            }
            if (model != null && model.GetSymbolInfo(outerIdentifier).Symbol is not (null or IDiscardSymbol))
                break;
            assignment = outer;
        }

        return assignment;
    }

    private static SyntaxNode UnwrapConditionalAccess(InvocationExpressionSyntax invocation)
    {
        SyntaxNode node = invocation;
        while (node.Parent is ConditionalAccessExpressionSyntax conditional &&
               conditional.WhenNotNull.Contains(node))
        {
            node = conditional;
        }

        return node;
    }

    /// <summary>
    /// Returns true when an invocation cannot bind to any of the target methods
    /// (same name) at compile time, for example because its argument count or
    /// explicit generic arity rules out every candidate. Named arguments are
    /// treated as applicable to stay conservative.
    /// </summary>
    private static bool IsAccessibleFromType(
        ISymbol symbol,
        INamedTypeSymbol withinType,
        Compilation compilation,
        ITypeSymbol? throughType = null)
    {
        try
        {
            return compilation.IsSymbolAccessibleWithin(symbol, withinType, throughType);
        }
        catch (ArgumentException)
        {
            // The method symbol can come from a linked compilation; fall back
            // to its declaration visibility rather than failing the operation.
            return symbol.DeclaredAccessibility == Accessibility.Public ||
                   symbol.DeclaredAccessibility == Accessibility.Internal ||
                   symbol.DeclaredAccessibility == Accessibility.ProtectedOrInternal;
        }
    }

    private static bool IsProvablyInapplicableOverload(
        InvocationExpressionSyntax invocation,
        IReadOnlyList<IMethodSymbol> methods,
        SemanticModel model)
    {
        SimpleNameSyntax? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            MemberBindingExpressionSyntax memberBinding => memberBinding.Name,
            _ => null
        };
        if (name == null)
            return false;

        var enclosing = model.GetEnclosingSymbol(invocation.SpanStart);
        var withinType = enclosing as INamedTypeSymbol ?? enclosing?.ContainingType;
        if (withinType != null)
        {
            var accessibleMethods = methods
                .Where(method => IsAccessibleFromType(method, withinType, model.Compilation))
                .ToList();
            if (accessibleMethods.Count == 0)
                return true;
            methods = accessibleMethods;
        }

        int explicitTypeArgumentCount = name is GenericNameSyntax genericName
            ? genericName.TypeArgumentList.Arguments.Count
            : 0;
        var arguments = invocation.ArgumentList.Arguments;
        if (arguments.Any(a => a.NameColon != null))
            return false;

        int argumentCount = arguments.Count;
        foreach (var method in methods)
        {
            if (explicitTypeArgumentCount > 0 && method.TypeParameters.Length != explicitTypeArgumentCount)
                continue;

            // With no explicit type arguments, a generic candidate whose type
            // parameters cannot be inferred from the supplied arguments cannot
            // bind at this call site.
            if (explicitTypeArgumentCount == 0 &&
                !HasInferableTypeArguments(method, argumentCount))
                continue;

            int requiredCount = method.Parameters.Count(p => !p.IsOptional && !p.IsParams);
            bool hasParams = method.Parameters.Length > 0 && method.Parameters[method.Parameters.Length - 1].IsParams;
            int maximumCount = hasParams ? int.MaxValue : method.Parameters.Length;
            if (argumentCount < requiredCount || argumentCount > maximumCount)
                continue;

            // A call without `ref`/`out` cannot bind to a parameter that
            // requires it, and a call with one cannot bind to a by-value
            // parameter. Named arguments already returned above.
            if (!ArgumentModifiersMatch(method, arguments))
                continue;

            // A statically typed argument that has no implicit conversion to a
            // parameter type cannot bind that candidate even with a dynamic
            // receiver; the runtime binder uses the same conversions.
            if (!ArgumentConversionsPossible(method, arguments, model))
                continue;

            return false;
        }

        return true;
    }

    private static bool ArgumentConversionsPossible(
        IMethodSymbol method,
        SeparatedSyntaxList<ArgumentSyntax> arguments,
        SemanticModel model)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            if (i >= method.Parameters.Length)
                break;
            var parameter = method.Parameters[i];
            if (parameter.IsParams || parameter.RefKind != RefKind.None)
                continue;

            var from = model.GetTypeInfo(arguments[i].Expression).Type;
            var to = parameter.Type;
            if (from == null || to == null)
                continue;
            if (from.TypeKind == TypeKind.Error || from.TypeKind == TypeKind.Dynamic ||
                to.TypeKind == TypeKind.Error || to.TypeKind == TypeKind.Dynamic)
                continue;
            if (from is ITypeParameterSymbol || to is ITypeParameterSymbol)
                continue;
            if (method.TypeParameters.Any(tp => TypeContainsTypeParameter(to, tp)))
                continue;

            // Classify the conversion from the expression itself so implicit
            // constant expression conversions (source type, value range and
            // enum zero) are checked exactly, rather than assuming every
            // constant can convert to every numeric or enum type.
            var conversion = model.ClassifyConversion(arguments[i].Expression, to);
            if (conversion.Exists && conversion.IsImplicit)
                continue;

            return false;
        }

        return true;
    }

    private static bool ArgumentModifiersMatch(
        IMethodSymbol method,
        SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            if (i >= method.Parameters.Length)
                continue;

            var parameter = method.Parameters[i];
            var parameterRefKind = parameter.RefKind;
            // An expanded params element is passed by value.
            if (parameter.IsParams && parameterRefKind != RefKind.None)
                parameterRefKind = RefKind.None;

            var argumentRefKind = arguments[i].RefKindKeyword.Kind() switch
            {
                SyntaxKind.RefKeyword => RefKind.Ref,
                SyntaxKind.OutKeyword => RefKind.Out,
                SyntaxKind.InKeyword => RefKind.In,
                _ => RefKind.None
            };

            if (parameterRefKind == RefKind.Ref)
            {
                if (argumentRefKind != RefKind.Ref)
                    return false;
            }
            else if (parameterRefKind == RefKind.Out)
            {
                if (argumentRefKind != RefKind.Out)
                    return false;
            }
            else if (parameterRefKind != RefKind.None)
            {
                // `in`/`ref readonly` accepts an omitted modifier or `in`.
                if (argumentRefKind is RefKind.Ref or RefKind.Out)
                    return false;
            }
            else if (argumentRefKind != RefKind.None)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasInferableTypeArguments(IMethodSymbol method, int argumentCount)
    {
        if (method.TypeParameters.Length == 0)
            return true;

        if (argumentCount == 0)
            return false;

        // Only parameters that receive supplied arguments take part in type
        // inference; an omitted optional parameter cannot infer a type argument.
        var suppliedParameters = method.Parameters.Take(Math.Min(argumentCount, method.Parameters.Length));
        foreach (var typeParameter in method.TypeParameters)
        {
            if (!suppliedParameters.Any(parameter =>
                    TypeContainsTypeParameter(parameter.Type, typeParameter)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TypeContainsTypeParameter(ITypeSymbol type, ITypeParameterSymbol typeParameter)
    {
        switch (type)
        {
            case ITypeParameterSymbol candidate:
                return SymbolEqualityComparer.Default.Equals(candidate, typeParameter);
            case IArrayTypeSymbol array:
                return TypeContainsTypeParameter(array.ElementType, typeParameter);
            case IPointerTypeSymbol pointer:
                return TypeContainsTypeParameter(pointer.PointedAtType, typeParameter);
            case INamedTypeSymbol named:
                return named.TypeArguments.Any(argument =>
                    TypeContainsTypeParameter(argument, typeParameter));
            default:
                return false;
        }
    }

    internal static bool IsVarInferredAssignment(InvocationExpressionSyntax invocation)
    {
        var node = UnwrapParentheses(UnwrapConditionalAccess(invocation));
        while (true)
        {
            var next = UnwrapParentheses(node);
            if (next != node)
            {
                node = next;
                continue;
            }
            // The null-forgiving operator has no runtime effect and the
            // initializer is still inferred from the invocation's result.
            if (node.Parent is PostfixUnaryExpressionSyntax suppress &&
                suppress.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            {
                node = suppress;
                continue;
            }
            break;
        }
        return node.Parent is EqualsValueClauseSyntax equals &&
               equals.Parent is VariableDeclaratorSyntax declarator &&
               declarator.Parent is VariableDeclarationSyntax declaration &&
               declaration.Type.IsVar;
    }

    internal static bool IsIterator(MethodDeclarationSyntax declaration)
    {
        SyntaxNode? body = declaration.Body ?? (SyntaxNode?)declaration.ExpressionBody;
        if (body == null)
            return false;

        return body.DescendantNodesAndSelf()
            .OfType<YieldStatementSyntax>()
            .Any(yield => !IsInNestedFunction(yield, declaration));
    }

    internal static bool MethodGroupStillCompatible(
        SyntaxNode node,
        ITypeSymbol newReturnType,
        SemanticModel model)
    {
        foreach (var candidate in node.AncestorsAndSelf())
        {
            var converted = model.GetTypeInfo(candidate).ConvertedType;
            if (converted is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke })
                continue;

            if (invoke.ReturnType.SpecialType == SpecialType.System_Void)
                return true;

            var conversion = model.Compilation.ClassifyConversion(newReturnType, invoke.ReturnType);
            return conversion.Exists && conversion.IsImplicit;
        }

        return false;
    }

    private static async Task<Solution> ApplyChangesAsync(
        Document originatingDocument,
        IReadOnlyList<DeclarationTarget> declarations,
        CancellationToken cancellationToken)
    {
        var solution = originatingDocument.Project.Solution;
        var documentIds = declarations.Select(d => d.Document.Id).ToHashSet();

        foreach (var documentId in documentIds)
        {
            var document = solution.GetDocument(documentId)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Document disappeared from solution.");
            var root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

            var documentTargets = declarations.Where(d => d.Document.Id == documentId).ToList();
            var methodSpans = documentTargets.Select(d => d.MethodSpan).ToHashSet();
            var methods = root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(m => methodSpans.Contains(m.Span))
                .ToList();

            if (methods.Count != documentTargets.Count)
            {
                throw new RefactoringException(
                    ErrorCodes.RoslynError,
                    "Could not relocate symbol-resolved change_return_type declaration spans.");
            }

            var rewriter = new ChangeReturnTypeRewriter(documentTargets, methods);
            root = rewriter.Visit(root)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Failed to rewrite change_return_type targets.");

            solution = document.WithSyntaxRoot(root).Project.Solution;
        }

        return solution;
    }

    internal static TypeSyntax CreateReturnTypeSyntax(string newReturnType, TypeSyntax original)
    {
        return SyntaxFactory.ParseTypeName(newReturnType)
            .WithLeadingTrivia(original.GetLeadingTrivia())
            .WithTrailingTrivia(original.GetTrailingTrivia());
    }

    internal static ReturnStatementSyntax StripReturnExpression(ReturnStatementSyntax statement)
    {
        if (statement.Expression == null)
            return statement;

        return statement
            .WithExpression(null)
            .WithReturnKeyword(statement.ReturnKeyword.WithTrailingTrivia());
    }

    internal static ReturnStatementSyntax AddDefaultReturnExpression(
        ReturnStatementSyntax statement,
        string newReturnType)
    {
        if (statement.Expression != null)
            return statement;

        var expression = CreateDefaultExpression(newReturnType);
        return statement
            .WithReturnKeyword(statement.ReturnKeyword.WithTrailingTrivia(SyntaxFactory.Space))
            .WithExpression(expression);
    }

    internal static ExpressionSyntax CreateDefaultExpression(string newReturnType)
    {
        return SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName(newReturnType));
    }

    internal static ReturnStatementSyntax CreateDefaultReturnStatement(string newReturnType)
    {
        return SyntaxFactory.ReturnStatement(
            SyntaxFactory.Token(SyntaxKind.ReturnKeyword).WithTrailingTrivia(SyntaxFactory.Space),
            CreateDefaultExpression(newReturnType),
            SyntaxFactory.Token(SyntaxKind.SemicolonToken));
    }

    internal static MethodDeclarationSyntax ConvertExpressionBodyFromValueToVoid(MethodDeclarationSyntax method)
    {
        var returnStatement = SyntaxFactory.ReturnStatement();
        return method
            .WithExpressionBody(null)
            .WithSemicolonToken(default)
            .WithBody(SyntaxFactory.Block(returnStatement))
            .NormalizeWhitespace();
    }

    internal static MethodDeclarationSyntax ConvertExpressionBodyFromVoidToValue(
        MethodDeclarationSyntax method,
        string newReturnType)
    {
        var expression = method.ExpressionBody!.Expression;
        var statements = new List<StatementSyntax>
        {
            SyntaxFactory.ExpressionStatement(expression.WithoutTrivia()),
            CreateDefaultReturnStatement(newReturnType)
        };

        return method
            .WithExpressionBody(null)
            .WithSemicolonToken(default)
            .WithBody(SyntaxFactory.Block(statements))
            .NormalizeWhitespace();
    }

    internal static MethodDeclarationSyntax AddTerminalDefaultReturn(
        MethodDeclarationSyntax method,
        string newReturnType)
    {
        if (method.Body == null)
            return method;

        var returnStatement = CreateDefaultReturnStatement(newReturnType)
            .WithLeadingTrivia(SyntaxFactory.CarriageReturnLineFeed);
        return method.WithBody(method.Body.AddStatements(returnStatement));
    }

    private static bool NeedsTerminalDefault(MethodDeclarationSyntax method)
    {
        if (method.Body == null)
            return false;

        return !method.Body.Statements.OfType<ReturnStatementSyntax>().Any();
    }

    private static async Task<RefactoringResult> CreatePreviewResultAsync(
        Guid operationId,
        ChangeReturnTypeParams @params,
        Document originalDocument,
        Solution newSolution,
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
                    Description = $"Change return type of '{@params.MethodName}' to '{@params.NewReturnType}'",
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
                Description = $"Change return type of '{@params.MethodName}' to '{@params.NewReturnType}'",
                BeforeSnippet = null,
                AfterSnippet = null
            });
        }

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    internal readonly record struct ReturnRewritePlan(
        ReturnRewriteKind Kind,
        IReadOnlyList<TextSpan> ReturnSpans,
        bool AddTerminalDefault,
        bool ConvertExpressionBodyToBlock)
    {
        public static ReturnRewritePlan DeclarationOnly { get; } = new(
            ReturnRewriteKind.DeclarationOnly,
            Array.Empty<TextSpan>(),
            AddTerminalDefault: false,
            ConvertExpressionBodyToBlock: false);
    }

    internal enum ReturnRewriteKind
    {
        DeclarationOnly,
        StripReturnExpressions,
        AddDefaultReturns
    }

    private sealed record DeclarationTarget(
        Document Document,
        TextSpan MethodSpan,
        IReadOnlyList<TextSpan> ReturnSpans,
        ReturnRewriteKind Kind,
        bool AddTerminalDefault,
        bool ConvertExpressionBodyToBlock,
        string ReturnTypeText);

    private sealed class ChangeReturnTypeRewriter : CSharpSyntaxRewriter
    {
        private readonly IReadOnlyList<DeclarationTarget> _targets;
        private readonly HashSet<MethodDeclarationSyntax> _methods;

        public ChangeReturnTypeRewriter(
            IReadOnlyList<DeclarationTarget> targets,
            IReadOnlyList<MethodDeclarationSyntax> methods)
        {
            _targets = targets;
            _methods = new HashSet<MethodDeclarationSyntax>(methods);
        }

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            var original = _methods.FirstOrDefault(m => m.Span == node.Span);
            if (original == null)
                return base.VisitMethodDeclaration(node);

            var target = _targets.FirstOrDefault(t => t.MethodSpan == original.Span);
            if (target == null)
                return base.VisitMethodDeclaration(node);

            var visited = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
            visited = visited.WithReturnType(CreateReturnTypeSyntax(target.ReturnTypeText, visited.ReturnType));

            var originalIsVoid = NonReturningMethodHelpers.IsVoidReturn(original.ReturnType);
            var newIsVoid = string.Equals(target.ReturnTypeText.Trim(), "void", StringComparison.Ordinal);
            var kind = target.Kind;
            if (kind == ReturnRewriteKind.DeclarationOnly && originalIsVoid && !newIsVoid)
                kind = ReturnRewriteKind.AddDefaultReturns;
            if (kind == ReturnRewriteKind.DeclarationOnly && !originalIsVoid && newIsVoid)
                kind = ReturnRewriteKind.StripReturnExpressions;

            if (kind == ReturnRewriteKind.AddDefaultReturns)
            {
                if (visited.ExpressionBody != null)
                    visited = ConvertExpressionBodyFromVoidToValue(visited, target.ReturnTypeText);
                else if (target.AddTerminalDefault || NeedsTerminalDefault(visited))
                    visited = AddTerminalDefaultReturn(visited, target.ReturnTypeText);
            }
            else if (kind == ReturnRewriteKind.StripReturnExpressions &&
                     visited.ExpressionBody != null)
            {
                visited = ConvertExpressionBodyFromValueToVoid(visited);
            }

            return visited;
        }

        public override SyntaxNode? VisitReturnStatement(ReturnStatementSyntax node)
        {
            var visited = (ReturnStatementSyntax)base.VisitReturnStatement(node)!;
            var target = _targets.FirstOrDefault(t => t.ReturnSpans.Any(span => span == node.Span));
            if (target == null)
                return visited;

            return target.Kind switch
            {
                ReturnRewriteKind.StripReturnExpressions => StripReturnExpression(visited),
                ReturnRewriteKind.AddDefaultReturns => AddDefaultReturnExpression(visited, target.ReturnTypeText),
                _ => visited
            };
        }
    }
}
