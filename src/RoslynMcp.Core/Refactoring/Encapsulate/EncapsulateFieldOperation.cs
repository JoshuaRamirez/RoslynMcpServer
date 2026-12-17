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

namespace RoslynMcp.Core.Refactoring.Encapsulate;

/// <summary>
/// Encapsulates a field by converting it to a property.
/// Honors optional <c>line</c> and <c>column</c> to disambiguate
/// same-named fields in one file (identifier preferred, then smallest
/// covering declarator/field). Omitted column keeps today's fieldName +
/// optional line pick. Omitted line keeps today's field
/// <c>VariableDeclaratorSyntax</c> <c>FirstOrDefault</c> pick. Column
/// without line keeps that omitted-line first-match after the fieldName
/// filter. Locals and other non-field declarators stay excluded. Nested
/// types participate when line is set. If line is set (including
/// column+line) and no covering field matches, throw
/// <c>FieldNotFound</c> rather than falling back to first-match. After
/// the rewrite rematches the selected field, recover it from a
/// per-execution syntax annotation and strip the annotation before
/// commit. Same-file outer/sibling references are external (semantic
/// containment in the selected type, not file-path equality) and are
/// annotated before the field rewrite. Optional <c>allFiles</c> walks
/// every C# document and encapsulates every eligible field (skip
/// const / name-collision / other per-field failures rather than
/// throwing).
/// </summary>
public sealed class EncapsulateFieldOperation : RefactoringOperationBase<EncapsulateFieldParams>
{
    /// <summary>
    /// Creates a new encapsulate field operation.
    /// </summary>
    public EncapsulateFieldOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(EncapsulateFieldParams @params) => Validate(@params);

