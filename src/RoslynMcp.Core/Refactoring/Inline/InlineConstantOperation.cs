using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Base;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Refactoring.Inline;

/// <summary>
/// Inlines a const field by replacing references with a formatted literal
/// and optionally removing the declaration. Optional <c>allFiles</c> walks
/// every C# document (or the optional single <c>sourceFile</c>) and inlines
/// every eligible const field, skipping ineligible constants rather than
/// throwing.
/// </summary>
public sealed class InlineConstantOperation : RefactoringOperationBase<InlineConstantParams>
{
    /// <summary>
    /// Creates a new inline constant operation.
    /// </summary>
    public InlineConstantOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(InlineConstantParams @params) => Validate(@params);

    /// <summary>
    /// Validates inline-constant parameters. Internal so tests can exercise
    /// input rules without loading a workspace.
    /// </summary>
    internal static void Validate(InlineConstantParams @params)
    {
        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.ConstantName) ||
                !string.IsNullOrWhiteSpace(@params.TypeName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with constantName, typeName, line, or column.");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.ConstantName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "constantName is required.");

        var sourceFile = @params.SourceFile!;
        var constantName = @params.ConstantName!;

        SourceFilePathHelpers.ValidateSourceFilePath(sourceFile);

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "Line number must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        if (!File.Exists(sourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {sourceFile}");

