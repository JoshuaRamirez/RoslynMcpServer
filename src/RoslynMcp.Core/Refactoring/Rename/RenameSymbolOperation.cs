using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.FileSystem;
using RoslynMcp.Core.Refactoring.Base;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;

namespace RoslynMcp.Core.Refactoring.Rename;

/// <summary>
/// Renames any symbol with automatic reference updates across the solution.
/// Optional <c>allFiles</c> walks every C# document (or the optional single
/// <c>sourceFile</c>) and renames every eligible declaration whose simple name
/// equals <c>symbolName</c> to <c>newName</c>, skipping ineligible targets
/// rather than throwing.
/// </summary>
public sealed class RenameSymbolOperation : RefactoringOperationBase<RenameSymbolParams>
{
    private static readonly Regex IdentifierPattern = new(
        @"^@?[A-Za-z_][A-Za-z0-9_]*\z",
        RegexOptions.Compiled);

    /// <summary>
    /// Creates a new rename symbol operation.
    /// </summary>
    /// <param name="context">Workspace context.</param>
    public RenameSymbolOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(RenameSymbolParams @params) => Validate(@params);

    /// <summary>
    /// Validates rename-symbol inputs. Internal so tests can exercise rules
    /// without loading a workspace.
    /// </summary>
    internal static void Validate(RenameSymbolParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.SymbolName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "symbolName is required.");

        if (string.IsNullOrWhiteSpace(@params.NewName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "newName is required.");

        if (!IdentifierPattern.IsMatch(@params.NewName))
            throw new RefactoringException(ErrorCodes.InvalidNewName, $"'{@params.NewName}' is not a valid C# identifier.");

        // Verbatim identifiers escape keywords; bare keywords remain reserved.
        if (!@params.NewName.StartsWith("@", StringComparison.Ordinal)
            && SyntaxFacts.GetKeywordKind(@params.NewName) != SyntaxKind.None)
        {
            throw new RefactoringException(ErrorCodes.ReservedKeyword, $"'{@params.NewName}' is a C# reserved keyword.");
        }

        // A symbol named '_' captures every discard in its scope ('_ = Log(x)', 'out _'), silently turning them
        // into writes to the renamed symbol, and the renamer sees no conflict because discards are not symbols (#3296).
        if (@params.NewName is "_" or "@_")
        {
            throw new RefactoringException(
                ErrorCodes.InvalidNewName,
                "'_' cannot be used as newName: a symbol named '_' would capture existing discards ('_ = ...', 'out _') in its scope.");
        }

        if (@params.SymbolName == @params.NewName)
            throw new RefactoringException(ErrorCodes.SameLocation, "New name is the same as current name.");

        if (@params.AllFiles)
        {
            if (@params.Line.HasValue || @params.Column.HasValue)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with line or column.");
            }

            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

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
        RenameSymbolParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        // Find the symbol
        var (symbol, document) = await FindSymbolAsync(@params, cancellationToken);

        // Validate rename is allowed
        ValidateRename(symbol, @params);

        // Only local functions: the method-scope scan is deliberately coarse
        // (sibling blocks count), so locals / parameters / method type
        // parameters keep deferring to Renamer for valid disjoint-block renames.
        if (symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction } &&
            HasSimpleNameConflict(symbol, @params.NewName))
        {
            throw new RefactoringException(
                ErrorCodes.NameConflictScope,
                $"Cannot rename '{symbol.Name}' to '{@params.NewName}' because a symbol with that name already exists in the same scope.");
        }

        // An extension method renamed onto an instance member of its
        // receiver type: method-group and ?. uses silently rebind to the
        // instance member (#3314).
        if (await ExtensionRenameConflictsAsync(
                symbol, @params.NewName, @params.RenameOverloads, Context.Solution, cancellationToken))
        {
            throw new RefactoringException(
                ErrorCodes.NameConflictScope,
                $"Cannot rename extension method '{symbol.Name}' to '{@params.NewName}' because the receiver type, one of its base types, or the static receiver type at a use site has an instance member named '{@params.NewName}'; method-group and '?.' uses would silently bind to it.");
        }

        // Find all references before rename
        var references = await ReferenceTracker.FindAllReferencesAsync(symbol, cancellationToken);

        // Compute rename options. Roslyn's Renamer always updates interface
        // implementations; renameImplementations: false is honored after the rename.
        var options = new SymbolRenameOptions(
            RenameOverloads: @params.RenameOverloads,
            RenameInStrings: @params.RenameInStrings,
            RenameInComments: @params.RenameInComments,
            RenameFile: false // We handle file rename separately
        );

        IReadOnlyList<MemberIdentity> interfaceMembersToPreserve = [];
        MemberIdentity? selectedImplementation = null;
        if (!@params.RenameImplementations)
        {
            interfaceMembersToPreserve = CollectInterfaceMembers(
                symbol,
                @params.RenameOverloads,
                Context.Solution);
            if (interfaceMembersToPreserve.Count > 0
                && symbol.ContainingType?.TypeKind != TypeKind.Interface)
            {
                selectedImplementation = MemberIdentity.From(symbol, Context.Solution);
            }
        }

        // Perform the rename. A C# 12 alias-any-type using alias (tuple / array / pointer target)
        // is not followed by Renamer, so its uses are rewritten by AliasAnyTypeRenamer (#3317).
        Solution newSolution;
        int? aliasReferencesUpdated = null;
        if (symbol is IAliasSymbol aliasSymbol && AliasAnyTypeRenamer.AppliesTo(aliasSymbol))
        {
            (newSolution, var aliasReferences) = await AliasAnyTypeRenamer.RenameAsync(
                Context.Solution,
                aliasSymbol,
                @params.NewName,
                cancellationToken);
            aliasReferencesUpdated = aliasReferences;
        }
        else
        {
            newSolution = await Renamer.RenameSymbolAsync(
                Context.Solution,
                symbol,
                options,
                @params.NewName,
                cancellationToken);
        }

        if (!@params.RenameImplementations && interfaceMembersToPreserve.Count > 0)
        {
            newSolution = await RestoreImplementationNamesAsync(
                newSolution,
                interfaceMembersToPreserve,
                selectedImplementation,
                GetRestoreName(symbol),
                @params.NewName,
                cancellationToken);
        }

        // Handle file rename for types
        string? renamedFile = null;
        if (@params.RenameFile && symbol is INamedTypeSymbol namedType && document.FilePath != null)
        {
            var fileName = Path.GetFileNameWithoutExtension(document.FilePath);
            if (fileName == symbol.Name)
            {
                var newFileName = @params.NewName + ".cs";
                var newFilePath = Path.Combine(Path.GetDirectoryName(document.FilePath)!, newFileName);

                // Rename the document in the solution
                var doc = newSolution.GetDocument(document.Id);
                if (doc != null)
                {
                    newSolution = newSolution.WithDocumentFilePath(document.Id, newFilePath);
                    renamedFile = newFilePath;
                }
            }
        }

        // If preview mode, return without applying. Derive PendingChanges from the
        // renamed solution so comment/string-only files are included when those
        // flags are on (ReferenceTracker only sees semantic references).
        if (@params.Preview)
        {
            return CreatePreviewResult(
                operationId,
                Context.Solution,
                newSolution,
                symbol.Name,
                @params.NewName,
                renamedFile);
        }

        // Commit changes
        var commitResult = await CommitChangesAsync(newSolution, cancellationToken);

        // Handle physical file rename
        string? fileRenameWarning = null;
        bool fileRenameSucceeded = false;
        if (renamedFile != null && document.FilePath != null)
        {
            try
            {
                if (File.Exists(document.FilePath) && !File.Exists(renamedFile))
                {
                    File.Move(document.FilePath, renamedFile);
                    fileRenameSucceeded = true;
                }
                else if (File.Exists(renamedFile))
                {
                    fileRenameWarning = $"File rename skipped: target file '{renamedFile}' already exists.";
                }
            }
            catch (IOException ex)
            {
                fileRenameWarning = $"File rename failed: {ex.Message}. Code references were updated but file was not renamed.";
                renamedFile = null; // Clear to indicate file was not actually renamed
            }
        }

        var changes = new FileChanges
        {
            FilesModified = commitResult.FilesModified,
            FilesCreated = fileRenameSucceeded ? commitResult.FilesCreated.Concat(new[] { renamedFile! }).ToList() : commitResult.FilesCreated,
            FilesDeleted = fileRenameSucceeded ? commitResult.FilesDeleted.Concat(new[] { document.FilePath! }).ToList() : commitResult.FilesDeleted
        };

        var result = RefactoringResult.Succeeded(
            operationId,
            changes,
            CreateSymbolInfo(symbol, @params.NewName, document.FilePath, fileRenameSucceeded ? renamedFile : null),
            aliasReferencesUpdated ?? references.TotalReferenceCount,
            0);