    /// <summary>
    /// Validates encapsulate-field parameters. Internal so tests can
    /// exercise input rules without loading a workspace.
    /// </summary>
    internal static void Validate(EncapsulateFieldParams @params)
    {
        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.FieldName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue ||
                !string.IsNullOrWhiteSpace(@params.PropertyName))
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with fieldName, line, column, or propertyName.");
            }

            // When processing all files, sourceFile is optional; validate path
            // shape only (filter throws SourceFileNotFound / SourceNotInWorkspace).
            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.FieldName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "fieldName is required.");

        if (!SyntaxIdentifierValidation.IsValidIdentifier(@params.FieldName))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, $"Invalid field name: {@params.FieldName}");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile);

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "Line number must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        if (!File.Exists(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        if (@params.PropertyName != null && !SyntaxIdentifierValidation.IsValidIdentifier(@params.PropertyName))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, $"Invalid property name: {@params.PropertyName}");

        // "_" is a legal identifier, but a property named "_" captures every discard in the
        // type (_ = Log(v) becomes a setter call; out _ fails with CS0206) (#3297).
        if (@params.PropertyName is "_" or "@_")
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSymbolName,
                "'_' is not a valid property name: existing discards (_ = ... / out _) would bind to the new property.");
        }
    }

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        EncapsulateFieldParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        var document = GetDocumentOrThrow(@params.SourceFile!);
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);

        if (root == null || semanticModel == null)
        {
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        }

        // Optional line/column disambiguates same-named fields. Omitted
        // column keeps today's fieldName + optional line pick. Omitted
        // line keeps today's field VariableDeclaratorSyntax FirstOrDefault.
        // Column without line keeps that omitted-line first-match after
        // the fieldName filter. Line set (including column+line) picks
        // the covering field (identifier preferred, then smallest
        // covering declarator/field). Nested types participate. Locals
        // stay excluded. Do not fall back to first-match when line is
        // set and nothing covers that position.
        var fieldName = @params.FieldName!;
        var fieldDeclarator = FindFieldDeclarator(root, fieldName, @params.Line, @params.Column);
        if (fieldDeclarator == null)
        {
            throw new RefactoringException(
                ErrorCodes.FieldNotFound,
                $"Field '{fieldName}' not found.");
        }

        var fieldDeclaration = (FieldDeclarationSyntax)fieldDeclarator.Parent!.Parent!;
        var fieldSymbol = semanticModel.GetDeclaredSymbol(fieldDeclarator, cancellationToken) as IFieldSymbol;

        if (fieldSymbol == null)
        {
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not resolve field symbol.");
        }

        // Check for const
        if (fieldSymbol.IsConst)
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSelection,
                "Cannot encapsulate const field.");
        }

        // Check for static
        var isStatic = fieldSymbol.IsStatic;

        // Determine property name
        var propertyName = @params.PropertyName ?? DerivePropertyName(fieldName);

        // A field named only underscores (e.g. `_`, `@_`, `__`) derives an
        // empty name; reject rather than generate a property with no identifier.
        if (propertyName.Length == 0)
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSymbolName,
                $"Cannot derive a property name from field '{fieldName}'; specify propertyName.");
        }

        // Check for an existing member with the same name (property,
        // field, method, …, including other partial declarations),
        // excluding the field being encapsulated, as the all-files path
        // does. Compare the unescaped name so `@foo` collides with `foo`.
        var containingTypeSymbol = fieldSymbol.ContainingType;
        var existingMember = containingTypeSymbol
            .GetMembers(SyntaxIdentifierValidation.NormalizeIdentifier(propertyName))
            .FirstOrDefault(member => !SymbolEqualityComparer.Default.Equals(member, fieldSymbol));

        if (existingMember != null)
        {
            throw new RefactoringException(
                ErrorCodes.NameCollision,
                existingMember is IPropertySymbol
                    ? $"Property '{propertyName}' already exists."
                    : $"Member '{propertyName}' already exists.");
        }

        // Create property
        var property = SyntaxGenerationHelper.CreatePropertyFromField(
            fieldSymbol,
            propertyName,
            @params.ReadOnly);

        if (isStatic)
        {
            property = property.AddModifiers(SyntaxFactory.Token(SyntaxKind.StaticKeyword));
        }

        // Find all references to the field
        var references = await SymbolFinder.FindReferencesAsync(
            fieldSymbol,
            Context.Solution,
            cancellationToken);

        var referenceLocations = references
            .SelectMany(r => r.Locations)
            .ToList();
        var externalReferences = referenceLocations
            .Where(loc => !IsInsideContainingType(loc, fieldSymbol.ContainingType))
            .ToList();
        var internalReferences = referenceLocations
            .Where(loc => IsInsideContainingType(loc, fieldSymbol.ContainingType))
            .ToList();

        // Rename field if property name would conflict (computed before preview
        // so the description can mention backing-field rename updates).
        var newFieldName = fieldName;
        var fieldRenamed = false;
        if (PropertyNameConflictsWithField(propertyName, fieldName))
        {
            newFieldName = DeriveBackingFieldName(fieldName);
            fieldRenamed = true;
            if (containingTypeSymbol.GetMembers(newFieldName).Any())
            {
                throw new RefactoringException(
                    ErrorCodes.NameCollision,
                    $"Backing field name '{newFieldName}' already exists.");
            }
        }

        // A rewritten use must not be captured by a local or parameter that
        // already has the new name (silent rebinding).
        var shadowed = await FindShadowedRewriteAsync(
            PlannedReferenceRewrites(externalReferences, internalReferences, propertyName, newFieldName, fieldRenamed, @params.UpdateReferences),
            cancellationToken,
            fieldSymbol);
        if (shadowed is { } hit)
        {
            throw new RefactoringException(
                ErrorCodes.NameCollision,
                $"Cannot rewrite references to '{hit.Name}': a local, parameter, lambda parameter or type member named '{hit.Name}' is already in scope at {Path.GetFileName(hit.FilePath)}:{hit.Line}, so the use would bind to it instead.");
        }

        // Inactive #if text cannot be bound, so the same shadowing check runs
        // on the disabled text itself (#3477); refuse rather than guess.
        if (fieldRenamed)
        {
            ThrowIfInactiveRewriteUnsafe(await PlanInactiveFieldRewritesAsync(
                Context.Solution, fieldSymbol, fieldName, newFieldName, cancellationToken));
        }

        if (@params.UpdateReferences)
        {
            var unassigned = await FindUnassignedStructReceiverAsync(
                externalReferences, fieldSymbol, cancellationToken);
            if (unassigned is { } site)
            {
                throw new RefactoringException(
                    ErrorCodes.CompilationError,
                    $"Cannot encapsulate field '{fieldName}': rewriting a use at {Path.GetFileName(site.FilePath)}:{site.Line} would turn field-by-field assignment of an unassigned struct local or out parameter into a property setter (CS0165 / CS0269 / CS0170 / CS9015).");
            }
        }

        var newSolution = await ApplyEncapsulateToSolutionAsync(
            document,
            root,
            fieldDeclarator,
            fieldDeclaration,
            fieldSymbol,
            fieldName,
            propertyName,
            property,
            externalReferences,
            internalReferences,
            newFieldName,
            fieldRenamed,
            @params.UpdateReferences,
            cancellationToken);

        // If preview mode, return without applying. The snippets come from the source declaration and the
        // computed result, so they show real modifiers and the renamed backing field (#3066).
        if (@params.Preview)
        {
            return await CreatePreviewResultAsync(
                operationId,
                @params,
                fieldDeclaration,
                newSolution.GetDocument(document.Id),
                fieldSymbol.ContainingType,
                newFieldName,
                propertyName,
                externalReferences.Count,
                fieldRenamed,
                cancellationToken);
        }

        var referenceReplacement = @params.UpdateReferences
            ? propertyName
            : fieldRenamed ? newFieldName : null;
        var referencesUpdated = referenceReplacement != null ? externalReferences.Count : 0;

        // Commit changes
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
                Name = propertyName,
                FullyQualifiedName = $"{fieldSymbol.ContainingType.ToDisplayString()}.{propertyName}",
                Kind = Contracts.Enums.SymbolKind.Property
            },
            referencesUpdated,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>FormatDocumentOperation.ExecuteAllFilesAsync</c>
    /// / <c>AddNullChecksOperation.ExecuteAllFilesAsync</c> /
    /// <c>ConvertToAsyncOperation.ExecuteAllFilesAsync</c> /
    /// <c>ConvertPropertyOperation.ExecuteAllFilesAsync</c> /
    /// <c>InvertIfOperation.ExecuteAllFilesAsync</c>) and encapsulates
    /// every eligible field <c>VariableDeclaratorSyntax</c> (same filter
    /// as <see cref="FindFieldDeclarator"/>; locals excluded). Optional
    /// <c>sourceFile</c> limits the <em>field-selection walk</em> via
    /// <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>
    /// (default path; same as FormatDocument / SortUsings / AddMissingUsings /
    /// RemoveUnusedUsings / simplify_name / add_braces / remove_braces /
    /// convert_expression_body / invert_if / convert_foreach_linq /
    /// convert_property / convert_to_async / convert_to_pattern_matching /
    /// convert_to_interpolated_string). The unfiltered document list is
    /// preserved for PendingChanges / preview so cross-file reference
    /// rewrites under <c>updateReferences: true</c> still appear even when
    /// <c>sourceFile</c> scoped the walk (same as InlineMethod / InlineConstant /
    /// InlineVariable / ConvertToAsync). Const fields, fields whose derived
    /// property name already exists, and other per-field failures are
    /// skipped. Property names are derived per field via
    /// <see cref="DerivePropertyName"/>. When every file is a no-op,
    /// succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        EncapsulateFieldParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);
        // Optional sourceFile limits which docs are scanned for fields to
        // encapsulate; keep the full list for documentsToCompare so
        // updateReferences cross-file callers still appear in preview /
        // PendingChanges (peer InlineMethod / InlineConstant / ConvertToAsync).
        var documentsToWalk = allDocuments;
        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
        {
            documentsToWalk = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(
                allDocuments, @params.SourceFile!);
        }

        var encapsulatedCountByDoc = new Dictionary<DocumentId, int>();

        foreach (var document in documentsToWalk)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (document is SourceGeneratedDocument)
                continue;

            while (true)
            {
                var currentDocument = currentSolution.GetDocument(document.Id);
                if (currentDocument == null || currentDocument is SourceGeneratedDocument)
                    break;

                var root = await currentDocument.GetSyntaxRootAsync(cancellationToken);
                var semanticModel = await currentDocument.GetSemanticModelAsync(cancellationToken);
                if (root == null || semanticModel == null)
                    break;

                Solution? updated = null;
                foreach (var fieldDeclarator in CollectFieldDeclarators(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        updated = await TryEncapsulateOneAsync(
                            currentDocument,
                            root,
                            semanticModel,
                            fieldDeclarator,
                            @params.ReadOnly,
                            @params.UpdateReferences,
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

                currentSolution = updated;
                encapsulatedCountByDoc[document.Id] =
                    encapsulatedCountByDoc.GetValueOrDefault(document.Id) + 1;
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
                var encapsulatedCount = encapsulatedCountByDoc.GetValueOrDefault(document.Id);
                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = encapsulatedCount > 0
                        ? BuildAllFilesDescription(encapsulatedCount)
                        : "Update references of encapsulated fields",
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
    /// Preview description for a file that encapsulated
    /// <paramref name="encapsulatedCount"/> fields.
    /// </summary>
    internal static string BuildAllFilesDescription(int encapsulatedCount) =>
        encapsulatedCount == 1
            ? "Encapsulate field"
            : $"Encapsulate {encapsulatedCount} fields";

    /// <summary>
    /// Collects every field <see cref="VariableDeclaratorSyntax"/> in
    /// <paramref name="root"/> using the same field-only filter as
    /// <see cref="FindFieldDeclarator"/> (locals and other non-field
    /// declarators stay excluded).
    /// </summary>
    internal static IReadOnlyList<VariableDeclaratorSyntax> CollectFieldDeclarators(SyntaxNode root) =>
        root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(IsFieldDeclarator)
            .ToList();

    private static bool IsFieldDeclarator(VariableDeclaratorSyntax declarator) =>
        declarator.Parent?.Parent is FieldDeclarationSyntax;

    private async Task<Solution?> TryEncapsulateOneAsync(
        Document document,
        SyntaxNode root,
        SemanticModel semanticModel,
        VariableDeclaratorSyntax fieldDeclarator,
        bool readOnly,
        bool updateReferences,
        CancellationToken cancellationToken)
    {
        if (fieldDeclarator.Parent?.Parent is not FieldDeclarationSyntax fieldDeclaration)
            return null;

        var fieldName = fieldDeclarator.Identifier.Text;
        var fieldSymbol = semanticModel.GetDeclaredSymbol(fieldDeclarator, cancellationToken) as IFieldSymbol;
        if (fieldSymbol == null)
            return null;

        if (fieldSymbol.IsConst)
            return null;

        var propertyName = DerivePropertyName(fieldName);
        if (propertyName.Length == 0)
            return null;

        var containingType = fieldDeclarator.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (containingType == null)
            return null;

        // Skip when the derived name is already a member of this type
        // (property, field, method, …), including other partial
        // declarations. Do not treat the field being encapsulated as a
        // collision with itself (e.g. field `Name` renamed to `_name`).
        var containingTypeSymbol = fieldSymbol.ContainingType;
        if (containingTypeSymbol != null &&
            containingTypeSymbol.GetMembers(propertyName)
                .Any(member => !SymbolEqualityComparer.Default.Equals(member, fieldSymbol)))
        {
            return null;
        }

        var newFieldName = fieldName;
        var fieldRenamed = false;
        if (PropertyNameConflictsWithField(propertyName, fieldName))
        {
            newFieldName = DeriveBackingFieldName(fieldName);
            fieldRenamed = true;
            if (containingTypeSymbol != null &&
                containingTypeSymbol.GetMembers(newFieldName).Any())
            {
                return null;
            }
        }

        var property = SyntaxGenerationHelper.CreatePropertyFromField(
            fieldSymbol,
            propertyName,
            readOnly);

        if (fieldSymbol.IsStatic)
            property = property.AddModifiers(SyntaxFactory.Token(SyntaxKind.StaticKeyword));

        var references = await SymbolFinder.FindReferencesAsync(
            fieldSymbol,
            document.Project.Solution,
            cancellationToken);

        var referenceLocations = references
            .SelectMany(r => r.Locations)
            .ToList();
        var externalReferences = referenceLocations
            .Where(loc => !IsInsideContainingType(loc, fieldSymbol.ContainingType))
            .ToList();
        var internalReferences = referenceLocations
            .Where(loc => IsInsideContainingType(loc, fieldSymbol.ContainingType))
            .ToList();

        var shadowed = await FindShadowedRewriteAsync(
            PlannedReferenceRewrites(externalReferences, internalReferences, propertyName, newFieldName, fieldRenamed, updateReferences),
            cancellationToken,
            fieldSymbol);
        if (shadowed != null)
            return null;

        if (fieldRenamed)
        {
            var inactivePlan = await PlanInactiveFieldRewritesAsync(
                document.Project.Solution, fieldSymbol, fieldName, newFieldName, cancellationToken);
            if (inactivePlan.NameCollisionMessage != null || inactivePlan.AmbiguityMessage != null)
                return null;
        }

        if (updateReferences &&
            await FindUnassignedStructReceiverAsync(externalReferences, fieldSymbol, cancellationToken) != null)
        {
            return null;
        }

        return await ApplyEncapsulateToSolutionAsync(
            document,
            root,
            fieldDeclarator,
            fieldDeclaration,
            fieldSymbol,
            fieldName,
            propertyName,
            property,
            externalReferences,
            internalReferences,
            newFieldName,
            fieldRenamed,
            updateReferences,
            cancellationToken);
    }

    /// <summary>
    /// Returns the first rewritten reference whose new simple name would bind
    /// to a local, parameter, lambda parameter, range variable or local
    /// function already in scope there, instead of the field or property
    /// (<c>int _foo = 100; return _foo + foo;</c> would silently become
    /// <c>_foo + _foo</c>). When <paramref name="fieldSymbol"/> is given, a
    /// rewritten use is also reported when the new name would bind to another
    /// type member (field, property or event), for example a derived class's
    /// own <c>Foo</c> (#3482). That check covers unqualified uses, qualified
    /// <c>receiver.foo</c> and <c>this.foo</c> uses, null-conditional
    /// <c>receiver?.foo</c> uses, and object-initializer / <c>with</c>-initializer
    /// targets (<c>new Derived { foo = 5 }</c>). Qualified <c>base.</c> uses look
    /// up from the base type and are exempt, as are namespace-qualified names.
    /// Qualified uses and initializer targets skip the local / parameter check,
    /// because locals cannot capture them. Returns null when every rewrite is safe.
    /// </summary>
    internal static async Task<(string Name, string FilePath, int Line)?> FindShadowedRewriteAsync(
        IEnumerable<(ReferenceLocation Reference, string Replacement)> rewrites,
        CancellationToken cancellationToken,
        IFieldSymbol? fieldSymbol = null)
    {
        var semanticModels = new Dictionary<DocumentId, SemanticModel?>();
        foreach (var (reference, replacement) in rewrites)
        {
            var document = reference.Document;
            if (!semanticModels.TryGetValue(document.Id, out var semanticModel))
            {
                semanticModel = await document.GetSemanticModelAsync(cancellationToken);
                semanticModels[document.Id] = semanticModel;
            }

            if (semanticModel == null)
                continue;

            var root = await semanticModel.SyntaxTree.GetRootAsync(cancellationToken);
            if (root.FindNode(reference.Location.SourceSpan, getInnermostNodeForTie: true)
                is not IdentifierNameSyntax identifier)
            {
                continue;
            }

            var qualifiedReceiver = GetQualifiedReceiver(identifier);
            var isInitializerTarget = qualifiedReceiver == null &&
                TryGetObjectOrWithInitializerTargetType(identifier, semanticModel, out _);

            if (qualifiedReceiver == null &&
                !isInitializerTarget &&
                (identifier.Parent is MemberBindingExpressionSyntax ||
                 identifier.Parent is QualifiedNameSyntax qualified && qualified.Right == identifier))
            {
                continue;
            }

            var name = SyntaxIdentifierValidation.NormalizeIdentifier(replacement);

            // #3482: a rewritten (possibly qualified) use can bind to a same-named
            // member of the receiver / enclosing type (for example a derived class's
            // own Foo) instead of the encapsulated field's property.
            if (fieldSymbol != null &&
                IsCapturedByTypeMember(identifier, qualifiedReceiver, name, fieldSymbol, semanticModel))
            {
                var capturedLine = reference.Location.GetLineSpan().StartLinePosition.Line + 1;
                return (name, document.FilePath ?? document.Name, capturedLine);
            }

            if (qualifiedReceiver != null || isInitializerTarget)
                continue;
            var shadowing = semanticModel.LookupSymbols(identifier.SpanStart, name: name)
                .Any(symbol => symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol ||
                               symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction });
            if (shadowing)
            {
                var line = reference.Location.GetLineSpan().StartLinePosition.Line + 1;
                return (name, document.FilePath ?? document.Name, line);
            }
        }

        return null;
    }

    /// <summary>
    /// For <c>receiver.name</c> returns the receiver expression. For a
    /// null-conditional <c>receiver?.name</c> (a <see cref="MemberBindingExpressionSyntax"/>)
    /// returns the expression to the left of the <c>?.</c> that binds it; in
    /// <c>d?.foo?.bar</c> the binding <c>.foo</c> is the Expression of the inner
    /// conditional access, so the receiver is the outer one's Expression (<c>d</c>).
    /// Null for unqualified uses and for namespace qualifications.
    /// </summary>
    private static ExpressionSyntax? GetQualifiedReceiver(IdentifierNameSyntax identifier)
    {
        if (identifier.Parent is MemberAccessExpressionSyntax memberAccess &&
            memberAccess.Name == identifier &&
            memberAccess.IsKind(SyntaxKind.SimpleMemberAccessExpression))
        {
            return memberAccess.Expression;
        }

        if (identifier.Parent is MemberBindingExpressionSyntax binding && binding.Name == identifier)
        {
            for (SyntaxNode current = binding; current.Parent is { } parent; current = parent)
            {
                if (parent is ConditionalAccessExpressionSyntax conditional &&
                    conditional.WhenNotNull == current)
                {
                    return conditional.Expression;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="name"/> is the left side of an assignment in an
    /// object initializer or <c>with</c> initializer, and returns the type of the
    /// object being initialized. Such names bind to members of that type, not to
    /// the enclosing scope: <c>new Derived { foo = 5 }</c>, <c>d with { foo = 1 }</c>,
    /// and nested member initializers (<c>new Holder { Child = { foo = 2 } }</c>,
    /// where the type is that of <c>Child</c>).
    /// </summary>
    private static bool TryGetObjectOrWithInitializerTargetType(
        IdentifierNameSyntax name,
        SemanticModel semanticModel,
        out ITypeSymbol? targetType)
    {
        targetType = null;

        if (name.Parent is not AssignmentExpressionSyntax assignment ||
            assignment.Left != name ||
            assignment.Parent is not InitializerExpressionSyntax initializer ||
            !(initializer.IsKind(SyntaxKind.ObjectInitializerExpression) ||
              initializer.IsKind(SyntaxKind.WithInitializerExpression)))
        {
            return false;
        }

        switch (initializer.Parent)
        {
            case BaseObjectCreationExpressionSyntax creation:
                targetType = semanticModel.GetTypeInfo(creation).Type;
                return true;
            case WithExpressionSyntax withExpression:
                targetType = semanticModel.GetTypeInfo(withExpression.Expression).Type;
                return true;
            case AssignmentExpressionSyntax outer when outer.Right == initializer:
                var memberSymbol = semanticModel.GetSymbolInfo(outer.Left).Symbol;
                targetType = memberSymbol switch
                {
                    IFieldSymbol field => field.Type,
                    IPropertySymbol property => property.Type,
                    _ => semanticModel.GetTypeInfo(outer.Left).Type
                };
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Unwraps <c>Nullable&lt;T&gt;</c> (a null-conditional receiver such as
    /// <c>d?.foo</c> on a <c>Derived?</c> struct) to <c>T</c>.
    /// </summary>
    private static ITypeSymbol UnwrapNullableValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable &&
        nullable.TypeArguments.Length == 1
            ? nullable.TypeArguments[0]
            : type;

    /// <summary>
    /// #3482: true when the rewritten reference would bind to a type member (field,
    /// property or event) named <paramref name="name"/> other than the encapsulated
    /// field. Qualified <c>base.</c> uses look up from the base type and cannot be
    /// captured by a derived member. The encapsulated field itself is excluded by
    /// original definition, so constructed generic receivers (<c>Box&lt;int&gt;.Foo</c>
    /// for a field of <c>Box&lt;T&gt;</c>) are not mistaken for captures. Members
    /// declared on the field's containing type or one of its base types are not
    /// captures either: the generated property is declared on the containing type
    /// and hides them.
    /// </summary>
    private static bool IsCapturedByTypeMember(
        IdentifierNameSyntax identifier,
        ExpressionSyntax? qualifiedReceiver,
        string name,
        IFieldSymbol fieldSymbol,
        SemanticModel semanticModel)
    {
        System.Collections.Immutable.ImmutableArray<ISymbol> symbols;
        if (qualifiedReceiver != null)
        {
            if (qualifiedReceiver is BaseExpressionSyntax)
                return false;

            var receiverType = semanticModel.GetTypeInfo(qualifiedReceiver).Type;
            if (receiverType == null)
                return false;

            symbols = semanticModel.LookupSymbols(
                identifier.SpanStart, container: UnwrapNullableValueType(receiverType), name: name);
        }
        else if (TryGetObjectOrWithInitializerTargetType(identifier, semanticModel, out var initializerTargetType))
        {
            if (initializerTargetType == null)
                return false;

            symbols = semanticModel.LookupSymbols(
                identifier.SpanStart, container: UnwrapNullableValueType(initializerTargetType), name: name);
        }
        else
        {
            symbols = semanticModel.LookupSymbols(identifier.SpanStart, name: name);
        }

        var containingType = fieldSymbol.ContainingType;
        foreach (var symbol in symbols)
        {
            if (symbol is not (IFieldSymbol or IPropertySymbol or IEventSymbol))
                continue;

            if (SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, fieldSymbol.OriginalDefinition))
                continue;

            if (containingType != null && IsTypeOrBaseOf(symbol.ContainingType, containingType))
                continue;

            return true;
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="candidate"/> is <paramref name="type"/> or one of
    /// its base classes (compared by original definition).
    /// </summary>
    private static bool IsTypeOrBaseOf(INamedTypeSymbol? candidate, INamedTypeSymbol type)
    {
        if (candidate == null)
            return false;

        for (var current = type; current != null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, candidate.OriginalDefinition))
                return true;
        }

        return false;
    }

    /// <summary>
    /// A rewritten external write or read of a struct field becomes a property
    /// access, which requires the receiver to already be definitely assigned.
    /// Field-by-field assignment of an unassigned struct local or <c>out</c>
    /// parameter (<c>Pt p; p.x = 3;</c> / <c>void Make(out Pt p) { p.x = 1; }</c>),
    /// including through a nested struct field (<c>w.p.x</c>, CS0170) or a
    /// constructed generic struct, would then fail with CS0165 / CS0269 / CS0170 / CS9015
    /// (#3425).
    /// </summary>
    private static async Task<(string FilePath, int Line)?> FindUnassignedStructReceiverAsync(
        IReadOnlyList<ReferenceLocation> references,
        IFieldSymbol field,
        CancellationToken cancellationToken)
    {
        var structType = field.ContainingType;
        if (structType is not { TypeKind: TypeKind.Struct })
            return null;

        var models = new Dictionary<DocumentId, SemanticModel?>();
        foreach (var reference in references)
        {
            if (reference.Location.Kind != LocationKind.SourceFile)
                continue;

            var document = reference.Document;
            if (!models.TryGetValue(document.Id, out var model))
            {
                model = await document.GetSemanticModelAsync(cancellationToken);
                models[document.Id] = model;
            }

            if (model == null)
                continue;

            var root = await document.GetSyntaxRootAsync(cancellationToken);
            if (root == null)
                continue;

            var node = root.FindNode(reference.Location.SourceSpan, getInnermostNodeForTie: true);
            var identifier = node as IdentifierNameSyntax ??
                node.FirstAncestorOrSelf<IdentifierNameSyntax>();
            if (identifier == null)
                continue;

            if (identifier.Parent is not MemberAccessExpressionSyntax memberAccess ||
                memberAccess.Name != identifier)
            {
                continue;
            }

            var receiverRoot = GetStructAssignmentRoot(
                model, memberAccess.Expression, cancellationToken);
            if (receiverRoot == null)
                continue;

            if (IsDefinitelyAssignedBefore(model, receiverRoot, identifier))
                continue;

            var line = reference.Location.GetLineSpan().StartLinePosition.Line + 1;
            return (document.FilePath ?? string.Empty, line);
        }

        return null;
    }

    /// <summary>
    /// The leftmost local or <c>out</c> parameter of a struct type in
    /// <paramref name="receiver"/>, walking through nested field / property
    /// access (<c>w.p</c> in <c>w.p.x</c>). A bare instance field in that
    /// field's struct constructor (<c>p.x</c> for <c>this.p.x</c>) is
    /// rooted at implicit <c>this</c>, gated on language version like an
    /// explicit <c>this</c>. Constructed generic structs are included via
    /// <c>OriginalDefinition</c>.
    /// </summary>
    private static ISymbol? GetStructAssignmentRoot(
        SemanticModel model,
        ExpressionSyntax receiver,
        CancellationToken cancellationToken)
    {
        var current = receiver;
        while (true)
        {
            while (current is ParenthesizedExpressionSyntax parenthesized)
                current = parenthesized.Expression;

            var symbol = model.GetSymbolInfo(current, cancellationToken).Symbol;
            if (symbol is IParameterSymbol { IsThis: true } thisParameter)
            {
                // Before C# 11, `this.p.x = a` in a struct constructor is
                // CS9015 (no auto-default). From C# 11 the rewrite is legal.
                return IsStructType(thisParameter.Type)
                    && RequiresStructThisDefiniteAssignment(current.SyntaxTree)
                    ? thisParameter
                    : null;
            }

            if (symbol is ILocalSymbol or IParameterSymbol)
            {
                var type = symbol switch
                {
                    ILocalSymbol local => local.Type,
                    IParameterSymbol parameter => parameter.Type,
                    _ => null
                };
                return IsStructType(type) ? symbol : null;
            }

            if (current is MemberAccessExpressionSyntax member)
            {
                current = member.Expression;
                // A class-typed hop (`s.h.pt`) does not depend on definite
                // assignment of an outer struct local (`s`).
                if (model.GetTypeInfo(current, cancellationToken).Type is { IsReferenceType: true })
                    return null;
                continue;
            }

            // Bare `p.x` in `Other(int a) { p.x = a; }` binds `p` to a
            // field, not a member access, so implicit this is the root.
            return TryGetImplicitThisRoot(model, current, symbol, cancellationToken);
        }
    }

    private static bool IsStructType(ITypeSymbol? type) =>
        type is { TypeKind: TypeKind.Struct } ||
        type?.OriginalDefinition is { TypeKind: TypeKind.Struct };

    /// <summary>
    /// True when <paramref name="variable"/> is definitely assigned on entry
    /// to the statement or expression that contains <paramref name="node"/>.
    /// Parameters other than <c>out</c> are assigned at the start of the method.
    /// A use inside a local function is safe only when the variable is
    /// definitely assigned at every invocation or method-group use of that
    /// function (C# checks captures at each call site, not at the declaration).
    /// When data flow cannot be analyzed, returns false so the encapsulate
    /// is refused rather than emitting CS0165 / CS0269 / CS0170 / CS9015.
    /// </summary>
    private static bool IsDefinitelyAssignedBefore(
        SemanticModel model,
        ISymbol variable,
        SyntaxNode node)
    {
        // Ordinary (non-this) parameters are assigned at method entry.
        // The implicit <c>this</c> of a struct constructor is an <c>out</c>
        // parameter and is handled below (gated on language version at
        // the root).
        if (variable is IParameterSymbol { IsThis: false, RefKind: not RefKind.Out })
            return true;

        if (IsAssignedOnEntryAt(model, variable, node))
            return true;

        // Lambdas: a capture is safe when the variable is assigned on entry
        // to the lambda. Local functions are not checked here — see
        // <see cref="IsLocalFunctionCaptureAssignedAtCallSites"/>.
        for (var current = node.Parent; current != null; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax
                && IsAssignedOnEntryAt(model, variable, current))
            {
                return true;
            }
        }

        if (node.FirstAncestorOrSelf<LocalFunctionStatementSyntax>() is not null)
            return IsLocalFunctionCaptureAssignedAtCallSites(model, variable, node);

        return false;
    }

    /// <summary>
    /// True when <paramref name="variable"/> is definitely assigned on entry
    /// to every invocation or method-group use of the local function that
    /// contains <paramref name="node"/>. Recursive uses inside the function
    /// are ignored.
    /// </summary>
    private static bool IsLocalFunctionCaptureAssignedAtCallSites(
        SemanticModel model,
        ISymbol variable,
        SyntaxNode node)
    {
        var localFunction = node.FirstAncestorOrSelf<LocalFunctionStatementSyntax>();
        if (localFunction is null)
            return false;

        var functionSymbol = model.GetDeclaredSymbol(localFunction);
        if (functionSymbol is null || localFunction.Parent is not { } scope)
            return false;

        var sites = 0;
        foreach (var identifier in scope.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (IsInsideLocalFunctionBody(identifier, localFunction))
                continue;

            var referenced = model.GetSymbolInfo(identifier).Symbol;
            if (referenced is null
                || !SymbolEqualityComparer.Default.Equals(referenced, functionSymbol)
                    && !SymbolEqualityComparer.Default.Equals(
                        referenced.OriginalDefinition, functionSymbol))
            {
                continue;
            }

            sites++;
            if (!IsAssignedOnEntryAt(model, variable, identifier))
                return false;
        }

        return sites > 0;
    }

    private static bool IsInsideLocalFunctionBody(
        SyntaxNode node, LocalFunctionStatementSyntax localFunction)
    {
        if (localFunction.Body is { } body && body.Span.Contains(node.Span))
            return true;
        if (localFunction.ExpressionBody is { } expressionBody
            && expressionBody.Span.Contains(node.Span))
        {
            return true;
        }

        return false;
    }

    private static bool IsAssignedOnEntryAt(SemanticModel model, ISymbol variable, SyntaxNode node)
    {
        // Start at the member access (`p.x`) rather than the identifier, so
        // the region is the use itself. Prefer the innermost expression that
        // data-flow accepts so a `for` condition/incrementor and an
        // assignment earlier in the same statement are visible, instead of
        // the whole <see cref="ForStatementSyntax"/> (whose entry is before
        // the declaration) or the whole expression-bodied member.
        var start = node.Parent is MemberAccessExpressionSyntax { Name: { } name } member
                    && name == node
            ? member
            : node;

        for (var current = start; current != null; current = current.Parent)
        {
            if (current is ExpressionSyntax expression)
            {
                var dataFlow = model.AnalyzeDataFlow(expression);
                if (dataFlow is { Succeeded: true })
                    return IsAssignedOnEntry(dataFlow, variable);
                continue;
            }

            if (current is ForStatementSyntax forStatement)
                return IsAssignedInForRegion(model, variable, node, forStatement);

            if (current is StatementSyntax statement)
                return IsAssignedOnEntry(model.AnalyzeDataFlow(statement), variable);

            if (current is ArrowExpressionClauseSyntax arrow)
                return IsAssignedOnEntry(model.AnalyzeDataFlow(arrow.Expression), variable);
        }

        return false;
    }

    private static bool IsAssignedInForRegion(
        SemanticModel model,
        ISymbol variable,
        SyntaxNode node,
        ForStatementSyntax forStatement)
    {
        if (forStatement.Condition is { } condition
            && condition.Span.Contains(node.Span))
        {
            return IsAssignedOnEntry(model.AnalyzeDataFlow(condition), variable);
        }

        foreach (var incrementor in forStatement.Incrementors)
        {
            if (incrementor.Span.Contains(node.Span))
                return IsAssignedOnEntry(model.AnalyzeDataFlow(incrementor), variable);
        }

        if (forStatement.Statement.Span.Contains(node.Span))
            return IsAssignedOnEntry(model.AnalyzeDataFlow(forStatement.Statement), variable);

        foreach (var initializer in forStatement.Initializers)
        {
            if (initializer.Span.Contains(node.Span))
                return IsAssignedOnEntry(model.AnalyzeDataFlow(initializer), variable);
        }

        return false;
    }

    private static bool RequiresStructThisDefiniteAssignment(SyntaxTree tree) =>
        tree.Options is not CSharpParseOptions parseOptions
        || parseOptions.LanguageVersion.MapSpecifiedToEffectiveVersion() < LanguageVersion.CSharp11;

    /// <summary>
    /// When <paramref name="receiver"/> is a bare instance field of a struct,
    /// used inside that struct's instance constructor, the assignment root
    /// is implicit <c>this</c> — the same C# &lt; 11 CS9015 gate as
    /// <c>this.p.x</c>. From C# 11, returns null so the encapsulate is
    /// allowed. After <c>: this()</c>, data flow treats <c>this</c> as
    /// assigned and the rewrite still succeeds at C# 10.
    /// </summary>
    private static IParameterSymbol? TryGetImplicitThisRoot(
        SemanticModel model,
        ExpressionSyntax receiver,
        ISymbol? symbol,
        CancellationToken cancellationToken)
    {
        if (symbol is not IFieldSymbol { IsStatic: false } field)
            return null;
        if (!IsStructType(field.ContainingType))
            return null;
        if (!RequiresStructThisDefiniteAssignment(receiver.SyntaxTree))
            return null;
        if (!IsInsideInstanceConstructorOf(
                model, receiver, field.ContainingType, cancellationToken))
        {
            return null;
        }

        return TryGetImplicitThisParameter(model, receiver);
    }

    private static bool IsInsideInstanceConstructorOf(
        SemanticModel model,
        SyntaxNode node,
        INamedTypeSymbol structType,
        CancellationToken cancellationToken)
    {
        var constructor = node.FirstAncestorOrSelf<ConstructorDeclarationSyntax>();
        if (constructor is null || constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
            return false;

        var symbol = model.GetDeclaredSymbol(constructor, cancellationToken);
        return symbol is { MethodKind: MethodKind.Constructor, IsStatic: false }
            && SymbolEqualityComparer.Default.Equals(symbol.ContainingType, structType);
    }

    private static IParameterSymbol? TryGetImplicitThisParameter(
        SemanticModel model, SyntaxNode node)
    {
        var info = model.GetSpeculativeSymbolInfo(
            node.SpanStart,
            SyntaxFactory.ThisExpression(),
            SpeculativeBindingOption.BindAsExpression);
        return info.Symbol is IParameterSymbol { IsThis: true } thisParameter
            ? thisParameter
            : null;
    }

    private static bool IsAssignedOnEntry(DataFlowAnalysis? dataFlow, ISymbol variable)
    {
        return dataFlow is { Succeeded: true, DefinitelyAssignedOnEntry: { } assigned } &&
               assigned.Any(symbol =>
                   SymbolEqualityComparer.Default.Equals(symbol, variable));
    }

    /// <summary>
    /// The (reference, new name) pairs <see cref="ApplyEncapsulateToSolutionAsync"/>
    /// will write: external uses follow the property (or the renamed field when
    /// references are not redirected), same-type uses follow a renamed field.
    /// </summary>
    private static IEnumerable<(ReferenceLocation Reference, string Replacement)> PlannedReferenceRewrites(
        IReadOnlyList<ReferenceLocation> externalReferences,
        IReadOnlyList<ReferenceLocation> internalReferences,
        string propertyName,
        string newFieldName,
        bool fieldRenamed,
        bool updateReferences)
    {
        var externalReplacement = updateReferences
            ? propertyName
            : fieldRenamed ? newFieldName : null;
        if (externalReplacement != null)
        {
            foreach (var reference in externalReferences)
                yield return (reference, externalReplacement);
        }

        if (fieldRenamed)
        {
            foreach (var reference in internalReferences)
                yield return (reference, newFieldName);
        }
    }

    private static async Task<Solution> ApplyEncapsulateToSolutionAsync(
        Document document,
        SyntaxNode root,
        VariableDeclaratorSyntax fieldDeclarator,
        FieldDeclarationSyntax fieldDeclaration,
        IFieldSymbol fieldSymbol,
        string fieldName,
        string propertyName,
        PropertyDeclarationSyntax property,
        IReadOnlyList<ReferenceLocation> externalReferences,
        IReadOnlyList<ReferenceLocation> internalReferences,
        string newFieldName,
        bool fieldRenamed,
        bool updateReferences,
        CancellationToken cancellationToken)
    {
        // A renamed backing field (`@foo` -> `_foo`) renames the selected
        // declarator and carries uses inside the same declaration along
        // (`static int @foo = 1, copy = foo;` -> `copy = _foo`), because
        // the same-type reference rewrite below skips the field
        // declaration it replaces wholesale.
        var newFieldDeclaration = fieldDeclaration;
        if (fieldRenamed)
        {
            var declarationIdentifiers = EnumerateSameFileIdentifiers(
                    root, document.Id, internalReferences, fieldName)
                .Where(identifier => fieldDeclaration.Span.Contains(identifier.Span))
                .ToList();
            newFieldDeclaration = fieldDeclaration.ReplaceNodes(
                declarationIdentifiers.Cast<SyntaxNode>().Append(fieldDeclarator),
                (original, rewritten) => original == fieldDeclarator
                    ? ((VariableDeclaratorSyntax)rewritten).WithIdentifier(SyntaxFactory.Identifier(newFieldName))
                    : SyntaxFactory.IdentifierName(newFieldName).WithTriviaFrom(original));

            // Update property to use new field name
            property = UpdatePropertyFieldName(property, newFieldName);
        }

        // Make field private if it's not already
        if (fieldSymbol.DeclaredAccessibility != Accessibility.Private)
        {
            var newModifiers = SyntaxFactory.TokenList(
                fieldDeclaration.Modifiers.Where(m =>
                    !m.IsKind(SyntaxKind.PublicKeyword) &&
                    !m.IsKind(SyntaxKind.ProtectedKeyword) &&
                    !m.IsKind(SyntaxKind.InternalKeyword))
                .Prepend(SyntaxFactory.Token(SyntaxKind.PrivateKeyword)));

            newFieldDeclaration = newFieldDeclaration.WithModifiers(newModifiers);
        }

        // Redirect to the property when updateReferences is true. When false,
        // still rewrite to the renamed backing field so callers stay on the
        // field (`name` → `_name`) instead of a name that no longer exists.
        var referenceReplacement = updateReferences
            ? propertyName
            : fieldRenamed ? newFieldName : null;

        // Fresh instance per execution. A static annotation is shared
        // across operations; after CommitChanges the in-memory solution
        // can still carry it, so a later encapsulate on another same-named
        // field would recover the stale node via FirstOrDefault.
        // Today's rematch First by fieldName / containing type name is
        // not enough — it retargets a nested same-named field to the
        // outer declaration. Same-file external identifiers also shift
        // when the property is inserted; annotate those before the
        // rewrite rather than rematching a stale SourceSpan.
        var fieldAnnotation = new SyntaxAnnotation("encapsulate-field-target");
        var refAnnotation = new SyntaxAnnotation("encapsulate-field-external-ref");
        var internalRefAnnotation = new SyntaxAnnotation("encapsulate-field-internal-ref");
        newFieldDeclaration = newFieldDeclaration.WithAdditionalAnnotations(fieldAnnotation);

        var replacements = new Dictionary<SyntaxNode, SyntaxNode> { [fieldDeclaration] = newFieldDeclaration };
        if (referenceReplacement != null)
        {
            foreach (var identifier in EnumerateSameFileIdentifiers(
                         root, document.Id, externalReferences, fieldName))
            {
                replacements[identifier] = identifier.WithAdditionalAnnotations(refAnnotation);
            }
        }

        // A renamed backing field (`foo` / `@foo` -> `_foo`) must also
        // carry same-type uses along, otherwise `Display() => foo` binds to
        // a name that no longer exists.
        if (fieldRenamed)
        {
            foreach (var identifier in EnumerateSameFileIdentifiers(
                         root, document.Id, internalReferences, fieldName))
            {
                if (fieldDeclaration.Span.Contains(identifier.Span))
                    continue;
                replacements[identifier] = identifier.WithAdditionalAnnotations(internalRefAnnotation);
            }
        }

        var newRoot = root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]);

        var updatedFieldDecl = newRoot.GetAnnotatedNodes(fieldAnnotation)
            .OfType<FieldDeclarationSyntax>()
            .FirstOrDefault()
            ?? throw new RefactoringException(
                ErrorCodes.RoslynError,
                "Could not recover the selected field after rewrite.");

        var updatedContainingType = updatedFieldDecl.Ancestors()
            .OfType<TypeDeclarationSyntax>()
            .FirstOrDefault()
            ?? throw new RefactoringException(
                ErrorCodes.RoslynError,
                "Could not recover the selected field's containing type after rewrite.");

        var fieldIndex = updatedContainingType.Members.IndexOf(updatedFieldDecl);
        var newMembers = updatedContainingType.Members.Insert(
            fieldIndex + 1,
            property.WithLeadingTrivia(SyntaxFactory.CarriageReturnLineFeed, SyntaxFactory.CarriageReturnLineFeed)
                   .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed));

        var newContainingType = updatedContainingType.WithMembers(newMembers);
        newRoot = newRoot.ReplaceNode(updatedContainingType, newContainingType);

        if (referenceReplacement != null)
        {
            var annotatedRefs = newRoot.GetAnnotatedNodes(refAnnotation)
                .OfType<IdentifierNameSyntax>()
                .ToList();
            if (annotatedRefs.Count > 0)
            {
                newRoot = newRoot.ReplaceNodes(
                    annotatedRefs,
                    (original, _) => SyntaxFactory.IdentifierName(referenceReplacement)
                        .WithTriviaFrom(original));
            }
        }

        if (fieldRenamed)
        {
            var annotatedInternalRefs = newRoot.GetAnnotatedNodes(internalRefAnnotation)
                .OfType<IdentifierNameSyntax>()
                .ToList();
            if (annotatedInternalRefs.Count > 0)
            {
                newRoot = newRoot.ReplaceNodes(
                    annotatedInternalRefs,
                    (original, _) => SyntaxFactory.IdentifierName(newFieldName)
                        .WithTriviaFrom(original));
            }
        }

        var stillAnnotated = newRoot.GetAnnotatedNodes(fieldAnnotation).FirstOrDefault();
        if (stillAnnotated != null)
            newRoot = newRoot.ReplaceNode(stillAnnotated, stillAnnotated.WithoutAnnotations(fieldAnnotation));

        var newSolution = document.WithSyntaxRoot(newRoot).Project.Solution;

        // Cross-file rewrites: external references follow
        // referenceReplacement; same-type references in other partial
        // declarations follow a renamed backing field.
        var crossFileRewrites = new List<(ReferenceLocation Reference, string Replacement)>();
        if (referenceReplacement != null)
            crossFileRewrites.AddRange(externalReferences.Select(r => (r, referenceReplacement)));
        if (fieldRenamed)
            crossFileRewrites.AddRange(internalReferences.Select(r => (r, newFieldName)));

        if (crossFileRewrites.Count > 0)
        {
            // Group by document and rewrite from the pre-replacement root
            // so later SourceSpans stay valid after the first identifier
            // in that file is replaced.
            foreach (var group in crossFileRewrites
                .Where(rewrite => rewrite.Reference.Document.Id != document.Id)
                .GroupBy(rewrite => rewrite.Reference.Document.Id))
            {
                var refDoc = newSolution.GetDocument(group.Key);
                if (refDoc == null) continue;

                var refRoot = await refDoc.GetSyntaxRootAsync(cancellationToken);
                if (refRoot == null) continue;

                var identifiers = new Dictionary<IdentifierNameSyntax, string>();
                foreach (var (reference, replacement) in group)
                {
                    var refNode = refRoot.FindNode(
                        reference.Location.SourceSpan, getInnermostNodeForTie: true);
                    if (refNode is IdentifierNameSyntax identifier &&
                        IdentifierMatchesField(identifier, fieldName))
                    {
                        identifiers.TryAdd(identifier, replacement);
                    }
                }

                if (identifiers.Count == 0)
                    continue;

                var newRefRoot = refRoot.ReplaceNodes(
                    identifiers.Keys,
                    (original, _) => SyntaxFactory.IdentifierName(identifiers[original])
                        .WithTriviaFrom(original));
                newSolution = refDoc.WithSyntaxRoot(newRefRoot).Project.Solution;
            }
        }

        // Inactive preprocessor branches are disabled trivia, invisible to
        // SymbolFinder, so the semantic rewrites above leave them stale: a
        // same-type use in `#if !DEBUG` stayed `foo` after the backing field
        // became `_foo`, breaking the Release build (#3477). Rewrite whole-word
        // `foo` / `@foo` there with the same replacement the semantic rewrite
        // would pick: the renamed backing field inside the containing type, the
        // property (or the renamed backing field when updateReferences is false)
        // elsewhere.
        if (fieldRenamed)
        {
            newSolution = await RewriteInactiveFieldTextAsync(
                newSolution,
                fieldSymbol,
                fieldName,
                newFieldName,
                cancellationToken);
        }

        return newSolution;
    }

    /// <summary>
    /// Finds a field by <paramref name="fieldName"/>. Omitted
    /// <paramref name="column"/> keeps today's fieldName + optional
    /// <paramref name="line"/> pick, including omitted-line field
    /// <c>VariableDeclaratorSyntax</c> <c>FirstOrDefault</c> and
    /// line-only exclusive-end coverage (<see cref="SpanCoverage.SpanCoversLine(FileLinePositionSpan, int)"/>).
    /// Do not force column 1 when omitted. Locals and other non-field
    /// declarators stay excluded. Column without line keeps today's
    /// <c>FirstOrDefault</c> after the fieldName filter rather than
    /// substituting each candidate's own start line. When column is set
    /// with line, picks the field whose identifier or declaration span
    /// covers that 1-based column (same exclusive-end coverage as
    /// <c>UseBaseTypeOperation.SpanCoversColumn</c> /
    /// <c>PushMembersDownOperation.SpanCoversColumn</c> /
    /// <c>PullMembersUpOperation.SpanCoversColumn</c>). Prefer the
    /// identifier hit, then the smallest covering declarator or field.
    /// Nested types participate. Do not require the declaration to start
    /// on <paramref name="line"/> when column is set — a split
    /// declaration may put the identifier on a continuation line. If
    /// column is set with line and nothing covers that position, return
    /// null (<c>FieldNotFound</c>) rather than falling back to
    /// first-match. Line-only with no covering span also returns null
    /// (today's <c>FieldNotFound</c>). After the rewrite rematches the
    /// selected field, recover it from the per-execution syntax
    /// annotation — do not reuse a pre-rewrite SpanStart or line.
    /// </summary>
    internal static VariableDeclaratorSyntax? FindFieldDeclarator(
        SyntaxNode root,
        string fieldName,
        int? line,
        int? column = null)
    {
        var matches = root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(IsMatchingFieldDeclarator)
            .ToList();

        // Column without line is not a source position: substituting each
        // candidate's own start line would match every equally-aligned
        // same-name field and could silently pick the shortest. Keep
        // today's FirstOrDefault after the fieldName filter.
        if (column.HasValue && !line.HasValue)
            return matches.FirstOrDefault();

        if (column.HasValue)
        {
            // Do not require the declaration to start on `line` — a split
            // field's identifier may live on a continuation line whose
            // declaration span still covers that column. Prefer the
            // identifier hit, then the smallest covering declarator or
            // field (nested over outer). Do not silently pick the first
            // when a covering node exists elsewhere — scan every
            // candidate. If nothing covers this position, keep today's
            // not-found (null) rather than inventing a first-match.
            return matches
                .Where(declarator => FieldCoverage.FieldCoversColumn(declarator, line!.Value, column.Value))
                .OrderBy(declarator => FieldCoverage.IdentifierCoversColumn(declarator, line!.Value, column.Value) ? 0 : 1)
                .ThenBy(declarator => FieldCoverage.SmallestCoveringSpanLength(declarator, line!.Value, column.Value))
                .FirstOrDefault();
        }

        if (!line.HasValue)
            return matches.FirstOrDefault();

        return matches
            .Where(declarator => FieldCoverage.FieldCoversLine(declarator, line.Value))
            .OrderBy(declarator => FieldCoverage.IdentifierCoversLine(declarator, line.Value) ? 0 : 1)
            .ThenBy(declarator => FieldCoverage.SmallestCoveringSpanLength(declarator, line.Value))
            .FirstOrDefault();

        bool IsMatchingFieldDeclarator(VariableDeclaratorSyntax declarator) =>
            declarator.Identifier.Text == fieldName &&
            IsFieldDeclarator(declarator);
    }

    /// <summary>
    /// True when the reference lives in the selected field's containing
    /// type (same-class / same-type). File-path equality is not enough:
    /// an outer or sibling type in the same source file is external.
    /// Innermost enclosing <c>TypeDeclarationSyntax</c> is matched to
    /// <paramref name="containingType"/>'s declaring syntax so a nested
    /// type is not treated as the outer type, and a later partial of the
    /// selected type still counts as same-type.
    /// </summary>
    internal static bool IsInsideContainingType(
        ReferenceLocation location,
        INamedTypeSymbol containingType)
    {
        var source = location.Location;
        if (!source.IsInSource || source.SourceTree == null)
            return false;

        var node = source.SourceTree.GetRoot().FindNode(source.SourceSpan, getInnermostNodeForTie: true);
        var innermost = node.FirstAncestorOrSelf<TypeDeclarationSyntax>();
        if (innermost == null)
            return false;

        foreach (var syntaxRef in containingType.DeclaringSyntaxReferences)
        {
            if (syntaxRef.SyntaxTree == innermost.SyntaxTree && syntaxRef.Span == innermost.Span)
                return true;
        }

        return false;
    }

    private static IEnumerable<IdentifierNameSyntax> EnumerateSameFileIdentifiers(
        SyntaxNode root,
        DocumentId documentId,
        IEnumerable<ReferenceLocation> references,
        string fieldName)
    {
        var seen = new HashSet<IdentifierNameSyntax>();
        foreach (var reference in references)
        {
            if (reference.Document.Id != documentId)
                continue;

            var refNode = root.FindNode(reference.Location.SourceSpan, getInnermostNodeForTie: true);
            if (refNode is IdentifierNameSyntax identifier &&
                IdentifierMatchesField(identifier, fieldName) &&
                seen.Add(identifier))
            {
                yield return identifier;
            }
        }
    }

    /// <summary>
    /// True when <paramref name="identifier"/> names <paramref name="fieldName"/>,
    /// comparing unescaped values so a verbatim declaration (<c>@foo</c>)
    /// matches a plain use (<c>foo</c>) and vice versa.
    /// </summary>
    private static bool IdentifierMatchesField(IdentifierNameSyntax identifier, string fieldName) =>
        identifier.Identifier.ValueText == SyntaxIdentifierValidation.NormalizeIdentifier(fieldName);

    /// <summary>
    /// Derives a property name from <paramref name="fieldName"/> by
    /// stripping a leading underscore and capitalizing the first letter.
    /// </summary>
    internal static string DerivePropertyName(string fieldName)
    {
        // Strip a verbatim '@' (e.g. '@class' -> 'class') before deriving
        // so the result is a plain identifier ('Class'), then remove a
        // leading underscore if present.
        var name = SyntaxIdentifierValidation.NormalizeIdentifier(fieldName).TrimStart('_');

        // Capitalize first letter
        if (name.Length > 0)
        {
            name = char.ToUpperInvariant(name[0]) + name.Substring(1);
        }

        return name;
    }

    /// <summary>
    /// True when <paramref name="propertyName"/> and <paramref name="fieldName"/>
    /// differ only by case or a verbatim <c>@</c> prefix, so the backing
    /// field must be renamed.
    /// </summary>
    internal static bool PropertyNameConflictsWithField(string propertyName, string fieldName) =>
        SyntaxIdentifierValidation.NormalizeIdentifier(propertyName).Equals(
            SyntaxIdentifierValidation.NormalizeIdentifier(fieldName),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Derives the renamed backing field name (<c>_camelCase</c>) from
    /// <paramref name="fieldName"/>, stripping a verbatim <c>@</c> first so
    /// <c>@class</c> becomes <c>_class</c> rather than the invalid <c>_@class</c>.
    /// </summary>
    internal static string DeriveBackingFieldName(string fieldName)
    {
        var bare = SyntaxIdentifierValidation.NormalizeIdentifier(fieldName);
        return "_" + char.ToLowerInvariant(bare[0]) + bare.Substring(1);
    }

    private static PropertyDeclarationSyntax UpdatePropertyFieldName(
        PropertyDeclarationSyntax property,
        string newFieldName)
    {
        return property.ReplaceNodes(
            property.DescendantNodes().OfType<IdentifierNameSyntax>(),
            (original, rewritten) =>
            {
                // Check if this identifier is the field reference in getter/setter
                if (original.Parent is ReturnStatementSyntax ||
                    (original.Parent is AssignmentExpressionSyntax assign && assign.Left == original))
                {
                    return SyntaxFactory.IdentifierName(newFieldName).WithTriviaFrom(original);
                }
                return rewritten;
            });
    }

    private static async Task<RefactoringResult> CreatePreviewResultAsync(
        Guid operationId,
        EncapsulateFieldParams @params,
        FieldDeclarationSyntax fieldDeclaration,
        Document? newDocument,
        INamedTypeSymbol containingType,
        string newFieldName,
        string propertyName,
        int externalRefCount,
        bool fieldRenamed,
        CancellationToken cancellationToken)
    {
        // Locate the rewritten field and new property through the containing type's symbol in the computed
        // compilation (metadata name, so E vs E<T> and A.E vs B.E stay distinct), not by short type name,
        // which could pick another same-named type's existing property (#3066 review).
        var afterParts = new List<string>();
        if (newDocument != null &&
            await newDocument.GetSyntaxTreeAsync(cancellationToken) is { } newTree &&
            await newDocument.Project.GetCompilationAsync(cancellationToken) is { } newCompilation &&
            newCompilation.Assembly.GetTypeByMetadataName(GetMetadataName(containingType)) is { } newType)
        {
            afterParts.AddRange(DeclarationsInTree<IFieldSymbol, FieldDeclarationSyntax>(newType, newFieldName, newTree, cancellationToken));
            afterParts.AddRange(DeclarationsInTree<IPropertySymbol, PropertyDeclarationSyntax>(newType, propertyName, newTree, cancellationToken));
        }

        var pendingChanges = new List<PendingChange>
        {
            new()
            {
                File = @params.SourceFile!,
                ChangeType = ChangeKind.Modify,
                Description = DescribeReferenceUpdates(
                    @params.FieldName!,
                    propertyName,
                    @params.UpdateReferences,
                    externalRefCount,
                    fieldRenamed),
                BeforeSnippet = fieldDeclaration.ToString(),
                AfterSnippet = string.Join("\n\n", afterParts)
            }
        };

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    private static IEnumerable<string> DeclarationsInTree<TSymbol, TSyntax>(
        INamedTypeSymbol type,
        string memberName,
        SyntaxTree tree,
        CancellationToken cancellationToken)
        where TSymbol : ISymbol
        where TSyntax : MemberDeclarationSyntax =>
        type.GetMembers(memberName)
            .OfType<TSymbol>()
            .SelectMany(member => member.DeclaringSyntaxReferences)
            .Where(reference => reference.SyntaxTree == tree)
            .Select(reference => reference.GetSyntax(cancellationToken).FirstAncestorOrSelf<TSyntax>())
            .OfType<TSyntax>()
            .Distinct()
            .OrderBy(declaration => declaration.SpanStart)
            .Select(declaration => declaration.ToString());

    /// <summary>
    /// CLR metadata name (<c>Ns.Outer+Inner`1</c>) for <see cref="IAssemblySymbol.GetTypeByMetadataName"/>.
    /// </summary>
    private static string GetMetadataName(INamedTypeSymbol type)
    {
        if (type.ContainingType != null)
            return GetMetadataName(type.ContainingType) + "+" + type.MetadataName;

        var namespaces = new Stack<string>();
        for (var ns = type.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
            namespaces.Push(ns.MetadataName);

        return namespaces.Count == 0 ? type.MetadataName : string.Join(".", namespaces) + "." + type.MetadataName;
    }

    internal static string DescribeReferenceUpdates(
        string fieldName,
        string propertyName,
        bool updateReferences,
        int externalRefCount,
        bool fieldRenamed = false)
    {
        var referenceClause = updateReferences
            ? $"{externalRefCount} external references to update"
            : fieldRenamed
                ? $"{externalRefCount} external references will follow the renamed backing field"
                : "external references will not be updated";
        return $"Encapsulate field '{fieldName}' as property '{propertyName}' ({referenceClause})";
    }


    /// <summary>
    /// A planned rewrite of one disabled-text trivia, or the reason the
    /// inactive text cannot be rewritten safely (#3477).
    /// </summary>
    private sealed class InactiveRewritePlan
    {
        public List<(DocumentId DocumentId, SyntaxTrivia Original, string Rewritten)> Edits { get; } = new();

        public string? NameCollisionMessage { get; set; }

        public string? AmbiguityMessage { get; set; }
    }

    /// <summary>
    /// Plans the rewrite of the field's uses in disabled preprocessor text
    /// (#3477) and records, instead of guessing, any collision or ambiguity.
    /// </summary>
    private static async Task<InactiveRewritePlan> PlanInactiveFieldRewritesAsync(
        Solution solution,
        IFieldSymbol fieldSymbol,
        string fieldName,
        string newFieldName,
        CancellationToken cancellationToken)
    {
        var plan = new InactiveRewritePlan();
        var bareFieldName = SyntaxIdentifierValidation.NormalizeIdentifier(fieldName);
        var bareNewName = SyntaxIdentifierValidation.NormalizeIdentifier(newFieldName);
        var containingType = fieldSymbol.ContainingType;
        var containingMetadataName = GetMetadataName(containingType);

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!document.SupportsSyntaxTree || document is SourceGeneratedDocument)
                    continue;

                var root = await document.GetSyntaxRootAsync(cancellationToken);
                if (root == null)
                    continue;

                SemanticModel? model = null;
                List<TextSpan>? typeBodies = null;
                foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
                {
                    if (!trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                        continue;

                    var original = trivia.ToFullString();
                    if (!original.Contains(bareFieldName, StringComparison.Ordinal))
                        continue;

                    model ??= await document.GetSemanticModelAsync(cancellationToken);
                    if (model == null)
                        continue;

                    // Only disabled text positioned inside the containing type's
                    // body (all partial declarations, nested type declarations
                    // excluded) can use the field by its simple name or via
                    // this. Anything else is left alone.
                    typeBodies ??= GetContainingTypeBodySpans(root, model, containingMetadataName, cancellationToken);
                    if (!typeBodies.Any(span => span.Contains(trivia.SpanStart)))
                        continue;

                    var fragment = ParseInactiveFragment(original);
                    if (fragment == null)
                    {
                        if (SyntaxFactory.ParseTokens(original).Any(token =>
                                token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == bareFieldName))
                        {
                            plan.AmbiguityMessage ??=
                                $"Cannot update inactive preprocessor text at {Path.GetFileName(document.FilePath ?? document.Name)}:{trivia.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: " +
                                $"it mentions '{bareFieldName}' but does not parse as members or statements, so the uses cannot be classified safely.";
                        }

                        continue;
                    }

                    var enclosingHidesField = HasEnclosingLocalNamed(model, trivia.SpanStart, bareFieldName);
                    var (edits, ambiguous) = CollectInactiveIdentifierEdits(
                        fragment,
                        bareFieldName,
                        newFieldName,
                        containingType.Name,
                        fieldSymbol.IsStatic,
                        enclosingHidesField);
                    var line = trivia.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                    var location = $"{Path.GetFileName(document.FilePath ?? document.Name)}:{line}";
                    if (ambiguous)
                    {
                        plan.AmbiguityMessage ??=
                            $"Cannot update inactive preprocessor text at {location}: " +
                            $"an unqualified use of '{bareFieldName}' cannot be classified as the field or as a local or parameter, so the uses cannot be rewritten safely.";
                        continue;
                    }

                    if (edits.Count == 0)
                        continue;

                    if (edits.Any(edit => !edit.IsQualified) &&
                        (FragmentMentionsIdentifier(fragment, bareNewName) ||
                         HasEnclosingLocalNamed(model, trivia.SpanStart, bareNewName)))
                    {
                        plan.NameCollisionMessage ??=
                            $"Cannot update inactive preprocessor text at {location}: " +
                            $"'{bareNewName}' is already declared or used there (or is a local or parameter in scope), so the rewritten use would bind to it instead.";
                        continue;
                    }

                    var builder = new System.Text.StringBuilder(original);
                    foreach (var edit in edits.OrderByDescending(item => item.Span.Start))
                    {
                        builder.Remove(edit.Span.Start, edit.Span.Length);
                        builder.Insert(edit.Span.Start, edit.Replacement);
                    }

                    plan.Edits.Add((document.Id, trivia, builder.ToString()));
                }
            }
        }

        return plan;
    }

    /// <summary>
    /// Throws the refusal for a plan that cannot be applied safely.
    /// </summary>
    private static void ThrowIfInactiveRewriteUnsafe(InactiveRewritePlan plan)
    {
        if (plan.NameCollisionMessage != null)
            throw new RefactoringException(ErrorCodes.NameCollision, plan.NameCollisionMessage);

        if (plan.AmbiguityMessage != null)
            throw new RefactoringException(ErrorCodes.CompilationError, plan.AmbiguityMessage);
    }

    /// <summary>
    /// Rewrites uses of the field inside disabled preprocessor trivia (#3477)
    /// to the renamed backing field. Only unqualified or <c>this.</c>-qualified
    /// uses inside the containing type's body are rewritten; see
    /// <see cref="PlanInactiveFieldRewritesAsync"/>.
    /// </summary>
    private static async Task<Solution> RewriteInactiveFieldTextAsync(
        Solution solution,
        IFieldSymbol fieldSymbol,
        string fieldName,
        string newFieldName,
        CancellationToken cancellationToken)
    {
        var plan = await PlanInactiveFieldRewritesAsync(solution, fieldSymbol, fieldName, newFieldName, cancellationToken);
        ThrowIfInactiveRewriteUnsafe(plan);

        foreach (var group in plan.Edits.GroupBy(edit => edit.DocumentId))
        {
            var document = solution.GetDocument(group.Key);
            var root = document == null ? null : await document.GetSyntaxRootAsync(cancellationToken);
            if (root == null)
                continue;

            var rewrites = group.ToDictionary(edit => edit.Original, edit => edit.Rewritten);
            root = root.ReplaceTrivia(
                rewrites.Keys,
                (original, _) => SyntaxFactory.DisabledText(rewrites[original]));
            solution = solution.WithDocumentSyntaxRoot(group.Key, root);
        }

        return solution;
    }

    /// <summary>
    /// Body spans (open brace end to close brace start) of every declaration
    /// of the containing type in this tree, minus the full spans of nested
    /// type declarations. Trivia owned by the next active token is decided by
    /// its own position, not by that token's enclosing type.
    /// </summary>
    private static List<TextSpan> GetContainingTypeBodySpans(
        SyntaxNode root,
        SemanticModel model,
        string containingMetadataName,
        CancellationToken cancellationToken)
    {
        var spans = new List<TextSpan>();
        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol declared ||
                GetMetadataName(declared) != containingMetadataName)
            {
                continue;
            }

            var open = declaration.OpenBraceToken;
            var close = declaration.CloseBraceToken;
            if (open.IsMissing || close.IsMissing)
                continue;

            var body = TextSpan.FromBounds(open.Span.End, close.SpanStart);
            var nested = declaration.Members
                .OfType<BaseTypeDeclarationSyntax>()
                .Select(member => member.Span)
                .OrderBy(span => span.Start)
                .ToList();

            var cursor = body.Start;
            foreach (var hole in nested)
            {
                if (hole.Start > cursor)
                    spans.Add(TextSpan.FromBounds(cursor, hole.Start));
                cursor = Math.Max(cursor, hole.End);
            }

            if (cursor < body.End)
                spans.Add(TextSpan.FromBounds(cursor, body.End));
        }

        return spans;
    }

    /// <summary>
    /// A parsed disabled-text fragment: the tree, the length of the wrapper
    /// prefix, and the units (top-level members, or the whole statement list)
    /// within which a declaration of the field's name hides the field.
    /// </summary>
    private sealed record InactiveFragment(SyntaxNode Root, int PrefixLength, IReadOnlyList<SyntaxNode> Units);

    /// <summary>
    /// Parses disabled text as type members first, then as statements.
    /// Returns null when neither parses without syntax errors.
    /// </summary>
    private static InactiveFragment? ParseInactiveFragment(string text)
    {
        const string MemberPrefix = "class __InactiveWrapper {\n";
        var memberTree = SyntaxFactory.ParseSyntaxTree(MemberPrefix + text + "\n}\n");
        var memberRoot = memberTree.GetRoot();
        if (!memberRoot.ContainsDiagnostics &&
            memberRoot.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault() is { } wrapper)
        {
            return new InactiveFragment(memberRoot, MemberPrefix.Length, wrapper.Members.Cast<SyntaxNode>().ToList());
        }

        const string StatementPrefix = "class __InactiveWrapper { void __M() {\n";
        var statementTree = SyntaxFactory.ParseSyntaxTree(StatementPrefix + text + "\n}}\n");
        var statementRoot = statementTree.GetRoot();
        if (!statementRoot.ContainsDiagnostics &&
            statementRoot.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { Body: { } body })
        {
            return new InactiveFragment(statementRoot, StatementPrefix.Length, new SyntaxNode[] { body });
        }

        return null;
    }

    /// <summary>
    /// True when a local, parameter, range variable or local function with
    /// this name is in scope at <paramref name="position"/>.
    /// </summary>
    private static bool HasEnclosingLocalNamed(SemanticModel model, int position, string name)
    {
        return model.LookupSymbols(position, name: name)
            .Any(symbol => symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol ||
                           symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction });
    }

    /// <summary>
    /// True when <paramref name="name"/> appears as an identifier anywhere in
    /// the fragment (declaration or use, interpolation holes included).
    /// </summary>
    private static bool FragmentMentionsIdentifier(InactiveFragment fragment, string name)
    {
        return fragment.Root.DescendantTokens().Any(token =>
            token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name);
    }

    /// <summary>
    /// Identifier edits (span relative to the disabled text) for the uses of
    /// <paramref name="bareFieldName"/> that unambiguously bind to the field:
    /// unqualified or <c>this.</c> uses, plus <c>Type.foo</c> for a static
    /// field. Declarations, named-argument and tuple/pattern labels,
    /// object-initializer and anonymous-type member names, uses on any other
    /// receiver, and uses in nested types are skipped. Qualified
    /// <c>this.foo</c> (and <c>Type.foo</c> for a static field) are rewritten
    /// even inside a member that declares a local or parameter of the same
    /// name; unqualified uses in the scope of such a declaration (or of an
    /// enclosing active local or parameter) are left unchanged. When an
    /// unqualified use cannot be classified, <c>Ambiguous</c> is true and
    /// no edits should be applied.
    /// </summary>
    private static (List<(TextSpan Span, string Replacement, bool IsQualified)> Edits, bool Ambiguous) CollectInactiveIdentifierEdits(
        InactiveFragment fragment,
        string bareFieldName,
        string replacement,
        string containingTypeName,
        bool isStaticField,
        bool enclosingHidesField)
    {
        var edits = new List<(TextSpan Span, string Replacement, bool IsQualified)>();
        if (!TryGetHidingScopes(fragment, bareFieldName, out var hidingScopes))
            return (edits, Ambiguous: true);

        foreach (var identifier in fragment.Root.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (identifier.Identifier.ValueText != bareFieldName)
                continue;

            if (identifier.Ancestors().Any(ancestor => ancestor is BaseTypeDeclarationSyntax &&
                    !(ancestor is ClassDeclarationSyntax { Identifier.ValueText: "__InactiveWrapper" })))
            {
                continue;
            }

            var isQualified = IsQualifiedFieldUse(identifier, containingTypeName, isStaticField);
            if (!isQualified && !IsFieldUseShape(identifier, containingTypeName, isStaticField))
                continue;

            if (!isQualified &&
                (enclosingHidesField || hidingScopes.Any(scope => scope.Contains(identifier.Span))))
            {
                continue;
            }

            var start = identifier.Identifier.SpanStart - fragment.PrefixLength;
            var length = identifier.Identifier.Span.Length;
            if (start < 0 || identifier.Identifier.Text == replacement)
                continue;

            edits.Add((new TextSpan(start, length), replacement, isQualified));
        }

        return (edits, Ambiguous: false);
    }

    /// <summary>
    /// True when the identifier is a <c>this.foo</c> access, or a
    /// <c>Type.foo</c> access of a static field.
    /// </summary>
    private static bool IsQualifiedFieldUse(
        IdentifierNameSyntax identifier, string containingTypeName, bool isStaticField)
    {
        return identifier.Parent is MemberAccessExpressionSyntax { Name: var name } access &&
               name == identifier &&
               (access.Expression is ThisExpressionSyntax ||
                (isStaticField &&
                 access.Expression is IdentifierNameSyntax { Identifier.ValueText: var typeName } &&
                 typeName == containingTypeName));
    }

    /// <summary>
    /// Collects the syntax spans in which <paramref name="name"/> is hidden by
    /// a local, parameter, range variable or local function in the fragment.
    /// Returns false when a declaration-like token of that name cannot be
    /// classified, so the caller can refuse rather than guess.
    /// </summary>
    private static bool TryGetHidingScopes(InactiveFragment fragment, string name, out List<TextSpan> scopes)
    {
        scopes = GetHidingScopes(fragment.Root, name);
        foreach (var token in fragment.Root.DescendantTokens())
        {
            if (!token.IsKind(SyntaxKind.IdentifierToken) || token.ValueText != name)
                continue;

            if (token.Parent is IdentifierNameSyntax or GenericNameSyntax)
                continue;

            if (IsNonHidingDeclarationToken(token))
                continue;

            if (!scopes.Any(scope => scope.Contains(token.Span)))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Member names, type names, labels and similar declarations that do not
    /// hide a field the way a local or parameter does.
    /// </summary>
    private static bool IsNonHidingDeclarationToken(SyntaxToken token)
    {
        return token.Parent is BaseTypeDeclarationSyntax
            or DelegateDeclarationSyntax
            or EnumMemberDeclarationSyntax
            or MethodDeclarationSyntax
            or ConstructorDeclarationSyntax
            or DestructorDeclarationSyntax
            or PropertyDeclarationSyntax
            or EventDeclarationSyntax
            or IndexerDeclarationSyntax
            or OperatorDeclarationSyntax
            or ConversionOperatorDeclarationSyntax
            or LabeledStatementSyntax
            or TypeParameterSyntax
            or IncompleteMemberSyntax
            or VariableDeclaratorSyntax
        {
            Parent: VariableDeclarationSyntax
            {
                Parent: FieldDeclarationSyntax or EventFieldDeclarationSyntax
            }
        };
    }

    /// <summary>
    /// Scope spans of locals, parameters, range variables and local functions
    /// named <paramref name="name"/> in <paramref name="root"/>.
    /// </summary>
    private static List<TextSpan> GetHidingScopes(SyntaxNode root, string name)
    {
        var scopes = new List<TextSpan>();

        foreach (var parameter in root.DescendantNodes().OfType<ParameterSyntax>())
        {
            if (parameter.Identifier.ValueText != name)
                continue;

            var owner = parameter.Ancestors().FirstOrDefault(ancestor =>
                ancestor is BaseMethodDeclarationSyntax
                    or LocalFunctionStatementSyntax
                    or AnonymousFunctionExpressionSyntax
                    or IndexerDeclarationSyntax
                    or TypeDeclarationSyntax);
            if (owner != null)
                scopes.Add(owner.Span);
        }

        foreach (var declarator in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (declarator.Identifier.ValueText != name)
                continue;

            if (declarator.Parent is not VariableDeclarationSyntax declaration)
                continue;

            if (declaration.Parent is FieldDeclarationSyntax or EventFieldDeclarationSyntax)
                continue;

            if (declaration.Parent is LocalDeclarationStatementSyntax local)
            {
                if (local.UsingKeyword.IsKind(SyntaxKind.UsingKeyword) && local.Parent != null)
                {
                    scopes.Add(TextSpan.FromBounds(declarator.SpanStart, local.Parent.Span.End));
                }
                else if (local.Parent != null)
                {
                    scopes.Add(local.Parent.Span);
                }

                continue;
            }

            var scoped = declaration.Parent switch
            {
                ForStatementSyntax forStatement => forStatement.Span,
                UsingStatementSyntax usingStatement => usingStatement.Span,
                FixedStatementSyntax fixedStatement => fixedStatement.Span,
                _ => declaration.Parent?.Span
            };
            if (scoped is { } scope)
                scopes.Add(scope);
        }

        foreach (var forEach in root.DescendantNodes().OfType<ForEachStatementSyntax>())
        {
            if (forEach.Identifier.ValueText == name)
                scopes.Add(forEach.Span);
        }

        foreach (var catchClause in root.DescendantNodes().OfType<CatchClauseSyntax>())
        {
            if (catchClause.Declaration?.Identifier.ValueText == name)
                scopes.Add(catchClause.Span);
        }

        foreach (var designation in root.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
        {
            if (designation.Identifier.ValueText != name)
                continue;

            if (designation.FirstAncestorOrSelf<IfStatementSyntax>() is { } ifStatement &&
                designation.Ancestors().Any(ancestor => ancestor == ifStatement.Condition ||
                    (ifStatement.Statement != null && ancestor == ifStatement.Statement) ||
                    (ifStatement.Else?.Statement != null && ancestor == ifStatement.Else.Statement)))
            {
                scopes.Add(ifStatement.Span);
                continue;
            }

            if (designation.FirstAncestorOrSelf<ForEachVariableStatementSyntax>() is { } forEachVariable)
            {
                scopes.Add(forEachVariable.Span);
                continue;
            }

            var block = designation.FirstAncestorOrSelf<BlockSyntax>();
            var statement = designation.FirstAncestorOrSelf<StatementSyntax>();
            scopes.Add(block?.Span ?? statement?.Span ?? designation.Span);
        }

        foreach (var fromClause in root.DescendantNodes().OfType<FromClauseSyntax>())
        {
            if (fromClause.Identifier.ValueText == name)
            {
                var query = fromClause.FirstAncestorOrSelf<QueryExpressionSyntax>();
                scopes.Add(query?.Span ?? fromClause.Span);
            }
        }

        foreach (var letClause in root.DescendantNodes().OfType<LetClauseSyntax>())
        {
            if (letClause.Identifier.ValueText == name)
            {
                var query = letClause.FirstAncestorOrSelf<QueryExpressionSyntax>();
                scopes.Add(query?.Span ?? letClause.Span);
            }
        }

        foreach (var joinClause in root.DescendantNodes().OfType<JoinClauseSyntax>())
        {
            if (joinClause.Identifier.ValueText == name)
            {
                var query = joinClause.FirstAncestorOrSelf<QueryExpressionSyntax>();
                scopes.Add(query?.Span ?? joinClause.Span);
            }
        }

        foreach (var intoClause in root.DescendantNodes().OfType<JoinIntoClauseSyntax>())
        {
            if (intoClause.Identifier.ValueText == name)
            {
                var query = intoClause.FirstAncestorOrSelf<QueryExpressionSyntax>();
                scopes.Add(query?.Span ?? intoClause.Span);
            }
        }

        foreach (var continuation in root.DescendantNodes().OfType<QueryContinuationSyntax>())
        {
            if (continuation.Identifier.ValueText == name)
            {
                var query = continuation.FirstAncestorOrSelf<QueryExpressionSyntax>();
                scopes.Add(query?.Span ?? continuation.Span);
            }
        }

        foreach (var localFunction in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
        {
            if (localFunction.Identifier.ValueText != name)
                continue;

            scopes.Add(localFunction.Parent?.Span ?? localFunction.Span);
        }

        return scopes;
    }

    private static bool IsFieldUseShape(IdentifierNameSyntax identifier, string containingTypeName, bool isStaticField)
    {
        switch (identifier.Parent)
        {
            case MemberAccessExpressionSyntax { Name: var name } access when name == identifier:
                return access.Expression is ThisExpressionSyntax ||
                       (isStaticField && access.Expression is IdentifierNameSyntax { Identifier.ValueText: var typeName } &&
                        typeName == containingTypeName);
            case MemberBindingExpressionSyntax:
            case QualifiedNameSyntax:
            case AliasQualifiedNameSyntax:
            case NameColonSyntax:
            case NameEqualsSyntax:
            case NameMemberCrefSyntax:
                return false;
            case AssignmentExpressionSyntax { Left: var left, Parent: InitializerExpressionSyntax initializer } when
                left == identifier && initializer.IsKind(SyntaxKind.ObjectInitializerExpression):
                return false;
            case AnonymousObjectMemberDeclaratorSyntax:
                return false;
            default:
                return true;
        }
    }
}