        if (!SyntaxIdentifierValidation.IsValidIdentifier(constantName))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, $"'{constantName}' is not a valid constant name.");

        if (@params.TypeName != null && string.IsNullOrWhiteSpace(@params.TypeName))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, "typeName must not be empty when provided.");
    }

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        InlineConstantParams @params,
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

        var declarator = FindConstantDeclarator(root, semanticModel, @params, cancellationToken);
        var fieldSymbol = semanticModel.GetDeclaredSymbol(declarator, cancellationToken) as IFieldSymbol
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not resolve constant symbol.");

        ValidateIsConstant(fieldSymbol);

        if (@params.RemoveConstant && IsPublicApiConstant(fieldSymbol))
        {
            throw new RefactoringException(
                ErrorCodes.PublicApiConstant,
                $"Removing public API constant '{fieldSymbol.Name}' would break ABI. Set removeConstant to false to inline references and keep the declaration.");
        }

        var literal = GetLiteralRepresentation(fieldSymbol, declarator, semanticModel, cancellationToken);
        var references = await FindReferenceLocationsAsync(fieldSymbol, declarator, document, cancellationToken);

        if (references.Any(r => r.InAttribute))
        {
            throw new RefactoringException(
                ErrorCodes.ConstantInAttribute,
                $"Constant '{fieldSymbol.Name}' is used in an attribute argument and cannot be inlined.");
        }

        foreach (var reference in references)
            DocumentEditableHelpers.ValidateDocumentIsEditable(reference.Document, Context.Workspace);

        var replaceable = references.Where(r => r.CanReplace).ToList();
        var remainingNonDeclaration = references.Count(r => !r.CanReplace);

        var removeConstant = @params.RemoveConstant && remainingNonDeclaration == 0;
        var newSolution = await ApplyInliningAsync(
            document,
            declarator,
            replaceable,
            literal,
            removeConstant,
            cancellationToken);

        if (@params.Preview)
        {
            return await CreatePreviewResultAsync(
                operationId,
                @params,
                document,
                newSolution,
                replaceable.Count,
                removeConstant,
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
                Name = @params.ConstantName!,
                FullyQualifiedName = fieldSymbol.ToDisplayString(),
                Kind = SymbolKindMapper.Map(fieldSymbol)
            },
            replaceable.Count,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>FormatDocumentOperation.ExecuteAllFilesAsync</c>
    /// / <c>MakeNonStaticOperation.ExecuteAllFilesAsync</c> /
    /// <c>MakeStaticOperation.ExecuteAllFilesAsync</c> /
    /// <c>EncapsulateFieldOperation.ExecuteAllFilesAsync</c>) and inlines
    /// every eligible const field <c>VariableDeclaratorSyntax</c> whose
    /// parent field is <c>const</c> (same kind filter as
    /// <see cref="FindConstantDeclarator"/> / <see cref="ValidateIsConstant"/>).
    /// Optional <c>sourceFile</c> limits via
    /// <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>. Attribute
    /// uses, public-API constants when <c>removeConstant</c> would apply,
    /// uneditable documents, missing literals, and otherwise ineligible
    /// constants are skipped rather than failing the walk. When a later
    /// rewrite conflicts with an earlier one, the later claim is skipped.
    /// When every constant is a no-op, succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        InlineConstantParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        var inlinedCountByDoc = new Dictionary<DocumentId, int>();
        var processedFields = new HashSet<IFieldSymbol>(SymbolEqualityComparer.Default);

        foreach (var document in allDocuments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!DocumentEditableHelpers.IsDocumentEditable(document, Context.Workspace))
                continue;

            while (true)
            {
                var currentDocument = currentSolution.GetDocument(document.Id);
                if (currentDocument == null || !DocumentEditableHelpers.IsDocumentEditable(currentDocument, Context.Workspace))
                    break;

                var root = await currentDocument.GetSyntaxRootAsync(cancellationToken);
                var semanticModel = await currentDocument.GetSemanticModelAsync(cancellationToken);
                if (root == null || semanticModel == null)
                    break;

                Solution? updated = null;
                foreach (var declarator in CollectConstDeclarators(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var fieldSymbol = semanticModel.GetDeclaredSymbol(declarator, cancellationToken) as IFieldSymbol;
                    if (fieldSymbol == null || !processedFields.Add(fieldSymbol))
                        continue;

                    try
                    {
                        updated = await TryInlineOneAsync(
                            currentDocument,
                            declarator,
                            @params.RemoveConstant,
                            cancellationToken);
                    }
                    catch (RefactoringException)
                    {
                        // Skip attribute / public-API+remove / uneditable /
                        // missing-literal / unsupported-use constants rather
                        // than failing the walk.
                        updated = null;
                    }

                    if (updated != null)
                        break;
                }

                if (updated == null)
                    break;

                currentSolution = updated;
                inlinedCountByDoc[document.Id] =
                    inlinedCountByDoc.GetValueOrDefault(document.Id) + 1;
            }
        }

        var documentsToCompare = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        var allPendingChanges = new List<PendingChange>();
        var anyChanged = false;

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
                var originalRoot = await originalDocument.GetSyntaxRootAsync(cancellationToken);
                var currentRoot = await currentDocument.GetSyntaxRootAsync(cancellationToken);
                if (originalRoot == null || currentRoot == null)
                    continue;

                var span = originalRoot.GetLocation().GetLineSpan();
                var inlinedCount = inlinedCountByDoc.GetValueOrDefault(document.Id);
                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = inlinedCount > 0
                        ? BuildAllFilesDescription(inlinedCount)
                        : "Update references of inlined constants",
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
    /// <paramref name="inlinedCount"/> constants.
    /// </summary>
    internal static string BuildAllFilesDescription(int inlinedCount) =>
        inlinedCount == 1
            ? "Inline constant"
            : $"Inline {inlinedCount} constants";

    /// <summary>
    /// Collects every const field <see cref="VariableDeclaratorSyntax"/> in
    /// <paramref name="root"/> whose parent field is <c>const</c> (same
    /// field-only filter as <see cref="FindConstantDeclarator"/>; locals
    /// and other non-field declarators stay excluded). Deterministic
    /// <c>SpanStart</c> then span-length order.
    /// </summary>
    internal static IReadOnlyList<VariableDeclaratorSyntax> CollectConstDeclarators(SyntaxNode root) =>
        root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(IsConstFieldDeclarator)
            .OrderBy(declarator => declarator.SpanStart)
            .ThenBy(declarator => declarator.Span.Length)
            .ToList();

    private static bool IsConstFieldDeclarator(VariableDeclaratorSyntax declarator) =>
        declarator.Parent?.Parent is FieldDeclarationSyntax field &&
        field.Modifiers.Any(SyntaxKind.ConstKeyword);

    private async Task<Solution?> TryInlineOneAsync(
        Document document,
        VariableDeclaratorSyntax declarator,
        bool removeConstantRequested,
        CancellationToken cancellationToken)
    {
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (semanticModel == null)
            return null;

        var fieldSymbol = semanticModel.GetDeclaredSymbol(declarator, cancellationToken) as IFieldSymbol;
        if (fieldSymbol == null || !fieldSymbol.IsConst)
            return null;

        if (removeConstantRequested && IsPublicApiConstant(fieldSymbol))
            return null;

        ExpressionSyntax literal;
        try
        {
            literal = GetLiteralRepresentation(fieldSymbol, declarator, semanticModel, cancellationToken);
        }
        catch (RefactoringException)
        {
            return null;
        }

        List<ConstantReference> references;
        try
        {
            references = await FindReferenceLocationsAsync(fieldSymbol, declarator, document, cancellationToken);
        }
        catch (RefactoringException)
        {
            return null;
        }

        if (references.Any(r => r.InAttribute))
            return null;

        if (references.Any(r => !DocumentEditableHelpers.IsDocumentEditable(r.Document, Context.Workspace)) ||
            !DocumentEditableHelpers.IsDocumentEditable(document, Context.Workspace))
        {
            return null;
        }

        var replaceable = references.Where(r => r.CanReplace).ToList();
        var remainingNonDeclaration = references.Count(r => !r.CanReplace);
        var removeConstant = removeConstantRequested && remainingNonDeclaration == 0;

        if (replaceable.Count == 0 && !removeConstant)
            return null;

        return await ApplyInliningAsync(
            document,
            declarator,
            replaceable,
            literal,
            removeConstant,
            cancellationToken);
    }


    /// <summary>
    /// Resolves the target const field. Omitted line/column keeps today's
    /// name + optional typeName path, including <c>SymbolAmbiguous</c> when
    /// several constants share the name. Column without line is not a
    /// source position: substituting each candidate's own start line would
    /// invent a new omitted-line FirstOrDefault across types — keep today's
    /// omitted-line path after the name/typeName filter. When line is set,
    /// picks the matching field whose identifier or declaration span covers
    /// that 1-based line (identifier preferred, then smallest covering
    /// declarator/field — same exclusive-end coverage as
    /// <c>EncapsulateFieldOperation.FindFieldDeclarator</c> /
    /// <see cref="SpanCoverage.SpanCoversLine(FileLinePositionSpan, int)"/>). When column is set with line, same
    /// covering-span rules as encapsulate_field (<c>SpanCoverage.SpanCoversColumn</c>,
    /// exclusive end). Nested types participate. Do not require the
    /// declaration to start on line — a split declaration may put the
    /// identifier on a continuation line. If line is set (with or without
    /// column) and nothing covers that position,
    /// <c>FieldNotFound</c> rather than falling back to first-match.
    /// <see cref="InlineConstantParams.TypeName"/> stays an additive filter.
    /// Locals and other non-field declarators stay excluded.
    /// </summary>
    internal static VariableDeclaratorSyntax FindConstantDeclarator(
        SyntaxNode root,
        SemanticModel? semanticModel,
        InlineConstantParams @params,
        CancellationToken cancellationToken)
    {
        var candidates = root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(v => NamesMatch(v.Identifier, @params.ConstantName!) && v.Parent?.Parent is FieldDeclarationSyntax)
            .ToList();

        if (!string.IsNullOrWhiteSpace(@params.TypeName))
        {
            candidates = candidates
                .Where(v => MatchesTypeName(semanticModel?.GetDeclaredSymbol(v, cancellationToken) as IFieldSymbol, @params.TypeName))
                .ToList();
        }

        // Column without line is not a source position: substituting each
        // candidate's own start line would match every equally-aligned
        // same-name constant and invent a new omitted-line FirstOrDefault.
        // Keep today's omitted-line path after the name/typeName filter.
        if (@params.Column.HasValue && !@params.Line.HasValue)
            return PickOmittedLineMatch(candidates, semanticModel, @params, cancellationToken);

        if (@params.Column.HasValue)
        {
            // Do not require the declaration to start on `line` — a split
            // field's identifier may live on a continuation line whose
            // declaration span still covers that column. Prefer the
            // identifier hit, then the smallest covering declarator or
            // field (nested over outer). Do not silently pick the first
            // when a covering node exists elsewhere — scan every
            // candidate. If nothing covers this position, keep today's
            // not-found rather than inventing a first-match.
            var covering = candidates
                .Where(declarator => FieldCoverage.FieldCoversColumn(declarator, @params.Line!.Value, @params.Column.Value))
                .OrderBy(declarator => FieldCoverage.IdentifierCoversColumn(declarator, @params.Line!.Value, @params.Column.Value) ? 0 : 1)
                .ThenBy(declarator => FieldCoverage.SmallestCoveringSpanLength(declarator, @params.Line!.Value, @params.Column.Value))
                .ToList();

            if (covering.Count == 0)
                throw FieldNotFound(@params);

            return covering[0];
        }

        if (!@params.Line.HasValue)
            return PickOmittedLineMatch(candidates, semanticModel, @params, cancellationToken);

        var lineCovering = candidates
            .Where(declarator => FieldCoverage.FieldCoversLine(declarator, @params.Line.Value))
            .OrderBy(declarator => FieldCoverage.IdentifierCoversLine(declarator, @params.Line.Value) ? 0 : 1)
            .ThenBy(declarator => FieldCoverage.SmallestCoveringSpanLength(declarator, @params.Line.Value))
            .ToList();

        if (lineCovering.Count == 0)
            throw FieldNotFound(@params);

        return lineCovering[0];
    }

    private static VariableDeclaratorSyntax PickOmittedLineMatch(
        List<VariableDeclaratorSyntax> candidates,
        SemanticModel? semanticModel,
        InlineConstantParams @params,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
            throw FieldNotFound(@params);

        if (candidates.Count > 1)
        {
            var types = candidates
                .Select(v => (semanticModel?.GetDeclaredSymbol(v, cancellationToken) as IFieldSymbol)?.ContainingType.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .ToList();
            throw new RefactoringException(
                ErrorCodes.SymbolAmbiguous,
                $"Multiple constants named '{@params.ConstantName}' found. Provide typeName. Options: {string.Join(", ", types)}");
        }

        return candidates[0];
    }

    private static RefactoringException FieldNotFound(InlineConstantParams @params) =>
        new(
            ErrorCodes.FieldNotFound,
            string.IsNullOrWhiteSpace(@params.TypeName)
                ? $"Constant '{@params.ConstantName}' not found."
                : $"Constant '{@params.ConstantName}' not found on type '{@params.TypeName}'.");

    private static bool MatchesTypeName(IFieldSymbol? field, string typeName)
    {
        if (field?.ContainingType == null)
            return false;

        var type = field.ContainingType;
        return type.Name == typeName
               || type.ToDisplayString() == typeName
               || type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == typeName
               || type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == "global::" + typeName;
    }

    private static void ValidateIsConstant(IFieldSymbol field)
    {
        if (field.IsConst)
            return;

        throw new RefactoringException(
            ErrorCodes.NotAConstant,
            $"Field '{field.Name}' is not a const or compile-time constant.");
    }

    private static bool IsPublicApiConstant(IFieldSymbol field)
    {
        for (ISymbol? current = field; current != null && current is not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
                return false;
        }

        return field.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal;
    }

    internal static ExpressionSyntax GetLiteralRepresentation(
        IFieldSymbol constant,
        VariableDeclaratorSyntax declarator,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (!TryGetConstantValue(constant, declarator, semanticModel, cancellationToken, out var value))
        {
            throw new RefactoringException(
                ErrorCodes.NotAConstant,
                $"Field '{constant.Name}' is not a const or compile-time constant.");
        }

        var type = constant.Type;
        if (value == null)
        {
            var declaredType = (declarator.Parent as VariableDeclarationSyntax)?.Type
                ?? throw new RefactoringException(
                    ErrorCodes.NotCompileTimeConstant,
                    $"Cannot inline constant of type {type}");
            return SyntaxFactory.CastExpression(
                declaredType.WithoutTrivia(),
                SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression));
        }

        return type.SpecialType switch
        {
            SpecialType.System_Int32 => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression,
                SyntaxFactory.Literal(System.Convert.ToInt32(value))),

            SpecialType.System_Int64 => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression,
                SyntaxFactory.Literal(System.Convert.ToInt64(value))),

            SpecialType.System_Single => CreateSingleLiteral(System.Convert.ToSingle(value)),

            SpecialType.System_Double => CreateDoubleLiteral(System.Convert.ToDouble(value)),

            SpecialType.System_Decimal => CreateDecimalLiteral(System.Convert.ToDecimal(value)),

            SpecialType.System_String => SyntaxFactory.LiteralExpression(
                SyntaxKind.StringLiteralExpression,
                SyntaxFactory.Literal((string)value)),

            SpecialType.System_Boolean => SyntaxFactory.LiteralExpression(
                System.Convert.ToBoolean(value) ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression),

            SpecialType.System_Char => SyntaxFactory.LiteralExpression(
                SyntaxKind.CharacterLiteralExpression,
                SyntaxFactory.Literal(System.Convert.ToChar(value))),

            _ => throw new RefactoringException(
                ErrorCodes.NotCompileTimeConstant,
                $"Cannot inline constant of type {type}")
        };
    }

    private static ExpressionSyntax CreateDoubleLiteral(double value)
    {
        // SyntaxFactory.Literal(double.NaN / ±Infinity) emits identifier-like token text
        // ("NaN", "Infinity", "-Infinity") that is not legal C# (#1985). Prefer the named members.
        if (double.IsNaN(value))
            return CreateFloatingMemberAccess(SyntaxKind.DoubleKeyword, "NaN");
        if (double.IsPositiveInfinity(value))
            return CreateFloatingMemberAccess(SyntaxKind.DoubleKeyword, "PositiveInfinity");
        if (double.IsNegativeInfinity(value))
            return CreateFloatingMemberAccess(SyntaxKind.DoubleKeyword, "NegativeInfinity");

        var token = SyntaxFactory.Literal(value);

        // SyntaxFactory.Literal(double) prints integral values with no decimal point, exponent or
        // suffix (2.0 -> "2", 1e10 -> "10000000000", -0.0 -> "-0"), which C# reparses as an int or
        // long literal: integer division, a different overload, CS0266, and a lost negative-zero sign
        // (#2224, #3423). Append ".0" so the pasted token is always a double and round-trips exactly.
        if (IsBareIntegerText(token.Text))
            token = SyntaxFactory.Literal(token.Text + ".0", value);

        return SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, token);
    }

    private static ExpressionSyntax CreateSingleLiteral(float value)
    {
        // Same non-finite issue as double: Literal(float.NaN / ±Infinity) emits "NaNF" /
        // "InfinityF" / "-InfinityF", which are not legal C# tokens (#1985).
        if (float.IsNaN(value))
            return CreateFloatingMemberAccess(SyntaxKind.FloatKeyword, "NaN");
        if (float.IsPositiveInfinity(value))
            return CreateFloatingMemberAccess(SyntaxKind.FloatKeyword, "PositiveInfinity");
        if (float.IsNegativeInfinity(value))
            return CreateFloatingMemberAccess(SyntaxKind.FloatKeyword, "NegativeInfinity");

        return SyntaxFactory.LiteralExpression(
            SyntaxKind.NumericLiteralExpression,
            SyntaxFactory.Literal(value));
    }

    private static MemberAccessExpressionSyntax CreateFloatingMemberAccess(
        SyntaxKind typeKeyword,
        string memberName)
    {
        return SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.PredefinedType(SyntaxFactory.Token(typeKeyword)),
            SyntaxFactory.IdentifierName(memberName));
    }

    private static bool IsBareIntegerText(string text)
    {
        var start = text.StartsWith('-') ? 1 : 0;
        if (text.Length == start)
            return false;

        for (var i = start; i < text.Length; i++)
        {
            if (!char.IsAsciiDigit(text[i]))
                return false;
        }

        return true;
    }

    private static LiteralExpressionSyntax CreateDecimalLiteral(decimal value)
    {
        var token = SyntaxFactory.Literal(value);

        // decimal.ToString never prints a sign for zero, so SyntaxFactory.Literal(-0.00m)
        // yields "0.00M" and silently drops the sign bit (#3423). Keep it explicit.
        if (value == 0m && decimal.IsNegative(value) && !token.Text.StartsWith('-'))
            token = SyntaxFactory.Literal("-" + token.Text, value);

        return SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, token);
    }

    private static bool TryGetConstantValue(
        IFieldSymbol field,
        VariableDeclaratorSyntax declarator,
        SemanticModel semanticModel,
        CancellationToken cancellationToken,
        out object? value)
    {
        if (field.HasConstantValue)
        {
            value = field.ConstantValue;
            return true;
        }

        if (declarator.Initializer != null)
        {
            var constant = semanticModel.GetConstantValue(declarator.Initializer.Value, cancellationToken);
            if (constant.HasValue)
            {
                value = constant.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private async Task<List<ConstantReference>> FindReferenceLocationsAsync(
        IFieldSymbol fieldSymbol,
        VariableDeclaratorSyntax declarator,
        Document declaringDocument,
        CancellationToken cancellationToken)
    {
        var references = await SymbolFinder.FindReferencesAsync(
            fieldSymbol,
            declaringDocument.Project.Solution,
            cancellationToken);

        var results = new List<ConstantReference>();
        var declarationSpan = declarator.Identifier.Span;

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

                var node = root.FindNode(location.Location.SourceSpan, getInnermostNodeForTie: true);
                if (document.Id == declaringDocument.Id &&
                    (declarationSpan.Contains(location.Location.SourceSpan) ||
                     location.Location.SourceSpan.Contains(declarationSpan) ||
                     node.AncestorsAndSelf().OfType<VariableDeclaratorSyntax>()
                         .Any(v => v.Identifier.Span == declarationSpan)))
                {
                    continue;
                }

                // A SuppressMessage Target documentation-ID literal only names the constant (#3383).
                if (Signature.SignatureReferenceHelpers.IsSuppressionTargetLiteral(node))
                    continue;

                if (IsInAttribute(node))
                {
                    results.Add(new ConstantReference(document, location.Location.SourceSpan, CanReplace: false, InAttribute: true));
                    continue;
                }

                if (MethodSymbolHelpers.IsInNameof(node))
                {
                    results.Add(new ConstantReference(document, location.Location.SourceSpan, CanReplace: false, InAttribute: false));
                    continue;
                }

                var expression = FindReplaceableExpression(node, location.Location.SourceSpan);
                if (expression == null)
                {
                    throw new RefactoringException(
                        ErrorCodes.InvalidSelection,
                        $"Constant '{fieldSymbol.Name}' is used in an unsupported target and cannot be inlined.");
                }

                results.Add(new ConstantReference(document, expression.Span, CanReplace: true, InAttribute: false));
            }
        }

        return results;
    }

    private static bool IsInAttribute(SyntaxNode node) =>
        node.AncestorsAndSelf().Any(n => n is AttributeSyntax or AttributeArgumentSyntax);


    private static ExpressionSyntax? FindReplaceableExpression(SyntaxNode node, TextSpan referenceSpan)
    {
        var name = node.AncestorsAndSelf().FirstOrDefault(n =>
            n is IdentifierNameSyntax or GenericNameSyntax);
        if (name == null)
            return null;

        if (name.Parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Name == name)
            return memberAccess;

        if (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name)
            return qualified;

        if (name.Parent is MemberBindingExpressionSyntax)
            return null;

        if (name is ExpressionSyntax expression &&
            (name.Span.Contains(referenceSpan) || referenceSpan.Contains(name.Span)))
        {
            return expression;
        }

        return null;
    }

    private static async Task<Solution> ApplyInliningAsync(
        Document declaringDocument,
        VariableDeclaratorSyntax declarator,
        IReadOnlyList<ConstantReference> replaceable,
        ExpressionSyntax literal,
        bool removeConstant,
        CancellationToken cancellationToken)
    {
        var solution = declaringDocument.Project.Solution;

        // Fresh instance per apply. A static annotation is shared across
        // calls; when the declaration is kept (nameof / other
        // non-replaceable refs) the mark stays on the tree and a later
        // same-named const in the same file can hit multi-annotated →
        // name fallback → SymbolAmbiguous. Same instance-not-kind
        // matching as encapsulate_field / simplify_name.
        var targetAnnotation = new SyntaxAnnotation("RoslynMcp.InlineConstant.Target");

        var declaringRoot = await declaringDocument.GetSyntaxRootAsync(cancellationToken)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        var currentDeclarator = RematchDeclarator(declaringRoot, declarator)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Constant declaration disappeared.");
        declaringRoot = declaringRoot.ReplaceNode(
            currentDeclarator,
            currentDeclarator.WithAdditionalAnnotations(targetAnnotation));
        solution = declaringDocument.WithSyntaxRoot(declaringRoot).Project.Solution;

        var documentsToRewrite = replaceable.Select(r => r.Document.Id).ToHashSet();
        if (removeConstant)
            documentsToRewrite.Add(declaringDocument.Id);

        foreach (var documentId in documentsToRewrite)
        {
            var document = solution.GetDocument(documentId)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Document disappeared from solution.");
            var root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

            var spans = replaceable
                .Where(r => r.Document.Id == documentId)
                .Select(r => r.Span)
                .ToHashSet();
            var targets = spans.Count == 0
                ? new List<ExpressionSyntax>()
                : root.DescendantNodes()
                    .OfType<ExpressionSyntax>()
                    .Where(expr => spans.Contains(expr.Span))
                    .ToList();

            if (targets.Count > 0)
            {
                var rewriter = new InlineConstantRewriter(targets, literal);
                root = rewriter.Visit(root)
                    ?? throw new RefactoringException(ErrorCodes.RoslynError, "Failed to rewrite constant references.");
            }

            if (removeConstant && documentId == declaringDocument.Id)
                root = RemoveAnnotatedConstant(root, declarator.Identifier.ValueText, targetAnnotation);

            solution = document.WithSyntaxRoot(root).Project.Solution;
        }

        return await StripTargetAnnotationAsync(
            solution,
            declaringDocument.Id,
            targetAnnotation,
            cancellationToken);
    }

    private static VariableDeclaratorSyntax? RematchDeclarator(SyntaxNode root, VariableDeclaratorSyntax original)
    {
        return root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .FirstOrDefault(v => v.Span == original.Span && v.Identifier.Text == original.Identifier.Text);
    }

    private static SyntaxNode RemoveAnnotatedConstant(
        SyntaxNode root,
        string constantName,
        SyntaxAnnotation targetAnnotation)
    {
        var annotated = root.GetAnnotatedNodes(targetAnnotation)
            .OfType<VariableDeclaratorSyntax>()
            .ToList();

        var declarator = annotated.Count == 1
            ? annotated[0]
            : root.DescendantNodes()
                .OfType<VariableDeclaratorSyntax>()
                .Where(v => NamesMatch(v.Identifier, constantName) && v.Parent?.Parent is FieldDeclarationSyntax)
                .ToList() switch
            {
                { Count: 1 } list => list[0],
                _ => throw new RefactoringException(
                    ErrorCodes.SymbolAmbiguous,
                    $"Could not uniquely identify constant '{constantName}' to remove after inlining. Provide typeName.")
            };

        if (declarator.Parent is VariableDeclarationSyntax declaration &&
            declaration.Parent is FieldDeclarationSyntax field)
        {
            if (declaration.Variables.Count == 1)
                return root.RemoveNode(field, SyntaxRemoveOptions.KeepDirectives) ?? root;

            return root.RemoveNode(declarator, SyntaxRemoveOptions.KeepNoTrivia) ?? root;
        }

        return root.RemoveNode(declarator, SyntaxRemoveOptions.KeepNoTrivia) ?? root;
    }

    /// <summary>
    /// Drops leftover target annotations when the declaration is kept
    /// (nameof / other non-replaceable refs) so a later bulk apply in
    /// the same file cannot see a stale mark.
    /// </summary>
    private static async Task<Solution> StripTargetAnnotationAsync(
        Solution solution,
        DocumentId declaringDocumentId,
        SyntaxAnnotation targetAnnotation,
        CancellationToken cancellationToken)
    {
        var document = solution.GetDocument(declaringDocumentId);
        if (document == null)
            return solution;

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        if (root == null)
            return solution;

        var leftover = root.GetAnnotatedNodes(targetAnnotation).ToList();
        if (leftover.Count == 0)
            return solution;

        root = root.ReplaceNodes(leftover, (original, _) => original.WithoutAnnotations(targetAnnotation));
        return document.WithSyntaxRoot(root).Project.Solution;
    }

    private static async Task<RefactoringResult> CreatePreviewResultAsync(
        Guid operationId,
        InlineConstantParams @params,
        Document originalDocument,
        Solution newSolution,
        int usageCount,
        bool removeConstant,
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
                    Description = $"Inline constant '{@params.ConstantName}' ({usageCount} usage(s)" +
                                  (removeConstant ? ", constant removed" : "") + ")",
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
                Description = $"Inline constant '{@params.ConstantName}' ({usageCount} usage(s))",
                BeforeSnippet = null,
                AfterSnippet = null
            });
        }

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    private sealed record ConstantReference(
        Document Document,
        TextSpan Span,
        bool CanReplace,
        bool InAttribute);

    private static bool NamesMatch(SyntaxToken identifier, string constantName)
    {
        return identifier.ValueText == SyntaxIdentifierValidation.NormalizeIdentifier(constantName);
    }

    private sealed class InlineConstantRewriter : CSharpSyntaxRewriter
    {
        private readonly HashSet<ExpressionSyntax> _targets;
        private readonly ExpressionSyntax _literal;

        public InlineConstantRewriter(
            IReadOnlyList<ExpressionSyntax> targets,
            ExpressionSyntax literal)
        {
            _targets = new HashSet<ExpressionSyntax>(targets);
            _literal = literal;
        }

        public override SyntaxNode? Visit(SyntaxNode? node)
        {
            if (node is ExpressionSyntax expression && _targets.Contains(expression))
                return AdaptReplacement(_literal, expression).WithTriviaFrom(expression);

            return base.Visit(node);
        }
    }

    private static ExpressionSyntax AdaptReplacement(
        ExpressionSyntax literal,
        ExpressionSyntax original)
    {
        var replacement = literal;
        if (NeedsReceiverParentheses(replacement, original))
            replacement = SyntaxFactory.ParenthesizedExpression(replacement);

        return replacement;
    }

    private static bool NeedsReceiverParentheses(ExpressionSyntax replacement, ExpressionSyntax original)
    {
        if (!IsNegativeNumeric(replacement))
            return false;

        // `x-X switch { ... }` or `x-X * 2` with a negative literal would print `x--1 ...`, gluing the
        // literal's sign onto a preceding `-` with no whitespace between them (reparses as a decrement).
        if (GluesToPrecedingMinus(original))
            return true;

        return original.Parent switch
        {
            // `-1 switch { ... }` already parses as `(-1) switch`, but keep the governing expression
            // explicitly grouped as `(-1) switch` so it never depends on the surrounding tokens.
            SwitchExpressionSyntax switchExpression => switchExpression.GoverningExpression == original,
            MemberAccessExpressionSyntax memberAccess => memberAccess.Expression == original,
            ElementAccessExpressionSyntax elementAccess => elementAccess.Expression == original,
            ConditionalAccessExpressionSyntax conditional => conditional.Expression == original,
            // `-X` or `a-X` with a negative literal would print `--5` / `a--5`, which reparses as a decrement.
            PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.UnaryMinusExpression) =>
                prefix.Operand == original,
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.SubtractExpression) =>
                binary.Right == original,
            // `(Color)X` with a negative literal would print `(Color)-1`, which parses as `Color - 1`.
            CastExpressionSyntax cast => cast.Expression == original,
            // `X!.ToString()` with a negative literal would print `-0.00M!.ToString()`, so unary minus
            // binds to the string result (CS0023); keep the literal grouped as `(-0.00M)!`.
            PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) =>
                postfix.Operand == original,
            _ => false
        };
    }

    private static bool GluesToPrecedingMinus(ExpressionSyntax original)
    {
        if (original.HasLeadingTrivia)
            return false;

        var previous = original.GetFirstToken().GetPreviousToken();
        return !previous.HasTrailingTrivia &&
            (previous.IsKind(SyntaxKind.MinusToken) || previous.IsKind(SyntaxKind.MinusMinusToken));
    }

    private static bool IsNegativeNumeric(ExpressionSyntax expression)
    {
        if (expression is PrefixUnaryExpressionSyntax prefix &&
            prefix.IsKind(SyntaxKind.UnaryMinusExpression))
        {
            return true;
        }

        if (expression is not LiteralExpressionSyntax literal)
            return false;

        return literal.Token.Value switch
        {
            int value => value < 0,
            long value => value < 0,
            // IsNegative (not `< 0`) so negative zero (-0F, -0) is treated as negative too.
            float value => float.IsNegative(value),
            double value => double.IsNegative(value),
            decimal value => decimal.IsNegative(value),
            _ => false
        };
    }
}
