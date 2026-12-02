using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.FileSystem;
using RoslynMcp.Core.Refactoring.Base;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Refactoring.Generate;

/// <summary>
/// Generates a constructor that initializes fields and/or properties.
/// Honors optional <c>line</c> / <c>column</c> to disambiguate same-named
/// types in one file (identifier preferred, then smallest containing type).
/// Honors <c>includeProperties</c> when auto-collecting members: omitted / true
/// keeps today's field + settable-property set; false uses instance fields only
/// unless <c>members</c> names a property (named resolution still considers
/// fields and settable properties).
/// Honors <c>includeInheritedMembers</c> to append accessible base-type members
/// (settable properties, not the readable-property equality collector),
/// <c>replaceExisting</c> to remove an existing non-implicit constructor
/// with the exact same signature (count, types, and RefKind) before generating
/// a fresh one, <c>visibility</c> for the generated constructor's
/// accessibility (omitted / public keeps today's public constructor),
/// and <c>copyConstructor</c> to emit a single same-type parameter whose
/// body assigns each selected member from that parameter instead of one
/// parameter per member. Derived records whose base is also a record get
/// <c>: base(other)</c> (CS8868). Ordinary classes do not unless
/// <c>classBaseCopy</c> is also true; then they emit
/// <c>: base((Base)other)</c> when the immediate base has an
/// accessible copy constructor of the base type. Unsealed record
/// copy constructors reject visibilities other than public / protected
/// (CS8878). Copy mode skips setter-only / unreadable properties.
/// <c>callBase</c> (non-copy only) emits <c>: base(...)</c> on an
/// ordinary class or record class when an accessible immediate-base
/// constructor's parameter types are a prefix of the generated
/// parameters. Record structs and structs ignore <c>callBase</c>.
/// Structs and record structs reject <c>protected</c> /
/// <c>protected internal</c> / <c>private protected</c> (CS0666) before any
/// generate, replace, or preview write. Primary constructors are not replaced.
/// Optional <c>allFiles</c> walks every C# document (or the optional single
/// <c>sourceFile</c>) and generates a constructor for every eligible type,
/// skipping ineligible types rather than throwing.
/// </summary>
public sealed class GenerateConstructorOperation : RefactoringOperationBase<GenerateConstructorParams>
{
    private static readonly HashSet<string> ProtectedVisibilities = new(StringComparer.OrdinalIgnoreCase)
    {
        "protected", "protected internal", "private protected"
    };

    private static readonly string[] CopyParameterNameCandidates = ["other", "source", "original"];

    /// <summary>
    /// CS8878: an unsealed record copy constructor must be public or protected.
    /// </summary>
    private static readonly HashSet<string> UnsealedRecordCopyVisibilities = new(StringComparer.OrdinalIgnoreCase)
    {
        "public", "protected"
    };

    /// <summary>
    /// Creates a new generate constructor operation.
    /// </summary>
    /// <param name="context">Workspace context.</param>
    public GenerateConstructorOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(GenerateConstructorParams @params) => Validate(@params);

