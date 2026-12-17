using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
/// Extracts an interface from a class's public members.
/// Honors optional <c>line</c> and <c>column</c> to disambiguate
/// same-named types in one file (identifier preferred, then smallest
/// containing type). Omitted column keeps today's typeName + optional
/// line pick. Omitted line keeps today's <c>TypeDeclarationSyntax</c>
/// <c>FirstOrDefault</c> pick (enum and
/// <c>DelegateDeclarationSyntax</c> do not participate).
/// When line is set, a covering enum or delegate is included so it
/// reaches <c>InvalidSymbolKind</c> rather than retargeting a later class.
/// After same-file extract and/or <c>addInterfaceToType</c> rewrites the
/// source document, the selected declaration is recovered by a
/// per-execution syntax annotation (stripped before commit).
/// Optional <c>allFiles</c> walks every C# document (or the optional
/// single <c>sourceFile</c>) and extracts an <c>I{TypeName}</c> interface
/// for every eligible non-static class/struct/record with extractable
/// public members into a sibling <c>I{TypeName}.cs</c>, skipping
/// ineligible sites rather than throwing.
/// </summary>
public sealed class ExtractInterfaceOperation : RefactoringOperationBase<ExtractInterfaceParams>
{
    /// <summary>
    /// Creates a new extract interface operation.
    /// </summary>
    public ExtractInterfaceOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(ExtractInterfaceParams @params) => Validate(@params);

