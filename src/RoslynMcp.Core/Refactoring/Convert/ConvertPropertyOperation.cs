using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Base;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Refactoring.Convert;

/// <summary>
/// Converts properties between auto-property and full-property forms.
/// </summary>
public sealed class ConvertPropertyOperation : RefactoringOperationBase<ConvertPropertyParams>
{
    /// <inheritdoc />
    public ConvertPropertyOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(ConvertPropertyParams @params) => Validate(@params);

    /// <summary>
    /// Validates convert-property parameters. Internal so tests can
    /// exercise input rules without loading a workspace.
    /// </summary>
    internal static void Validate(ConvertPropertyParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.Direction))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "direction is required.");

        if (!Enum.TryParse<ConversionDirection>(@params.Direction, ignoreCase: true, out var dir) ||
            (dir != ConversionDirection.ToAutoProperty && dir != ConversionDirection.ToFullProperty))
        {
            throw new RefactoringException(ErrorCodes.CannotConvert,
                "direction must be 'ToAutoProperty' or 'ToFullProperty'.");
        }

        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.PropertyName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with propertyName, line, or column.");
            }

            // When processing all files, sourceFile is optional; validate path
            // shape only (filter throws SourceFileNotFound / SourceNotInWorkspace).
            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

        if (!@params.Line.HasValue && string.IsNullOrWhiteSpace(@params.PropertyName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "Either propertyName or line must be provided.");

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "Line number must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        if (!File.Exists(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");
    }

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        ConvertPropertyParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        var document = GetDocumentOrThrow(@params.SourceFile!);
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);

        if (root == null || semanticModel == null)
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

        var direction = Enum.Parse<ConversionDirection>(@params.Direction, ignoreCase: true);

        var property = FindProperty(root, @params.PropertyName, @params.Line, @params.Column);
        if (property == null)
        {
            var location = @params.Column.HasValue
                ? $"{@params.PropertyName ?? $"at line {@params.Line}"}, column {@params.Column.Value}"
                : @params.PropertyName ?? $"at line {@params.Line}";
            throw new RefactoringException(ErrorCodes.SymbolNotFound,
                $"Property '{location}' not found.");
        }

        SyntaxNode newRoot;
        string beforeSnippet;
        string afterSnippet;

        if (direction == ConversionDirection.ToFullProperty)
        {
            (newRoot, beforeSnippet, afterSnippet) = ConvertToFullProperty(root, property, semanticModel);
        }
        else
        {
            // In an interface, bodiless accessors declare an abstract member, not an auto-property, so
            // the default implementation would vanish and every implementer would fail with CS0535 (#3197).
            if (property.Parent is InterfaceDeclarationSyntax && !property.Modifiers.Any(SyntaxKind.StaticKeyword))
            {
                throw new RefactoringException(ErrorCodes.CannotConvert,
                    $"Cannot convert '{property.Identifier.ValueText}' to an auto-property: in an interface, " +
                    "accessors without bodies declare an abstract member and would drop the default implementation.");
            }

            (newRoot, beforeSnippet, afterSnippet) = ConvertToAutoProperty(root, property, semanticModel);
        }

        if (@params.Preview)
        {
            var pendingChanges = new List<PendingChange>
            {
                new()
                {
                    File = @params.SourceFile!,
                    ChangeType = ChangeKind.Modify,
                    Description = $"Convert property to {direction}",
                    BeforeSnippet = beforeSnippet,
                    AfterSnippet = afterSnippet
                }
            };
            return RefactoringResult.PreviewResult(operationId, pendingChanges);
        }

        var newDocument = document.WithSyntaxRoot(newRoot);
        var commitResult = await CommitChangesAsync(newDocument.Project.Solution, cancellationToken);

        return RefactoringResult.Succeeded(operationId,
            new FileChanges { FilesModified = commitResult.FilesModified, FilesCreated = commitResult.FilesCreated, FilesDeleted = commitResult.FilesDeleted },
            new Contracts.Models.SymbolInfo { Name = property.Identifier.Text, FullyQualifiedName = property.Identifier.Text, Kind = Contracts.Enums.SymbolKind.Property },
            0, 0);
    }

    /// <summary>
    /// Converts every distinct eligible property in every C# document
    /// (same document filter as <c>FormatDocumentOperation.ExecuteAllFilesAsync</c>
    /// / <c>InvertIfOperation.ExecuteAllFilesAsync</c> /
    /// <c>ConvertToPatternMatchingOperation.ExecuteAllFilesAsync</c>:
    /// <c>FilePath</c> ends with <c>.cs</c>). Optional <c>sourceFile</c>
    /// limits the walk via
    /// <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>
    /// (default path; same as FormatDocument / SortUsings / AddMissingUsings /
    /// RemoveUnusedUsings / simplify_name / add_braces / remove_braces /
    /// convert_expression_body / invert_if / convert_foreach_linq). Missing-accessors,
    /// already-auto, already-full, and otherwise ineligible properties or documents
    /// whose text is unchanged are skipped. When every file is a no-op, succeeds
    /// with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        ConvertPropertyParams @params,
        CancellationToken cancellationToken)
    {
        var direction = Enum.Parse<ConversionDirection>(@params.Direction, ignoreCase: true);
        var currentSolution = Context.Solution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(currentSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
        {
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);
        }

        var allPendingChanges = new List<PendingChange>();
        var anyChanged = false;

        foreach (var document in allDocuments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var currentDocument = currentSolution.GetDocument(document.Id) ?? document;
            if (currentDocument is SourceGeneratedDocument)
                continue;

            var root = await currentDocument.GetSyntaxRootAsync(cancellationToken);
            if (root == null)
                continue;

            var allFilesModel = await currentDocument.GetSemanticModelAsync(cancellationToken);
            var newRoot = ConvertAllProperties(root, direction, out var convertedCount, allFilesModel);
            if (convertedCount == 0)
                continue;

            var newDocument = currentDocument.WithSyntaxRoot(newRoot);
            var beforeText = await currentDocument.GetTextAsync(cancellationToken);
            var afterText = await newDocument.GetTextAsync(cancellationToken);
            if (beforeText.ContentEquals(afterText))
                continue;

            if (@params.Preview)
            {
                var span = root.GetLocation().GetLineSpan();
                allPendingChanges.Add(new PendingChange
                {
                    File = currentDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = BuildAllFilesDescription(direction, convertedCount),
                    BeforeSnippet = root.NormalizeWhitespace().ToFullString().Trim(),
                    AfterSnippet = newRoot.NormalizeWhitespace().ToFullString().Trim(),
                    StartLine = span.StartLinePosition.Line + 1,
                    EndLine = span.EndLinePosition.Line + 1
                });
                continue;
            }

            currentSolution = newDocument.Project.Solution;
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

    private static readonly SyntaxAnnotation InitializedBackingFieldAnnotation = new("ConvertProperty.InitializedBackingField");
    private static readonly SyntaxAnnotation CollidingBackingFieldAnnotation = new("ConvertProperty.CollidingBackingField");

    internal static string BuildAllFilesDescription(ConversionDirection direction, int convertedCount) =>
        convertedCount == 1
            ? $"Convert property to {direction}"
            : $"Convert {convertedCount} properties to {direction}";

    /// <summary>
    /// Collects every distinct eligible property in <paramref name="root"/>
    /// using the same missing-accessors / already-auto / already-full
    /// eligibility as the single-site helpers (skip, not throw), plus
    /// allFiles-only skips for interface and abstract properties that
    /// cannot legally own a generated backing field or accessor bodies.
    /// </summary>
    internal static IReadOnlyList<PropertyDeclarationSyntax> CollectEligibleProperties(
        SyntaxNode root,
        ConversionDirection direction) =>
        root.DescendantNodes()
            .OfType<PropertyDeclarationSyntax>()
            .Where(property => IsEligibleForAllFiles(property, direction))
            .ToList();

    /// <summary>
    /// Converts every eligible property once in a single rewrite pass.
    /// Nested types are rewritten first. <see cref="ConversionDirection.ToFullProperty"/>
    /// inserts a backing field immediately before each converted auto-property
    /// so field insertion indices stay correct.
    /// </summary>
    internal static SyntaxNode ConvertAllProperties(
        SyntaxNode root,
        ConversionDirection direction,
        out int convertedCount,
        SemanticModel? semanticModel = null)
    {
        if (direction == ConversionDirection.ToAutoProperty)
        {
            // Mark properties over an initialized backing field (any partial part) up front, while the nodes are
            // still in the semantic model's tree; the rewriter then skips them (#3281).
            var blocked = root.DescendantNodes()
                .OfType<PropertyDeclarationSyntax>()
                .Where(p => TryGetInitializedBackingField(p, semanticModel, out _)
                    || TryGetIncompatibleAutoPropertyBackingField(p, semanticModel, out _))
                .ToList();
            if (blocked.Count > 0)
                root = root.ReplaceNodes(blocked, (_, rewritten) => rewritten.WithAdditionalAnnotations(InitializedBackingFieldAnnotation));
        }
        else if (direction == ConversionDirection.ToFullProperty)
        {
            // Mark a colliding generated backing-field name (any partial part, any file)
            // up front, while the nodes are still in the semantic model's tree; the
            // rewriter then skips them via TryBuildFullProperty (#1125).
            var blocked = root.DescendantNodes()
                .OfType<PropertyDeclarationSyntax>()
                .Where(p => HasBackingFieldNameCollision(p, semanticModel, out _))
                .ToList();
            if (blocked.Count > 0)
                root = root.ReplaceNodes(blocked, (_, rewritten) => rewritten.WithAdditionalAnnotations(CollidingBackingFieldAnnotation));
        }

        var rewriter = new ConvertPropertyRewriter(direction);
        var rewritten = rewriter.Visit(root);
        convertedCount = rewriter.ConvertedCount;
        return rewritten ?? root;
    }

    private static bool IsEligibleForAllFiles(PropertyDeclarationSyntax property, ConversionDirection direction) =>
        CanOwnGeneratedMembers(property) &&
        (direction == ConversionDirection.ToFullProperty
            ? CanConvertToFullProperty(property)
            : CanConvertToAutoProperty(property));

    /// <summary>
    /// Interface and abstract properties cannot legally receive a private
    /// backing field or accessor bodies. allFiles skips them; single-site
    /// conversion is unchanged.
    /// </summary>
    private static bool CanOwnGeneratedMembers(PropertyDeclarationSyntax property) =>
        property.Parent is not InterfaceDeclarationSyntax &&
        !property.Modifiers.Any(SyntaxKind.AbstractKeyword);

    private static bool CanConvertToFullProperty(PropertyDeclarationSyntax property) =>
        property.AccessorList != null && IsAutoProperty(property);

    private static bool CanConvertToAutoProperty(PropertyDeclarationSyntax property) =>
        property.AccessorList != null && !IsAutoProperty(property);

    private static bool IsAutoProperty(PropertyDeclarationSyntax property) =>
        property.AccessorList!.Accessors.All(a => a.Body == null && a.ExpressionBody == null);

    private static (SyntaxNode newRoot, string before, string after) ConvertToFullProperty(
        SyntaxNode root, PropertyDeclarationSyntax property, SemanticModel? semanticModel)
    {
        // Collision must be reported as itself, not as "already a full property" (#1125).
        // Uses the semantic type so a _age in another partial part is seen too.
        if (HasBackingFieldNameCollision(property, semanticModel, out var colliding))
        {
            throw new RefactoringException(
                ErrorCodes.CannotConvert,
                $"Cannot convert to a full property: a member named '{colliding}' already exists.");
        }

        if (!TryBuildFullProperty(property, out var backingField, out var newProperty, out var before, out var after))
        {
            if (property.AccessorList == null)
                throw new RefactoringException(ErrorCodes.CannotConvert, "Property does not have accessors.");

            throw new RefactoringException(ErrorCodes.CannotConvert, "Property is already a full property.");
        }

        // Insert backing field before the property
        var parent = property.Parent;
        if (parent is TypeDeclarationSyntax typeDecl)
        {
            var propertyIndex = typeDecl.Members.IndexOf(property);
            var (fieldWithTrivia, propertyWithTrivia) = WithFullPropertyTrivia(
                backingField, newProperty, property);
            var newMembers = typeDecl.Members
                .Insert(propertyIndex, fieldWithTrivia);
            var newTypeDecl = typeDecl.WithMembers(newMembers);

            // Now replace the original property (which shifted by 1) with the new full property
            var shiftedProperty = newTypeDecl.Members[propertyIndex + 1] as PropertyDeclarationSyntax;
            if (shiftedProperty != null)
            {
                newTypeDecl = (TypeDeclarationSyntax)newTypeDecl.ReplaceNode(shiftedProperty, propertyWithTrivia);
            }

            after = fieldWithTrivia.ToFullString() + propertyWithTrivia.ToFullString();
            return (root.ReplaceNode(typeDecl, newTypeDecl), before, after);
        }

        // Fallback: just replace the property
        var (_, fallbackProperty) = WithFullPropertyTrivia(backingField, newProperty, property);
        after = fallbackProperty.ToFullString();
        return (root.ReplaceNode(property, fallbackProperty), before, after);
    }

    private static (SyntaxNode newRoot, string before, string after) ConvertToAutoProperty(
        SyntaxNode root, PropertyDeclarationSyntax property, SemanticModel semanticModel)
    {
        if (!TryBuildAutoProperty(property, out var newProperty, out var before, out var after))
        {
            if (property.AccessorList == null)
                throw new RefactoringException(ErrorCodes.CannotConvert, "Property does not have accessors.");

            throw new RefactoringException(ErrorCodes.CannotConvert, "Property is already an auto-property.");
        }

        if (TryGetInitializedBackingField(property, semanticModel, out var fieldName))
        {
            throw new RefactoringException(
                ErrorCodes.CannotConvert,
                $"Backing field '{fieldName}' has an initializer; the auto-property would start at its default value instead.");
        }

        if (TryGetIncompatibleAutoPropertyBackingField(property, semanticModel, out var incompatibleMessage))
        {
            throw new RefactoringException(ErrorCodes.CannotConvert, incompatibleMessage);
        }

        var autoWithTrivia = WithAutoPropertyTrivia(newProperty, property);
        after = autoWithTrivia.ToFullString();
        return (root.ReplaceNode(property, autoWithTrivia), before, after);
    }

    /// <summary>
    /// True when ToAutoProperty would change storage or memory semantics of the
    /// field the getter returns or the setter assigns: a static/instance mismatch
    /// (#3199), a <c>volatile</c> field, or a <c>[ThreadStatic]</c> field.
    /// Requires a semantic model bound to the property's tree.
    /// </summary>
    internal static bool TryGetIncompatibleAutoPropertyBackingField(
        PropertyDeclarationSyntax property,
        SemanticModel? semanticModel,
        out string message)
    {
        message = string.Empty;
        if (semanticModel == null || !TryGetBackingField(property, semanticModel, out var field))
            return false;
        if (semanticModel.GetDeclaredSymbol(property) is not IPropertySymbol propertySymbol)
            return false;

        if (field.IsStatic != propertySymbol.IsStatic)
        {
            message = field.IsStatic
                ? $"Backing field '{field.Name}' is static but property '{propertySymbol.Name}' is instance; converting to an auto-property would change shared storage to per-instance storage."
                : $"Backing field '{field.Name}' is instance but property '{propertySymbol.Name}' is static; converting to an auto-property would change per-instance storage to shared storage.";
            return true;
        }

        if (field.IsVolatile)
        {
            message = $"Backing field '{field.Name}' is volatile; converting to an auto-property would drop volatile memory semantics.";
            return true;
        }

        if (HasThreadStaticAttribute(field))
        {
            message = $"Backing field '{field.Name}' is [ThreadStatic]; converting to an auto-property would drop thread-local storage.";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves the field returned by a trivial getter or assigned by a trivial
    /// setter (<c>return _f;</c>, <c>=> this._f</c>, <c>set { _f = value; }</c>,
    /// parentheses and <c>!</c> allowed). <c>this._f</c> on a static field binds
    /// as CS0176 (Symbol is null), so CandidateSymbols and the member-access name
    /// are consulted as well.
    /// </summary>
    internal static bool TryGetBackingField(
        PropertyDeclarationSyntax property,
        SemanticModel semanticModel,
        out IFieldSymbol field)
    {
        field = null!;
        if (property.SyntaxTree != semanticModel.SyntaxTree)
            return false;

        return TryResolveFieldExpression(GetTrivialGetterExpression(property), property, semanticModel, out field)
            || TryResolveFieldExpression(GetTrivialSetterAssignmentTarget(property), property, semanticModel, out field);
    }

    private static bool TryResolveFieldExpression(
        ExpressionSyntax? expression,
        PropertyDeclarationSyntax property,
        SemanticModel semanticModel,
        out IFieldSymbol field)
    {
        field = null!;
        if (expression == null)
            return false;

        var info = semanticModel.GetSymbolInfo(expression);
        if (info.Symbol is IFieldSymbol resolved)
        {
            field = resolved;
            return true;
        }

        // this._total on a static field: CS0176 leaves Symbol null.
        foreach (var candidate in info.CandidateSymbols)
        {
            if (candidate is IFieldSymbol candidateField)
            {
                field = candidateField;
                return true;
            }
        }

        var name = expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax member } => member.Identifier.ValueText,
            _ => null
        };
        if (name == null)
            return false;

        var containing = semanticModel.GetDeclaredSymbol(property)?.ContainingType;
        var matches = containing?.GetMembers(name).OfType<IFieldSymbol>().ToList();
        if (matches is { Count: 1 })
        {
            field = matches[0];
            return true;
        }

        return false;
    }

    private static bool HasThreadStaticAttribute(IFieldSymbol field) =>
        field.GetAttributes().Any(attribute =>
            attribute.AttributeClass is { Name: "ThreadStaticAttribute", ContainingNamespace.Name: "System" });

    private static ExpressionSyntax? GetTrivialGetterExpression(PropertyDeclarationSyntax property)
    {
        if (property.AccessorList == null)
            return null;

        var getter = property.AccessorList.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        var returned = getter?.ExpressionBody?.Expression
            ?? (getter?.Body?.Statements is [ReturnStatementSyntax { Expression: { } expression }] ? expression : null);
        // Look past parentheses and the null-forgiving operator: (_p), _n!, (S._s)!.
        while (returned is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
        {
            returned = returned is ParenthesizedExpressionSyntax parenthesized
                ? parenthesized.Expression
                : ((PostfixUnaryExpressionSyntax)returned).Operand;
        }

        return returned;
    }

    private static ExpressionSyntax? GetTrivialSetterAssignmentTarget(PropertyDeclarationSyntax property)
    {
        if (property.AccessorList == null)
            return null;

        var setter = property.AccessorList.Accessors.FirstOrDefault(a =>
            a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration));
        var assigned = setter?.ExpressionBody?.Expression
            ?? (setter?.Body?.Statements is [ExpressionStatementSyntax { Expression: { } expression }] ? expression : null);

        if (assigned is not AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } assignment)
            return null;
        if (assignment.Right is not IdentifierNameSyntax { Identifier.ValueText: "value" })
            return null;

        var left = assignment.Left;
        while (left is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
        {
            left = left is ParenthesizedExpressionSyntax parenthesized
                ? parenthesized.Expression
                : ((PostfixUnaryExpressionSyntax)left).Operand;
        }

        return left;
    }

    /// <summary>
    /// True when the getter returns a field that has an initializer (<c>private int _retries = 3;</c> +
    /// <c>get { return _retries; }</c>), looking past parentheses and <c>!</c>. The generated auto-property has no
    /// initializer, so converting would silently reset the property to <c>default</c> (#3281). With a semantic model
    /// the returned field is resolved (<c>_x</c>, <c>this._x</c>, <c>S._s</c>, inherited fields) and its own
    /// declarator is checked wherever it is declared (any partial part, any file, a base class); without one
    /// (or when the property is not in it) only simple / <c>this.</c> names in the property's own type declaration
    /// are matched.
    /// </summary>
    internal static bool TryGetInitializedBackingField(
        PropertyDeclarationSyntax property, SemanticModel? semanticModel, out string fieldName)
    {
        fieldName = string.Empty;
        if (property.Parent is not TypeDeclarationSyntax type || property.AccessorList == null)
            return false;

        var getter = property.AccessorList.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        var returned = getter?.ExpressionBody?.Expression
            ?? (getter?.Body?.Statements is [ReturnStatementSyntax { Expression: { } expression }] ? expression : null);
        // Look past parentheses and the null-forgiving operator: (_p), _n!, (S._s)!.
        while (returned is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
        {
            returned = returned is ParenthesizedExpressionSyntax parenthesized
                ? parenthesized.Expression
                : ((PostfixUnaryExpressionSyntax)returned).Operand;
        }

        if (returned == null)
            return false;

        // Semantic path: resolve the returned field (instance, this., static Type._s, inherited) and check its own
        // declarator, wherever it is declared (another partial part, another file, a base class).
        if (semanticModel != null && property.SyntaxTree == semanticModel.SyntaxTree)
        {
            if (semanticModel.GetSymbolInfo(returned).Symbol is not IFieldSymbol field)
                return false;

            var hasInitializer = field.OriginalDefinition.DeclaringSyntaxReferences
                .Select(r => r.GetSyntax())
                .OfType<VariableDeclaratorSyntax>()
                .Any(v => v.Initializer != null);
            if (hasInitializer)
                fieldName = field.Name;
            return hasInitializer;
        }

        // Syntactic fallback (no semantic model): a simple or this.-qualified name declared in this type declaration.
        var name = returned switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax member } =>
                member.Identifier.ValueText,
            _ => null
        };
        if (name == null)
            return false;

        var initialized = type.Members
            .OfType<FieldDeclarationSyntax>()
            .SelectMany(f => f.Declaration.Variables)
            .Any(v => v.Identifier.ValueText == name && v.Initializer != null);
        if (initialized)
            fieldName = name;
        return initialized;
    }

    /// <summary>
    /// The backing-field identifier ToFullProperty would emit for
    /// <paramref name="property"/> (<c>_</c> + camelCase of the logical name).
    /// </summary>
    internal static string GeneratedBackingFieldName(PropertyDeclarationSyntax property)
    {
        var logicalName = property.Identifier.ValueText;
        return "_" + char.ToLowerInvariant(logicalName[0]) + logicalName.Substring(1);
    }

    /// <summary>
    /// True when the owning type already declares the generated backing-field
    /// name, including in another partial part or file. Uses
    /// <see cref="INamespaceOrTypeSymbol.GetMembers(string)"/> when a semantic model
    /// is available (this type only, not a base). Falls back to the property's
    /// own declaration. #1125
    /// </summary>
    internal static bool HasBackingFieldNameCollision(
        PropertyDeclarationSyntax property,
        SemanticModel? semanticModel,
        out string fieldName)
    {
        fieldName = GeneratedBackingFieldName(property);
        if (semanticModel != null && property.SyntaxTree == semanticModel.SyntaxTree)
        {
            var containing = semanticModel.GetDeclaredSymbol(property)?.ContainingType;
            if (containing != null)
                return containing.GetMembers(fieldName).Length > 0;
        }

        return property.Parent is TypeDeclarationSyntax type &&
               TypeDeclaresMemberName(type, fieldName);
    }

    /// <summary>
    /// True when a sibling member of this syntax declaration already declares
    /// <paramref name="name"/> (fields, events, properties, methods, nested
    /// types). Syntactic fallback for <see cref="HasBackingFieldNameCollision"/>;
    /// it does not see other partial parts. #1125
    /// </summary>
    internal static bool TypeDeclaresMemberName(TypeDeclarationSyntax type, string name)
    {
        foreach (var member in type.Members)
        {
            switch (member)
            {
                case FieldDeclarationSyntax field:
                    if (field.Declaration.Variables.Any(v => v.Identifier.ValueText == name))
                        return true;
                    break;
                case EventFieldDeclarationSyntax eventField:
                    if (eventField.Declaration.Variables.Any(v => v.Identifier.ValueText == name))
                        return true;
                    break;
                case PropertyDeclarationSyntax prop:
                    if (prop.Identifier.ValueText == name)
                        return true;
                    break;
                case EventDeclarationSyntax ev:
                    if (ev.Identifier.ValueText == name)
                        return true;
                    break;
                case MethodDeclarationSyntax method:
                    if (method.Identifier.ValueText == name)
                        return true;
                    break;
                case DelegateDeclarationSyntax del:
                    if (del.Identifier.ValueText == name)
                        return true;
                    break;
                case BaseTypeDeclarationSyntax nested:
                    if (nested.Identifier.ValueText == name)
                        return true;
                    break;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds a full-property rewrite without throwing. Used by allFiles so
    /// missing-accessors, already-full, and colliding-backing-field properties
    /// stay no-ops.
    /// </summary>
    internal static bool TryBuildFullProperty(

        PropertyDeclarationSyntax property,
        out FieldDeclarationSyntax backingField,
        out PropertyDeclarationSyntax newProperty,
        out string before,
        out string after)
    {
        backingField = null!;
        newProperty = property;
        before = string.Empty;
        after = string.Empty;

        if (!CanConvertToFullProperty(property))
            return false;

        // Generate backing field name (culture-invariant, like every other backing-field name generator:
        // under tr-TR / az, char.ToLower turns "Index" into "_\u0131ndex" with a dotless i, #3068).
        // Use ValueText so a verbatim property `@class` becomes `_class`, not `_@class` (#1295).
        // allFiles skips a colliding name (including another partial part) rather than emit CS0102 (#1125).
        var fieldName = GeneratedBackingFieldName(property);
        if (property.HasAnnotation(CollidingBackingFieldAnnotation) ||
            HasBackingFieldNameCollision(property, semanticModel: null, out _))
        {
            return false;
        }

        var declarator = SyntaxFactory.VariableDeclarator(fieldName);
        if (property.Initializer != null)
            declarator = declarator.WithInitializer(property.Initializer);

        var modifiers = new List<SyntaxToken> { SyntaxFactory.Token(SyntaxKind.PrivateKeyword) };
        if (property.Modifiers.Any(SyntaxKind.StaticKeyword))
            modifiers.Add(SyntaxFactory.Token(SyntaxKind.StaticKeyword));

        // Create backing field
        backingField = SyntaxFactory.FieldDeclaration(
            SyntaxFactory.VariableDeclaration(property.Type)
                .WithVariables(SyntaxFactory.SingletonSeparatedList(declarator)))
            .WithModifiers(SyntaxFactory.TokenList(modifiers))
            .NormalizeWhitespace();

        // Create full property with getter and setter
        var accessors = new List<AccessorDeclarationSyntax>();

        var hasGetter = property.AccessorList!.Accessors.Any(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        var hasSetter = property.AccessorList.Accessors.Any(a =>
            a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration));

        if (hasGetter)
        {
            var getter = SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                .WithBody(SyntaxFactory.Block(
                    SyntaxFactory.ReturnStatement(SyntaxFactory.IdentifierName(fieldName))));
            accessors.Add(getter);
        }

        if (hasSetter)
        {
            var originalSetter = property.AccessorList.Accessors.First(a =>
                a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration));

            var setterKind = originalSetter.IsKind(SyntaxKind.InitAccessorDeclaration)
                ? SyntaxKind.InitAccessorDeclaration
                : SyntaxKind.SetAccessorDeclaration;

            var setter = SyntaxFactory.AccessorDeclaration(setterKind)
                .WithModifiers(originalSetter.Modifiers)
                .WithBody(SyntaxFactory.Block(
                    SyntaxFactory.ExpressionStatement(
                        SyntaxFactory.AssignmentExpression(
                            SyntaxKind.SimpleAssignmentExpression,
                            SyntaxFactory.IdentifierName(fieldName),
                            SyntaxFactory.IdentifierName("value")))));
            accessors.Add(setter);
        }

        newProperty = property
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors)))
            .WithInitializer(null)
            .WithSemicolonToken(default)
            .NormalizeWhitespace();

        before = property.NormalizeWhitespace().ToFullString();
        after = backingField.NormalizeWhitespace().ToFullString() + "\n" + newProperty.NormalizeWhitespace().ToFullString();
        return true;
    }

    /// <summary>
    /// Builds an auto-property rewrite without throwing. Used by allFiles so
    /// missing-accessors and already-auto properties stay no-ops.
    /// </summary>
    internal static bool TryBuildAutoProperty(
        PropertyDeclarationSyntax property,
        out PropertyDeclarationSyntax newProperty,
        out string before,
        out string after)
    {
        newProperty = property;
        before = string.Empty;
        after = string.Empty;

        if (!CanConvertToAutoProperty(property))
            return false;

        // Create auto-property accessors
        var accessors = new List<AccessorDeclarationSyntax>();

        foreach (var accessor in property.AccessorList!.Accessors)
        {
            var autoAccessor = SyntaxFactory.AccessorDeclaration(accessor.Kind())
                .WithModifiers(accessor.Modifiers)
                .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));
            accessors.Add(autoAccessor);
        }

        newProperty = property
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors)))
            .WithExpressionBody(null)
            .NormalizeWhitespace();

        before = property.NormalizeWhitespace().ToFullString();
        after = newProperty.NormalizeWhitespace().ToFullString();
        return true;
    }

    /// <summary>
    /// Finds a property. When <paramref name="column"/> is omitted, keeps
    /// today's pick (propertyName and/or line start-line <c>FirstOrDefault</c>).
    /// When set with <paramref name="line"/>, picks the smallest property
    /// whose identifier or declaration span covers that 1-based column.
    /// Column without line cannot disambiguate same-indent same-name
    /// properties across lines — keep today's first-match rather than
    /// substituting each candidate's own start line. Do not require the
    /// declaration to start on <paramref name="line"/> when column is set
    /// — a split property may put the identifier on a continuation line.
    /// </summary>
    internal static PropertyDeclarationSyntax? FindProperty(
        SyntaxNode root,
        string? propertyName,
        int? line,
        int? column)
    {
        IEnumerable<PropertyDeclarationSyntax> properties = root.DescendantNodes()
            .OfType<PropertyDeclarationSyntax>();

        if (!string.IsNullOrWhiteSpace(propertyName))
        {
            // Match Identifier.ValueText so PropertyName "class" finds
            // `public int @class`. Normalize a leading @ on the argument
            // as well (`"@class"`). #3575
            var requested = SyntaxIdentifierValidation.NormalizeIdentifier(propertyName);
            properties = properties.Where(p => p.Identifier.ValueText == requested);
        }

        // Column without line is not a source position: substituting each
        // candidate's own start line would match every equally-aligned
        // same-name property and could silently pick the shortest. Keep
        // today's FirstOrDefault after the propertyName filter.
        if (column.HasValue && !line.HasValue)
            return properties.FirstOrDefault();

        if (column.HasValue)
        {
            // Do not require the declaration to start on `line` — a split
            // property's identifier may live on a continuation line whose
            // declaration span still covers that column.
            return properties
                .Where(p => PropertyCoverage.PropertyCoversColumn(p, line!.Value, column.Value))
                .OrderBy(p => PropertyCoverage.IdentifierCoversColumn(p, line!.Value, column.Value) ? 0 : 1)
                .ThenBy(p => p.Span.Length)
                .FirstOrDefault();
        }

        if (line.HasValue)
            properties = properties.Where(p => SyntaxLineHelpers.StartLine(p) == line.Value);

        return properties.FirstOrDefault();
    }

    /// <summary>
    /// Puts leading <c>#if</c> / <c>#region</c> (and other) directives on
    /// the new backing field and trailing directives after the rewritten
    /// property so they stay on their own lines (CS1040 / CS1038). Same-line
    /// comments on the auto-property semicolon are copied once onto the
    /// field. Documentation comments and ordinary <c>//</c> comments that
    /// sit after the last leading directive stay on the property;
    /// comments interleaved among directives stay with those directives
    /// on the field, with their indent and trailing newline kept intact
    /// so they do not comment out the property. #2366
    /// </summary>
    internal static (FieldDeclarationSyntax Field, PropertyDeclarationSyntax Property)
        WithFullPropertyTrivia(
            FieldDeclarationSyntax backingField,
            PropertyDeclarationSyntax newProperty,
            PropertyDeclarationSyntax original)
    {
        // Auto-property trailing trivia is the semicolon's trailing trivia;
        // do not concatenate both or the comment is applied twice.
        var trailing = original.SemicolonToken.IsKind(SyntaxKind.SemicolonToken)
            ? original.SemicolonToken.TrailingTrivia
            : original.GetTrailingTrivia();
        var (sameLine, afterLine) = SplitTrailingTrivia(trailing);
        var (directiveLeading, memberLeading) = SplitLeadingTrivia(original.GetLeadingTrivia());

        // Indent the field like sibling members; directives stay on their
        // own preceding lines. #3643
        var indent = MemberIndentTrivia(original.GetLeadingTrivia())
            .Last(t => t.IsKind(SyntaxKind.WhitespaceTrivia));
        var field = backingField
            .WithLeadingTrivia(EnsureEndsWithEndOfLine(directiveLeading).Add(indent))
            .WithSemicolonToken(
                backingField.SemicolonToken.WithTrailingTrivia(
                    EnsureEndsWithEndOfLine(sameLine)));

        var propertyLeading = memberLeading.Count > 0
            ? EnsureSingleLineCommentTerminated(memberLeading)
            : MemberIndentTrivia(original.GetLeadingTrivia());

        var property = newProperty
            .WithLeadingTrivia(propertyLeading)
            .WithTrailingTrivia(EnsureStartsWithEndOfLine(afterLine));

        return (field, property);
    }

    /// <summary>
    /// Restores leading / trailing trivia on a ToAutoProperty rewrite so
    /// a following <c>#endregion</c> / <c>#endif</c> stays on its own line.
    /// </summary>
    internal static PropertyDeclarationSyntax WithAutoPropertyTrivia(
        PropertyDeclarationSyntax newProperty,
        PropertyDeclarationSyntax original)
    {
        var (sameLine, afterLine) = SplitTrailingTrivia(original.GetTrailingTrivia());
        var trailing = sameLine.AddRange(
            afterLine.Count == 0 && sameLine.Count == 0
                ? SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed)
                : afterLine.Count == 0
                    ? SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed)
                    : afterLine);

        if (sameLine.Count > 0 && afterLine.Count == 0)
            trailing = EnsureEndsWithEndOfLine(sameLine);

        return newProperty
            .WithLeadingTrivia(original.GetLeadingTrivia())
            .WithTrailingTrivia(EnsureStartsWithEndOfLine(
                sameLine.Count > 0 && afterLine.Count > 0
                    ? sameLine.AddRange(EnsureStartsWithEndOfLine(afterLine))
                    : trailing));
    }

    /// <summary>
    /// Trivia through the last leading directive — including comments
    /// that sit between directives, with their indentation and trailing
    /// end-of-line — goes on the field. Trivia after that last directive
    /// (docs, comments, indent) stays on the property. Splitting a
    /// comment away from its following newline would glue the comment
    /// onto the property line.
    /// </summary>
    private static (SyntaxTriviaList Directives, SyntaxTriviaList Members)
        SplitLeadingTrivia(SyntaxTriviaList trivia)
    {
        var lastDirective = -1;
        for (var i = 0; i < trivia.Count; i++)
        {
            if (IsPreprocessorDirective(trivia[i]))
                lastDirective = i;
        }

        if (lastDirective < 0)
            return (SyntaxFactory.TriviaList(), trivia);

        var directives = new List<SyntaxTrivia>(lastDirective + 1);
        for (var i = 0; i <= lastDirective; i++)
            directives.Add(trivia[i]);

        var members = new List<SyntaxTrivia>();
        for (var i = lastDirective + 1; i < trivia.Count; i++)
            members.Add(trivia[i]);

        return (SyntaxFactory.TriviaList(directives), SyntaxFactory.TriviaList(members));
    }

    /// <summary>
    /// If a <c>//</c> (or <c>///</c>) comment is the last significant
    /// leading trivia and has no trailing end-of-line, append one so the
    /// following property is not commented out.
    /// </summary>
    private static SyntaxTriviaList EnsureSingleLineCommentTerminated(SyntaxTriviaList trivia)
    {
        var lastComment = -1;
        for (var i = trivia.Count - 1; i >= 0; i--)
        {
            if (trivia[i].IsKind(SyntaxKind.WhitespaceTrivia) ||
                trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
            {
                continue;
            }

            if (trivia[i].IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                trivia[i].IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
            {
                lastComment = i;
            }

            break;
        }

        if (lastComment < 0)
            return trivia;

        // An end-of-line after the comment already terminates the line,
        // even if indent trivia follows. Only append a newline when the
        // comment would otherwise glue onto the property.
        for (var i = lastComment + 1; i < trivia.Count; i++)
        {
            if (trivia[i].IsKind(SyntaxKind.EndOfLineTrivia))
                return trivia;
        }

        return EnsureEndsWithEndOfLine(trivia);
    }

    private static (SyntaxTriviaList SameLine, SyntaxTriviaList AfterLine)
        SplitTrailingTrivia(SyntaxTriviaList trivia)
    {
        var same = new List<SyntaxTrivia>();
        var after = new List<SyntaxTrivia>();
        var seenEndOfLine = false;
        foreach (var item in trivia)
        {
            if (!seenEndOfLine)
            {
                if (item.IsKind(SyntaxKind.EndOfLineTrivia))
                {
                    seenEndOfLine = true;
                    after.Add(item);
                }
                else if (IsPreprocessorDirective(item))
                {
                    // A directive in trailing trivia must start a new line.
                    seenEndOfLine = true;
                    after.Add(SyntaxFactory.CarriageReturnLineFeed);
                    after.Add(item);
                }
                else
                {
                    same.Add(item);
                }
            }
            else
            {
                after.Add(item);
            }
        }

        return (SyntaxFactory.TriviaList(same), SyntaxFactory.TriviaList(after));
    }

    private static bool IsPreprocessorDirective(SyntaxTrivia trivia) =>
        trivia.IsDirective ||
        trivia.IsKind(SyntaxKind.RegionDirectiveTrivia) ||
        trivia.IsKind(SyntaxKind.EndRegionDirectiveTrivia) ||
        trivia.IsKind(SyntaxKind.IfDirectiveTrivia) ||
        trivia.IsKind(SyntaxKind.ElseDirectiveTrivia) ||
        trivia.IsKind(SyntaxKind.ElifDirectiveTrivia) ||
        trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia);

    private static SyntaxTriviaList EnsureEndsWithEndOfLine(SyntaxTriviaList trivia)
    {
        if (trivia.Count == 0)
            return SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed);
        if (trivia.ToFullString().EndsWith("\n", StringComparison.Ordinal))
            return trivia;
        return trivia.Add(SyntaxFactory.CarriageReturnLineFeed);
    }

    private static SyntaxTriviaList EnsureStartsWithEndOfLine(SyntaxTriviaList trivia)
    {
        if (trivia.Count == 0)
            return SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed);
        var text = trivia.ToFullString();
        if (text.StartsWith("\n", StringComparison.Ordinal) ||
            text.StartsWith("\r\n", StringComparison.Ordinal))
            return trivia;
        return SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed).AddRange(trivia);
    }

    private static SyntaxTriviaList MemberIndentTrivia(SyntaxTriviaList originalLeading)
    {
        var indent = "    ";
        var text = originalLeading.ToFullString().Replace("\r\n", "\n", StringComparison.Ordinal);
        var newline = text.LastIndexOf('\n');
        var suffix = newline >= 0 ? text[(newline + 1)..] : text;
        if (suffix.Length > 0 && suffix.All(ch => ch is ' ' or '\t'))
            indent = suffix;

        return SyntaxFactory.TriviaList(
            SyntaxFactory.CarriageReturnLineFeed,
            SyntaxFactory.Whitespace(indent));
    }

    /// <summary>
    /// Visits nested types first, then converts each eligible property in
    /// the current type once. ToFullProperty inserts the backing field
    /// immediately before the converted property so insertion indices stay
    /// correct without a last-to-first pass.
    /// </summary>
    private sealed class ConvertPropertyRewriter : CSharpSyntaxRewriter
    {
        private readonly ConversionDirection _direction;

        public ConvertPropertyRewriter(ConversionDirection direction)
        {
            _direction = direction;
        }

        public int ConvertedCount { get; private set; }

        public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
        {
            var rewritten = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
            return RewriteType(rewritten);
        }

        public override SyntaxNode? VisitStructDeclaration(StructDeclarationSyntax node)
        {
            var rewritten = (StructDeclarationSyntax)base.VisitStructDeclaration(node)!;
            return RewriteType(rewritten);
        }

        public override SyntaxNode? VisitInterfaceDeclaration(InterfaceDeclarationSyntax node)
        {
            var rewritten = (InterfaceDeclarationSyntax)base.VisitInterfaceDeclaration(node)!;
            return RewriteType(rewritten);
        }

        public override SyntaxNode? VisitRecordDeclaration(RecordDeclarationSyntax node)
        {
            var rewritten = (RecordDeclarationSyntax)base.VisitRecordDeclaration(node)!;
            return RewriteType(rewritten);
        }

        private TypeDeclarationSyntax RewriteType(TypeDeclarationSyntax type)
        {
            var newMembers = new List<MemberDeclarationSyntax>(type.Members.Count);
            var changed = false;

            foreach (var member in type.Members)
            {
                if (member is PropertyDeclarationSyntax property &&
                    IsEligibleForAllFiles(property, _direction))
                {
                    if (_direction == ConversionDirection.ToFullProperty &&
                        TryBuildFullProperty(property, out var backingField, out var newProperty, out _, out _))
                    {
                        var (fieldWithTrivia, propertyWithTrivia) = WithFullPropertyTrivia(
                            backingField, newProperty, property);
                        newMembers.Add(fieldWithTrivia);
                        newMembers.Add(propertyWithTrivia);
                        ConvertedCount++;
                        changed = true;
                        continue;
                    }

                    if (_direction == ConversionDirection.ToAutoProperty &&
                        !property.HasAnnotation(InitializedBackingFieldAnnotation) &&
                        TryBuildAutoProperty(property, out var autoProperty, out _, out _))
                    {
                        newMembers.Add(WithAutoPropertyTrivia(autoProperty, property));
                        ConvertedCount++;
                        changed = true;
                        continue;
                    }
                }

                newMembers.Add(member);
            }

            return changed ? type.WithMembers(SyntaxFactory.List(newMembers)) : type;
        }
    }
}