    /// <summary>
    /// Validates generate-constructor parameters. Internal so tests can exercise
    /// input rules without loading a workspace.
    /// </summary>
    internal static void Validate(GenerateConstructorParams @params)
    {
        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.TypeName) ||
                @params.Members != null ||
                @params.Line.HasValue ||
                @params.Column.HasValue)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with typeName, members, line, or column.");
            }

            ValidateConstructorShapeFlags(@params);
            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.TypeName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "typeName is required.");

        var sourceFile = @params.SourceFile!;

        SourceFilePathHelpers.ValidateSourceFilePath(sourceFile);

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "Line number must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        ValidateConstructorShapeFlags(@params);

        if (!File.Exists(sourceFile))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {sourceFile}");
    }

    /// <summary>
    /// Visibility and constructor-shape flag combos stay valid with
    /// <c>allFiles</c> and keep today's reject-before-write rules.
    /// </summary>
    private static void ValidateConstructorShapeFlags(GenerateConstructorParams @params)
    {
        if (!string.IsNullOrWhiteSpace(@params.Visibility) && !VisibilityTokenHelpers.IsValidVisibility(@params.Visibility.Trim()))
            throw new RefactoringException(ErrorCodes.InvalidVisibility, $"Invalid visibility: {@params.Visibility}");

        if (@params.ClassBaseCopy && !@params.CopyConstructor)
        {
            throw new RefactoringException(
                ErrorCodes.ClassBaseCopyRequiresCopyConstructor,
                "classBaseCopy requires copyConstructor to be true.");
        }

        if (@params.CallBase && @params.CopyConstructor)
        {
            throw new RefactoringException(
                ErrorCodes.CallBaseConflictsWithCopyConstructor,
                "callBase cannot be combined with copyConstructor. Use classBaseCopy for copy-mode class chaining.");
        }
    }

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        GenerateConstructorParams @params,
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

        // Find the type declaration (optional line/column disambiguates same-named types)
        var typeDeclaration = TypeDeclarationHelpers.FindTypeDeclaration(root, @params.TypeName!, @params.Line, @params.Column);

        if (typeDeclaration == null)
        {
            throw new RefactoringException(
                ErrorCodes.TypeNotFound,
                $"Type '{@params.TypeName}' not found in file.");
        }

        // Get the type symbol
        var typeSymbol = semanticModel.GetDeclaredSymbol(typeDeclaration, cancellationToken) as INamedTypeSymbol;
        if (typeSymbol == null)
        {
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not resolve type symbol.");
        }

        // Check for static class
        if (typeSymbol.IsStatic)
        {
            throw new RefactoringException(
                ErrorCodes.TypeIsStatic,
                "Cannot add constructor to static class.");
        }

        // C# forbids protected members on structs / record structs (CS0666).
        // Reject before member collection, generation, replaceExisting, or preview.
        var visibility = ResolveVisibility(@params.Visibility);
        if (typeSymbol.TypeKind == TypeKind.Struct && ProtectedVisibilities.Contains(visibility))
        {
            throw new RefactoringException(
                ErrorCodes.InvalidVisibility,
                $"Cannot generate a {visibility} constructor on struct '{@params.TypeName}'. C# does not allow protected members on structs (CS0666).");
        }

        // CS8878: a copy constructor on an unsealed record must be public or protected.
        // Sealed records and record structs (implicitly sealed) may use other visibilities.
        if (@params.CopyConstructor &&
            typeSymbol.IsRecord &&
            !typeSymbol.IsSealed &&
            !UnsealedRecordCopyVisibilities.Contains(visibility))
        {
            throw new RefactoringException(
                ErrorCodes.InvalidVisibility,
                $"Cannot generate a {visibility} copy constructor on unsealed record '{@params.TypeName}'. C# requires the copy constructor to be public or protected (CS8878).");
        }

        // Get fields and properties to initialize
        var members = GetMembersToInitialize(
            typeSymbol,
            @params.Members,
            @params.IncludeProperties,
            @params.IncludeInheritedMembers,
            @params.CopyConstructor);

        if (members.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.MemberNotFound,
                "No members found to initialize in constructor.");
        }

        if (FindConditionallyDeclaredAssignedMember(typeSymbol, members, typeDeclaration) is { } conditional)
        {
            throw new RefactoringException(
                ErrorCodes.CompilationError,
                $"Cannot generate a constructor that assigns '{conditional.Name}' because it is declared under a preprocessor directive; the assignment would sit outside the directive (CS0117 / CS1061).");
        }

        // callBase prefix-matching uses generated parameter order. Inherited
        // members are typically the ones passed to the base constructor, so
        // they come first when includeInheritedMembers collected any.
        // Skip the reorder when callBase is a no-op (ineligible record
        // inheriting object, record struct / struct / object or non-class
        // base) so the documented ignore stays order-neutral.
        if (@params.CallBase && !@params.CopyConstructor && IsEligibleForCallBase(typeSymbol))
            members = OrderMembersForCallBase(members, typeSymbol);

        // Check for existing constructor with same signature or ambiguous due to optional params.
        // replaceExisting only lifts the exact-signature reject (same count/types/RefKind in order)
        // for a non-primary constructor; optional-param / required-param ambiguity still throws
        // — do not guess an overload. Primary constructors cannot be removed (their declaring
        // syntax is the type parameter list), so they stay ConstructorExists even when replacing.
        // Copy constructors compare against exactly one by-value parameter of the target type.
        var parameterTypes = @params.CopyConstructor
            ? new List<ITypeSymbol> { typeSymbol }
            : members.Select(GetMemberType).ToList();
        var newParamCount = parameterTypes.Count;
        var copyParameterName = @params.CopyConstructor ? ChooseCopyParameterName(typeSymbol) : null;
        IMethodSymbol? exactMatch = null;

        foreach (var ctor in typeSymbol.Constructors.Where(c => !c.IsImplicitlyDeclared))
        {
            // Exact signature match
            if (HasExactSignature(ctor, parameterTypes))
            {
                if (@params.ReplaceExisting && !IsPrimaryConstructor(ctor))
                {
                    exactMatch = ctor;
                    continue;
                }

                throw new RefactoringException(
                    ErrorCodes.ConstructorExists,
                    "A constructor with the same signature already exists.");
            }

            // Check for ambiguity with optional parameters
            // Case 1: New constructor could be called where existing has optional params
            var requiredParams = ctor.Parameters.TakeWhile(p => !p.IsOptional).ToList();

            if (requiredParams.Count <= newParamCount && ctor.Parameters.Length >= newParamCount)
            {
                // Check if first N types and RefKinds match (where N is new param count)
                if (ParametersMatchGeneratedSignature(ctor.Parameters.Take(newParamCount), parameterTypes))
                {
                    throw new RefactoringException(
                        ErrorCodes.ConstructorExists,
                        $"New constructor would be ambiguous with existing constructor that has optional parameters.");
                }
            }

            // Case 2: Existing constructor with fewer params could match if new constructor adds optionals
            if (requiredParams.Count == newParamCount &&
                ParametersMatchGeneratedSignature(requiredParams, parameterTypes))
            {
                throw new RefactoringException(
                    ErrorCodes.ConstructorExists,
                    $"New constructor would conflict with existing constructor's required parameters.");
            }
        }

        // Class : base((Base)other) is opt-in. Records already chain (CS8868)
        // and ignore classBaseCopy. Only an ordinary class whose immediate
        // base has an accessible Base(Base) copy constructor gets the
        // initializer; the argument is cast to the base type so that ctor wins.
        var addClassBaseCopy = @params.CopyConstructor
            && @params.ClassBaseCopy
            && TryGetClassBaseCopyInitializer(typeSymbol);

        // Non-copy : base(...) is opt-in via callBase. Copy mode is rejected
        // above. Ineligible records (object / ValueType / struct base),
        // structs, and record structs are no-ops.
        var callBase = @params.CallBase && !@params.CopyConstructor
            ? ResolveCallBaseInitializer(typeSymbol, members)
            : CallBaseResolution.None;

        var bodyMembers = addClassBaseCopy
            ? members.Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, typeSymbol)).ToList()
            : callBase.PassedThroughCount > 0
                ? members.Skip(callBase.PassedThroughCount).ToList()
                : members;

        // Generate the constructor. Visibility is always the requested
        // accessibility (default public) — never copied from a replaced ctor.
        var constructor = @params.CopyConstructor
            ? GenerateCopyConstructor(
                bodyMembers,
                typeDeclaration,
                typeSymbol,
                copyParameterName!,
                @params.AddNullChecks && typeSymbol.IsReferenceType,
                visibility,
                addClassBaseCopy)
            : GenerateConstructor(members, bodyMembers, typeDeclaration, typeSymbol, @params.AddNullChecks, visibility, callBase.Initializer);
        var replacing = exactMatch != null;

        // If preview mode, return without applying (but include generated constructor code)
        if (@params.Preview)
        {
            return await CreatePreviewResultAsync(
                operationId, @params, bodyMembers, constructor, exactMatch, document.Project.Solution, copyParameterName, addClassBaseCopy, callBase, typeDeclaration, cancellationToken);
        }

        var solution = document.Project.Solution;
        // Fresh instance per execution. A static annotation is shared
        // across operations; after CommitChanges the in-memory solution
        // can still carry it, so a later replaceExisting on another type
        // would recover the stale node via FirstOrDefault.
        SyntaxAnnotation? targetTypeAnnotation = null;
        if (replacing)
        {
            // Annotate before the rewrite. Removing a constructor from an
            // earlier same-file partial shifts both SpanStart and the
            // physical line of a later selected partial — do not re-find
            // with those stale values.
            targetTypeAnnotation = new SyntaxAnnotation("generate-constructor-target-type");
            root = root.ReplaceNode(
                typeDeclaration,
                typeDeclaration.WithAdditionalAnnotations(targetTypeAnnotation));
            document = document.WithSyntaxRoot(root);
            solution = document.Project.Solution;

            solution = await RemoveExistingConstructorAcrossPartialsAsync(
                solution, typeSymbol, exactMatch!, cancellationToken);
            document = solution.GetDocument(document.Id)
                ?? throw new RefactoringException(
                    ErrorCodes.DocumentNotEditable,
                    $"Could not locate the document for type '{@params.TypeName}'.");
            root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
            typeDeclaration = root.GetAnnotatedNodes(targetTypeAnnotation)
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault()
                ?? throw new RefactoringException(
                    ErrorCodes.TypeNotFound,
                    $"Type '{@params.TypeName}' not found in file.");
        }

        // Add constructor to type. Strip the per-execution annotation
        // so it does not linger in the workspace after commit.
        var newTypeDeclaration = InsertConstructor(typeDeclaration, constructor);
        if (targetTypeAnnotation != null)
            newTypeDeclaration = (TypeDeclarationSyntax)newTypeDeclaration.WithoutAnnotations(targetTypeAnnotation);
        var newRoot = root.ReplaceNode(typeDeclaration, newTypeDeclaration);

        var newDocument = document.WithSyntaxRoot(newRoot);

        // Commit changes
        var commitResult = await CommitChangesAsync(newDocument.Project.Solution, cancellationToken);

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
                Name = @params.TypeName!,
                FullyQualifiedName = @params.TypeName!,
                Kind = Contracts.Enums.SymbolKind.Class
            },
            0,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>FormatDocumentOperation.ExecuteAllFilesAsync</c>
    /// / <c>InlineConstantOperation.ExecuteAllFilesAsync</c> /
    /// <c>MakeStaticOperation.ExecuteAllFilesAsync</c> /
    /// <c>MakeNonStaticOperation.ExecuteAllFilesAsync</c> /
    /// <c>EncapsulateFieldOperation.ExecuteAllFilesAsync</c>) and generates
    /// a constructor for every eligible <see cref="TypeDeclarationSyntax"/>
    /// (class / struct / record / record struct, including nested — same
    /// node kind as <see cref="TypeDeclarationHelpers.FindTypeDeclaration"/>). Optional
    /// <see cref="GenerateConstructorParams.SourceFile"/> limits via
    /// <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>. Interface,
    /// static, no-member, <c>ConstructorExists</c>, uneditable, CS0666,
    /// CS8878, primary-constructor exact match, and otherwise ineligible
    /// types are skipped rather than failing the walk. When a later
    /// rewrite conflicts with an earlier one, the later claim is skipped.
    /// When every type is a no-op, succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        GenerateConstructorParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        var generatedCountByDoc = new Dictionary<DocumentId, int>();
        var processedTypes = new HashSet<string>(StringComparer.Ordinal);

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
                foreach (var typeDeclaration in TypeDeclarationHelpers.CollectTypeDeclarations(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var typeSymbol = semanticModel.GetDeclaredSymbol(typeDeclaration, cancellationToken) as INamedTypeSymbol;
                    if (typeSymbol == null)
                        continue;

                    var typeKey = TypeWalkKeyHelpers.TypeWalkKey(currentDocument.Project.Id, typeSymbol);
                    if (!processedTypes.Add(typeKey))
                        continue;

                    try
                    {
                        updated = await TryGenerateOneAsync(
                            currentDocument,
                            typeDeclaration,
                            typeSymbol,
                            @params,
                            cancellationToken);
                    }
                    catch (RefactoringException)
                    {
                        // Skip interface / static / no-members /
                        // ConstructorExists / uneditable / CS0666 /
                        // CS8878 / primary-constructor / callBase
                        // conflicts rather than failing the walk.
                        updated = null;
                    }

                    if (updated != null)
                        break;
                }

                if (updated == null)
                    break;

                currentSolution = updated;
                generatedCountByDoc[document.Id] =
                    generatedCountByDoc.GetValueOrDefault(document.Id) + 1;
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
                var generatedCount = generatedCountByDoc.GetValueOrDefault(document.Id);
                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = generatedCount > 0
                        ? BuildAllFilesDescription(generatedCount)
                        : "Update constructors generated in other files",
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
    /// Preview description for a file that generated
    /// <paramref name="generatedCount"/> constructors.
    /// </summary>
    internal static string BuildAllFilesDescription(int generatedCount) =>
        generatedCount == 1
            ? "Generate constructor"
            : $"Generate {generatedCount} constructors";

    private async Task<Solution?> TryGenerateOneAsync(
        Document document,
        TypeDeclarationSyntax typeDeclaration,
        INamedTypeSymbol typeSymbol,
        GenerateConstructorParams @params,
        CancellationToken cancellationToken)
    {
        if (!DocumentEditableHelpers.IsDocumentEditable(document, Context.Workspace))
            return null;

        // Interfaces have no instance fields to initialize; skip rather
        // than inventing a constructor (CS0526).
        if (typeSymbol.TypeKind == TypeKind.Interface || typeDeclaration is InterfaceDeclarationSyntax)
            return null;

        if (typeSymbol.IsStatic)
            return null;

        var visibility = ResolveVisibility(@params.Visibility);
        if (typeSymbol.TypeKind == TypeKind.Struct && ProtectedVisibilities.Contains(visibility))
            return null;

        if (@params.CopyConstructor &&
            typeSymbol.IsRecord &&
            !typeSymbol.IsSealed &&
            !UnsealedRecordCopyVisibilities.Contains(visibility))
        {
            return null;
        }

        List<ISymbol> members;
        try
        {
            members = GetMembersToInitialize(
                typeSymbol,
                requestedMembers: null,
                @params.IncludeProperties,
                @params.IncludeInheritedMembers,
                @params.CopyConstructor);
        }
        catch (RefactoringException)
        {
            return null;
        }

        if (members.Count == 0)
            return null;

        if (FindConditionallyDeclaredAssignedMember(typeSymbol, members, typeDeclaration) != null)
            return null;

        if (@params.CallBase && !@params.CopyConstructor && IsEligibleForCallBase(typeSymbol))
            members = OrderMembersForCallBase(members, typeSymbol);

        var parameterTypes = @params.CopyConstructor
            ? new List<ITypeSymbol> { typeSymbol }
            : members.Select(GetMemberType).ToList();
        var newParamCount = parameterTypes.Count;
        var copyParameterName = @params.CopyConstructor ? ChooseCopyParameterName(typeSymbol) : null;
        IMethodSymbol? exactMatch = null;

        foreach (var ctor in typeSymbol.Constructors.Where(c => !c.IsImplicitlyDeclared))
        {
            if (HasExactSignature(ctor, parameterTypes))
            {
                if (@params.ReplaceExisting && !IsPrimaryConstructor(ctor))
                {
                    exactMatch = ctor;
                    continue;
                }

                return null;
            }

            var requiredParams = ctor.Parameters.TakeWhile(p => !p.IsOptional).ToList();

            if (requiredParams.Count <= newParamCount && ctor.Parameters.Length >= newParamCount)
            {
                if (ParametersMatchGeneratedSignature(ctor.Parameters.Take(newParamCount), parameterTypes))
                    return null;
            }

            if (requiredParams.Count == newParamCount &&
                ParametersMatchGeneratedSignature(requiredParams, parameterTypes))
            {
                return null;
            }
        }

        var addClassBaseCopy = @params.CopyConstructor
            && @params.ClassBaseCopy
            && TryGetClassBaseCopyInitializer(typeSymbol);

        CallBaseResolution callBase;
        try
        {
            callBase = @params.CallBase && !@params.CopyConstructor
                ? ResolveCallBaseInitializer(typeSymbol, members)
                : CallBaseResolution.None;
        }
        catch (RefactoringException)
        {
            return null;
        }

        var bodyMembers = addClassBaseCopy
            ? members.Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, typeSymbol)).ToList()
            : callBase.PassedThroughCount > 0
                ? members.Skip(callBase.PassedThroughCount).ToList()
                : members;

        var constructor = @params.CopyConstructor
            ? GenerateCopyConstructor(
                bodyMembers,
                typeDeclaration,
                typeSymbol,
                copyParameterName!,
                @params.AddNullChecks && typeSymbol.IsReferenceType,
                visibility,
                addClassBaseCopy)
            : GenerateConstructor(members, bodyMembers, typeDeclaration, typeSymbol, @params.AddNullChecks, visibility, callBase.Initializer);

        try
        {
            return await ApplyConstructorToSolutionAsync(
                document.Project.Solution,
                document,
                typeDeclaration,
                typeSymbol,
                constructor,
                exactMatch,
                typeSymbol.Name,
                cancellationToken);
        }
        catch (RefactoringException)
        {
            return null;
        }
    }

    private static async Task<Solution> ApplyConstructorToSolutionAsync(
        Solution solution,
        Document document,
        TypeDeclarationSyntax typeDeclaration,
        INamedTypeSymbol typeSymbol,
        ConstructorDeclarationSyntax constructor,
        IMethodSymbol? exactMatch,
        string typeName,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        SyntaxAnnotation? targetTypeAnnotation = null;
        if (exactMatch != null)
        {
            targetTypeAnnotation = new SyntaxAnnotation("generate-constructor-target-type");
            root = root.ReplaceNode(
                typeDeclaration,
                typeDeclaration.WithAdditionalAnnotations(targetTypeAnnotation));
            document = document.WithSyntaxRoot(root);
            solution = document.Project.Solution;

            solution = await RemoveExistingConstructorAcrossPartialsAsync(
                solution, typeSymbol, exactMatch, cancellationToken);
            document = solution.GetDocument(document.Id)
                ?? throw new RefactoringException(
                    ErrorCodes.DocumentNotEditable,
                    $"Could not locate the document for type '{typeName}'.");
            root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
            typeDeclaration = root.GetAnnotatedNodes(targetTypeAnnotation)
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault()
                ?? throw new RefactoringException(
                    ErrorCodes.TypeNotFound,
                    $"Type '{typeName}' not found in file.");
        }

        var newTypeDeclaration = InsertConstructor(typeDeclaration, constructor);
        if (targetTypeAnnotation != null)
            newTypeDeclaration = (TypeDeclarationSyntax)newTypeDeclaration.WithoutAnnotations(targetTypeAnnotation);
        var newRoot = root.ReplaceNode(typeDeclaration, newTypeDeclaration);
        return document.WithSyntaxRoot(newRoot).Project.Solution;
    }

    /// <summary>
    /// A member (or leftover struct field / field-like event that must be
    /// assigned by name) declared under <c>#if</c> / <c>#elif</c> /
    /// <c>#else</c> cannot safely be assigned by a constructor that sits
    /// outside that directive (CS0117 / CS1061 in other configurations).
    /// A leftover is only a problem when the struct would emit
    /// <c>this.M = default;</c> rather than <c>: this()</c> — i.e. when it
    /// has a member initializer or a user-declared parameterless constructor.
    /// #3481
    /// </summary>
    private static ISymbol? FindConditionallyDeclaredAssignedMember(
        INamedTypeSymbol typeSymbol,
        IReadOnlyList<ISymbol> members,
        TypeDeclarationSyntax typeDeclaration)
    {
        var originStart = GetConditionalOrigin(typeDeclaration);
        foreach (var member in members)
        {
            if (IsDeclaredUnderConditionalDirective(member, typeDeclaration, originStart))
                return member;
        }

        // : this() zero-initializes leftovers without naming them, so a
        // leftover under #if is safe unless that path is not used.
        if (RequiresStructDefiniteAssignment(typeSymbol, typeDeclaration.SyntaxTree)
            && MustAssignStructLeftoversByName(typeSymbol))
        {
            foreach (var leftover in GetUnassignedStructMembers(typeSymbol, members))
            {
                if (IsDeclaredUnderConditionalDirective(leftover, typeDeclaration, originStart))
                    return leftover;
            }
        }

        return null;
    }

    private static bool MustAssignStructLeftoversByName(INamedTypeSymbol typeSymbol) =>
        HasUserDeclaredParameterlessInstanceConstructor(typeSymbol)
        || HasInstanceMemberInitializers(typeSymbol);

    private static bool IsDeclaredUnderConditionalDirective(
        ISymbol member,
        TypeDeclarationSyntax typeDeclaration,
        int originStart)
    {
        foreach (var syntaxRef in member.DeclaringSyntaxReferences)
        {
            var node = syntaxRef.GetSyntax();
            if (IsInsideConditionalDirectiveRegion(
                    node, typeDeclaration.SyntaxTree, originStart))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="node"/> is inside a conditional directive
    /// region that does not also wrap the constructor insertion point.
    /// <c>#if</c> blocks that wrap the whole type, namespace, or an outer
    /// type are ignored when the constructor would be inserted in the same
    /// region. A member in a different syntax tree is refused whenever any
    /// <c>#if</c> wraps it. <c>#region</c> is ignored.
    /// </summary>
    internal static bool IsInsideConditionalDirectiveRegion(
        SyntaxNode node,
        SyntaxTree originTree,
        int originStart)
    {
        var openAtMember = GetOpenConditionalDirectives(node.SyntaxTree, node.SpanStart);
        if (openAtMember.Count == 0)
            return false;

        if (node.SyntaxTree != originTree)
            return true;

        var openAtOrigin = GetOpenConditionalDirectives(originTree, originStart);
        return openAtMember.Any(directive =>
            openAtOrigin.All(origin => !ReferenceEquals(origin, directive)));
    }

    private static List<DirectiveTriviaSyntax> GetOpenConditionalDirectives(
        SyntaxTree tree, int position)
    {
        var open = new List<DirectiveTriviaSyntax>();
        for (var directive = tree.GetRoot().GetFirstDirective();
             directive != null && directive.SpanStart <= position;
             directive = directive.GetNextDirective())
        {
            switch (directive.Kind())
            {
                case SyntaxKind.IfDirectiveTrivia:
                    open.Add(directive);
                    break;
                case SyntaxKind.EndIfDirectiveTrivia:
                    if (open.Count > 0)
                        open.RemoveAt(open.Count - 1);
                    break;
            }
        }

        return open;
    }

    /// <summary>
    /// Origin for <see cref="IsInsideConditionalDirectiveRegion"/>: the
    /// start of the type body, so <c>#if</c> wrappers around the type,
    /// namespace, or an outer type are shared with the constructor, while
    /// directives that open after the opening brace are not. Constructor
    /// insertion itself is placed after the closing <c>#endif</c> of any
    /// member-level region that contains the last field or constructor
    /// (<see cref="InsertConstructor"/>, #2585).
    /// </summary>
    private static int GetConditionalOrigin(TypeDeclarationSyntax typeDeclaration)
    {
        if (!typeDeclaration.OpenBraceToken.IsMissing)
            return typeDeclaration.OpenBraceToken.Span.End;

        return typeDeclaration.SpanStart;
    }

    private static List<ISymbol> GetMembersToInitialize(
        INamedTypeSymbol typeSymbol,
        IReadOnlyList<string>? requestedMembers,
        bool includeProperties,
        bool includeInheritedMembers,
        bool copyConstructor)
    {
        var allMembers = new List<ISymbol>();
        var hasRequestedMembers = requestedMembers != null && requestedMembers.Count > 0;

        CollectDeclaredMembers(
            typeSymbol, typeSymbol, allMembers, includeProperties, hasRequestedMembers, requireAccessible: false,
            includeGetOnlyAutoProperties: copyConstructor);

        if (includeInheritedMembers)
        {
            for (var baseType = typeSymbol.BaseType; baseType != null; baseType = baseType.BaseType)
            {
                if (NamedTypeHelpers.IsObjectOrValueType(baseType))
                    break;

                CollectDeclaredMembers(
                    baseType, typeSymbol, allMembers, includeProperties, hasRequestedMembers, requireAccessible: true);
            }
        }

        if (hasRequestedMembers)
        {
            // Filter to only requested members
            var requestedSet = new HashSet<string>(requestedMembers!);
            allMembers = allMembers.Where(m => requestedSet.Contains(m.Name)).ToList();

            // Validate all requested members were found
            var foundNames = allMembers.Select(m => m.Name).ToHashSet();
            var notFound = requestedMembers!.Where(n => !foundNames.Contains(n)).ToList();
            if (notFound.Count > 0)
            {
                throw new RefactoringException(
                    ErrorCodes.MemberNotFound,
                    $"Members not found: {string.Join(", ", notFound)}");
            }

            // Copy mode reads other.Member — a named setter-only / unreadable
            // property is not a silent skip; fail with MemberNotFound.
            if (copyConstructor)
            {
                var unreadable = allMembers
                    .Where(m => !IsReadableInCopyConstructor(m, typeSymbol))
                    .Select(m => m.Name)
                    .ToList();
                if (unreadable.Count > 0)
                {
                    throw new RefactoringException(
                        ErrorCodes.MemberNotFound,
                        $"Members not readable in copy constructor: {string.Join(", ", unreadable)}");
                }
            }
        }
        else if (copyConstructor)
        {
            // Auto-collection: skip properties that cannot be read as other.Member.
            allMembers = allMembers.Where(m => IsReadableInCopyConstructor(m, typeSymbol)).ToList();
        }

        return allMembers;
    }

    /// <summary>
    /// Puts inherited members ahead of this-type members so <c>callBase</c>
    /// can prefix-match the immediate base constructor. Relative order
    /// within each group is unchanged. A no-op when nothing inherited
    /// was collected.
    /// </summary>
    private static List<ISymbol> OrderMembersForCallBase(List<ISymbol> members, INamedTypeSymbol typeSymbol)
    {
        var inherited = new List<ISymbol>();
        var declared = new List<ISymbol>();
        foreach (var member in members)
        {
            if (SymbolEqualityComparer.Default.Equals(member.ContainingType, typeSymbol))
                declared.Add(member);
            else
                inherited.Add(member);
        }

        if (inherited.Count == 0)
            return members;

        inherited.AddRange(declared);
        return inherited;
    }

    /// <summary>
    /// Collects instance fields and, when requested, settable properties declared
    /// on <paramref name="declaringType"/>. Indexers are never collected — there
    /// are no index arguments for a constructor assignment. When
    /// <paramref name="requireAccessible"/> is true (inherited members), only
    /// members visible from <paramref name="fromType"/> are added, hidden/overridden
    /// names are skipped, and inherited readonly fields are omitted because a
    /// derived constructor cannot assign them.
    /// </summary>
    private static void CollectDeclaredMembers(
        INamedTypeSymbol declaringType,
        INamedTypeSymbol fromType,
        List<ISymbol> members,
        bool includeProperties,
        bool hasRequestedMembers,
        bool requireAccessible,
        bool includeGetOnlyAutoProperties = false)
    {
        foreach (var field in declaringType.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst || field.IsImplicitlyDeclared)
                continue;
            // Inherited readonly fields cannot be assigned in a derived constructor (CS0191).
            if (requireAccessible && field.IsReadOnly)
                continue;
            if (requireAccessible && !IsAccessibleFrom(field, fromType))
                continue;
            if (requireAccessible && MemberHidingHelpers.IsHiddenFrom(field, fromType))
                continue;
            members.Add(field);
        }

        // Auto-collection includes settable properties only when includeProperties is true.
        // A non-empty members list is authoritative and still resolves against settable
        // properties even if includeProperties is false (same rule as equals/tostring).
        if (includeProperties || hasRequestedMembers)
        {
            foreach (var prop in declaringType.GetMembers().OfType<IPropertySymbol>())
            {
                // A copy constructor of the declaring type can assign its own get-only auto-properties
                // (this.Id = other.Id); skipping them silently lost their state in every copy (#3170).
                var isOwnGetOnlyAutoProperty = includeGetOnlyAutoProperties && !requireAccessible &&
                    !prop.IsStatic && !prop.IsIndexer && !prop.IsImplicitlyDeclared && prop.SetMethod == null &&
                    IsAutoProperty(prop, declaringType);
                if (!isOwnGetOnlyAutoProperty &&
                    (prop.IsStatic || prop.IsReadOnly || prop.SetMethod == null || prop.IsImplicitlyDeclared || prop.IsIndexer))
                    continue;
                if (requireAccessible && !IsAccessibleFrom(prop, fromType))
                    continue;
                if (requireAccessible && MemberHidingHelpers.IsHiddenFrom(prop, fromType))
                    continue;
                members.Add(prop);
            }
        }
    }

    private static bool IsAutoProperty(IPropertySymbol property, INamedTypeSymbol declaringType) =>
        declaringType.GetMembers()
            .OfType<IFieldSymbol>()
            .Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));

    /// <summary>
    /// True when <paramref name="member"/> can be assigned as <c>this.Name</c> from
    /// <paramref name="fromType"/> (public / protected / protected-internal;
    /// internal and private-protected when the same assembly). For properties the
    /// setter accessibility is used (constructor initialization, not read).
    /// </summary>
    private static bool IsAccessibleFrom(ISymbol member, INamedTypeSymbol fromType)
    {
        var accessibility = member.DeclaredAccessibility;
        if (member is IPropertySymbol { SetMethod: { } setter })
            accessibility = MoreRestrictiveAccessibilityHelpers.MoreRestrictive(accessibility, setter.DeclaredAccessibility);

        return MoreRestrictiveAccessibilityHelpers.IsAccessibilityVisibleFrom(accessibility, member, fromType);
    }

    /// <summary>
    /// Copy mode emits <c>other.Member</c>, so the member must be readable.
    /// Fields already collected are readable. Properties need a getter; inherited
    /// getters must be accessible from <paramref name="fromType"/>.
    /// </summary>
    private static bool IsReadableInCopyConstructor(ISymbol member, INamedTypeSymbol fromType)
    {
        if (member is IFieldSymbol)
            return true;

        if (member is not IPropertySymbol property || property.GetMethod == null)
            return false;

        if (SymbolEqualityComparer.Default.Equals(property.ContainingType, fromType))
            return true;

        return IsAccessorAccessibleFrom(property.GetMethod, fromType);
    }

    private static bool IsAccessorAccessibleFrom(IMethodSymbol accessor, INamedTypeSymbol fromType) =>
        MoreRestrictiveAccessibilityHelpers.IsAccessibilityVisibleFrom(accessor.DeclaredAccessibility, accessor, fromType);

    /// <summary>
    /// True when <paramref name="constructor"/> has the same parameter count, types
    /// (in order, via <see cref="SymbolEqualityComparer"/>), and <see cref="RefKind"/>
    /// as the constructor we would generate (all generated parameters are by-value).
    /// <c>ref</c> / <c>out</c> / <c>in</c> overloads are distinct and must not be
    /// treated as replaceable exact matches.
    /// </summary>
    private static bool HasExactSignature(IMethodSymbol constructor, IReadOnlyList<ITypeSymbol> parameterTypes) =>
        constructor.Parameters.Length == parameterTypes.Count &&
        ParametersMatchGeneratedSignature(constructor.Parameters, parameterTypes);

    /// <summary>
    /// Generated constructors are always by-value (<see cref="RefKind.None"/>).
    /// Types and RefKinds must both match — <c>Widget(ref string)</c> is not
    /// <c>Widget(string)</c>.
    /// </summary>
    private static bool ParametersMatchGeneratedSignature(
        IEnumerable<IParameterSymbol> parameters,
        IReadOnlyList<ITypeSymbol> expectedTypes)
    {
        var list = parameters as IReadOnlyList<IParameterSymbol> ?? parameters.ToList();
        if (list.Count != expectedTypes.Count)
            return false;

        for (var i = 0; i < expectedTypes.Count; i++)
        {
            if (list[i].RefKind != RefKind.None)
                return false;
            if (!SymbolEqualityComparer.Default.Equals(list[i].Type, expectedTypes[i]))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Primary constructors are declared as the type's parameter list, not a
    /// <see cref="ConstructorDeclarationSyntax"/>. Removal would skip them and
    /// still insert an explicit constructor (duplicate signatures).
    /// </summary>
    private static bool IsPrimaryConstructor(IMethodSymbol constructor)
    {
        foreach (var reference in constructor.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax();
            if (syntax is ConstructorDeclarationSyntax)
                return false;
            if (syntax is ParameterListSyntax)
                return true;
            if (syntax.Parent is ParameterListSyntax)
                return true;
            if (syntax is TypeDeclarationSyntax { ParameterList: not null })
                return true;
        }

        return false;
    }

    /// <summary>
    /// Removes the exact-signature constructor declaration from every partial
    /// that holds it. Match by span/kind, not SyntaxNode reference — same seam
    /// as Equals / ToString replaceExisting.
    /// </summary>
    private static async Task<Solution> RemoveExistingConstructorAcrossPartialsAsync(
        Solution solution,
        INamedTypeSymbol typeSymbol,
        IMethodSymbol constructor,
        CancellationToken cancellationToken)
    {
        var membersByTreeAndPart = new Dictionary<SyntaxTree, Dictionary<int, HashSet<(int Start, int End, SyntaxKind Kind)>>>();

        foreach (var reference in constructor.DeclaringSyntaxReferences)
        {
            var syntax = await reference.GetSyntaxAsync(cancellationToken);
            if (syntax.Parent is not TypeDeclarationSyntax part)
                continue;

            if (!membersByTreeAndPart.TryGetValue(syntax.SyntaxTree, out var byPart))
            {
                byPart = new Dictionary<int, HashSet<(int Start, int End, SyntaxKind Kind)>>();
                membersByTreeAndPart[syntax.SyntaxTree] = byPart;
            }

            if (!byPart.TryGetValue(part.SpanStart, out var keys))
            {
                keys = new HashSet<(int Start, int End, SyntaxKind Kind)>();
                byPart[part.SpanStart] = keys;
            }

            keys.Add((syntax.SpanStart, syntax.Span.End, syntax.Kind()));
        }

        foreach (var (tree, byPart) in membersByTreeAndPart)
        {
            var document = DocumentForTreeHelpers.GetDocumentForTree(solution, tree, typeSymbol.Name);
            var root = await document.GetSyntaxRootAsync(cancellationToken)
                ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

            var replacements = new Dictionary<TypeDeclarationSyntax, TypeDeclarationSyntax>();
            foreach (var reference in typeSymbol.DeclaringSyntaxReferences)
            {
                if (!TypePartRematch.SameSyntaxTree(reference.SyntaxTree, tree))
                    continue;
                if (await reference.GetSyntaxAsync(cancellationToken) is not TypeDeclarationSyntax originalPart)
                    continue;
                // The solution root may already carry a target-type
                // annotation (new tree). Rematch by span — annotation does
                // not change SpanStart — so ReplaceNodes sees nodes from
                // this root and keeps the annotation on the selected type.
                var part = TypePartRematch.RematchTypeDeclaration(root, originalPart);
                if (part == null)
                    continue;
                if (!byPart.TryGetValue(part.SpanStart, out var keys) || keys.Count == 0)
                    continue;

                var remainingMembers = part.Members
                    .Where(m => !keys.Contains((m.SpanStart, m.Span.End, m.Kind())))
                    .ToArray();
                replacements[part] = part.WithMembers(SyntaxFactory.List(remainingMembers));
            }

            if (replacements.Count == 0)
                continue;

            var newRoot = root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]);
            solution = solution.WithDocumentSyntaxRoot(document.Id, newRoot);
        }

        return solution;
    }

    private static ITypeSymbol GetMemberType(ISymbol member)
    {
        return member switch
        {
            IFieldSymbol field => field.Type,
            IPropertySymbol property => property.Type,
            _ => throw new InvalidOperationException($"Unexpected member type: {member.GetType()}")
        };
    }

    private static string ResolveVisibility(string? visibility) =>
        string.IsNullOrWhiteSpace(visibility) ? "public" : visibility.Trim();

    private static ConstructorDeclarationSyntax GenerateConstructor(
        List<ISymbol> parameterMembers,
        List<ISymbol> bodyMembers,
        TypeDeclarationSyntax typeDeclaration,
        INamedTypeSymbol typeSymbol,
        bool addNullChecks,
        string visibility,
        ConstructorInitializerSyntax? initializer)
    {
        // Build parameters from every selected member, including those
        // passed through to : base(...) (they stay on the derived signature).
        var parameters = new List<ParameterSyntax>();
        foreach (var member in parameterMembers)
        {
            var type = GetMemberType(member);
            var paramName = ToCamelCase(member.Name);

            var parameter = SyntaxFactory.Parameter(SyntaxGenerationHelper.EscapedIdentifier(paramName))
                .WithType(SyntaxFactory.ParseTypeName(type.ToDisplayString()).WithTrailingTrivia(SyntaxFactory.Space));

            parameters.Add(parameter);
        }

        // Build body statements. Null-check every generated parameter
        // (including those forwarded to : base(...)) before assignments.
        // Assignments skip members whose parameters were passed through.
        var statements = new List<StatementSyntax>();

        if (addNullChecks)
        {
            foreach (var member in parameterMembers)
            {
                var memberType = GetMemberType(member);
                // Null checks are generated for:
                // - Reference types that are not nullable (e.g., string, not string?)
                // - Nullable<T> value types (e.g., int?) since they can hold null
                // Null checks are NOT generated for:
                // - Non-nullable value types (e.g., int, bool) - cannot be null
                // - Nullable-annotated reference types (e.g., string?) - null is expected
                if (ShouldGenerateNullCheck(memberType))
                    statements.Add(CreateArgumentNullCheck(ToCamelCase(member.Name)));
            }
        }

        foreach (var member in bodyMembers)
        {
            var paramName = ToCamelCase(member.Name);

            // Assignment statement
            ExpressionSyntax left;
            if (member.Name == paramName || member.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                // Need to disambiguate with "this."
                left = SyntaxGenerationHelper.ThisMemberAccess(member.Name);
            }
            else
            {
                left = SyntaxGenerationHelper.CreateEscapedIdentifierName(member.Name);
            }

            var assignment = SyntaxFactory.ExpressionStatement(
                SyntaxFactory.AssignmentExpression(
                    SyntaxKind.SimpleAssignmentExpression,
                    left,
                    SyntaxGenerationHelper.CreateEscapedIdentifierName(paramName)));

            statements.Add(assignment);
        }

        initializer = ApplyStructDefiniteAssignment(typeSymbol, typeDeclaration, bodyMembers, statements, initializer);

        // Build constructor
        var constructor = SyntaxFactory.ConstructorDeclaration(typeDeclaration.Identifier)
            .WithModifiers(SyntaxFactory.TokenList(VisibilityTokenHelpers.ParseVisibilityTokens(visibility)))
            .WithParameterList(SyntaxFactory.ParameterList(SyntaxFactory.SeparatedList(parameters)))
            .WithBody(SyntaxFactory.Block(statements));

        if (initializer != null)
            constructor = constructor.WithInitializer(initializer);

        return constructor.NormalizeWhitespace();
    }

    /// <summary>
    /// Single-parameter copy constructor: <c>TypeName(TypeName other)</c> with
    /// <c>this.Member = other.Member;</c> for each selected member. Parameter
    /// name is the first of <c>other</c> / <c>source</c> / <c>original</c>
    /// that does not collide with a member or type parameter on the type.
    /// Null-check the copy parameter only when requested and the target is a
    /// reference type — structs / record structs skip it.
    /// Derived records whose base is also a record get
    /// <c>: base(other)</c> (CS8868). Ordinary classes get
    /// <c>: base((Base)other)</c> only when <paramref name="addClassBaseCopy"/>
    /// is true.
    /// </summary>
    private static ConstructorDeclarationSyntax GenerateCopyConstructor(
        List<ISymbol> members,
        TypeDeclarationSyntax typeDeclaration,
        INamedTypeSymbol typeSymbol,
        string parameterName,
        bool addNullCheckOnParameter,
        string visibility,
        bool addClassBaseCopy)
    {
        var selfTypeName = TypeDeclarationHelpers.GetSelfTypeName(typeDeclaration);
        var parameter = SyntaxFactory.Parameter(SyntaxGenerationHelper.EscapedIdentifier(parameterName))
            .WithType(SyntaxFactory.ParseTypeName(selfTypeName).WithTrailingTrivia(SyntaxFactory.Space));

        var statements = new List<StatementSyntax>();

        if (addNullCheckOnParameter)
            statements.Add(CreateArgumentNullCheck(parameterName));

        foreach (var member in members)
        {
            var left = SyntaxGenerationHelper.ThisMemberAccess(member.Name);
            var right = SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                SyntaxGenerationHelper.CreateEscapedIdentifierName(parameterName),
                SyntaxGenerationHelper.CreateEscapedIdentifierName(member.Name));

            statements.Add(SyntaxFactory.ExpressionStatement(
                SyntaxFactory.AssignmentExpression(
                    SyntaxKind.SimpleAssignmentExpression,
                    left,
                    right)));
        }

        ConstructorInitializerSyntax? initializer = null;
        if (RequiresRecordBaseCopyInitializer(typeSymbol) || addClassBaseCopy)
        {
            initializer = SyntaxFactory.ConstructorInitializer(
                SyntaxKind.BaseConstructorInitializer,
                SyntaxFactory.ArgumentList(
                    SyntaxFactory.SingletonSeparatedList(
                        SyntaxFactory.Argument(
                            CreateBaseCopyInitializerArgument(
                                typeSymbol, parameterName, addClassBaseCopy)))));
        }

        initializer = ApplyStructDefiniteAssignment(typeSymbol, typeDeclaration, members, statements, initializer);

        var constructor = SyntaxFactory.ConstructorDeclaration(typeDeclaration.Identifier)
            .WithModifiers(SyntaxFactory.TokenList(VisibilityTokenHelpers.ParseVisibilityTokens(visibility)))
            .WithParameterList(SyntaxFactory.ParameterList(SyntaxFactory.SingletonSeparatedList(parameter)))
            .WithBody(SyntaxFactory.Block(statements));

        if (initializer != null)
            constructor = constructor.WithInitializer(initializer);

        return constructor.NormalizeWhitespace();
    }

    /// <summary>
    /// On a struct compiled with LangVersion &lt; 11, a constructor must
    /// definitely assign every instance field and auto-property (CS0171 /
    /// CS0843). Prefer <c>: this()</c> when the struct has no user-declared
    /// parameterless constructor; otherwise assign leftover members to
    /// <c>default</c>. C# 11+ auto-default structs are left unchanged (#3271).
    /// </summary>
    private static ConstructorInitializerSyntax? ApplyStructDefiniteAssignment(
        INamedTypeSymbol typeSymbol,
        TypeDeclarationSyntax typeDeclaration,
        IReadOnlyList<ISymbol> assignedMembers,
        List<StatementSyntax> statements,
        ConstructorInitializerSyntax? initializer)
    {
        if (!RequiresStructDefiniteAssignment(typeSymbol, typeDeclaration.SyntaxTree))
            return initializer;

        var leftovers = GetUnassignedStructMembers(typeSymbol, assignedMembers);
        if (leftovers.Count == 0)
            return initializer;

        // : this() on a struct without a user-declared parameterless ctor calls the
        // implicit zero-initializer, which skips declaration initializers, so fall
        // back to explicit default assignments whenever any initializer must run.
        if (initializer == null
            && !HasUserDeclaredParameterlessInstanceConstructor(typeSymbol)
            && !HasInstanceMemberInitializers(typeSymbol))
        {
            return SyntaxFactory.ConstructorInitializer(
                SyntaxKind.ThisConstructorInitializer,
                SyntaxFactory.ArgumentList());
        }

        foreach (var leftover in leftovers)
            statements.Add(CreateDefaultAssignment(leftover));

        return initializer;
    }

    private static bool HasInstanceMemberInitializers(INamedTypeSymbol typeSymbol)
    {
        foreach (var field in typeSymbol.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst)
                continue;

            ISymbol member = field.IsImplicitlyDeclared && field.AssociatedSymbol is IPropertySymbol property
                ? property
                : field;
            if (HasDeclarationInitializer(member))
                return true;
        }

        foreach (var eventSymbol in typeSymbol.GetMembers().OfType<IEventSymbol>())
        {
            if (!eventSymbol.IsStatic && HasDeclarationInitializer(eventSymbol))
                return true;
        }

        return false;
    }

    private static bool RequiresStructDefiniteAssignment(INamedTypeSymbol typeSymbol, SyntaxTree tree)
    {
        if (typeSymbol.TypeKind != TypeKind.Struct)
            return false;
        if (tree.Options is not CSharpParseOptions parseOptions)
            return false;

        return parseOptions.LanguageVersion.MapSpecifiedToEffectiveVersion() < LanguageVersion.CSharp11;
    }

    private static bool HasUserDeclaredParameterlessInstanceConstructor(INamedTypeSymbol typeSymbol)
    {
        foreach (var constructor in typeSymbol.InstanceConstructors)
        {
            if (!constructor.IsImplicitlyDeclared && constructor.Parameters.Length == 0)
                return true;
        }

        return false;
    }

    private static List<ISymbol> GetUnassignedStructMembers(
        INamedTypeSymbol typeSymbol,
        IReadOnlyList<ISymbol> assignedMembers)
    {
        var assigned = new HashSet<ISymbol>(assignedMembers, SymbolEqualityComparer.Default);
        var leftovers = new List<ISymbol>();

        foreach (var field in typeSymbol.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsConst)
                continue;

            if (field.IsImplicitlyDeclared)
            {
                if (field.AssociatedSymbol is IPropertySymbol property
                    && !property.IsIndexer
                    && !assigned.Contains(property)
                    && !HasDeclarationInitializer(property))
                {
                    leftovers.Add(property);
                }

                continue;
            }

            if (!assigned.Contains(field) && !HasDeclarationInitializer(field))
                leftovers.Add(field);
        }

        // A field-like event (`public event Action E;`) has a compiler-generated
        // backing field that must also be definitely assigned (CS0171). Its
        // backing field is not surfaced as an ordinary field above, so look at
        // the events themselves; `this.E = default;` assigns that field.
        foreach (var eventSymbol in typeSymbol.GetMembers().OfType<IEventSymbol>())
        {
            if (eventSymbol.IsStatic
                || !IsFieldLikeEvent(eventSymbol)
                || assigned.Contains(eventSymbol)
                || HasDeclarationInitializer(eventSymbol))
            {
                continue;
            }

            leftovers.Add(eventSymbol);
        }

        return leftovers;
    }

    /// <summary>
    /// True for a field-like event (<c>event Action E;</c>), which owns an
    /// implicit backing field; false for events with explicit
    /// <c>add</c>/<c>remove</c> accessors, which store nothing in the struct.
    /// </summary>
    private static bool IsFieldLikeEvent(IEventSymbol eventSymbol)
    {
        if (eventSymbol.IsAbstract || eventSymbol.IsExtern)
            return false;

        foreach (var reference in eventSymbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is VariableDeclaratorSyntax
                { Parent: VariableDeclarationSyntax { Parent: EventFieldDeclarationSyntax } })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the member's declaration carries an initializer
    /// (<c>int _x = 42;</c> / <c>int P { get; } = 42;</c>); the initializer
    /// already definitely assigns it, so it must not be overwritten with
    /// <c>default</c>.
    /// </summary>
    private static bool HasDeclarationInitializer(ISymbol member)
    {
        foreach (var reference in member.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax();
            if (syntax is VariableDeclaratorSyntax { Initializer: not null }
                or PropertyDeclarationSyntax { Initializer: not null })
            {
                return true;
            }
        }

        return false;
    }

    private static StatementSyntax CreateDefaultAssignment(ISymbol member)
    {
        return SyntaxFactory.ExpressionStatement(
            SyntaxFactory.AssignmentExpression(
                SyntaxKind.SimpleAssignmentExpression,
                SyntaxGenerationHelper.ThisMemberAccess(member.Name),
                SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression)));
    }

    /// <summary>
    /// True when the target is a record whose immediate base is also a record
    /// (not <c>object</c> / <c>ValueType</c>). The generated copy constructor
    /// must invoke the base copy constructor.
    /// </summary>
    private static bool RequiresRecordBaseCopyInitializer(INamedTypeSymbol typeSymbol)
    {
        if (!typeSymbol.IsRecord)
            return false;

        var baseType = typeSymbol.BaseType;
        if (baseType == null || NamedTypeHelpers.IsObjectOrValueType(baseType))
            return false;

        return baseType.IsRecord;
    }

    /// <summary>
    /// Record copy constructors pass the copy parameter through unchanged
    /// (<c>: base(other)</c>, CS8868). Class <c>classBaseCopy</c> casts to
    /// the immediate base type (<c>: base((Base)other)</c>) so the call
    /// binds to the validated <c>Base(Base)</c> constructor.
    /// </summary>
    private static ExpressionSyntax CreateBaseCopyInitializerArgument(
        INamedTypeSymbol typeSymbol,
        string parameterName,
        bool addClassBaseCopy)
    {
        var parameter = SyntaxGenerationHelper.CreateEscapedIdentifierName(parameterName);
        if (!addClassBaseCopy || typeSymbol.BaseType == null)
            return parameter;

        var baseTypeName = typeSymbol.BaseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        return SyntaxFactory.CastExpression(
            SyntaxFactory.ParseTypeName(baseTypeName),
            parameter);
    }

    /// <summary>
    /// True when the target is an ordinary class (not a record / struct /
    /// record struct) whose immediate base is a class other than
    /// <c>object</c> and that base has an accessible instance constructor
    /// with exactly one by-value parameter of the <em>base</em> type.
    /// Public / protected / protected-internal always count; internal and
    /// private-protected count when the same assembly. Private and
    /// otherwise-inaccessible constructors do not. A record / struct base
    /// does not qualify — classBaseCopy is a no-op in those cases.
    /// </summary>
    private static bool TryGetClassBaseCopyInitializer(INamedTypeSymbol typeSymbol)
    {
        if (typeSymbol.IsRecord || typeSymbol.TypeKind != TypeKind.Class)
            return false;

        var baseType = typeSymbol.BaseType;
        if (baseType == null || NamedTypeHelpers.IsObjectOrValueType(baseType))
            return false;
        if (baseType.IsRecord || baseType.TypeKind != TypeKind.Class)
            return false;

        foreach (var constructor in baseType.InstanceConstructors)
        {
            if (constructor.Parameters.Length != 1)
                continue;

            var parameter = constructor.Parameters[0];
            if (parameter.RefKind != RefKind.None)
                continue;
            if (!SymbolEqualityComparer.Default.Equals(parameter.Type, baseType))
                continue;
            if (!IsConstructorAccessibleFrom(constructor, typeSymbol))
                continue;

            return true;
        }

        return false;
    }

    /// <summary>
    /// Accessibility of a base constructor from a derived type: public /
    /// protected / protected-internal, plus internal and private-protected
    /// when the same assembly.
    /// </summary>
    private static bool IsConstructorAccessibleFrom(IMethodSymbol constructor, INamedTypeSymbol fromType) =>
        MoreRestrictiveAccessibilityHelpers.IsAccessibilityVisibleFrom(constructor.DeclaredAccessibility, constructor, fromType);

    /// <summary>
    /// Result of resolving a non-copy <c>callBase</c> initializer.
    /// <see cref="None"/> means the flag was a no-op (ineligible record
    /// inheriting object, record struct / struct / object / non-class
    /// base) and generation should continue without <c>: base(...)</c>.
    /// </summary>
    private readonly record struct CallBaseResolution(
        ConstructorInitializerSyntax? Initializer,
        int PassedThroughCount,
        IMethodSymbol? BaseConstructor,
        bool Applied)
    {
        public static CallBaseResolution None { get; } = new(null, 0, null, false);
    }

    /// <summary>
    /// True when non-copy <c>callBase</c> may emit <c>: base(...)</c>:
    /// an ordinary class (not a record / struct / record struct) whose
    /// immediate base is a class other than <c>object</c> / <c>ValueType</c>
    /// and is not itself a record or struct.
    /// </summary>
    private static bool IsEligibleOrdinaryClassForCallBase(INamedTypeSymbol typeSymbol)
    {
        if (typeSymbol.IsRecord || typeSymbol.TypeKind != TypeKind.Class)
            return false;

        var baseType = typeSymbol.BaseType;
        if (baseType == null || NamedTypeHelpers.IsObjectOrValueType(baseType))
            return false;
        if (baseType.IsRecord || baseType.TypeKind != TypeKind.Class)
            return false;

        return true;
    }

    /// <summary>
    /// True when non-copy <c>callBase</c> may emit <c>: base(...)</c> on a
    /// record class (not a record struct) whose immediate base is a class
    /// or record other than <c>object</c> / <c>ValueType</c>. A struct
    /// base is a no-op. Ordinary classes keep
    /// <see cref="IsEligibleOrdinaryClassForCallBase"/>.
    /// </summary>
    private static bool IsEligibleRecordClassForCallBase(INamedTypeSymbol typeSymbol)
    {
        if (!typeSymbol.IsRecord || typeSymbol.TypeKind != TypeKind.Class)
            return false;

        var baseType = typeSymbol.BaseType;
        if (baseType == null || NamedTypeHelpers.IsObjectOrValueType(baseType))
            return false;
        if (baseType.TypeKind != TypeKind.Class)
            return false;

        return true;
    }

    /// <summary>
    /// True when non-copy <c>callBase</c> should attempt prefix matching
    /// and inherited-member reorder. Ordinary classes and record classes
    /// use their own eligibility rules; record structs and structs never
    /// qualify.
    /// </summary>
    private static bool IsEligibleForCallBase(INamedTypeSymbol typeSymbol) =>
        IsEligibleOrdinaryClassForCallBase(typeSymbol) || IsEligibleRecordClassForCallBase(typeSymbol);

    /// <summary>
    /// Resolves <c>: base(...)</c> for non-copy <c>callBase</c> on an ordinary
    /// class or record class. Record structs, structs, <c>object</c> /
    /// <c>ValueType</c> bases, and struct bases are no-ops (no initializer,
    /// no failure). Accessible instance constructors whose parameter types
    /// in order (by-value, same <see cref="RefKind"/>) are a prefix of the
    /// generated constructor's parameter types are candidates. The longest
    /// prefix wins; same-length ties prefer case-insensitive parameter-name
    /// matches; a remaining tie is <see cref="ErrorCodes.AmbiguousBaseConstructor"/>.
    /// No accessible match and no accessible parameterless constructor is
    /// <see cref="ErrorCodes.NoMatchingBaseConstructor"/>.
    /// </summary>
    private static CallBaseResolution ResolveCallBaseInitializer(
        INamedTypeSymbol typeSymbol,
        IReadOnlyList<ISymbol> members)
    {
        if (!IsEligibleForCallBase(typeSymbol))
            return CallBaseResolution.None;

        var baseType = typeSymbol.BaseType!;
        var generatedTypes = members.Select(GetMemberType).ToList();
        var generatedNames = members.Select(m => ToCamelCase(m.Name)).ToList();

        var candidates = new List<IMethodSymbol>();
        foreach (var constructor in baseType.InstanceConstructors)
        {
            if (!IsConstructorAccessibleFrom(constructor, typeSymbol))
                continue;
            if (!IsByValueTypePrefix(constructor, generatedTypes))
                continue;
            candidates.Add(constructor);
        }

        if (candidates.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.NoMatchingBaseConstructor,
                $"No accessible constructor on base type '{baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' matches the generated constructor parameter types, and the base has no accessible parameterless constructor.");
        }

        var selected = SelectCallBaseCandidate(candidates, generatedNames, baseType);
        var count = selected.Parameters.Length;
        var arguments = generatedNames.Take(count)
            .Select(name => SyntaxFactory.Argument(SyntaxGenerationHelper.CreateEscapedIdentifierName(name)));
        var initializer = SyntaxFactory.ConstructorInitializer(
            SyntaxKind.BaseConstructorInitializer,
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments)));

        return new CallBaseResolution(initializer, count, selected, true);
    }

    /// <summary>
    /// Prefer the longest matching prefix. If two candidates share that
    /// length, prefer the one whose parameter names match the generated
    /// names (case-insensitive). If still tied, reject — do not guess.
    /// </summary>
    private static IMethodSymbol SelectCallBaseCandidate(
        List<IMethodSymbol> candidates,
        IReadOnlyList<string> generatedNames,
        INamedTypeSymbol baseType)
    {
        var maxLength = candidates.Max(c => c.Parameters.Length);
        var longest = candidates.Where(c => c.Parameters.Length == maxLength).ToList();
        if (longest.Count == 1)
            return longest[0];

        var namedMatches = longest
            .Where(c => ConstructorParameterNamesMatch(c, generatedNames))
            .ToList();
        if (namedMatches.Count == 1)
            return namedMatches[0];

        throw new RefactoringException(
            ErrorCodes.AmbiguousBaseConstructor,
            $"Multiple accessible constructors on base type '{baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' match the generated constructor parameter types; cannot choose a : base(...) initializer.");
    }

    /// <summary>
    /// True when every constructor parameter is by-value and its type equals
    /// the corresponding generated parameter type — i.e. the constructor's
    /// full parameter list is a prefix of <paramref name="generatedTypes"/>.
    /// </summary>
    private static bool IsByValueTypePrefix(IMethodSymbol constructor, IReadOnlyList<ITypeSymbol> generatedTypes)
    {
        if (constructor.Parameters.Length > generatedTypes.Count)
            return false;

        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            var parameter = constructor.Parameters[i];
            if (parameter.RefKind != RefKind.None)
                return false;
            if (!SymbolEqualityComparer.Default.Equals(parameter.Type, generatedTypes[i]))
                return false;
        }

        return true;
    }

    private static bool ConstructorParameterNamesMatch(IMethodSymbol constructor, IReadOnlyList<string> generatedNames)
    {
        for (var i = 0; i < constructor.Parameters.Length; i++)
        {
            if (!string.Equals(constructor.Parameters[i].Name, generatedNames[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Prefer <c>other</c>, then <c>source</c>, then <c>original</c> — first
    /// identifier that is not already a member or type parameter on the type.
    /// If all three collide, append a numeric suffix to <c>other</c>.
    /// </summary>
    private static string ChooseCopyParameterName(INamedTypeSymbol typeSymbol)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in typeSymbol.GetMembers())
        {
            if (member.IsImplicitlyDeclared)
                continue;
            taken.Add(member.Name);
        }

        foreach (var typeParameter in typeSymbol.TypeParameters)
            taken.Add(typeParameter.Name);

        foreach (var candidate in CopyParameterNameCandidates)
        {
            if (!taken.Contains(candidate))
                return candidate;
        }

        var suffix = 1;
        while (taken.Contains($"other{suffix}"))
            suffix++;
        return $"other{suffix}";
    }

    private static IfStatementSyntax CreateArgumentNullCheck(string paramName)
    {
        return SyntaxFactory.IfStatement(
            SyntaxFactory.BinaryExpression(
                SyntaxKind.EqualsExpression,
                SyntaxGenerationHelper.CreateEscapedIdentifierName(paramName),
                SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression)),
            SyntaxFactory.ThrowStatement(
                SyntaxFactory.ObjectCreationExpression(
                    SyntaxFactory.IdentifierName("ArgumentNullException"))
                .WithArgumentList(SyntaxFactory.ArgumentList(
                    SyntaxFactory.SingletonSeparatedList(
                        SyntaxFactory.Argument(
                            SyntaxFactory.InvocationExpression(
                                SyntaxFactory.IdentifierName("nameof"))
                            .WithArgumentList(SyntaxFactory.ArgumentList(
                                SyntaxFactory.SingletonSeparatedList(
                                    SyntaxFactory.Argument(
                                        SyntaxGenerationHelper.CreateEscapedIdentifierName(paramName)))))))))));
    }

    private static TypeDeclarationSyntax InsertConstructor(
        TypeDeclarationSyntax typeDeclaration,
        ConstructorDeclarationSyntax constructor)
    {
        // After the last field or existing constructor, then (if that
        // point is still inside a member-level #if) after the #endif
        // that closes every open conditional, so the new constructor
        // is never left inside the region (#2585).
        var members = typeDeclaration.Members.ToList();
        var insertIndex = 0;
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i] is FieldDeclarationSyntax ||
                members[i] is ConstructorDeclarationSyntax)
            {
                insertIndex = i + 1;
            }
        }

        (typeDeclaration, members, insertIndex) = PlaceConstructorOutsideConditionals(
            typeDeclaration,
            members,
            insertIndex);

        members.Insert(insertIndex, constructor
            .WithLeadingTrivia(SyntaxFactory.CarriageReturnLineFeed, SyntaxFactory.CarriageReturnLineFeed)
            .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed));

        return typeDeclaration.WithMembers(SyntaxFactory.List(members));
    }

    /// <summary>
    /// If the insertion point after the last field or constructor is
    /// still inside a member-level <c>#if</c>, move the trivia that
    /// closes that region (including nested <c>#if</c> / <c>#region</c>
    /// / <c>#pragma</c> / <c>#nullable</c>) onto the last member inside
    /// it and return an index after the <c>#endif</c>. Throws rather
    /// than emit a constructor that would stay inside an open
    /// conditional (#2585).
    /// </summary>
    private static (TypeDeclarationSyntax Type, List<MemberDeclarationSyntax> Members, int InsertIndex)
        PlaceConstructorOutsideConditionals(
            TypeDeclarationSyntax typeDeclaration,
            List<MemberDeclarationSyntax> members,
            int insertIndex)
    {
        var depth = ApplyDirectiveDepth(0, typeDeclaration.OpenBraceToken.TrailingTrivia);
        var lastHostIndex = insertIndex - 1;
        for (var i = 0; i < insertIndex && i < members.Count; i++)
        {
            depth = ApplyDirectiveDepth(depth, members[i].GetLeadingTrivia());
            depth = ApplyDirectiveDepth(depth, members[i].GetTrailingTrivia());
        }

        if (depth == 0)
            return (typeDeclaration, members, insertIndex);

        var lastInsideIndex = lastHostIndex;
        for (var i = insertIndex; i < members.Count; i++)
        {
            var leading = members[i].GetLeadingTrivia();
            var depthAfterLeading = ApplyDirectiveDepth(depth, leading);
            if (depthAfterLeading == 0)
            {
                var (closing, remainder) = SplitUntilConditionalClosed(leading, depth);
                if (closing.Count == 0)
                    throw CannotPlaceConstructorOutsideConditional();

                if (i == 0)
                    throw CannotPlaceConstructorOutsideConditional();

                members[i - 1] = members[i - 1].WithTrailingTrivia(
                    members[i - 1].GetTrailingTrivia().AddRange(closing));
                members[i] = members[i].WithLeadingTrivia(remainder);
                return (typeDeclaration, members, i);
            }

            depth = ApplyDirectiveDepth(depthAfterLeading, members[i].GetTrailingTrivia());
            lastInsideIndex = i;
            if (depth == 0)
                return (typeDeclaration, members, i + 1);
        }

        var closeLeading = typeDeclaration.CloseBraceToken.LeadingTrivia;
        var (closeClosing, closeRemainder) = SplitUntilConditionalClosed(closeLeading, depth);
        if (closeClosing.Count == 0 || lastInsideIndex < 0)
            throw CannotPlaceConstructorOutsideConditional();

        members[lastInsideIndex] = members[lastInsideIndex].WithTrailingTrivia(
            members[lastInsideIndex].GetTrailingTrivia().AddRange(closeClosing));
        typeDeclaration = typeDeclaration
            .WithMembers(SyntaxFactory.List(members))
            .WithCloseBraceToken(typeDeclaration.CloseBraceToken.WithLeadingTrivia(closeRemainder));
        return (typeDeclaration, typeDeclaration.Members.ToList(), lastInsideIndex + 1);
    }

    private static RefactoringException CannotPlaceConstructorOutsideConditional() =>
        new(
            ErrorCodes.CompilationError,
            "Cannot insert the constructor outside a preprocessor region that starts after the last field or constructor; the closing #endif could not be placed so the constructor would remain inside the region.");

    private static int ApplyDirectiveDepth(int depth, SyntaxTriviaList trivia)
    {
        foreach (var item in trivia)
            depth = ApplyDirectiveDepth(depth, item);
        return depth;
    }

    private static int ApplyDirectiveDepth(int depth, SyntaxTrivia trivia)
    {
        if (!trivia.IsDirective || trivia.GetStructure() is not DirectiveTriviaSyntax directive)
            return depth;

        return directive.Kind() switch
        {
            SyntaxKind.IfDirectiveTrivia => depth + 1,
            SyntaxKind.EndIfDirectiveTrivia => depth > 0 ? depth - 1 : 0,
            _ => depth
        };
    }

    /// <summary>
    /// Prefix of <paramref name="leading"/> that brings <paramref name="startingDepth"/>
    /// back to 0, walking through nested <c>#if</c>, <c>#else</c> / <c>#elif</c>,
    /// <c>#region</c>, <c>#pragma</c>, <c>#nullable</c>, comments, and
    /// disabled text (#2585).
    /// </summary>
    private static (SyntaxTriviaList Closing, SyntaxTriviaList Remainder) SplitUntilConditionalClosed(
        SyntaxTriviaList leading,
        int startingDepth)
    {
        if (startingDepth <= 0)
            return (SyntaxFactory.TriviaList(), leading);

        var depth = startingDepth;
        var lastZero = -1;
        for (var i = 0; i < leading.Count; i++)
        {
            depth = ApplyDirectiveDepth(depth, leading[i]);
            if (depth == 0)
            {
                lastZero = i;
                break;
            }
        }

        if (lastZero < 0)
            return (SyntaxFactory.TriviaList(), leading);

        var end = lastZero + 1;
        while (end < leading.Count
            && (leading[end].IsKind(SyntaxKind.WhitespaceTrivia)
                || leading[end].IsKind(SyntaxKind.EndOfLineTrivia)))
        {
            end++;
        }

        return (
            SyntaxFactory.TriviaList(leading.Take(end)),
            SyntaxFactory.TriviaList(leading.Skip(end)));
    }

    /// <summary>
    /// Converts a name to camelCase following common C# conventions.
    /// </summary>
    /// <param name="name">The name to convert.</param>
    /// <returns>The camelCase version of the name.</returns>
    /// <remarks>
    /// Handles edge cases:
    /// <list type="bullet">
    ///   <item>Leading underscores: _foo -> foo, __bar -> bar</item>
    ///   <item>Single character after underscore: _X -> x</item>
    ///   <item>All caps: URL -> url, HTTP -> http</item>
    ///   <item>All caps with trailing lowercase: HTTPClient -> httpClient</item>
    ///   <item>Empty/null strings: returns as-is</item>
    /// </list>
    /// </remarks>
    private static string ToCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        // Remove all leading underscores
        var startIndex = 0;
        while (startIndex < name.Length && name[startIndex] == '_')
        {
            startIndex++;
        }

        // If all underscores or empty after stripping, return a default
        if (startIndex >= name.Length)
        {
            return "value";
        }

        name = name.Substring(startIndex);

        // Handle empty result after underscore removal
        if (name.Length == 0)
        {
            return "value";
        }

        // Handle single character
        if (name.Length == 1)
        {
            return char.ToLowerInvariant(name[0]).ToString();
        }

        // Handle all caps: URL -> url, HTTP -> http
        // Also handles all caps with trailing lowercase: HTTPClient -> httpClient
        if (char.IsUpper(name[0]))
        {
            // Count consecutive uppercase characters
            var upperCount = 0;
            while (upperCount < name.Length && char.IsUpper(name[upperCount]))
            {
                upperCount++;
            }

            if (upperCount == name.Length)
            {
                // Entire string is uppercase: URL -> url
                return name.ToLowerInvariant();
            }
            else if (upperCount > 1)
            {
                // Multiple uppercase followed by lowercase: HTTPClient -> httpClient
                // Keep the last uppercase as the start of the next word
                return name.Substring(0, upperCount - 1).ToLowerInvariant() +
                       name.Substring(upperCount - 1);
            }
            else
            {
                // Single uppercase at start: MyProperty -> myProperty
                return char.ToLowerInvariant(name[0]) + name.Substring(1);
            }
        }

        return name;
    }

    /// <summary>
    /// Determines whether a null check should be generated for a given type.
    /// </summary>
    /// <param name="type">The type to evaluate.</param>
    /// <returns>
    /// True if a null check should be generated; false otherwise.
    /// </returns>
    /// <remarks>
    /// Null check generation rules:
    /// <list type="bullet">
    ///   <item>Reference types (non-nullable): Generate null check</item>
    ///   <item>Reference types (nullable-annotated, e.g., string?): No null check</item>
    ///   <item>Value types (non-nullable): No null check (cannot be null)</item>
    ///   <item>Nullable value types (Nullable&lt;T&gt;, e.g., int?): Generate null check</item>
    /// </list>
    /// </remarks>
    private static bool ShouldGenerateNullCheck(ITypeSymbol type)
    {
        // Non-nullable reference types should have null checks
        if (type.IsReferenceType)
        {
            return type.NullableAnnotation != NullableAnnotation.Annotated;
        }

        // Nullable<T> value types (e.g., int?) should have null checks
        // Check if it's a Nullable<T> by looking for OriginalDefinition being System.Nullable<T>
        if (type is INamedTypeSymbol namedType &&
            namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }

        // Regular value types cannot be null, no check needed
        return false;
    }

    /// <summary>
    /// Creates a preview result with the generated constructor code.
    /// When replacing a constructor that lives in another partial, also
    /// includes a Modify pending change per affected file with that
    /// constructor as <c>BeforeSnippet</c>.
    /// </summary>
    private static async Task<RefactoringResult> CreatePreviewResultAsync(
        Guid operationId,
        GenerateConstructorParams @params,
        List<ISymbol> members,
        ConstructorDeclarationSyntax constructor,
        IMethodSymbol? exactMatch,
        Solution solution,
        string? copyParameterName,
        bool addClassBaseCopy,
        CallBaseResolution callBase,
        TypeDeclarationSyntax typeDeclaration,
        CancellationToken cancellationToken)
    {
        var replacing = exactMatch != null;
        var memberNames = string.Join(", ", members.Select(m => m.Name));
        var inherited = @params.IncludeInheritedMembers ? " including inherited members" : "";
        var visibility = ResolveVisibility(@params.Visibility);
        var verb = replacing ? "Replace" : "Generate";
        var mode = @params.CopyConstructor
            ? $"copy constructor from '{copyParameterName}'"
            : "constructor";
        var classBaseCopyNote = !@params.ClassBaseCopy || !@params.CopyConstructor
            ? ""
            : addClassBaseCopy
                ? $" with class : base({copyParameterName}) initializer"
                : " (no class base-copy initializer was added)";
        var callBaseNote = !@params.CallBase
            ? ""
            : callBase.Applied && callBase.BaseConstructor != null
                ? $" with callBase : base({FormatCallBaseArguments(callBase)}) initializer ({FormatBaseConstructor(callBase.BaseConstructor)})"
                : " (no callBase initializer was added)";

        // Run the same InsertConstructor / PlaceConstructorOutsideConditionals
        // path as apply so the snippet is indented and, when the last field
        // sits under #if, appears after the closing #endif (#3628).
        var afterSnippet = BuildConstructorPreviewSnippet(typeDeclaration, constructor);

        var pendingChanges = new List<PendingChange>
        {
            new()
            {
                File = @params.SourceFile!,
                ChangeType = Contracts.Enums.ChangeKind.Modify,
                Description = $"{verb} {mode}{inherited} for {@params.TypeName} initializing: {memberNames} ({visibility}){classBaseCopyNote}{callBaseNote}",
                BeforeSnippet = replacing
                    ? $"// Type '{@params.TypeName}' (replacing existing constructor)"
                    : $"// Type '{@params.TypeName}' (no constructor with these parameters)",
                AfterSnippet = afterSnippet
            }
        };

        if (exactMatch != null)
        {
            var sourcePath = PathResolver.NormalizePath(@params.SourceFile!);
            foreach (var reference in exactMatch.DeclaringSyntaxReferences)
            {
                var syntax = await reference.GetSyntaxAsync(cancellationToken);
                if (syntax is not ConstructorDeclarationSyntax existingCtor)
                    continue;

                var document = solution.GetDocument(syntax.SyntaxTree);
                var filePath = document?.FilePath ?? syntax.SyntaxTree.FilePath;
                if (string.IsNullOrWhiteSpace(filePath))
                    continue;
                if (string.Equals(PathResolver.NormalizePath(filePath), sourcePath, StringComparison.OrdinalIgnoreCase))
                    continue;

                pendingChanges.Add(new PendingChange
                {
                    File = filePath,
                    ChangeType = Contracts.Enums.ChangeKind.Modify,
                    Description = $"Remove existing constructor from {@params.TypeName}",
                    BeforeSnippet = existingCtor.NormalizeWhitespace().ToFullString(),
                    AfterSnippet = "// constructor removed"
                });
            }
        }

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    /// <summary>
    /// After-snippet for preview: the constructor as it would be inserted,
    /// including trailing <c>#endif</c> trivia moved by
    /// <see cref="PlaceConstructorOutsideConditionals"/> and indented to
    /// match existing members. The file is not written.
    /// </summary>
    private static string BuildConstructorPreviewSnippet(
        TypeDeclarationSyntax typeDeclaration,
        ConstructorDeclarationSyntax constructor)
    {
        var previewType = InsertConstructor(typeDeclaration, constructor);
        var inserted = FindInsertedConstructor(previewType, constructor)
            ?? constructor;
        var indent = GetMemberIndent(typeDeclaration);

        var prefix = "";
        var members = previewType.Members;
        var index = members.IndexOf(inserted);
        if (index > 0)
        {
            var trailing = members[index - 1].GetTrailingTrivia().ToFullString()
                .Replace("\r\n", "\n", StringComparison.Ordinal);
            if (trailing.Contains("#endif", StringComparison.Ordinal) ||
                trailing.Contains("#else", StringComparison.Ordinal) ||
                trailing.Contains("#endregion", StringComparison.Ordinal))
            {
                prefix = trailing;
            }
        }

        var ctorText = inserted.NormalizeWhitespace().ToFullString()
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        return prefix + IndentPreviewLines(ctorText, indent);
    }

    private static ConstructorDeclarationSyntax? FindInsertedConstructor(
        TypeDeclarationSyntax typeDeclaration,
        ConstructorDeclarationSyntax template)
    {
        var templateParams = NormalizeParameterList(template.ParameterList);
        ConstructorDeclarationSyntax? last = null;
        foreach (var ctor in typeDeclaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (NormalizeParameterList(ctor.ParameterList) == templateParams)
                last = ctor;
        }

        return last ?? typeDeclaration.Members.OfType<ConstructorDeclarationSyntax>().LastOrDefault();
    }

    private static string NormalizeParameterList(ParameterListSyntax list) =>
        string.Join(",", list.Parameters.Select(p => p.Identifier.ValueText));

    private static string GetMemberIndent(TypeDeclarationSyntax typeDeclaration)
    {
        foreach (var member in typeDeclaration.Members)
        {
            var text = member.GetLeadingTrivia().ToFullString()
                .Replace("\r\n", "\n", StringComparison.Ordinal);
            var newline = text.LastIndexOf('\n');
            var suffix = newline >= 0 ? text[(newline + 1)..] : text;
            if (suffix.Length > 0 && suffix.All(ch => ch is ' ' or '\t'))
                return suffix;
        }

        return "    ";
    }

    private static string IndentPreviewLines(string text, string indent)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var minIndent = int.MaxValue;
        foreach (var line in lines)
        {
            var leading = LeadingWhitespaceLength(line);
            if (leading == line.Length)
                continue;

            if (line[leading] == '#')
                continue;

            if (leading < minIndent)
                minIndent = leading;
        }

        if (minIndent == int.MaxValue)
            minIndent = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var leading = LeadingWhitespaceLength(line);
            if (leading == line.Length)
            {
                lines[i] = "";
                continue;
            }

            var content = line[leading..];
            if (content.StartsWith('#'))
            {
                lines[i] = content;
                continue;
            }

            lines[i] = indent + line[minIndent..];
        }

        return string.Join("\n", lines);
    }

    private static int LeadingWhitespaceLength(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] is ' ' or '\t')
            i++;
        return i;
    }

    private static string FormatCallBaseArguments(CallBaseResolution callBase)
    {
        if (callBase.BaseConstructor == null || callBase.PassedThroughCount == 0)
            return "";

        var names = callBase.Initializer?.ArgumentList.Arguments
            .Select(a => a.Expression.ToString()) ?? [];
        return string.Join(", ", names);
    }

    private static string FormatBaseConstructor(IMethodSymbol constructor)
    {
        var typeName = constructor.ContainingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var parameters = string.Join(", ", constructor.Parameters.Select(p =>
            p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        return $"{typeName}({parameters})";
    }
}