    /// <summary>
    /// Validates extract-interface parameters. Internal so tests can exercise
    /// input rules without loading a workspace.
    /// </summary>
    internal static void Validate(ExtractInterfaceParams @params)
    {
        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.TypeName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue ||
                !string.IsNullOrWhiteSpace(@params.InterfaceName) ||
                @params.Members != null ||
                !string.IsNullOrWhiteSpace(@params.TargetFile))
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with typeName, line, column, interfaceName, members, or targetFile.");
            }

            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.TypeName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "typeName is required.");

        if (!IsValidTypeName(@params.TypeName!))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, $"Invalid type name: {@params.TypeName}");

        if (string.IsNullOrWhiteSpace(@params.InterfaceName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "interfaceName is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "Line number must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        if (!File.Exists(@params.SourceFile!))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        if (!SyntaxIdentifierValidation.IsValidIdentifier(@params.InterfaceName!))
            throw new RefactoringException(ErrorCodes.InvalidSymbolName, $"Invalid interface name: {@params.InterfaceName}");

        if (@params.TargetFile != null)
            TargetFilePathHelpers.ValidateTargetFilePath(@params.TargetFile);
    }

    /// <summary>
    /// The type name must be one complete C# identifier token, spelled the
    /// way it appears in source, because lookup compares it to
    /// <c>Identifier.Text</c>. It is parsed with
    /// <see cref="SyntaxFactory.ParseToken"/> and must come back as a single
    /// <see cref="SyntaxKind.IdentifierToken"/> with no diagnostics or
    /// trivia that covers the whole string. So <c>@class</c>, Unicode escapes
    /// such as <c>\u0041</c>, and combining marks such as <c>A</c> + U+0301
    /// are accepted. A bare reserved keyword such as <c>class</c>, <c>@</c>,
    /// <c>@@class</c>, <c>123Bad</c>, <c>a.b</c> and <c>Foo Bar</c> are
    /// rejected.
    /// </summary>
    private static bool IsValidTypeName(string name)
    {
        var token = SyntaxFactory.ParseToken(name);
        return token.IsKind(SyntaxKind.IdentifierToken)
            && !token.ContainsDiagnostics
            && !token.HasLeadingTrivia
            && !token.HasTrailingTrivia
            && token.Text == name;
    }


    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        ExtractInterfaceParams @params,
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

        // Optional line/column disambiguates same-named types. Omitted
        // column keeps today's TypeDeclarationSyntax FirstOrDefault
        // pick (enum and DelegateDeclarationSyntax do not participate).
        // Line set also includes a covering enum or delegate so it
        // reaches InvalidSymbolKind instead of retargeting a later class.
        var found = FindTypeDeclaration(root, @params.TypeName!, @params.Line, @params.Column);

        if (found == null)
        {
            throw new RefactoringException(
                ErrorCodes.TypeNotFound,
                $"Type '{@params.TypeName}' not found in file.");
        }

        // Get the type symbol
        var typeSymbol = semanticModel.GetDeclaredSymbol(found, cancellationToken) as INamedTypeSymbol;
        if (typeSymbol == null)
        {
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not resolve type symbol.");
        }

        if (found is not TypeDeclarationSyntax typeDeclaration)
        {
            throw new RefactoringException(
                ErrorCodes.InvalidSymbolKind,
                $"Type '{typeSymbol.Name}' is not a supported target for extract_interface.");
        }

        // Check for static class
        if (typeSymbol.IsStatic)
        {
            throw new RefactoringException(
                ErrorCodes.CannotExtractFromStatic,
                "Cannot extract interface from static class.");
        }

        // Check if interface name already exists. Compare by ValueText so
        // @IWidget detects an existing IWidget (CS0101). #3648
        var interfaceName = SyntaxIdentifierValidation.NormalizeIdentifier(@params.InterfaceName!);
        var existingInterface = await TypeResolver.FindTypeByNameAsync(
            BuildInterfaceKey(typeSymbol, interfaceName),
            cancellationToken);

        if (existingInterface != null)
        {
            throw new RefactoringException(
                ErrorCodes.InterfaceAlreadyExists,
                $"Interface '{interfaceName}' already exists.");
        }

        // Get members to extract
        var allExtractable = MemberAnalyzer.GetExtractableMembers(typeSymbol).ToList();
        var membersToExtract = FilterMembers(allExtractable, @params.Members);

        if (membersToExtract.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.NoExtractableMembers,
                "No extractable public members found.");
        }

        // Generate interface declaration
        var interfaceDecl = SyntaxGenerationHelper.CreateInterfaceDeclaration(
            interfaceName,
            membersToExtract,
            typeDeclaration,
            typeSymbol);
        var interfaceImplementationName = SyntaxGenerationHelper.CreateInterfaceImplementationName(
            interfaceName,
            typeSymbol);

        // Get namespace
        var namespaceName = GetContainingNamespaceName(typeSymbol);

        // Explicit targetFile always wins. separateFile=true with no targetFile
        // writes {InterfaceName}.cs next to the source.
        var targetFile = ResolveTargetFile(@params);
        ThrowIfSiblingTargetExists(@params, targetFile);

        // File-local types (file interface IWidget) in the source file's declaration
        // space, or in an explicit existing targetFile, are missed by the metadata-name
        // lookup above: same-file CS9071, and the base list binds to the file-local
        // type. #3323
        if (await FileLocalTypeHelpers.HasFileLocalTypeCollisionAsync(
                document.Project.Solution, typeSymbol, interfaceName, @params.SourceFile, cancellationToken) ||
            await FileLocalTypeHelpers.HasFileLocalTypeCollisionAsync(
                document.Project.Solution, typeSymbol, interfaceName, targetFile, cancellationToken))
        {
            throw new RefactoringException(
                ErrorCodes.InterfaceAlreadyExists,
                $"Interface '{interfaceName}' already exists.");
        }

        // If preview mode, return without applying
        if (@params.Preview)
        {
            return CreatePreviewResult(
                operationId,
                @params,
                membersToExtract,
                interfaceDecl,
                namespaceName,
                targetFile,
                interfaceImplementationName,
                FormatTypePreviewName(typeDeclaration, typeSymbol));
        }

        // Fresh instance per execution. A static annotation is shared
        // across operations; after CommitChanges the in-memory solution
        // can still carry it, so a later extract on another type would
        // recover the stale node via FirstOrDefault.
        SyntaxAnnotation? targetTypeAnnotation = null;
        var willRewriteSource = targetFile == @params.SourceFile! || @params.AddInterfaceToType;
        if (willRewriteSource)
        {
            // Annotate before the rewrite. Same-file extract inserts the
            // interface before the selected type and addInterfaceToType
            // rematches the source type afterward — both shift later
            // same-named types. Do not re-find with stale SpanStart or
            // line. Today's AddInterfaceToBaseListAsync FirstOrDefault
            // by typeName is not enough.
            targetTypeAnnotation = new SyntaxAnnotation("extract-interface-target-type");
            root = root.ReplaceNode(
                typeDeclaration,
                typeDeclaration.WithAdditionalAnnotations(targetTypeAnnotation));
            document = document.WithSyntaxRoot(root);
            typeDeclaration = root.GetAnnotatedNodes(targetTypeAnnotation)
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault()
                ?? throw new RefactoringException(ErrorCodes.TypeNotFound, $"Type '{@params.TypeName}' not found in file.");
        }

        // Apply changes
        Solution newSolution;
        if (targetFile != @params.SourceFile!)
        {
            // Create new file with interface
            newSolution = await CreateInterfaceInNewFileAsync(
                document.Project.Solution,
                document.Project,
                targetFile,
                interfaceDecl,
                namespaceName,
                root,
                cancellationToken);
        }
        else
        {
            // Add interface to same file
            newSolution = AddInterfaceToSameFile(
                document,
                root,
                typeDeclaration,
                interfaceDecl);
        }

        // Add interface to type's base list if requested
        if (@params.AddInterfaceToType)
        {
            var updatedDoc = newSolution.GetDocument(document.Id);
            if (updatedDoc != null)
            {
                newSolution = await AddInterfaceToBaseListAsync(
                    newSolution,
                    updatedDoc,
                    targetTypeAnnotation!,
                    @params.TypeName!,
                    interfaceImplementationName,
                    cancellationToken);
            }
        }
        else if (targetTypeAnnotation != null)
        {
            newSolution = await StripTargetTypeAnnotationAsync(
                newSolution,
                document.Id,
                targetTypeAnnotation,
                cancellationToken);
        }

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
                Name = interfaceName,
                FullyQualifiedName = string.IsNullOrEmpty(namespaceName)
                    ? interfaceName
                    : $"{namespaceName}.{interfaceName}",
                Kind = Contracts.Enums.SymbolKind.Interface
            },
            0,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// helpers as <c>ExtractConstantOperation.ExecuteAllFilesAsync</c> /
    /// <c>IntroduceFieldOperation.ExecuteAllFilesAsync</c>) and extracts an
    /// <c>I{TypeName}</c> interface for every eligible non-static
    /// class/struct/record with extractable public members into a sibling
    /// <c>I{TypeName}.cs</c>. Optional <c>sourceFile</c> limits via
    /// <see cref="DocumentSourceFileFilter"/>. Linked documents that share a
    /// physical path are rewritten once and sibling text is coalesced via
    /// <see cref="AllFilesDocumentHelpers.CoalesceLinkedDocumentTextAsync"/>.
    /// Static types, interfaces, enums, types with no extractable members,
    /// name collisions, occupied sibling destinations, uneditable /
    /// source-generated docs, and otherwise ineligible targets are skipped
    /// rather than failing the walk. Deterministic <c>SpanStart</c> order
    /// within a file. When every file is a no-op, succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        ExtractInterfaceParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        var documentGroups = AllFilesDocumentHelpers.GroupByLinkedPath(allDocuments);
        var extractedCountByDoc = new Dictionary<DocumentId, int>();
        var processedTypes = new HashSet<string>(StringComparer.Ordinal);
        var claimedDestinations = new HashSet<string>(StringComparer.Ordinal);
        var claimedInterfaces = new HashSet<string>(StringComparer.Ordinal);
        var pendingProjectUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var linkedDocuments in documentGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Linked multi-project views of the same path can diverge under
            // preprocessor symbols; skip rather than coalescing an interface
            // rewrite that only one compilation can honor (Copilot).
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
                foreach (var typeDeclaration in TypeDeclarationHelpers.CollectTypeDeclarations(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Interfaces themselves are not extract-interface sources.
                    if (typeDeclaration is InterfaceDeclarationSyntax)
                        continue;

                    var typeSymbol = semanticModel.GetDeclaredSymbol(typeDeclaration, cancellationToken) as INamedTypeSymbol;
                    // Skip static, generic (I{Name} would omit type params), and nested
                    // types (separate-file extract unsupported, same as extract_base_class).
                    if (typeSymbol == null ||
                        typeSymbol.IsStatic ||
                        typeSymbol.IsGenericType ||
                        typeSymbol.ContainingType != null)
                    {
                        continue;
                    }

                    var typeKey = TypeWalkKeyHelpers.TypeWalkKey(currentDocument.Project.Id, typeSymbol);
                    if (!processedTypes.Add(typeKey))
                        continue;

                    var interfaceName = DeriveInterfaceName(typeSymbol.Name);
                    if (!IdentifierValidation.IsValidIdentifier(interfaceName))
                        continue;

                    var interfaceKey = BuildInterfaceKey(typeSymbol, interfaceName);
                    if (!claimedInterfaces.Add(interfaceKey))
                        continue;

                    if (await InterfaceExistsInSolutionAsync(currentSolution, typeSymbol, interfaceName, cancellationToken))
                    {
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    if (await FileLocalTypeHelpers.HasFileLocalTypeCollisionAsync(
                            currentSolution, typeSymbol, interfaceName, currentDocument.FilePath, cancellationToken))
                    {
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    var sourceFile = currentDocument.FilePath;
                    if (string.IsNullOrWhiteSpace(sourceFile))
                    {
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    var siteParams = new ExtractInterfaceParams
                    {
                        SourceFile = sourceFile,
                        TypeName = typeSymbol.Name,
                        InterfaceName = interfaceName,
                        SeparateFile = true,
                        AddInterfaceToType = @params.AddInterfaceToType,
                        Preview = false,
                        AllFiles = true
                    };

                    string targetFile;
                    try
                    {
                        targetFile = ResolveTargetFile(siteParams);
                        ThrowIfSiblingTargetExists(siteParams, targetFile);
                    }
                    catch (RefactoringException)
                    {
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    var destinationKey = PathResolver.GetPathComparisonKey(targetFile);
                    if (!claimedDestinations.Add(destinationKey))
                    {
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    if (File.Exists(targetFile))
                    {
                        claimedDestinations.Remove(destinationKey);
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    string? projectPathForCompile = null;
                    string? updatedProjectText = null;
                    try
                    {
                        (projectPathForCompile, updatedProjectText) =
                            TryPrepareExplicitCompileItemUpdate(currentDocument.Project, targetFile);
                    }
                    catch (RefactoringException)
                    {
                        claimedDestinations.Remove(destinationKey);
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    try
                    {
                        updated = await TryExtractOneAsync(
                            currentDocument,
                            root,
                            typeDeclaration,
                            typeSymbol,
                            siteParams,
                            targetFile,
                            cancellationToken);
                    }
                    catch (RefactoringException)
                    {
                        claimedDestinations.Remove(destinationKey);
                        claimedInterfaces.Remove(interfaceKey);
                        updated = null;
                    }

                    if (updated == null)
                    {
                        claimedDestinations.Remove(destinationKey);
                        claimedInterfaces.Remove(interfaceKey);
                        continue;
                    }

                    if (updatedProjectText != null && !string.IsNullOrWhiteSpace(projectPathForCompile))
                        pendingProjectUpdates[projectPathForCompile!] = updatedProjectText;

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

                extractedCountByDoc[primary.Id] =
                    extractedCountByDoc.GetValueOrDefault(primary.Id) + 1;
            }
        }

        var documentsToCompare = AllFilesDocumentHelpers.EnumerateCsharpDocumentsIncludingAdded(originalSolution, currentSolution);

        var allPendingChanges = new List<PendingChange>();
        var anyChanged = false;
        var previewedPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var document in documentsToCompare)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var originalDocument = originalSolution.GetDocument(document.Id);
            var currentDocument = currentSolution.GetDocument(document.Id);
            if (currentDocument == null)
                continue;

            if (originalDocument == null)
            {
                // Newly created interface file.
                if (@params.Preview)
                {
                    var pathKey = PathResolver.GetPathComparisonKey(currentDocument.FilePath!);
                    if (!previewedPaths.Add(pathKey))
                        continue;

                    var currentRoot = await currentDocument.GetSyntaxRootAsync(cancellationToken);
                    if (currentRoot == null)
                        continue;

                    allPendingChanges.Add(new PendingChange
                    {
                        File = currentDocument.FilePath!,
                        ChangeType = ChangeKind.Create,
                        Description = "Extract interface",
                        BeforeSnippet = "// (new file)",
                        AfterSnippet = currentRoot.NormalizeWhitespace().ToFullString().Trim()
                    });
                }
                else
                {
                    anyChanged = true;
                }

                continue;
            }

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
                var extractedCount = extractedCountByDoc.GetValueOrDefault(document.Id);
                if (extractedCount == 0)
                {
                    foreach (var linkedId in documentsToCompare
                        .Where(d => d.FilePath != null &&
                                    PathResolver.GetPathComparisonKey(d.FilePath!) == pathKey)
                        .Select(d => d.Id))
                    {
                        extractedCount = Math.Max(extractedCount, extractedCountByDoc.GetValueOrDefault(linkedId));
                    }
                }

                allPendingChanges.Add(new PendingChange
                {
                    File = originalDocument.FilePath!,
                    ChangeType = ChangeKind.Modify,
                    Description = extractedCount > 0
                        ? BuildAllFilesDescription(extractedCount)
                        : "Update extract_interface rewrites",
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
            var filesModified = commitResult.FilesModified.ToList();
            foreach (var (projectPath, projectText) in pendingProjectUpdates
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                TextFileEncoding.WriteAllText(projectPath, projectText);
                if (!filesModified.Contains(projectPath, StringComparer.OrdinalIgnoreCase))
                    filesModified.Add(projectPath);
            }

            return RefactoringResult.Succeeded(operationId,
                new FileChanges
                {
                    FilesModified = filesModified,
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
    /// Namespace-qualified interface key used to claim bulk destinations
    /// across the walk (avoids relying on <c>TypeResolver</c> bound to the
    /// original <c>Context.Solution</c>).
    /// </summary>
    internal static string BuildInterfaceKey(INamedTypeSymbol typeSymbol, string interfaceName)
    {
        var name = SyntaxIdentifierValidation.NormalizeIdentifier(interfaceName);
        var namespaceName = GetContainingNamespaceName(typeSymbol);
        return string.IsNullOrEmpty(namespaceName)
            ? name
            : namespaceName + "." + name;
    }

    /// <summary>
    /// The source type's namespace, or <see langword="null"/> when it is
    /// the global namespace. <c>ToDisplayString()</c> on the global
    /// namespace is <c>"&lt;global namespace&gt;"</c>, which is not a
    /// legal namespace identifier (CS1001). #1403
    /// </summary>
    internal static string? GetContainingNamespaceName(INamedTypeSymbol typeSymbol)
    {
        if (typeSymbol.ContainingNamespace is null
            || typeSymbol.ContainingNamespace.IsGlobalNamespace)
        {
            return null;
        }

        return typeSymbol.ContainingNamespace.ToDisplayString();
    }

    private static async Task<bool> InterfaceExistsInSolutionAsync(
        Solution solution,
        INamedTypeSymbol sourceType,
        string interfaceName,
        CancellationToken cancellationToken)
    {
        var wantedKey = BuildInterfaceKey(sourceType, interfaceName);
        foreach (var project in solution.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compilation = await project.GetCompilationAsync(cancellationToken);
            if (compilation == null)
                continue;

            var existing = compilation.GetTypeByMetadataName(wantedKey);
            if (existing != null)
                return true;
        }

        return false;
    }

    private static (string? ProjectPath, string? UpdatedText) TryPrepareExplicitCompileItemUpdate(
        Project project,
        string targetFile)
    {
        var projectPath = project.FilePath;
        if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
            return (null, null);

        var projectDirectory = Path.GetDirectoryName(projectPath);
        if (string.IsNullOrEmpty(projectDirectory))
            return (null, null);

        var original = File.ReadAllText(projectPath);
        var updated = ExtractBaseClassOperation.AddExplicitCompileItemIfNeeded(
            original, projectDirectory, targetFile);
        if (string.Equals(original, updated, StringComparison.Ordinal))
            return (projectPath, null);

        if (new FileInfo(projectPath).IsReadOnly)
        {
            throw new RefactoringException(
                ErrorCodes.DocumentNotEditable,
                $"Project '{project.Name}' is not editable.");
        }

        return (projectPath, updated);
    }

    private async Task<Solution?> TryExtractOneAsync(
        Document document,
        SyntaxNode root,
        TypeDeclarationSyntax typeDeclaration,
        INamedTypeSymbol typeSymbol,
        ExtractInterfaceParams @params,
        string targetFile,
        CancellationToken cancellationToken)
    {
        var allExtractable = MemberAnalyzer.GetExtractableMembers(typeSymbol).ToList();
        if (allExtractable.Count == 0)
            return null;

        var interfaceDecl = SyntaxGenerationHelper.CreateInterfaceDeclaration(
            @params.InterfaceName!,
            allExtractable,
            typeDeclaration,
            typeSymbol);
        var interfaceImplementationName = SyntaxGenerationHelper.CreateInterfaceImplementationName(
            @params.InterfaceName!,
            typeSymbol);

        var namespaceName = GetContainingNamespaceName(typeSymbol);

        SyntaxAnnotation? targetTypeAnnotation = null;
        var willRewriteSource = targetFile == @params.SourceFile || @params.AddInterfaceToType;
        var workingDocument = document;
        var workingRoot = root;
        var workingType = typeDeclaration;

        if (willRewriteSource)
        {
            targetTypeAnnotation = new SyntaxAnnotation("extract-interface-target-type");
            workingRoot = workingRoot.ReplaceNode(
                workingType,
                workingType.WithAdditionalAnnotations(targetTypeAnnotation));
            workingDocument = workingDocument.WithSyntaxRoot(workingRoot);
            workingType = workingRoot.GetAnnotatedNodes(targetTypeAnnotation)
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault()
                ?? throw new RefactoringException(
                    ErrorCodes.TypeNotFound,
                    $"Type '{@params.TypeName}' not found in file.");
        }

        Solution newSolution;
        if (targetFile != @params.SourceFile)
        {
            newSolution = await CreateInterfaceInNewFileAsync(
                workingDocument.Project.Solution,
                workingDocument.Project,
                targetFile,
                interfaceDecl,
                namespaceName,
                workingRoot,
                cancellationToken);
        }
        else
        {
            newSolution = AddInterfaceToSameFile(
                workingDocument,
                workingRoot,
                workingType,
                interfaceDecl);
        }

        if (@params.AddInterfaceToType)
        {
            var updatedDoc = newSolution.GetDocument(workingDocument.Id);
            if (updatedDoc != null)
            {
                newSolution = await AddInterfaceToBaseListAsync(
                    newSolution,
                    updatedDoc,
                    targetTypeAnnotation!,
                    @params.TypeName!,
                    interfaceImplementationName,
                    cancellationToken);
            }
        }
        else if (targetTypeAnnotation != null)
        {
            newSolution = await StripTargetTypeAnnotationAsync(
                newSolution,
                workingDocument.Id,
                targetTypeAnnotation,
                cancellationToken);
        }

        return newSolution;
    }

    private static List<ISymbol> FilterMembers(
        List<ISymbol> allMembers,
        IReadOnlyList<string>? requestedMembers)
    {
        if (requestedMembers == null || requestedMembers.Count == 0)
        {
            return allMembers;
        }

        var requestedSet = new HashSet<string>(requestedMembers);
        // Indexers match metadata name (Item), Roslyn name (this[]), and
        // conventional display (this[int i]) — same identity forms as
        // implement_interface.
        var filtered = allMembers
            .Where(m => MemberDisplayHelpers.MatchesRequestedMember(m, requestedSet))
            .ToList();

        var notFound = requestedMembers
            .Where(n => !allMembers.Any(m =>
                MemberDisplayHelpers.MatchesRequestedMember(m, new HashSet<string> { n })))
            .ToList();

        if (notFound.Count > 0)
        {
            throw new RefactoringException(
                ErrorCodes.MemberNotFound,
                $"Members not found or not extractable: {string.Join(", ", notFound)}");
        }

        return filtered;
    }

    private Task<Solution> CreateInterfaceInNewFileAsync(
        Solution solution,
        Project project,
        string targetFile,
        InterfaceDeclarationSyntax interfaceDecl,
        string? namespaceName,
        SyntaxNode sourceRoot,
        CancellationToken cancellationToken)
    {
        // Build compilation unit with usings from source
        var usings = sourceRoot.DescendantNodes()
            .OfType<UsingDirectiveSyntax>()
            .ToList();

        MemberDeclarationSyntax wrappedInterface;
        if (!string.IsNullOrEmpty(namespaceName))
        {
            wrappedInterface = SyntaxFactory.FileScopedNamespaceDeclaration(
                    SyntaxFactory.ParseName(namespaceName))
                .WithMembers(SyntaxFactory.SingletonList<MemberDeclarationSyntax>(interfaceDecl));
        }
        else
        {
            wrappedInterface = interfaceDecl;
        }

        var compilationUnit = SyntaxFactory.CompilationUnit()
            .WithUsings(SyntaxFactory.List(usings))
            .WithMembers(SyntaxFactory.SingletonList(wrappedInterface))
            .NormalizeWhitespace();

        // Create new document
        var newDoc = project.AddDocument(
            Path.GetFileName(targetFile),
            compilationUnit,
            filePath: targetFile);

        return Task.FromResult(newDoc.Project.Solution);
    }

    private static Solution AddInterfaceToSameFile(
        Document document,
        SyntaxNode root,
        TypeDeclarationSyntax typeDeclaration,
        InterfaceDeclarationSyntax interfaceDecl)
    {
        // Find insertion point - before the class
        var newInterface = interfaceDecl
            .WithLeadingTrivia(SyntaxFactory.CarriageReturnLineFeed)
            .WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed, SyntaxFactory.CarriageReturnLineFeed);

        var newRoot = root.InsertNodesBefore(typeDeclaration, new[] { newInterface });
        var newDoc = document.WithSyntaxRoot(newRoot);

        return newDoc.Project.Solution;
    }

    private static async Task<Solution> AddInterfaceToBaseListAsync(
        Solution solution,
        Document document,
        SyntaxAnnotation targetTypeAnnotation,
        string typeName,
        string interfaceName,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        if (root == null) return solution;

        // Recover the selected declaration from the per-execution
        // annotation. Do not rematch FirstOrDefault by typeName — that
        // attaches to an earlier same-named type after the rewrite.
        var typeDeclaration = root.GetAnnotatedNodes(targetTypeAnnotation)
            .OfType<TypeDeclarationSyntax>()
            .FirstOrDefault()
            ?? throw new RefactoringException(
                ErrorCodes.TypeNotFound,
                $"Type '{typeName}' not found in file.");

        var newTypeDeclaration = TypeBaseListHelpers.WithAddedBaseType(typeDeclaration, interfaceName);

        // Strip the per-execution annotation so it does not linger in the
        // workspace after commit.
        newTypeDeclaration = (TypeDeclarationSyntax)newTypeDeclaration.WithoutAnnotations(targetTypeAnnotation);

        var newRoot = root.ReplaceNode(typeDeclaration, newTypeDeclaration);
        var newDoc = document.WithSyntaxRoot(newRoot);

        return newDoc.Project.Solution;
    }

    private static async Task<Solution> StripTargetTypeAnnotationAsync(
        Solution solution,
        DocumentId documentId,
        SyntaxAnnotation targetTypeAnnotation,
        CancellationToken cancellationToken)
    {
        var document = solution.GetDocument(documentId);
        if (document == null)
            return solution;

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        if (root == null)
            return solution;

        var annotated = root.GetAnnotatedNodes(targetTypeAnnotation).FirstOrDefault();
        if (annotated == null)
            return solution;

        var newRoot = root.ReplaceNode(annotated, annotated.WithoutAnnotations(targetTypeAnnotation));
        return document.WithSyntaxRoot(newRoot).Project.Solution;
    }

    /// <summary>
    /// Resolves the destination for the extracted interface.
    /// Explicit <see cref="ExtractInterfaceParams.TargetFile"/> always wins.
    /// </summary>
    private static string ResolveTargetFile(ExtractInterfaceParams @params) =>
        // allFiles always uses a sibling I{TypeName}.cs (SeparateFile forced).
        TargetFilePathHelpers.ResolveTargetFile(
            @params.TargetFile,
            @params.SourceFile,
            @params.SeparateFile,
            @params.AllFiles,
            // @IWidget.cs would not match the emitted `interface IWidget`. #3648
            @params.InterfaceName is null
                ? @params.InterfaceName
                : SyntaxIdentifierValidation.NormalizeIdentifier(@params.InterfaceName));

    /// <summary>
    /// Derives the bulk interface name <c>I{TypeName}</c>.
    /// </summary>
    internal static string DeriveInterfaceName(string typeName) => "I" + typeName;

    /// <summary>
    /// Preview description for a file that extracted
    /// <paramref name="extractedCount"/> interfaces.
    /// </summary>
    internal static string BuildAllFilesDescription(int extractedCount) =>
        extractedCount == 1
            ? "Extract interface"
            : $"Extract {extractedCount} interfaces";

    private static void ThrowIfSiblingTargetExists(ExtractInterfaceParams @params, string targetFile) =>
        TargetFilePathHelpers.ThrowIfSiblingTargetExists(@params.TargetFile, @params.SeparateFile, targetFile);

    private static RefactoringResult CreatePreviewResult(
        Guid operationId,
        ExtractInterfaceParams @params,
        List<ISymbol> members,
        InterfaceDeclarationSyntax interfaceDecl,
        string? namespaceName,
        string targetFile,
        string interfaceImplementationName,
        string typePreviewName)
    {
        var memberNames = string.Join(", ", members.Select(m => m.Name));
        var interfaceCode = interfaceDecl.NormalizeWhitespace().ToFullString();

        var isNewFile = targetFile != @params.SourceFile!;

        var pendingChanges = new List<PendingChange>
        {
            new()
            {
                File = targetFile,
                ChangeType = isNewFile ? ChangeKind.Create : ChangeKind.Modify,
                Description = $"Extract interface {@params.InterfaceName!} with members: {memberNames}",
                BeforeSnippet = isNewFile ? "// (new file)" : $"// Before type '{@params.TypeName}'",
                AfterSnippet = interfaceCode
            }
        };

        if (@params.AddInterfaceToType)
        {
            pendingChanges.Add(new PendingChange
            {
                File = @params.SourceFile!,
                ChangeType = ChangeKind.Modify,
                Description = $"Add {@params.InterfaceName} to base list of {@params.TypeName}",
                BeforeSnippet = typePreviewName,
                AfterSnippet = $"{typePreviewName} : {interfaceImplementationName}"
            });
        }

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    /// <summary>
    /// Type name in preview snippets, including arity and escaped
    /// identifiers (<c>class Box&lt;T&gt;</c>, <c>class @Item</c>, #3648).
    /// </summary>
    internal static string FormatTypePreviewName(
        TypeDeclarationSyntax typeDeclaration,
        INamedTypeSymbol sourceType)
    {
        var name = SyntaxGenerationHelper.EscapedIdentifierText(sourceType.Name);
        if (sourceType.TypeParameters.Length > 0)
        {
            var arguments = string.Join(
                ", ",
                sourceType.TypeParameters.Select(typeParameter =>
                    SyntaxGenerationHelper.EscapedIdentifierText(typeParameter.Name)));
            name = $"{name}<{arguments}>";
        }

        return $"{typeDeclaration.Keyword.ValueText} {name}";
    }

    /// <summary>
    /// Forwards to <see cref="HierarchyTypeDeclarationHelpers.FindTypeDeclaration"/>
    /// with <c>stripQualifiedName: false</c> (exact identifier text; no FQN
    /// simple-name strip). Kept as <c>internal static</c> so existing
    /// ExtractInterface unit tests keep calling the operation type.
    /// </summary>
    internal static MemberDeclarationSyntax? FindTypeDeclaration(
        SyntaxNode root,
        string typeName,
        int? line,
        int? column = null) =>
        HierarchyTypeDeclarationHelpers.FindTypeDeclaration(
            root, typeName, line, column, stripQualifiedName: false);


}