        // Include warning in result if file rename failed
        if (fileRenameWarning != null)
        {
            return new RefactoringResult
            {
                Success = true,
                OperationId = result.OperationId,
                Preview = result.Preview,
                Changes = result.Changes,
                Symbol = result.Symbol,
                ReferencesUpdated = result.ReferencesUpdated,
                UsingDirectivesAdded = result.UsingDirectivesAdded,
                UsingDirectivesRemoved = result.UsingDirectivesRemoved,
                ExecutionTimeMs = result.ExecutionTimeMs,
                Error = RefactoringError.Create("PARTIAL_SUCCESS", fileRenameWarning),
                PendingChanges = result.PendingChanges
            };
        }

        return result;
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>RenameNamespaceOperation.ExecuteAllFilesAsync</c>)
    /// and renames every eligible declaration whose simple name equals
    /// <paramref name="params"/>.SymbolName to <paramref name="params"/>.NewName.
    /// Optional <c>sourceFile</c> limits via
    /// <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>.
    /// Linked multi-project views of the same path are skipped rather than
    /// coalescing (same contract as <c>SafeDeleteOperation.ExecuteAllFilesAsync</c> /
    /// rename_namespace / remove_parameter allFiles). Symbols already at
    /// <c>newName</c>, name-conflict cases, constructors/destructors/operators,
    /// uneditable / source-generated docs, colliding <c>renameFile</c>
    /// destinations, and otherwise inapplicable declarations are skipped rather
    /// than failing the walk. Deduplicates by symbol identity (and overload group
    /// when <c>renameOverloads</c> expands the set) so partials / linked views
    /// are not double-applied. Deterministic <c>SpanStart</c> order within a file.
    /// The document-group walk repeats until a full pass makes no progress.
    /// When every file is a no-op, succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        RenameSymbolParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        var documentGroups = AllFilesDocumentHelpers.GroupByLinkedPath(allDocuments);
        var linkedPathCounts = AllFilesDocumentHelpers.BuildLinkedPathCounts(originalSolution);
        var renamedSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var claimedFileDestinations = new HashSet<string>(StringComparer.Ordinal);
        var plannedFileRenames = new List<(string SourcePath, string DestinationPath)>();
        var changedCountByDoc = new Dictionary<DocumentId, int>();

        bool madeProgress;
        do
        {
            madeProgress = false;

            foreach (var linkedDocuments in documentGroups)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (linkedDocuments.Count > 1)
                    continue;

                var primary = linkedDocuments.FirstOrDefault(d =>
                    d is not SourceGeneratedDocument &&
                    DocumentEditableHelpers.IsDocumentEditable(d, Context.Workspace));
                if (primary == null)
                    continue;

                while (true)
                {
                    Context.UpdateSolution(currentSolution);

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
                    (string SourcePath, string DestinationPath)? fileRename = null;
                    foreach (var decl in CollectNamedDeclarations(root, semanticModel, @params.SymbolName, cancellationToken))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            (updated, fileRename) = await TryRenameOneAsync(
                                currentDocument,
                                semanticModel,
                                decl,
                                @params,
                                renamedSymbols,
                                claimedFileDestinations,
                                linkedPathCounts,
                                cancellationToken);
                        }
                        catch (RefactoringException)
                        {
                            updated = null;
                            fileRename = null;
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
                    Context.UpdateSolution(currentSolution);

                    if (fileRename is { } rename)
                    {
                        plannedFileRenames.Add(rename);
                        claimedFileDestinations.Add(PathResolver.GetPathComparisonKey(rename.DestinationPath));
                    }

                    changedCountByDoc[primary.Id] =
                        changedCountByDoc.GetValueOrDefault(primary.Id) + 1;
                    madeProgress = true;
                }
            }
        } while (madeProgress);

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
                        ? BuildAllFilesDescription(changedCount, @params.SymbolName, @params.NewName)
                        : $"Rename '{@params.SymbolName}' to '{@params.NewName}'"
                });
                continue;
            }

            anyChanged = true;
        }

        if (@params.Preview)
        {
            foreach (var (sourcePath, destinationPath) in plannedFileRenames)
            {
                allPendingChanges.Add(new PendingChange
                {
                    File = destinationPath,
                    ChangeType = ChangeKind.Create,
                    Description = "Rename file to match type name"
                });
                allPendingChanges.Add(new PendingChange
                {
                    File = sourcePath,
                    ChangeType = ChangeKind.Delete,
                    Description = $"Rename '{Path.GetFileName(sourcePath)}' to '{Path.GetFileName(destinationPath)}'"
                });
            }

            Context.UpdateSolution(originalSolution);
            return RefactoringResult.PreviewResult(operationId, allPendingChanges);
        }

        Context.UpdateSolution(originalSolution);

        if (!anyChanged && plannedFileRenames.Count == 0)
        {
            return RefactoringResult.Succeeded(operationId,
                new FileChanges { FilesModified = [], FilesCreated = [], FilesDeleted = [] },
                null, 0, 0);
        }

        var commitResult = await CommitChangesAsync(currentSolution, cancellationToken);
        var filesModified = commitResult.FilesModified.ToList();
        var filesCreated = commitResult.FilesCreated.ToList();
        var filesDeleted = commitResult.FilesDeleted.ToList();

        var fileRenameWarnings = new List<string>();
        foreach (var (sourcePath, destinationPath) in plannedFileRenames)
        {
            try
            {
                if (!File.Exists(sourcePath))
                    continue;

                // CommitChangesAsync writes to the WithDocumentFilePath destination,
                // so the destination often already exists here. Move when absent;
                // otherwise delete the stale source that still holds the old type.
                if (!File.Exists(destinationPath))
                    File.Move(sourcePath, destinationPath);
                else
                    File.Delete(sourcePath);

                var destKey = PathResolver.GetPathComparisonKey(destinationPath);
                filesModified.RemoveAll(p =>
                    PathResolver.GetPathComparisonKey(p) == destKey);
                if (!filesCreated.Any(p => PathResolver.GetPathComparisonKey(p) == destKey))
                    filesCreated.Add(destinationPath);
                var sourceKey = PathResolver.GetPathComparisonKey(sourcePath);
                if (!filesDeleted.Any(p => PathResolver.GetPathComparisonKey(p) == sourceKey))
                    filesDeleted.Add(sourcePath);
            }
            catch (IOException ex)
            {
                fileRenameWarnings.Add(
                    $"File rename failed for '{sourcePath}': {ex.Message}. " +
                    "Code references were updated but file was not renamed.");
            }
        }

        var changes = new FileChanges
        {
            FilesModified = filesModified,
            FilesCreated = filesCreated,
            FilesDeleted = filesDeleted
        };

        if (fileRenameWarnings.Count > 0)
        {
            var succeeded = RefactoringResult.Succeeded(operationId, changes, null, 0, 0);
            return new RefactoringResult
            {
                Success = true,
                OperationId = succeeded.OperationId,
                Preview = succeeded.Preview,
                Changes = succeeded.Changes,
                Symbol = succeeded.Symbol,
                ReferencesUpdated = succeeded.ReferencesUpdated,
                UsingDirectivesAdded = succeeded.UsingDirectivesAdded,
                UsingDirectivesRemoved = succeeded.UsingDirectivesRemoved,
                ExecutionTimeMs = succeeded.ExecutionTimeMs,
                Error = RefactoringError.Create(
                    "PARTIAL_SUCCESS",
                    string.Join(" ", fileRenameWarnings)),
                PendingChanges = succeeded.PendingChanges
            };
        }

        return RefactoringResult.Succeeded(operationId, changes, null, 0, 0);
    }

    /// <summary>
    /// Preview description for a file that renamed
    /// <paramref name="changedCount"/> symbols from
    /// <paramref name="symbolName"/> to <paramref name="newName"/>.
    /// </summary>
    internal static string BuildAllFilesDescription(int changedCount, string symbolName, string newName) =>
        changedCount == 1
            ? $"Rename '{symbolName}' to '{newName}'"
            : $"Rename {changedCount} symbols '{symbolName}' to '{newName}'";

    /// <summary>
    /// True when <paramref name="symbol"/>'s simple name equals
    /// <paramref name="symbolName"/> after
    /// <see cref="SyntaxIdentifierValidation.NormalizeIdentifier"/>, so
    /// SymbolName "@x" matches a declaration named <c>x</c> / <c>@x</c> (#3606).
    /// </summary>
    internal static bool SymbolNameMatches(ISymbol symbol, string symbolName) =>
        symbol.Name == SyntaxIdentifierValidation.NormalizeIdentifier(symbolName);

    /// <summary>
    /// Declarations in <paramref name="root"/> whose declared symbol simple
    /// name equals <paramref name="symbolName"/>, in deterministic
    /// <c>SpanStart</c> then span-length order.
    /// </summary>
    internal static IReadOnlyList<SyntaxNode> CollectNamedDeclarations(
        SyntaxNode root,
        SemanticModel semanticModel,
        string symbolName,
        CancellationToken cancellationToken)
    {
        var results = new List<(SyntaxNode Node, int SpanStart, int Length)>();
        foreach (var node in root.DescendantNodes())
        {
            var symbol = semanticModel.GetDeclaredSymbol(node, cancellationToken);
            if (symbol != null && SymbolNameMatches(symbol, symbolName))
                results.Add((node, node.SpanStart, node.Span.Length));
        }

        return results
            .OrderBy(r => r.SpanStart)
            .ThenBy(r => r.Length)
            .Select(r => r.Node)
            .ToList();
    }

    private async Task<(Solution? Solution, (string SourcePath, string DestinationPath)? FileRename)> TryRenameOneAsync(
        Document document,
        SemanticModel semanticModel,
        SyntaxNode declaration,
        RenameSymbolParams @params,
        HashSet<ISymbol> renamedSymbols,
        HashSet<string> claimedFileDestinations,
        IReadOnlyDictionary<string, int> linkedPathCounts,
        CancellationToken cancellationToken)
    {
        var symbol = semanticModel.GetDeclaredSymbol(declaration, cancellationToken);
        if (symbol == null || !SymbolNameMatches(symbol, @params.SymbolName))
            return (null, null);

        if (renamedSymbols.Contains(symbol))
            return (null, null);

        if (string.Equals(symbol.Name, @params.NewName, StringComparison.Ordinal))
            return (null, null);

        try
        {
            ValidateRename(symbol, @params);
        }
        catch (RefactoringException)
        {
            return (null, null);
        }

        if (HasSimpleNameConflict(symbol, @params.NewName))
            return (null, null);

        if (await ExtensionRenameConflictsAsync(
                symbol, @params.NewName, @params.RenameOverloads, document.Project.Solution, cancellationToken))
            return (null, null);

        // When renameFile is requested for a type whose file matches the type
        // name, colliding destinations skip the entire symbol rewrite (not just
        // the physical move) so we never leave newName in the old-named file.
        (string SourcePath, string DestinationPath)? plannedFileRename = null;
        if (@params.RenameFile
            && symbol is INamedTypeSymbol
            && document.FilePath != null)
        {
            var fileName = Path.GetFileNameWithoutExtension(document.FilePath);
            if (fileName == symbol.Name)
            {
                var newFilePath = Path.Combine(
                    Path.GetDirectoryName(document.FilePath)!,
                    @params.NewName + ".cs");
                var destKey = PathResolver.GetPathComparisonKey(newFilePath);
                var sourceKey = PathResolver.GetPathComparisonKey(document.FilePath);
                if (!string.Equals(sourceKey, destKey, StringComparison.Ordinal))
                {
                    if (claimedFileDestinations.Contains(destKey) || File.Exists(newFilePath))
                        return (null, null);

                    plannedFileRename = (document.FilePath, newFilePath);
                }
            }
        }

        var options = new SymbolRenameOptions(
            RenameOverloads: @params.RenameOverloads,
            RenameInStrings: @params.RenameInStrings,
            RenameInComments: @params.RenameInComments,
            RenameFile: false);

        IReadOnlyList<MemberIdentity> interfaceMembersToPreserve = [];
        MemberIdentity? selectedImplementation = null;
        if (!@params.RenameImplementations)
        {
            interfaceMembersToPreserve = CollectInterfaceMembers(
                symbol,
                @params.RenameOverloads,
                Context.Solution);
            if (interfaceMembersToPreserve.Count > 0
                && symbol.ContainingType?.TypeKind != TypeKind.Interface)
            {
                selectedImplementation = MemberIdentity.From(symbol, Context.Solution);
            }
        }

        var beforeSolution = document.Project.Solution;
        Solution newSolution;
        try
        {
            // allFiles: route alias-any-type aliases through AliasAnyTypeRenamer too (#3317);
            // a conflict it refuses (3010) propagates and the allFiles walk skips this symbol.
            if (symbol is IAliasSymbol allFilesAlias && AliasAnyTypeRenamer.AppliesTo(allFilesAlias))
            {
                (newSolution, _) = await AliasAnyTypeRenamer.RenameAsync(
                    beforeSolution,
                    allFilesAlias,
                    @params.NewName,
                    cancellationToken);
            }
            else
            {
                newSolution = await Renamer.RenameSymbolAsync(
                    beforeSolution,
                    symbol,
                    options,
                    @params.NewName,
                    cancellationToken);
            }
        }
        catch (ArgumentException)
        {
            return (null, null);
        }

        if (!@params.RenameImplementations && interfaceMembersToPreserve.Count > 0)
        {
            newSolution = await RestoreImplementationNamesAsync(
                newSolution,
                interfaceMembersToPreserve,
                selectedImplementation,
                GetRestoreName(symbol),
                @params.NewName,
                cancellationToken);
        }

        if (AllFilesDocumentHelpers.ChangedDocumentsTouchLinkedMultiView(beforeSolution, newSolution, linkedPathCounts))
            return (null, null);

        ValidateAllFilesChangedDocumentsAreEditable(beforeSolution, newSolution);

        // Mark after a successful rewrite so renameOverloads expansion and
        // partials of this symbol are not selected again on later passes.
        MarkRenamed(renamedSymbols, symbol, @params.RenameOverloads);

        if (plannedFileRename is { } rename)
        {
            var doc = newSolution.GetDocument(document.Id);
            if (doc == null)
                return (newSolution, null);

            newSolution = newSolution.WithDocumentFilePath(document.Id, rename.DestinationPath);
            return (newSolution, rename);
        }

        return (newSolution, null);
    }

    private static void MarkRenamed(HashSet<ISymbol> renamedSymbols, ISymbol symbol, bool renameOverloads)
    {
        renamedSymbols.Add(symbol);
        if (!renameOverloads || symbol is not IMethodSymbol method || method.ContainingType == null)
            return;

        foreach (var overload in method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>())
            renamedSymbols.Add(overload);
    }

    /// <summary>
    /// True when <paramref name="symbol"/> is an extension method and the
    /// receiver type (first parameter), one of its base types, or an
    /// implemented interface declares an instance member named
    /// <paramref name="newName"/>. Instance members win over extension
    /// methods in member lookup, so method-group and conditional-access
    /// uses would rebind (#3314).
    /// </summary>
    internal static bool ExtensionRenameConflictsWithReceiverMember(ISymbol symbol, string newName)
    {
        if (symbol is not IMethodSymbol { IsExtensionMethod: true } method || method.Parameters.Length == 0)
            return false;

        newName = SyntaxIdentifierValidation.NormalizeIdentifier(newName);
        var receiver = method.Parameters[0].Type;
        if (receiver is ITypeParameterSymbol typeParameter)
        {
            foreach (var constraint in typeParameter.ConstraintTypes)
            {
                if (TypeOrBasesHaveInstanceMember(constraint, newName))
                    return true;
            }

            return false;
        }

        return TypeOrBasesHaveInstanceMember(receiver, newName);
    }

    /// <summary>
    /// Use-site-aware form of <see cref="ExtensionRenameConflictsWithReceiverMember"/>
    /// (#3314). Extension-method binding happens at each use site's static
    /// receiver type, so besides the declared receiver this finds every
    /// reduced-form use (<c>x.M()</c>, <c>x.M</c> method group, <c>x?.M()</c>) and
    /// refuses when that receiver type (with its bases, interfaces, or a type
    /// parameter's constraints and <c>object</c>) has an accessible instance member
    /// named <paramref name="newName"/>. With <paramref name="renameOverloads"/>
    /// every sibling extension overload that would be renamed is checked too.
    /// </summary>
    internal static async Task<bool> ExtensionRenameConflictsAsync(
        ISymbol symbol,
        string newName,
        bool renameOverloads,
        Solution solution,
        CancellationToken cancellationToken)
    {
        if (symbol is not IMethodSymbol method)
            return false;

        var candidates = new List<IMethodSymbol> { method };
        if (renameOverloads && method.ContainingType != null)
        {
            foreach (var overload in method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>())
            {
                if (!SymbolEqualityComparer.Default.Equals(overload, method))
                    candidates.Add(overload);
            }
        }

        var normalized = SyntaxIdentifierValidation.NormalizeIdentifier(newName);
        foreach (var candidate in candidates)
        {
            if (!candidate.IsExtensionMethod || candidate.Parameters.Length == 0)
                continue;

            if (ExtensionRenameConflictsWithReceiverMember(candidate, newName))
                return true;

            if (await ReceiverInheritsObjectMemberAsync(candidate, normalized, solution, cancellationToken))
                return true;

            var references = await SymbolFinder.FindReferencesAsync(candidate, solution, cancellationToken);
            foreach (var referenced in references)
            {
                foreach (var location in referenced.Locations)
                {
                    if (location.IsImplicit || !location.Location.IsInSource)
                        continue;

                    if (await UseSiteReceiverHasInstanceMemberAsync(location, normalized, cancellationToken))
                        return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// An interface receiver or a type-parameter receiver also exposes
    /// <c>object</c>'s instance members (<c>ToString</c>, <c>Equals</c>, ...).
    /// </summary>
    private static async Task<bool> ReceiverInheritsObjectMemberAsync(
        IMethodSymbol method,
        string newName,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var receiver = method.Parameters[0].Type;
        if (receiver.TypeKind is not (TypeKind.Interface or TypeKind.TypeParameter))
            return false;

        var project = solution.GetProject(method.ContainingAssembly);
        var compilation = project == null ? null : await project.GetCompilationAsync(cancellationToken);
        var objectType = compilation?.GetSpecialType(SpecialType.System_Object);
        return objectType != null && objectType.GetMembers(newName).Any(m => !m.IsStatic);
    }

    private static async Task<bool> UseSiteReceiverHasInstanceMemberAsync(
        ReferenceLocation location,
        string newName,
        CancellationToken cancellationToken)
    {
        var tree = location.Location.SourceTree;
        if (tree == null)
            return false;

        var root = await tree.GetRootAsync(cancellationToken);
        var model = await location.Document.GetSemanticModelAsync(cancellationToken);
        if (model == null)
            return false;

        var node = root.FindNode(location.Location.SourceSpan, getInnermostNodeForTie: true);
        if (node is not SimpleNameSyntax name)
            return false;

        ExpressionSyntax? receiver = null;
        if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
        {
            receiver = access.Expression;
        }
        else if (name.Parent is MemberBindingExpressionSyntax binding && binding.Name == name)
        {
            receiver = binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                .FirstOrDefault(c => c.WhenNotNull.Span.Contains(binding.Span))?.Expression;
        }

        if (receiver == null)
            return false;

        // 'Ext.M(x)': the receiver is a type, so this is a plain static call that cannot rebind.
        var receiverSymbol = model.GetSymbolInfo(receiver, cancellationToken).Symbol;
        if (receiverSymbol is INamedTypeSymbol or INamespaceSymbol)
            return false;

        var type = model.GetTypeInfo(receiver, cancellationToken).Type;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        if (type == null || type.TypeKind == TypeKind.Error)
            return false;

        var position = name.SpanStart;
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>();
        pending.Push(type);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current))
                continue;

            if (current is ITypeParameterSymbol typeParameter)
            {
                foreach (var constraint in typeParameter.ConstraintTypes)
                    pending.Push(constraint);
                continue;
            }

            foreach (var member in current.GetMembers(newName))
            {
                if (!member.IsStatic && model.IsAccessible(position, member))
                    return true;
            }

            if (current.BaseType != null)
                pending.Push(current.BaseType);
            foreach (var iface in current.Interfaces)
                pending.Push(iface);
        }

        // Interface and type-parameter receivers also see object's members.
        if (type.TypeKind is TypeKind.Interface or TypeKind.TypeParameter)
        {
            var objectType = model.Compilation.GetSpecialType(SpecialType.System_Object);
            if (objectType.GetMembers(newName).Any(m => !m.IsStatic))
                return true;
        }

        return false;
    }

    private static bool TypeOrBasesHaveInstanceMember(ITypeSymbol type, string newName)
    {
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<ITypeSymbol>();
        pending.Push(type);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current))
                continue;

            foreach (var member in current.GetMembers(newName))
            {
                if (!member.IsStatic)
                    return true;
            }

            if (current.BaseType != null)
                pending.Push(current.BaseType);
            foreach (var iface in current.Interfaces)
                pending.Push(iface);
        }

        return false;
    }

    /// <summary>
    /// True when a sibling member / type / method-scoped name already uses
    /// <paramref name="newName"/> in the same container (cases single-site
    /// Renamer would leave conflicted). Locals, parameters, method type
    /// parameters, and local functions are checked against lexical scope —
    /// <c>INamedTypeSymbol.GetMembers</c> cannot see them.
    /// </summary>
    internal static bool HasSimpleNameConflict(ISymbol symbol, string newName)
    {
        // ValueText / ISymbol.Name do not include a leading `@`, so
        // NewName "@x" must be normalized or an existing `@x` (or `x`)
        // is missed and the write fails with CS0128 (#3580).
        newName = SyntaxIdentifierValidation.NormalizeIdentifier(newName);

        if (IsMethodScopedSymbol(symbol))
            return HasMethodScopeNameConflict(symbol, newName);

        if (symbol.ContainingType != null)
        {
            foreach (var member in symbol.ContainingType.GetMembers(newName))
            {
                if (!SymbolEqualityComparer.Default.Equals(member, symbol))
                    return true;
            }

            return false;
        }

        if (symbol is INamedTypeSymbol namedType && namedType.ContainingNamespace != null)
        {
            foreach (var member in namedType.ContainingNamespace.GetMembers(newName))
            {
                if (member is INamedTypeSymbol existing
                    && !SymbolEqualityComparer.Default.Equals(existing, namedType))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Locals, parameters, method type parameters, and local functions live in
    /// a method's lexical declaration space rather than on <see cref="INamedTypeSymbol"/>.
    /// </summary>
    internal static bool IsMethodScopedSymbol(ISymbol symbol) =>
        symbol.Kind is Microsoft.CodeAnalysis.SymbolKind.Local or Microsoft.CodeAnalysis.SymbolKind.Parameter
        || symbol is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }
        || symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction };

    /// <summary>
    /// Enclosing <see cref="IMethodSymbol"/> for a method-scoped symbol
    /// (walks through local functions / transparent enclosing symbols).
    /// </summary>
    internal static IMethodSymbol? GetEnclosingMethod(ISymbol symbol)
    {
        for (var current = symbol.ContainingSymbol; current != null; current = current.ContainingSymbol)
        {
            if (current is IMethodSymbol method)
                return method;
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="newName"/> collides with a parameter, method
    /// type parameter, local, or local function whose declaration scope overlaps
    /// the renamed symbol (same block or one enclosing the other; CS0136).
    /// Sibling blocks do not conflict (#3478). Local functions also walk every
    /// enclosing method, local function, and lambda so a nested function cannot
    /// silently shadow an outer one (#2962).
    /// </summary>
    internal static bool HasMethodScopeNameConflict(ISymbol symbol, string newName)
    {
        if (symbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction })
        {
            for (var current = symbol.ContainingSymbol; current != null; current = current.ContainingSymbol)
            {
                if (current is IMethodSymbol method && MethodScopeHasNameConflict(method, symbol, newName))
                    return true;
                if (current is INamedTypeSymbol or INamespaceSymbol)
                    break;
            }

            return false;
        }

        var enclosing = GetEnclosingMethod(symbol);
        return enclosing != null && MethodScopeHasNameConflict(enclosing, symbol, newName);
    }

    private static bool MethodScopeHasNameConflict(IMethodSymbol method, ISymbol symbol, string newName)
    {
        foreach (var parameter in method.Parameters)
        {
            if (parameter.Name == newName
                && !SymbolEqualityComparer.Default.Equals(parameter, symbol)
                && ConflictsInLocalScope(symbol, parameter))
            {
                return true;
            }
        }

        foreach (var typeParameter in method.TypeParameters)
        {
            if (typeParameter.Name == newName
                && !SymbolEqualityComparer.Default.Equals(typeParameter, symbol)
                && ConflictsInLocalScope(symbol, typeParameter))
            {
                return true;
            }
        }

        foreach (var syntaxRef in method.DeclaringSyntaxReferences)
        {
            var syntax = syntaxRef.GetSyntax();
            var body = GetMethodBodySyntax(syntax);
            if (body == null)
                continue;

            foreach (var declarator in body.DescendantNodes().OfType<VariableDeclaratorSyntax>())
            {
                if (declarator.Identifier.ValueText != newName)
                    continue;
                if (IsDeclaredBySymbol(symbol, declarator.Span))
                    continue;
                if (ConflictsInLocalScope(symbol, declarator))
                    return true;
            }

            foreach (var designation in body.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
            {
                if (designation.Identifier.ValueText != newName)
                    continue;
                if (IsDeclaredBySymbol(symbol, designation.Span))
                    continue;
                if (ConflictsInLocalScope(symbol, designation))
                    return true;
            }

            // Simple foreach / catch identifiers are not VariableDeclaratorSyntax;
            // parameters of nested lambdas, anonymous methods, and local
            // functions are not on IMethodSymbol.Parameters of the outer method.
            // Query range variables (from / let / join / join … into / into)
            // also claim the name in the enclosing scope (CS1931).
            foreach (var node in body.DescendantNodes())
            {
                var identifier = node switch
                {
                    ForEachStatementSyntax forEach => forEach.Identifier,
                    CatchDeclarationSyntax catchDeclaration => catchDeclaration.Identifier,
                    ParameterSyntax parameterSyntax => parameterSyntax.Identifier,
                    FromClauseSyntax fromClause => fromClause.Identifier,
                    LetClauseSyntax letClause => letClause.Identifier,
                    JoinClauseSyntax joinClause => joinClause.Identifier,
                    JoinIntoClauseSyntax joinInto => joinInto.Identifier,
                    QueryContinuationSyntax continuation => continuation.Identifier,
                    _ => default
                };
                if (identifier.ValueText != newName || identifier.IsKind(SyntaxKind.None))
                    continue;
                if (IsDeclaredBySymbol(symbol, identifier.Span))
                    continue;
                if (ConflictsInLocalScope(symbol, node))
                    return true;
            }

            foreach (var localFunction in body.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            {
                if (localFunction.Identifier.ValueText != newName)
                    continue;
                if (IsDeclaredBySymbol(symbol, localFunction.Identifier.Span))
                    continue;
                if (ConflictsInLocalScope(symbol, localFunction))
                    return true;
            }
        }

        return false;
    }

    private static SyntaxNode? GetMethodBodySyntax(SyntaxNode methodSyntax) =>
        methodSyntax switch
        {
            MethodDeclarationSyntax method => (SyntaxNode?)method.Body ?? method.ExpressionBody,
            LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody,
            AccessorDeclarationSyntax accessor => (SyntaxNode?)accessor.Body ?? accessor.ExpressionBody,
            ConstructorDeclarationSyntax ctor => (SyntaxNode?)ctor.Body ?? ctor.ExpressionBody,
            DestructorDeclarationSyntax dtor => (SyntaxNode?)dtor.Body ?? dtor.ExpressionBody,
            OperatorDeclarationSyntax op => (SyntaxNode?)op.Body ?? op.ExpressionBody,
            ConversionOperatorDeclarationSyntax conv => (SyntaxNode?)conv.Body ?? conv.ExpressionBody,
            _ => methodSyntax
        };

    private static bool IsDeclaredBySymbol(ISymbol symbol, TextSpan span)
    {
        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            var node = syntaxRef.GetSyntax();
            if (node.Span.Contains(span) || span.Contains(node.Span) || node.Span.OverlapsWith(span))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="symbol"/> and <paramref name="existing"/> share a
    /// declaration space in the same function, or one scope encloses the other
    /// (CS0136). Names that exist only inside a nested local function or lambda
    /// do not occupy the enclosing method (#3581), unless that nested function's
    /// body or parameter list references or declares the symbol being renamed
    /// (#2962). Sibling blocks do not conflict (#3478).
    /// </summary>
    internal static bool ConflictsInLocalScope(ISymbol symbol, SyntaxNode existing)
    {
        var existingScope = GetLocalDeclarationScope(existing);
        var refs = symbol.DeclaringSyntaxReferences;
        if (refs.Length == 0)
            return true;

        foreach (var syntaxRef in refs)
        {
            if (LocalScopesConflict(symbol, GetLocalDeclarationScope(syntaxRef.GetSyntax()), existingScope))
                return true;
        }

        return false;
    }

    internal static bool ConflictsInLocalScope(ISymbol symbol, ISymbol existing)
    {
        var refs = existing.DeclaringSyntaxReferences;
        if (refs.Length == 0)
            return true;

        return refs.Any(syntaxRef => ConflictsInLocalScope(symbol, syntaxRef.GetSyntax()));
    }

    /// <summary>
    /// Declaration space that owns <paramref name="declaration"/>. A local
    /// function's name lives in the enclosing block; parameters and locals live
    /// in the nearest block, function, or method.
    /// </summary>
    internal static SyntaxNode? GetLocalDeclarationScope(SyntaxNode declaration)
    {
        // The local function's name is introduced in the enclosing block, not
        // inside the function body (two local functions in the same block conflict).
        if (declaration is LocalFunctionStatementSyntax localFunction)
            return localFunction.Ancestors().FirstOrDefault(IsLocalDeclarationScope);

        return declaration.AncestorsAndSelf().FirstOrDefault(IsLocalDeclarationScope);
    }

    private static bool IsLocalDeclarationScope(SyntaxNode node) =>
        node is BlockSyntax
            or AnonymousFunctionExpressionSyntax
            or LocalFunctionStatementSyntax
            or MethodDeclarationSyntax
            or AccessorDeclarationSyntax
            or ConstructorDeclarationSyntax
            or DestructorDeclarationSyntax
            or OperatorDeclarationSyntax
            or ConversionOperatorDeclarationSyntax;

    /// <summary>
    /// The function whose local declaration space contains
    /// <paramref name="scope"/>. Locals inside a nested local function or
    /// lambda do not occupy the enclosing method's declaration space (#3581).
    /// </summary>
    private static SyntaxNode? GetOwningFunction(SyntaxNode scope) =>
        scope.AncestorsAndSelf().FirstOrDefault(static node =>
            node is MethodDeclarationSyntax
                or LocalFunctionStatementSyntax
                or AnonymousFunctionExpressionSyntax
                or AccessorDeclarationSyntax
                or ConstructorDeclarationSyntax
                or DestructorDeclarationSyntax
                or OperatorDeclarationSyntax
                or ConversionOperatorDeclarationSyntax);

    private static bool LocalScopesConflict(
        ISymbol symbol,
        SyntaxNode? symbolScope,
        SyntaxNode? existingScope)
    {
        if (symbolScope == null || existingScope == null)
            return true;
        if (symbolScope == existingScope)
            return true;

        // A name inside a nested local function or lambda lives in that
        // function's declaration space, not the enclosing method's, so it
        // does not conflict with a later sibling in the outer block (#3581).
        // for / foreach / using / catch / switch / query locals do occupy
        // the enclosing method (CS0136 / CS1931) and still conflict.
        // Still conflict when the existing name's declaring function/lambda
        // (body + parameter list) references or declares the symbol being
        // renamed: Note → Log (#2962), F → x with `x => F() + x` (CS0149),
        // or y → x when Inner(int x) captures y.
        var symbolFunction = GetOwningFunction(symbolScope);
        var existingFunction = GetOwningFunction(existingScope);
        if (symbolFunction != existingFunction)
        {
            return existingFunction != null
                && ExistingFunctionDeclaresOrReferencesSymbol(existingFunction, symbol);
        }

        return symbolScope.Span.Contains(existingScope.Span)
            || existingScope.Span.Contains(symbolScope.Span);
    }

    /// <summary>
    /// True when <paramref name="existingFunction"/>'s body or parameter list
    /// contains a declaration of, or an identifier referring to,
    /// <paramref name="symbol"/>.
    /// </summary>
    private static bool ExistingFunctionDeclaresOrReferencesSymbol(
        SyntaxNode existingFunction,
        ISymbol symbol)
    {
        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            var syntax = syntaxRef.GetSyntax();
            if (syntax.SyntaxTree == existingFunction.SyntaxTree &&
                existingFunction.FullSpan.Contains(syntax.Span))
            {
                return true;
            }
        }

        var name = symbol.Name;
        foreach (var token in existingFunction.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name)
                return true;
        }

        return false;
    }

    private void ValidateAllFilesChangedDocumentsAreEditable(Solution oldSolution, Solution newSolution)
    {
        foreach (var projectChange in newSolution.GetChanges(oldSolution).GetProjectChanges())
        {
            foreach (var documentId in projectChange.GetChangedDocuments())
            {
                var document = newSolution.GetDocument(documentId)
                    ?? oldSolution.GetDocument(documentId);
                if (document == null)
                    continue;

                DocumentEditableHelpers.ValidateDocumentIsEditable(document, Context.Workspace);
            }
        }
    }

    private async Task<(ISymbol Symbol, Document Document)> FindSymbolAsync(
        RenameSymbolParams @params,
        CancellationToken cancellationToken)
    {
        var document = GetDocumentOrThrow(@params.SourceFile!);
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);

        if (root == null || semanticModel == null)
        {
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");
        }

        // Line without column: scan the whole line for SymbolName.
        // Defaulting column to 1 (the previous behavior) landed on
        // `private` / a type name and produced 2003 for fields or silently
        // renamed the wrong symbol (`Color Color = Color.Green;`). #2358
        if (@params.Line.HasValue && !@params.Column.HasValue)
        {
            var matches = FindDistinctSymbolsOnLine(
                root, semanticModel, @params.Line.Value, @params.SymbolName, cancellationToken);
            if (matches.Count == 0)
            {
                throw new RefactoringException(
                    ErrorCodes.SymbolNotFound,
                    $"No symbol named '{@params.SymbolName}' found at line {@params.Line}.");
            }

            if (matches.Count > 1)
            {
                throw new RefactoringException(
                    ErrorCodes.SymbolAmbiguous,
                    $"Multiple symbols named '{@params.SymbolName}' found at line {@params.Line}. Provide column to disambiguate.",
                    new Dictionary<string, object>
                    {
                        ["candidateCount"] = matches.Count,
                        ["candidates"] = FormatAmbiguousCandidatesOnLine(
                            root, semanticModel, @params.Line.Value, @params.SymbolName, matches, cancellationToken)
                    });
            }

            return (matches[0], document);
        }

        // Line + column: find the symbol at that position.
        if (@params.Line.HasValue)
        {
            var position = SymbolResolver.GetPosition(root, @params.Line.Value, @params.Column!.Value);
            // Look inside structured trivia first so a caret on a doc-comment cref binds the cref target
            // rather than the member the comment documents (#3105); then fall back to the next real token.
            var triviaToken = root.FindToken(position, findInsideTrivia: true);
            var tokens = new[] { triviaToken, root.FindToken(position) }.Distinct();
            foreach (var token in tokens)
            {
                // Walk up to find the symbol declaration or reference
                var node = token.Parent;
                while (node != null)
                {
                    var symbol = semanticModel.GetDeclaredSymbol(node, cancellationToken);
                    if (symbol != null && SymbolNameMatches(symbol, @params.SymbolName))
                    {
                        return (symbol, document);
                    }

                    // Check for symbol info (reference)
                    var symbolInfo = semanticModel.GetSymbolInfo(node, cancellationToken);
                    if (symbolInfo.Symbol != null && SymbolNameMatches(symbolInfo.Symbol, @params.SymbolName))
                    {
                        return (symbolInfo.Symbol, document);
                    }

                    node = node.Parent;
                }
            }

            throw new RefactoringException(
                ErrorCodes.SymbolNotFound,
                $"No symbol named '{@params.SymbolName}' found at line {@params.Line}.");
        }

        // Otherwise, search by name
        var candidates = new List<ISymbol>();

        foreach (var node in root.DescendantNodes())
        {
            var symbol = semanticModel.GetDeclaredSymbol(node, cancellationToken);
            if (symbol != null && SymbolNameMatches(symbol, @params.SymbolName))
            {
                candidates.Add(symbol);
            }
        }

        if (candidates.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.SymbolNotFound,
                $"No symbol named '{@params.SymbolName}' found in file.");
        }

        if (candidates.Count > 1)
        {
            throw new RefactoringException(
                ErrorCodes.SymbolAmbiguous,
                $"Multiple symbols named '{@params.SymbolName}' found. Provide line number to disambiguate.",
                new Dictionary<string, object>
                {
                    ["candidateCount"] = candidates.Count,
                    ["candidates"] = candidates.Select(FormatAmbiguousCandidate).ToList()
                });
        }

        return (candidates[0], document);
    }

    /// <summary>
    /// 2004 candidate label with kind and 1-based line:column, e.g.
    /// <c>Enum Color @ 1:13</c> or <c>Local Color @ 7:15</c> (#3654).
    /// </summary>
    internal static string FormatAmbiguousCandidate(ISymbol symbol) =>
        FormatAmbiguousCandidate(symbol, symbol.Locations.FirstOrDefault(candidate => candidate.IsInSource));

    /// <summary>
    /// 2004 candidate labels for symbols found on <paramref name="line"/>,
    /// using each symbol's identifier column on that line (not the
    /// declaration site of a referenced type). #3654
    /// </summary>
    internal static List<string> FormatAmbiguousCandidatesOnLine(
        SyntaxNode root,
        SemanticModel semanticModel,
        int line,
        string symbolName,
        IReadOnlyList<ISymbol> matches,
        CancellationToken cancellationToken)
    {
        var labels = new List<string>();
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var text = root.GetText() ?? root.SyntaxTree.GetText();
        if (text == null || line < 1 || line > text.Lines.Count)
            return matches.Select(FormatAmbiguousCandidate).ToList();

        var span = text.Lines[line - 1].Span;
        var expectedName = SyntaxIdentifierValidation.NormalizeIdentifier(symbolName);
        foreach (var token in root.DescendantTokens(span, descendIntoTrivia: true))
        {
            if (!token.IsKind(SyntaxKind.IdentifierToken) || !token.Span.OverlapsWith(span))
                continue;
            if (SyntaxIdentifierValidation.NormalizeIdentifier(token.ValueText) != expectedName)
                continue;

            ISymbol? symbol = null;
            if (TryGetDeclaredSymbolForIdentifier(token, semanticModel, cancellationToken) is { } declared &&
                SymbolNameMatches(declared, symbolName))
            {
                symbol = declared;
            }
            else if (TryGetReferencedSymbolForIdentifier(token, semanticModel, symbolName, cancellationToken) is { } referenced)
            {
                symbol = referenced;
            }

            if (symbol == null ||
                matches.All(match => !SymbolEqualityComparer.Default.Equals(match, symbol)) ||
                !seen.Add(symbol))
            {
                continue;
            }

            labels.Add(FormatAmbiguousCandidate(symbol, token.GetLocation()));
        }

        foreach (var match in matches)
        {
            if (seen.Add(match))
                labels.Add(FormatAmbiguousCandidate(match));
        }

        return labels;
    }

    internal static string FormatAmbiguousCandidate(ISymbol symbol, Location? occurrence)
    {
        var kind = symbol switch
        {
            INamedTypeSymbol named => named.TypeKind.ToString(),
            ILocalSymbol => "Local",
            IParameterSymbol => "Parameter",
            IFieldSymbol => "Field",
            IPropertySymbol => "Property",
            IMethodSymbol => "Method",
            _ => symbol.Kind.ToString()
        };

        var name = GetRestoreName(symbol);
        if (occurrence is null)
            return $"{kind} {name}";

        var position = occurrence.GetLineSpan().StartLinePosition;
        return $"{kind} {name} @ {position.Line + 1}:{position.Character + 1}";
    }

    private static List<ISymbol> FindDistinctSymbolsOnLine(
        SyntaxNode root,
        SemanticModel semanticModel,
        int line,
        string symbolName,
        CancellationToken cancellationToken)
    {
        var declarations = new List<ISymbol>();
        var references = new List<ISymbol>();
        var text = root.GetText() ?? root.SyntaxTree.GetText();
        if (text == null || line < 1 || line > text.Lines.Count)
            return declarations;

        var span = text.Lines[line - 1].Span;
        var expectedName = SyntaxIdentifierValidation.NormalizeIdentifier(symbolName);
        foreach (var token in root.DescendantTokens(span, descendIntoTrivia: true))
        {
            // Only the identifier token itself, not a containing type or
            // method whose FullSpan overlaps this line. #2358
            if (!token.IsKind(SyntaxKind.IdentifierToken) || !token.Span.OverlapsWith(span))
                continue;
            if (SyntaxIdentifierValidation.NormalizeIdentifier(token.ValueText) != expectedName)
                continue;

            if (TryGetDeclaredSymbolForIdentifier(token, semanticModel, cancellationToken) is { } declared &&
                SymbolNameMatches(declared, symbolName))
            {
                AddUniqueSymbol(declarations, declared);
                continue;
            }

            if (TryGetReferencedSymbolForIdentifier(token, semanticModel, symbolName, cancellationToken) is { } referenced)
                AddUniqueSymbol(references, referenced);
        }

        return ResolveSymbolsOnLine(declarations, references);
    }

    /// <summary>
    /// When exactly one type or member is declared on the line, resolve to
    /// it (so <c>public static Widget Widget()</c> renames the method, and
    /// <c>public class Widget { … int Widget … }</c> renames the class).
    /// References to that same symbol are not ambiguity. A local or
    /// parameter declaration beside a distinct referenced type, such as
    /// <c>Color Color = Color.Green;</c>, stays ambiguous. #2358
    /// </summary>
    private static List<ISymbol> ResolveSymbolsOnLine(
        List<ISymbol> declarations,
        List<ISymbol> references)
    {
        var primary = new List<ISymbol>();
        foreach (var symbol in declarations)
        {
            if (IsTypeOrMemberDeclaration(symbol))
                AddUniqueSymbol(primary, symbol);
        }

        if (primary.Count == 1)
            return primary;

        var matches = new List<ISymbol>();
        foreach (var symbol in declarations)
            AddUniqueSymbol(matches, symbol);
        foreach (var symbol in references)
            AddUniqueSymbol(matches, symbol);
        return matches;
    }

    private static bool IsTypeOrMemberDeclaration(ISymbol symbol) =>
        symbol is INamedTypeSymbol
            or INamespaceSymbol
            or IMethodSymbol
            or IFieldSymbol
            or IPropertySymbol
            or IEventSymbol
            or ITypeParameterSymbol;

    private static ISymbol? TryGetDeclaredSymbolForIdentifier(
        SyntaxToken token,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        var node = token.Parent;
        if (node == null)
            return null;

        var declared = semanticModel.GetDeclaredSymbol(node, cancellationToken);
        if (declared == null)
            return null;

        // Constructor identifiers use the type name, but the declared
        // symbol is .ctor. Map to the type so the name can match.
        if (declared is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
            return constructor.ContainingType;

        return declared;
    }

    private static ISymbol? TryGetReferencedSymbolForIdentifier(
        SyntaxToken token,
        SemanticModel semanticModel,
        string symbolName,
        CancellationToken cancellationToken)
    {
        for (var node = token.Parent; node != null; node = node.Parent)
        {
            var symbol = semanticModel.GetSymbolInfo(node, cancellationToken).Symbol;
            symbol = NormalizeReferencedSymbol(symbol, symbolName);
            if (symbol != null)
                return symbol;

            // Stay on the name / type syntax; do not walk into the
            // containing statement or declaration.
            if (node.Parent is not NameSyntax and not TypeSyntax)
                break;
        }

        return null;
    }

    private static ISymbol? NormalizeReferencedSymbol(ISymbol? symbol, string symbolName)
    {
        if (symbol == null)
            return null;
        if (SymbolNameMatches(symbol, symbolName))
            return symbol;
        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor &&
            constructor.ContainingType != null &&
            SymbolNameMatches(constructor.ContainingType, symbolName))
        {
            return constructor.ContainingType;
        }

        return null;
    }

    private static void AddUniqueSymbol(List<ISymbol> symbols, ISymbol symbol)
    {
        if (symbols.All(existing => !SymbolEqualityComparer.Default.Equals(existing, symbol)))
            symbols.Add(symbol);
    }

    private static void ValidateRename(ISymbol symbol, RenameSymbolParams @params)
    {
        // Cannot rename constructors directly
        if (symbol is IMethodSymbol method)
        {
            if (method.MethodKind == MethodKind.Constructor)
            {
                throw new RefactoringException(
                    ErrorCodes.CannotRenameConstructor,
                    "Cannot rename constructor directly. Rename the containing type instead.");
            }

            if (method.MethodKind == MethodKind.Destructor)
            {
                throw new RefactoringException(
                    ErrorCodes.CannotRenameDestructor,
                    "Cannot rename destructor directly. Rename the containing type instead.");
            }

            if (method.MethodKind == MethodKind.UserDefinedOperator ||
                method.MethodKind == MethodKind.Conversion)
            {
                throw new RefactoringException(
                    ErrorCodes.CannotRenameOperator,
                    "Cannot rename operators.");
            }
        }

        // Cannot rename symbols from external assemblies
        if (symbol.ContainingAssembly != null &&
            !symbol.Locations.Any(l => l.IsInSource))
        {
            throw new RefactoringException(
                ErrorCodes.CannotRenameExternal,
                "Cannot rename symbols from external assemblies.");
        }
    }

    /// <summary>
    /// Creates symbol information for the result, with safe null handling for locations.
    /// </summary>
    private static Contracts.Models.SymbolInfo CreateSymbolInfo(
        ISymbol symbol,
        string newName,
        string? previousFile,
        string? newFile)
    {
        var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
        FileLinePositionSpan? lineSpan = null;

        // Safely get line span only if location is valid and in source
        if (location != null && location.IsInSource)
        {
            try
            {
                var span = location.GetLineSpan();
                // Validate the span has meaningful data
                if (span.Path != null || span.StartLinePosition.Line >= 0)
                {
                    lineSpan = span;
                }
            }
            catch (InvalidOperationException)
            {
                // GetLineSpan can throw if location is invalid - treat as no location
            }
        }

        SymbolLocation? prevLocation = null;
        SymbolLocation? newLocation = null;

        if (previousFile != null && lineSpan.HasValue)
        {
            prevLocation = new SymbolLocation
            {
                File = previousFile,
                Line = lineSpan.Value.StartLinePosition.Line + 1,
                Column = lineSpan.Value.StartLinePosition.Character + 1
            };
        }

        if (newFile != null)
        {
            // Use line span if available, otherwise default to line 1, column 1
            newLocation = new SymbolLocation
            {
                File = newFile,
                Line = lineSpan?.StartLinePosition.Line + 1 ?? 1,
                Column = lineSpan?.StartLinePosition.Character + 1 ?? 1
            };
        }

        return new Contracts.Models.SymbolInfo
        {
            Name = newName,
            FullyQualifiedName = BuildRenamedDisplayString(symbol, newName),
            Kind = MapSymbolKind(symbol),
            PreviousLocation = prevLocation,
            NewLocation = newLocation
        };
    }

    /// <summary>
    /// Builds the renamed symbol's display string by replacing only the display part that names the symbol
    /// itself. A plain string replace of the old name also rewrote namespaces, containing types and parameter
    /// types that merely contain it (Widgets.WidgetCore.Widget → Gadgets.GadgetCore.Gadget, #3289).
    /// </summary>
    internal static string BuildRenamedDisplayString(ISymbol symbol, string newName)
    {
        var builder = new System.Text.StringBuilder();
        var replaced = false;
        foreach (var part in symbol.ToDisplayParts())
        {
            var text = part.ToString();
            if (!replaced
                && part.Symbol != null
                && SymbolEqualityComparer.Default.Equals(part.Symbol, symbol)
                && text == symbol.Name)
            {
                builder.Append(newName);
                replaced = true;
            }
            else
            {
                builder.Append(text);
            }
        }

        return replaced ? builder.ToString() : symbol.ToDisplayString();
    }

    private static Contracts.Enums.SymbolKind MapSymbolKind(ISymbol symbol)
    {
        return symbol switch
        {
            INamedTypeSymbol namedType => NamedTypeSymbolKindHelpers.Map(namedType),
            IMethodSymbol => Contracts.Enums.SymbolKind.Method,
            IPropertySymbol => Contracts.Enums.SymbolKind.Property,
            IFieldSymbol => Contracts.Enums.SymbolKind.Field,
            IEventSymbol => Contracts.Enums.SymbolKind.Event,
            ILocalSymbol => Contracts.Enums.SymbolKind.Local,
            IParameterSymbol => Contracts.Enums.SymbolKind.Parameter,
            INamespaceSymbol => Contracts.Enums.SymbolKind.Namespace,
            _ => Contracts.Enums.SymbolKind.Class
        };
    }

    private static RefactoringResult CreatePreviewResult(
        Guid operationId,
        Solution oldSolution,
        Solution newSolution,
        string oldName,
        string newName,
        string? renamedFile)
    {
        // Mirror RenameNamespaceOperation.CreatePreviewResult: list every document
        // that Renamer actually rewrote (semantic refs + optional comment/string hits).
        var pendingChanges = new List<PendingChange>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var projectChange in newSolution.GetChanges(oldSolution).GetProjectChanges())
        {
            foreach (var documentId in projectChange.GetChangedDocuments())
            {
                var document = oldSolution.GetDocument(documentId)
                    ?? newSolution.GetDocument(documentId);
                var path = document?.FilePath ?? document?.Name ?? "(unknown)";
                var pathKey = document?.FilePath != null
                    ? PathResolver.GetPathComparisonKey(document.FilePath)
                    : path;
                if (!seenPaths.Add(pathKey))
                    continue;

                pendingChanges.Add(new PendingChange
                {
                    File = path,
                    ChangeType = ChangeKind.Modify,
                    Description = $"Rename '{oldName}' to '{newName}'"
                });
            }
        }

        if (renamedFile != null)
        {
            pendingChanges.Add(new PendingChange
            {
                File = renamedFile,
                ChangeType = ChangeKind.Create,
                Description = "Rename file to match type name"
            });
        }

        if (pendingChanges.Count == 0)
        {
            pendingChanges.Add(new PendingChange
            {
                File = "(solution)",
                ChangeType = ChangeKind.Modify,
                Description = $"Rename '{oldName}' to '{newName}'"
            });
        }

        return RefactoringResult.PreviewResult(operationId, pendingChanges);
    }

    /// <summary>
    /// Collects interface members whose implementations should keep the original
    /// name when <c>renameImplementations</c> is false.
    /// </summary>
    private static List<MemberIdentity> CollectInterfaceMembers(
        ISymbol symbol,
        bool renameOverloads,
        Solution solution)
    {
        var result = new List<MemberIdentity>();

        if (symbol.ContainingType?.TypeKind == TypeKind.Interface)
        {
            AddInterfaceMember(result, symbol, renameOverloads, solution);
            return result;
        }

        foreach (var implemented in GetImplementedInterfaceMembers(symbol))
            AddInterfaceMember(result, implemented, renameOverloads, solution);

        return result;
    }

    private static void AddInterfaceMember(
        List<MemberIdentity> result,
        ISymbol interfaceMember,
        bool renameOverloads,
        Solution solution)
    {
        result.Add(MemberIdentity.From(interfaceMember, solution));
        if (!renameOverloads || interfaceMember is not IMethodSymbol method)
            return;

        foreach (var overload in method.ContainingType.GetMembers(method.Name).OfType<IMethodSymbol>())
            result.Add(MemberIdentity.From(overload, solution));
    }

    private static IEnumerable<ISymbol> GetImplementedInterfaceMembers(ISymbol symbol)
    {
        switch (symbol)
        {
            case IMethodSymbol method:
                foreach (var implemented in method.ExplicitInterfaceImplementations)
                    yield return implemented;
                break;
            case IPropertySymbol property:
                foreach (var implemented in property.ExplicitInterfaceImplementations)
                    yield return implemented;
                break;
            case IEventSymbol @event:
                foreach (var implemented in @event.ExplicitInterfaceImplementations)
                    yield return implemented;
                break;
        }

        var containing = symbol.ContainingType;
        if (containing == null)
            yield break;

        foreach (var member in MethodInterfaceHelpers.ImplicitlyImplementedInterfaceMembers(symbol, containing))
            yield return member;
    }

    private async Task<Solution> RestoreImplementationNamesAsync(
        Solution solution,
        IReadOnlyList<MemberIdentity> interfaceMembers,
        MemberIdentity? selectedImplementation,
        string originalName,
        string newName,
        CancellationToken cancellationToken)
    {
        var spansByDocument = new Dictionary<DocumentId, HashSet<TextSpan>>();

        foreach (var identity in interfaceMembers)
        {
            var ifaceMember = await ResolveMemberAsync(solution, identity, newName, cancellationToken);
            if (ifaceMember == null)
                continue;

            var implementations = await SymbolFinder.FindImplementationsAsync(
                ifaceMember,
                solution,
                cancellationToken: cancellationToken);

            foreach (var impl in implementations)
            {
                if (impl is INamedTypeSymbol)
                    continue;

                if (selectedImplementation is { } selected && selected.SameMemberIgnoringName(impl))
                    continue;

                await AddImplementationNameSpansAsync(
                    solution,
                    impl,
                    spansByDocument,
                    cancellationToken);
            }
        }

        return await ApplyNameRestoresAsync(
            solution,
            spansByDocument,
            newName,
            originalName,
            cancellationToken);
    }

    private static async Task<ISymbol?> ResolveMemberAsync(
        Solution solution,
        MemberIdentity identity,
        string name,
        CancellationToken cancellationToken)
    {
        if (identity.DefiningProjectId is { } projectId)
        {
            var project = solution.GetProject(projectId);
            if (project != null)
            {
                var member = await TryResolveInProjectAsync(project, identity, name, cancellationToken);
                if (member != null)
                    return member;
            }
        }

        foreach (var project in solution.Projects)
        {
            if (identity.DefiningProjectId != null && project.Id == identity.DefiningProjectId)
                continue;

            var member = await TryResolveInProjectAsync(project, identity, name, cancellationToken);
            if (member != null)
                return member;
        }

        return null;
    }

    private static async Task<ISymbol?> TryResolveInProjectAsync(
        Project project,
        MemberIdentity identity,
        string name,
        CancellationToken cancellationToken)
    {
        var compilation = await project.GetCompilationAsync(cancellationToken);
        if (compilation == null)
            return null;

        if (!string.IsNullOrEmpty(identity.AssemblyName)
            && !string.Equals(compilation.AssemblyName, identity.AssemblyName, StringComparison.Ordinal)
            && !string.Equals(compilation.Assembly.Name, identity.AssemblyName, StringComparison.Ordinal))
        {
            return null;
        }

        // Look up on this project's assembly only so a referenced type with the
        // same metadata name cannot steal the restore.
        var type = compilation.Assembly.GetTypeByMetadataName(identity.ContainingTypeMetadataName);
        if (type == null)
            return null;

        foreach (var member in type.GetMembers(name))
        {
            if (identity.Matches(member))
                return member;
        }

        return null;
    }

    private static async Task AddImplementationNameSpansAsync(
        Solution solution,
        ISymbol implementation,
        Dictionary<DocumentId, HashSet<TextSpan>> spansByDocument,
        CancellationToken cancellationToken)
    {
        foreach (var syntaxRef in implementation.DeclaringSyntaxReferences)
        {
            var node = await syntaxRef.GetSyntaxAsync(cancellationToken);
            var document = solution.GetDocument(syntaxRef.SyntaxTree);
            if (document == null)
                continue;

            var span = TryGetDeclarationNameSpan(node);
            if (span is { } nameSpan)
                AddSpan(spansByDocument, document.Id, nameSpan);
        }

        var references = await SymbolFinder.FindReferencesAsync(
            implementation,
            solution,
            cancellationToken);

        foreach (var referenced in references)
        {
            // Renamer cascades to the interface member; only revert the
            // implementing symbol and its own references.
            if (referenced.Definition.ContainingType?.TypeKind == TypeKind.Interface)
                continue;

            foreach (var location in referenced.Locations)
            {
                if (location.IsImplicit || !location.Location.IsInSource)
                    continue;

                AddSpan(spansByDocument, location.Document.Id, location.Location.SourceSpan);
            }
        }
    }

    private static SyntaxToken? TryGetDeclarationIdentifier(SyntaxNode node)
    {
        return node switch
        {
            MethodDeclarationSyntax method => method.Identifier,
            PropertyDeclarationSyntax property => property.Identifier,
            EventDeclarationSyntax @event => @event.Identifier,
            VariableDeclaratorSyntax variable => variable.Identifier,
            EventFieldDeclarationSyntax eventField =>
                eventField.Declaration.Variables.FirstOrDefault()?.Identifier,
            _ => null
        };
    }

    private static TextSpan? TryGetDeclarationNameSpan(SyntaxNode node) =>
        TryGetDeclarationIdentifier(node)?.Span;

    /// <summary>
    /// Recovers the identifier text to write back when implementations are
    /// preserved. <see cref="ISymbol.Name"/> drops the <c>@</c> on verbatim
    /// keywords (<c>@class</c> becomes <c>class</c>), which would emit invalid C#.
    /// </summary>
    private static string GetRestoreName(ISymbol symbol)
    {
        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            var identifier = TryGetDeclarationIdentifier(syntaxRef.GetSyntax());
            if (identifier is { } token
                && token.ValueText == symbol.Name
                && !string.IsNullOrEmpty(token.Text))
            {
                return token.Text;
            }
        }

        return EscapeIfReservedKeyword(symbol.Name);
    }

    private static string EscapeIfReservedKeyword(string name)
    {
        if (name.StartsWith('@'))
            return name;

        return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            ? "@" + name
            : name;
    }

    private static async Task<Solution> ApplyNameRestoresAsync(
        Solution solution,
        Dictionary<DocumentId, HashSet<TextSpan>> spansByDocument,
        string currentName,
        string originalName,
        CancellationToken cancellationToken)
    {
        foreach (var (documentId, spans) in spansByDocument)
        {
            var document = solution.GetDocument(documentId);
            if (document == null)
                continue;

            var text = await document.GetTextAsync(cancellationToken);
            var changes = spans
                .Where(span => span.End <= text.Length
                    && string.Equals(text.ToString(span), currentName, StringComparison.Ordinal))
                .OrderBy(span => span.Start)
                .Select(span => new TextChange(span, originalName))
                .ToList();

            if (changes.Count == 0)
                continue;

            solution = document.WithText(text.WithChanges(changes)).Project.Solution;
        }

        return solution;
    }

    private static void AddSpan(
        Dictionary<DocumentId, HashSet<TextSpan>> spansByDocument,
        DocumentId documentId,
        TextSpan span)
    {
        if (!spansByDocument.TryGetValue(documentId, out var spans))
        {
            spans = [];
            spansByDocument[documentId] = spans;
        }

        spans.Add(span);
    }

    private static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var parts = new List<string>();
        for (var current = type; current != null; current = current.ContainingType)
            parts.Add(current.MetadataName);

        parts.Reverse();
        var typeName = string.Join("+", parts);
        return type.ContainingNamespace.IsGlobalNamespace
            ? typeName
            : type.ContainingNamespace.ToDisplayString() + "." + typeName;
    }

    private static string[] GetParameterTypeKeys(ISymbol symbol)
    {
        var parameters = symbol switch
        {
            IMethodSymbol method => method.Parameters,
            IPropertySymbol property => property.Parameters,
            _ => default
        };

        if (parameters.IsDefaultOrEmpty)
            return [];

        return parameters
            .Select(p => $"{p.RefKind}:{p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}")
            .ToArray();
    }

    private readonly record struct MemberIdentity(
        string ContainingTypeMetadataName,
        string AssemblyName,
        ProjectId? DefiningProjectId,
        Microsoft.CodeAnalysis.SymbolKind Kind,
        int Arity,
        string[] ParameterTypeKeys)
    {
        public bool Matches(ISymbol symbol)
        {
            if (symbol.Kind != Kind)
                return false;

            if (symbol is IMethodSymbol method && method.Arity != Arity)
                return false;

            return GetParameterTypeKeys(symbol).SequenceEqual(ParameterTypeKeys, StringComparer.Ordinal);
        }

        public bool SameMemberIgnoringName(ISymbol symbol)
        {
            return symbol.ContainingType != null
                && ContainingTypeMetadataName == GetFullMetadataName(symbol.ContainingType)
                && (string.IsNullOrEmpty(AssemblyName)
                    || string.Equals(AssemblyName, symbol.ContainingAssembly?.Name, StringComparison.Ordinal))
                && Matches(symbol);
        }

        public static MemberIdentity From(ISymbol symbol, Solution solution)
        {
            var type = symbol.ContainingType
                ?? throw new ArgumentException("Symbol must be a type member.", nameof(symbol));

            return new MemberIdentity(
                GetFullMetadataName(type),
                symbol.ContainingAssembly?.Name ?? string.Empty,
                GetDefiningProjectId(symbol, solution),
                symbol.Kind,
                symbol is IMethodSymbol method ? method.Arity : 0,
                GetParameterTypeKeys(symbol));
        }

        private static ProjectId? GetDefiningProjectId(ISymbol symbol, Solution solution)
        {
            foreach (var location in symbol.Locations)
            {
                if (!location.IsInSource || location.SourceTree == null)
                    continue;

                var document = solution.GetDocument(location.SourceTree);
                if (document != null)
                    return document.Project.Id;
            }

            return null;
        }
    }
}
