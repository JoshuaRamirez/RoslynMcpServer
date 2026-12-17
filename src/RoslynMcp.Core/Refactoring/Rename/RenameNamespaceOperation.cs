using System.Text.RegularExpressions;
using System.Xml.Linq;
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
/// Renames a namespace across the solution, updating declarations,
/// using directives, and qualified name references.
/// Optional <c>allFiles</c> walks every C# document (or the optional single
/// <c>sourceFile</c>) and renames every eligible top-level namespace declaration
/// to <c>newName</c>, skipping ineligible declarations rather than throwing.
/// </summary>
public sealed class RenameNamespaceOperation : RefactoringOperationBase<RenameNamespaceParams>
{
    private static readonly Regex NamespacePattern = new(
        @"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$",
        RegexOptions.Compiled);

    /// <summary>
    /// Creates a new rename-namespace operation.
    /// </summary>
    public RenameNamespaceOperation(WorkspaceContext context) : base(context)
    {
    }

    /// <inheritdoc />
    protected override void ValidateParams(RenameNamespaceParams @params) => Validate(@params);

    /// <summary>
    /// Validates rename-namespace inputs. Internal so tests can exercise
    /// rules without loading a workspace.
    /// </summary>
    internal static void Validate(RenameNamespaceParams @params)
    {
        if (string.IsNullOrWhiteSpace(@params.NewName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "newName is required.");

        if (!IsValidNamespaceName(@params.NewName))
        {
            throw new RefactoringException(
                ErrorCodes.InvalidNamespace,
                $"'{@params.NewName}' is not a valid namespace name.");
        }

        foreach (var segment in SplitNamespace(@params.NewName))
        {
            if (SyntaxFacts.GetKeywordKind(segment) != SyntaxKind.None)
            {
                throw new RefactoringException(
                    ErrorCodes.ReservedKeyword,
                    $"'{segment}' is a C# reserved keyword.");
            }
        }

        if (@params.AllFiles)
        {
            if (!string.IsNullOrWhiteSpace(@params.NamespaceName) ||
                @params.Line.HasValue ||
                @params.Column.HasValue)
            {
                throw new RefactoringException(
                    ErrorCodes.MissingRequiredParam,
                    "allFiles cannot be combined with namespaceName, line, or column.");
            }

            // Optional sourceFile still must be an absolute .cs path when set
            // (RemoveParameter / MoveTypeToNamespace allFiles).
            if (!string.IsNullOrWhiteSpace(@params.SourceFile))
                SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

            return;
        }

        if (string.IsNullOrWhiteSpace(@params.SourceFile))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "sourceFile is required.");

        if (string.IsNullOrWhiteSpace(@params.NamespaceName))
            throw new RefactoringException(ErrorCodes.MissingRequiredParam, "namespaceName is required.");

        SourceFilePathHelpers.ValidateSourceFilePath(@params.SourceFile!);

        if (!File.Exists(@params.SourceFile!))
            throw new RefactoringException(ErrorCodes.SourceFileNotFound, $"Source file not found: {@params.SourceFile}");

        if (@params.Line.HasValue && @params.Line.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidLineNumber, "line must be >= 1.");

        if (@params.Column.HasValue && @params.Column.Value < 1)
            throw new RefactoringException(ErrorCodes.InvalidColumnNumber, "column must be >= 1.");

        if (!IsValidNamespaceName(@params.NamespaceName!))
        {
            throw new RefactoringException(
                ErrorCodes.InvalidNamespace,
                $"'{@params.NamespaceName}' is not a valid namespace name.");
        }

        if (string.Equals(@params.NamespaceName!.Trim(), @params.NewName.Trim(), StringComparison.Ordinal))
        {
            throw new RefactoringException(
                ErrorCodes.SameLocation,
                "New name is the same as current name.");
        }
    }


    /// <summary>
    /// True when <paramref name="name"/> is a dotted sequence of C# identifiers.
    /// </summary>
    internal static bool IsValidNamespaceName(string name) =>
        !string.IsNullOrWhiteSpace(name) && NamespacePattern.IsMatch(name.Trim());

    /// <inheritdoc />
    protected override async Task<RefactoringResult> ExecuteCoreAsync(
        Guid operationId,
        RenameNamespaceParams @params,
        CancellationToken cancellationToken)
    {
        if (@params.AllFiles)
            return await ExecuteAllFilesAsync(operationId, @params, cancellationToken);

        var document = GetDocumentOrThrow(@params.SourceFile!);
        DocumentEditableHelpers.ValidateDocumentIsEditable(document, Context.Workspace);

        var namespaceSymbol = await FindNamespaceAsync(document, @params, cancellationToken);
        var oldFullName = GetFullName(namespaceSymbol);
        var newFullName = @params.NewName.Trim();

        if (string.Equals(oldFullName, newFullName, StringComparison.Ordinal))
        {
            throw new RefactoringException(
                ErrorCodes.SameLocation,
                "New name is the same as current name.");
        }

        var compilation = await document.Project.GetCompilationAsync(cancellationToken)
            ?? throw new RefactoringException(ErrorCodes.RoslynError, "Could not get compilation.");

        ValidateNoNameConflict(namespaceSymbol, newFullName, compilation);

        var references = await ReferenceTracker.FindAllReferencesAsync(namespaceSymbol, cancellationToken);
        var (newSolution, inactiveReferenceCount) = await ComputeRenamedSolutionAsync(
            namespaceSymbol,
            oldFullName,
            newFullName,
            @params.RenameInComments,
            @params.RenameInStrings,
            cancellationToken);

        ValidateChangedDocumentsAreEditable(Context.Solution, newSolution);

        FolderMovePlan? folderPlan = null;
        if (@params.UpdateFolders)
            folderPlan = PlanFolderMoves(document, oldFullName, newFullName, Context.Solution, Context.Workspace);

        if (@params.Preview)
        {
            return CreatePreviewResult(operationId, Context.Solution, newSolution, oldFullName, newFullName, folderPlan);
        }

        var commitResult = await CommitChangesAsync(newSolution, cancellationToken);

        var filesModified = commitResult.FilesModified.ToList();
        var filesCreated = commitResult.FilesCreated.ToList();
        var filesDeleted = commitResult.FilesDeleted.ToList();
        var resultSourceFile = document.FilePath;

        if (folderPlan != null)
        {
            ApplyFolderMoves(folderPlan);
            WriteProjectUpdates(folderPlan);
            Context.UpdateSolution(ApplyDocumentPathUpdates(Context.Solution, folderPlan));

            filesModified = filesModified.Select(path => RemapCommittedPath(path, folderPlan)).ToList();
            filesModified.AddRange(folderPlan.ProjectTexts.Keys);
            foreach (var file in folderPlan.Files)
            {
                filesCreated.Add(file.DestinationFile);
                filesDeleted.Add(file.SourceFile);
            }

            if (resultSourceFile != null)
                resultSourceFile = RemapCommittedPath(resultSourceFile, folderPlan);
        }

        return RefactoringResult.Succeeded(
            operationId,
            new FileChanges
            {
                FilesModified = filesModified,
                FilesCreated = filesCreated,
                FilesDeleted = filesDeleted
            },
            CreateSymbolInfo(namespaceSymbol, oldFullName, newFullName, resultSourceFile),
            // Inactive #if/#else rewrites are invisible to FindReferences (#2941).
            references.TotalReferenceCount + inactiveReferenceCount,
            0);
    }

    /// <summary>
    /// Walks every C# document (<c>FilePath</c> ends with <c>.cs</c>; same
    /// document filter as <c>RemoveParameterOperation.ExecuteAllFilesAsync</c>)
    /// and renames every eligible top-level <see cref="BaseNamespaceDeclarationSyntax"/>
    /// to <paramref name="params"/>.NewName. Optional <c>sourceFile</c> limits
    /// via <see cref="AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile"/>.
    /// Linked multi-project views of
    /// the same path are skipped rather than coalescing (same contract as
    /// <c>SafeDeleteOperation.ExecuteAllFilesAsync</c> / remove_parameter allFiles).
    /// Namespaces already at <c>newName</c>, name-conflict cases, uneditable /
    /// source-generated docs, and otherwise inapplicable declarations are skipped
    /// rather than failing the walk. Deterministic <c>SpanStart</c> order within
    /// a file. The document-group walk repeats until a full pass makes no progress.
    /// When every file is a no-op, succeeds with empty changes.
    /// </summary>
    private async Task<RefactoringResult> ExecuteAllFilesAsync(
        Guid operationId,
        RenameNamespaceParams @params,
        CancellationToken cancellationToken)
    {
        var originalSolution = Context.Solution;
        var currentSolution = originalSolution;
        var newFullName = @params.NewName.Trim();
        var allDocuments = AllFilesDocumentHelpers.EnumerateCsharpDocuments(originalSolution);

        if (!string.IsNullOrWhiteSpace(@params.SourceFile))
            allDocuments = AllFilesDocumentHelpers.FilterAllFilesDocumentsBySourceFile(allDocuments, @params.SourceFile!);

        var documentGroups = AllFilesDocumentHelpers.GroupByLinkedPath(allDocuments);
        // Full-solution multi-view counts (independent of optional sourceFile)
        // so solution-wide rename cannot coalesce onto a linked multi-view path.
        var linkedPathCounts = AllFilesDocumentHelpers.BuildLinkedPathCounts(originalSolution);
        // Key by project + full name so same-named namespaces in unrelated
        // compilations are each renamed once (Codex).
        var renamedKeys = new HashSet<(ProjectId ProjectId, string FullName)>();
        var folderPlans = new List<FolderMovePlan>();
        var claimedFolderPaths = new List<string>();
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
                    FolderMovePlan? folderPlan = null;
                    foreach (var namespaceDecl in CollectTopLevelNamespaces(root))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            (updated, folderPlan) = await TryRenameOneAsync(
                                currentDocument,
                                semanticModel,
                                namespaceDecl,
                                newFullName,
                                @params.UpdateFolders,
                                @params.RenameInComments,
                                @params.RenameInStrings,
                                renamedKeys,
                                claimedFolderPaths,
                                linkedPathCounts,
                                cancellationToken);
                        }
                        catch (RefactoringException)
                        {
                            updated = null;
                            folderPlan = null;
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

                    if (folderPlan != null)
                    {
                        folderPlans.Add(folderPlan);
                        foreach (var folder in folderPlan.Folders)
                        {
                            claimedFolderPaths.Add(folder.SourceFolder);
                            claimedFolderPaths.Add(folder.DestinationFolder);
                        }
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
                        ? BuildAllFilesDescription(changedCount, newFullName)
                        : $"Rename namespace to '{newFullName}'"
                });
                continue;
            }

            anyChanged = true;
        }

        if (@params.Preview)
        {
            foreach (var plan in folderPlans)
            {
                foreach (var folder in plan.Folders)
                {
                    allPendingChanges.Add(new PendingChange
                    {
                        File = folder.SourceFolder,
                        ChangeType = ChangeKind.Delete,
                        Description = $"Move folder to match namespace '{newFullName}'"
                    });
                    allPendingChanges.Add(new PendingChange
                    {
                        File = folder.DestinationFolder,
                        ChangeType = ChangeKind.Create,
                        Description = $"Move '{folder.SourceFolder}' to '{folder.DestinationFolder}'"
                    });
                }

                foreach (var projectPath in plan.ProjectTexts.Keys)
                {
                    allPendingChanges.Add(new PendingChange
                    {
                        File = projectPath,
                        ChangeType = ChangeKind.Modify,
                        Description = "Update explicit Compile items to the moved folder"
                    });
                }
            }

            Context.UpdateSolution(originalSolution);
            return RefactoringResult.PreviewResult(operationId, allPendingChanges);
        }

        Context.UpdateSolution(originalSolution);

        if (!anyChanged && folderPlans.Count == 0)
        {
            return RefactoringResult.Succeeded(operationId,
                new FileChanges { FilesModified = [], FilesCreated = [], FilesDeleted = [] },
                null, 0, 0);
        }

        var filesModified = new List<string>();
        var filesCreated = new List<string>();
        var filesDeleted = new List<string>();

        if (anyChanged)
        {
            var commitResult = await CommitChangesAsync(currentSolution, cancellationToken);
            filesModified.AddRange(commitResult.FilesModified);
            filesCreated.AddRange(commitResult.FilesCreated);
            filesDeleted.AddRange(commitResult.FilesDeleted);
        }

        foreach (var folderPlan in folderPlans)
        {
            ApplyFolderMoves(folderPlan);
            Context.UpdateSolution(ApplyDocumentPathUpdates(Context.Solution, folderPlan));

            filesModified = filesModified.Select(path => RemapCommittedPath(path, folderPlan)).ToList();
            foreach (var file in folderPlan.Files)
            {
                filesCreated.Add(file.DestinationFile);
                filesDeleted.Add(file.SourceFile);
            }
        }

        // Compose project-file rewrites from the original XML across every
        // accepted plan so later plans cannot overwrite earlier Compile
        // remaps (Codex).
        if (folderPlans.Count > 0)
        {
            var composedProjectTexts = ComposeFolderPlanProjectTexts(folderPlans);
            WriteProjectUpdates(composedProjectTexts);
            filesModified.AddRange(composedProjectTexts.Keys);
        }

        return RefactoringResult.Succeeded(operationId,
            new FileChanges
            {
                FilesModified = filesModified,
                FilesCreated = filesCreated,
                FilesDeleted = filesDeleted
            },
            null, 0, 0);
    }

    /// <summary>
    /// Preview description for a file that renamed
    /// <paramref name="changedCount"/> namespace declarations to
    /// <paramref name="newFullName"/>.
    /// </summary>
    internal static string BuildAllFilesDescription(int changedCount, string newFullName) =>
        changedCount == 1
            ? $"Rename namespace to '{newFullName}'"
            : $"Rename {changedCount} namespaces to '{newFullName}'";

    /// <summary>
    /// Top-level namespace declarations in a file (file-scoped or block).
    /// Nested namespace declarations are ignored so bulk does not rename
    /// child segments independently of their outer declaration.
    /// </summary>
    internal static IReadOnlyList<BaseNamespaceDeclarationSyntax> CollectTopLevelNamespaces(SyntaxNode root) =>
        root.ChildNodes()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .OrderBy(n => n.SpanStart)
            .ThenBy(n => n.Span.Length)
            .ToList();

    private async Task<(Solution? Solution, FolderMovePlan? FolderPlan)> TryRenameOneAsync(
        Document document,
        SemanticModel semanticModel,
        BaseNamespaceDeclarationSyntax namespaceDecl,
        string newFullName,
        bool updateFolders,
        bool renameInComments,
        bool renameInStrings,
        HashSet<(ProjectId ProjectId, string FullName)> renamedKeys,
        List<string> claimedFolderPaths,
        IReadOnlyDictionary<string, int> linkedPathCounts,
        CancellationToken cancellationToken)
    {
        if (semanticModel.GetDeclaredSymbol(namespaceDecl, cancellationToken) is not INamespaceSymbol namespaceSymbol)
            return (null, null);

        if (namespaceSymbol.IsGlobalNamespace)
            return (null, null);

        var oldFullName = GetFullName(namespaceSymbol);
        if (string.IsNullOrEmpty(oldFullName))
            return (null, null);

        var renameKey = (document.Project.Id, oldFullName);
        if (renamedKeys.Contains(renameKey))
            return (null, null);

        if (string.Equals(oldFullName, newFullName, StringComparison.Ordinal))
            return (null, null);

        var compilation = await document.Project.GetCompilationAsync(cancellationToken);
        if (compilation == null)
            return (null, null);

        ValidateNoNameConflict(namespaceSymbol, newFullName, compilation);

        var beforeSolution = document.Project.Solution;
        var (newSolution, _) = await ComputeRenamedSolutionAsync(
            namespaceSymbol,
            oldFullName,
            newFullName,
            renameInComments,
            renameInStrings,
            cancellationToken);

        // Renamer may rewrite references on linked multi-view paths; coalesce
        // would then copy onto siblings. Skip-not-throw (Copilot / remove_parameter).
        if (AllFilesDocumentHelpers.ChangedDocumentsTouchLinkedMultiView(beforeSolution, newSolution, linkedPathCounts))
            return (null, null);

        ValidateChangedDocumentsAreEditable(Context.Solution, newSolution);

        FolderMovePlan? folderPlan = null;
        if (updateFolders)
        {
            try
            {
                // Plan against the pre-rename document path / solution so folder
                // matching still sees the old namespace segments on disk.
                folderPlan = PlanFolderMoves(
                    document,
                    oldFullName,
                    newFullName,
                    Context.Solution,
                    Context.Workspace);

                // Skip when any source/destination overlaps a previously claimed
                // folder tree (not only equal destinations) so applying one plan
                // cannot invalidate another (Codex).
                if (FolderPlanOverlapsClaimed(folderPlan, claimedFolderPaths))
                    folderPlan = null;
            }
            catch (RefactoringException)
            {
                folderPlan = null;
            }
        }

        renamedKeys.Add(renameKey);
        return (newSolution, folderPlan);
    }

    /// <summary>
    /// True when any folder in <paramref name="plan"/> shares a path tree with
    /// a previously claimed source or destination folder.
    /// </summary>
    private static bool FolderPlanOverlapsClaimed(
        FolderMovePlan plan,
        IReadOnlyList<string> claimedFolderPaths)
    {
        foreach (var folder in plan.Folders)
        {
            foreach (var claimed in claimedFolderPaths)
            {
                if (FoldersOverlap(folder.SourceFolder, claimed) ||
                    FoldersOverlap(folder.DestinationFolder, claimed))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="left"/> and <paramref name="right"/> refer to
    /// the same directory or one is nested under the other.
    /// </summary>
    internal static bool FoldersOverlap(string left, string right) =>
        ReferToSameDirectory(left, right) ||
        IsUnderOrEqual(left, right) ||
        IsUnderOrEqual(right, left);

    /// <summary>
    /// Rebuilds project XML remaps from the original on-disk texts for every
    /// accepted folder plan so Compile updates compose instead of overwrite.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ComposeFolderPlanProjectTexts(
        IReadOnlyList<FolderMovePlan> plans)
    {
        var compileMoves = plans
            .SelectMany(plan => plan.Files)
            .Select(file => (file.SourceFile, file.DestinationFile))
            .ToList();
        var folderPairs = plans
            .SelectMany(plan => plan.Folders)
            .Select(folder => (folder.SourceFolder, folder.DestinationFolder))
            .ToList();

        var projectPaths = plans
            .SelectMany(plan => plan.ProjectTexts.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var composed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var projectPath in projectPaths)
        {
            if (!File.Exists(projectPath))
                continue;

            var projectDirectory = Path.GetDirectoryName(projectPath);
            if (string.IsNullOrEmpty(projectDirectory))
                continue;

            var original = File.ReadAllText(projectPath);
            var updated = UpdateExplicitCompileItemsForMoves(
                original,
                projectDirectory,
                compileMoves,
                folderPairs);
            if (!string.Equals(original, updated, StringComparison.Ordinal))
                composed[projectPath] = updated;
        }

        return composed;
    }

    /// <summary>
    /// Resolves the namespace declared in <paramref name="document"/> that matches
    /// <see cref="RenameNamespaceParams.NamespaceName"/>.
    /// </summary>
    internal static async Task<INamespaceSymbol> FindNamespaceAsync(
        Document document,
        RenameNamespaceParams @params,
        CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (root == null || semanticModel == null)
            throw new RefactoringException(ErrorCodes.RoslynError, "Could not parse file.");

        return FindNamespace(
            root,
            semanticModel,
            @params.NamespaceName!,
            @params.Line,
            @params.Column,
            cancellationToken);
    }

    /// <summary>
    /// Resolves the namespace in <paramref name="root"/> that matches
    /// <paramref name="namespaceName"/>. Omitted <paramref name="column"/>
    /// keeps today's namespaceName + optional line covering-span pick
    /// exactly (do not force column 1; do not rewrite line-only to
    /// covering-span). <paramref name="column"/> without
    /// <paramref name="line"/> keeps today's omitted-line path — do not
    /// invent column-only disambiguation across lines. When both are set,
    /// picks the smallest namespace whose matching name segment or
    /// declaration span covers that 1-based column (that candidate's
    /// identifier preferred, then smallest covering declaration, then
    /// the declared symbol of that declaration).
    /// </summary>
    internal static INamespaceSymbol FindNamespace(
        SyntaxNode root,
        SemanticModel semanticModel,
        string namespaceName,
        int? line,
        int? column,
        CancellationToken cancellationToken = default)
    {
        var requested = namespaceName.Trim();
        var declarations = root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().ToList();
        var matches = new List<(INamespaceSymbol Symbol, BaseNamespaceDeclarationSyntax Declaration, INamespaceSymbol Declared)>();

        foreach (var declaration in declarations)
        {
            if (semanticModel.GetDeclaredSymbol(declaration, cancellationToken) is not INamespaceSymbol declared)
                continue;

            foreach (var candidate in EnumerateNamespaceChain(declared))
            {
                if (NamespaceMatches(candidate, declaration, requested, declared))
                    matches.Add((candidate, declaration, declared));
            }
        }

        matches = matches
            .DistinctBy(m => (GetFullName(m.Symbol), m.Declaration.SpanStart))
            .ToList();

        // Column without Line is not a source position: do not invent
        // column-only cross-line disambiguation or substitute each
        // candidate's own start line.
        if (line.HasValue)
        {
            if (column.HasValue)
            {
                // Exclusive-end covering-span: prefer the name segment
                // that corresponds to this candidate (not the whole
                // qualified name), then the smallest covering
                // declaration, then the declared symbol of that
                // declaration (chain ancestors of the same node lose).
                // A repeated segment such as Foo.Bar.Foo must not treat
                // both Foos as a name hit.
                var covering = matches
                    .Select(m => (
                        m.Symbol,
                        m.Declared,
                        m.Declaration,
                        NameHit: NameCoversColumn(m.Symbol, m.Declared, m.Declaration, line.Value, column.Value),
                        DeclarationHit: SpanCoverage.SpanCoversColumn(
                            m.Declaration.GetLocation().GetLineSpan(), line.Value, column.Value)))
                    .Where(m => m.NameHit || m.DeclarationHit)
                    .OrderBy(m => m.NameHit ? 0 : 1)
                    .ThenBy(m => m.Declaration.Span.Length)
                    .ThenBy(m => SymbolEqualityComparer.Default.Equals(m.Symbol, m.Declared) ? 0 : 1)
                    .ToList();

                if (covering.Count == 0)
                {
                    throw new RefactoringException(
                        ErrorCodes.SymbolNotFound,
                        $"No namespace named '{requested}' found at line {line}.");
                }

                return covering[0].Symbol;
            }

            // Omitted column keeps today's namespaceName + optional line
            // pick exactly. SpanCoversLine without a column is multi-line
            // declaration coverage — do not force column 1.
            var atLocation = matches
                .Where(m => SpanCoverage.SpanCoversLine(m.Declaration.GetLocation().GetLineSpan(), line.Value, column: null))
                .ToList();

            if (atLocation.Count == 1)
                return atLocation[0].Symbol;

            if (atLocation.Count == 0)
            {
                throw new RefactoringException(
                    ErrorCodes.SymbolNotFound,
                    $"No namespace named '{requested}' found at line {line}.");
            }

            var distinct = atLocation.Select(m => GetFullName(m.Symbol)).Distinct(StringComparer.Ordinal).ToList();
            if (distinct.Count == 1)
                return atLocation[0].Symbol;

            throw new RefactoringException(
                ErrorCodes.SymbolAmbiguous,
                $"Multiple namespaces named '{requested}' found at line {line}. Provide column.");
        }

        if (matches.Count == 0)
        {
            throw new RefactoringException(
                ErrorCodes.SymbolNotFound,
                $"No namespace named '{requested}' found in file.");
        }

        var unique = matches.Select(m => m.Symbol).DistinctBy(GetFullName).ToList();
        if (unique.Count == 1)
            return unique[0];

        throw new RefactoringException(
            ErrorCodes.SymbolAmbiguous,
            $"Multiple namespaces named '{requested}' found. Provide line number to disambiguate.",
            new Dictionary<string, object>
            {
                ["candidateCount"] = unique.Count
            });
    }

    /// <summary>
    /// True when the declared or containing namespace matches <paramref name="requested"/>.
    /// </summary>
    internal static bool NamespaceMatches(
        INamespaceSymbol symbol,
        BaseNamespaceDeclarationSyntax declaration,
        string requested,
        INamespaceSymbol declaredSymbol)
    {
        if (symbol.IsGlobalNamespace)
            return false;

        if (string.Equals(GetFullName(symbol), requested, StringComparison.Ordinal))
            return true;

        if (string.Equals(symbol.Name, requested, StringComparison.Ordinal))
            return true;

        return SymbolEqualityComparer.Default.Equals(symbol, declaredSymbol)
               && string.Equals(declaration.Name.ToString(), requested, StringComparison.Ordinal);
    }

    /// <summary>
    /// Display name of a namespace, empty for the global namespace.
    /// </summary>
    internal static string GetFullName(INamespaceSymbol symbol) =>
        symbol.IsGlobalNamespace ? string.Empty : symbol.ToDisplayString();

    /// <summary>
    /// Splits a dotted namespace into identifier segments.
    /// </summary>
    internal static string[] SplitNamespace(string name) =>
        name.Trim().Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Parent path of a dotted namespace, or empty when it is a single segment.
    /// </summary>
    internal static string GetParentName(string fullName)
    {
        var lastDot = fullName.LastIndexOf('.');
        return lastDot < 0 ? string.Empty : fullName[..lastDot];
    }

    /// <summary>
    /// Last identifier of a dotted namespace.
    /// </summary>
    internal static string GetLastSegment(string fullName)
    {
        var lastDot = fullName.LastIndexOf('.');
        return lastDot < 0 ? fullName : fullName[(lastDot + 1)..];
    }

    /// <summary>
    /// True when <paramref name="oldFullName"/> and <paramref name="newFullName"/> share
    /// a parent path so only the last identifier needs to change.
    /// </summary>
    internal static bool IsLastSegmentRename(string oldFullName, string newFullName) =>
        string.Equals(GetParentName(oldFullName), GetParentName(newFullName), StringComparison.Ordinal)
        && !string.Equals(GetLastSegment(oldFullName), GetLastSegment(newFullName), StringComparison.Ordinal);

    /// <summary>
    /// True when <paramref name="prefix"/> is a proper dotted prefix of <paramref name="fullName"/>.
    /// </summary>
    internal static bool IsPrefixOfNamespace(string prefix, string fullName) =>
        !string.IsNullOrEmpty(prefix)
        && fullName.StartsWith(prefix + ".", StringComparison.Ordinal);

    /// <summary>
    /// Declaration name to write inside <paramref name="enclosingFullName"/> so the
    /// resulting fully qualified name is <paramref name="fullName"/>.
    /// </summary>
    internal static string GetRelativeNamespaceName(string fullName, string enclosingFullName)
    {
        if (string.IsNullOrEmpty(enclosingFullName))
            return fullName;

        if (IsPrefixOfNamespace(enclosingFullName, fullName))
            return fullName[(enclosingFullName.Length + 1)..];

        if (string.Equals(fullName, enclosingFullName, StringComparison.Ordinal))
            return GetLastSegment(fullName);

        return fullName;
    }

    /// <summary>
    /// Maps an ancestor declaration of <paramref name="oldFullName"/> onto the
    /// corresponding prefix of <paramref name="newFullName"/>.
    /// </summary>
    internal static string GetCorrespondingPrefix(string oldFullName, string newFullName, string declaredFullName)
    {
        if (string.Equals(declaredFullName, oldFullName, StringComparison.Ordinal)
            || IsPrefixOfNamespace(oldFullName, declaredFullName))
        {
            return RewriteFullName(declaredFullName, oldFullName, newFullName);
        }

        if (!IsPrefixOfNamespace(declaredFullName, oldFullName))
            return declaredFullName;

        var declaredSegments = SplitNamespace(declaredFullName);
        var newSegments = SplitNamespace(newFullName);
        if (declaredSegments.Length >= newSegments.Length)
            return newFullName;

        return string.Join(".", newSegments.Take(declaredSegments.Length));
    }

    /// <summary>
    /// Replaces <paramref name="oldFullName"/> (or that prefix) in <paramref name="current"/>
    /// with <paramref name="newFullName"/>.
    /// </summary>
    internal static string RewriteFullName(string current, string oldFullName, string newFullName)
    {
        if (string.Equals(current, oldFullName, StringComparison.Ordinal))
            return newFullName;

        if (IsPrefixOfNamespace(oldFullName, current))
            return newFullName + current[oldFullName.Length..];

        return current;
    }

    /// <summary>
    /// True when the identifier token for <paramref name="candidate"/> in
    /// <paramref name="declaration"/>'s name covers the column. Walks from
    /// the declared (rightmost) identifier up through containing segments
    /// so <c>namespace Foo.Bar.Foo</c> maps the first <c>Foo</c> to the
    /// ancestor and the last <c>Foo</c> to the declared namespace.
    /// </summary>
    private static bool NameCoversColumn(
        INamespaceSymbol candidate,
        INamespaceSymbol declared,
        BaseNamespaceDeclarationSyntax declaration,
        int line,
        int column)
    {
        var token = FindNameToken(candidate, declared, declaration);
        return token.HasValue
               && SpanCoverage.SpanCoversColumn(token.Value.GetLocation().GetLineSpan(), line, column);
    }

    private static SyntaxToken? FindNameToken(
        INamespaceSymbol candidate,
        INamespaceSymbol declared,
        BaseNamespaceDeclarationSyntax declaration)
    {
        var identifiers = GetNameIdentifiers(declaration.Name);
        if (identifiers.Count == 0)
            return null;

        var current = declared;
        for (var i = identifiers.Count - 1; i >= 0; i--)
        {
            if (current is null || current.IsGlobalNamespace)
                return null;

            if (SymbolEqualityComparer.Default.Equals(current, candidate))
            {
                if (!string.Equals(identifiers[i].Text, candidate.Name, StringComparison.Ordinal))
                    return null;
                return identifiers[i];
            }

            current = current.ContainingNamespace;
        }

        return null;
    }

    private static List<SyntaxToken> GetNameIdentifiers(NameSyntax name)
    {
        var tokens = new List<SyntaxToken>();
        CollectNameIdentifiers(name, tokens);
        return tokens;
    }

    private static void CollectNameIdentifiers(NameSyntax name, List<SyntaxToken> tokens)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                tokens.Add(identifier.Identifier);
                break;
            case QualifiedNameSyntax qualified:
                CollectNameIdentifiers(qualified.Left, tokens);
                tokens.Add(qualified.Right.Identifier);
                break;
            default:
                foreach (var identifier in name.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                    tokens.Add(identifier.Identifier);
                break;
        }
    }

    private static IEnumerable<INamespaceSymbol> EnumerateNamespaceChain(INamespaceSymbol symbol)
    {
        for (var current = symbol; current is { IsGlobalNamespace: false }; current = current.ContainingNamespace)
            yield return current;
    }

    private static void ValidateNoNameConflict(
        INamespaceSymbol source,
        string newFullName,
        Compilation compilation)
    {
        var targetParentName = GetParentName(newFullName);
        var targetLast = GetLastSegment(newFullName);
        var targetParent = FindNamespace(compilation.GlobalNamespace, targetParentName);
        if (targetParent == null)
            return;

        foreach (var member in targetParent.GetMembers(targetLast))
        {
            if (SymbolEqualityComparer.Default.Equals(member, source))
                continue;

            if (member is INamedTypeSymbol type)
            {
                throw new RefactoringException(
                    ErrorCodes.NameConflictScope,
                    $"New namespace name '{newFullName}' conflicts with type '{type.ToDisplayString()}'.",
                    suggestions: ["Choose a different new name"]);
            }

            if (member is INamespaceSymbol existing && HasNamespaceCollision(source, existing))
            {
                throw new RefactoringException(
                    ErrorCodes.NameConflictScope,
                    $"Namespace '{newFullName}' already contains a type or namespace that would collide with '{GetFullName(source)}'.",
                    suggestions: ["Rename the conflicting type first", "Choose a different new name"]);
            }
        }
    }

    /// <summary>
    /// True when merging <paramref name="source"/> into <paramref name="target"/> would
    /// create duplicate types or namespace/type name clashes, including descendants.
    /// </summary>
    internal static bool HasNamespaceCollision(INamespaceSymbol source, INamespaceSymbol target)
    {
        if (SymbolEqualityComparer.Default.Equals(source, target))
            return false;

        var targetTypeNames = target.GetTypeMembers().Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var targetNamespaceNames = target.GetNamespaceMembers().Select(n => n.Name).ToHashSet(StringComparer.Ordinal);

        if (source.GetTypeMembers().Any(t =>
                targetTypeNames.Contains(t.Name) || targetNamespaceNames.Contains(t.Name)))
        {
            return true;
        }

        if (target.GetTypeMembers().Any(t =>
                source.GetNamespaceMembers().Any(n => string.Equals(n.Name, t.Name, StringComparison.Ordinal))))
        {
            return true;
        }

        foreach (var sourceChild in source.GetNamespaceMembers())
        {
            var targetChild = target.GetNamespaceMembers()
                .FirstOrDefault(n => string.Equals(n.Name, sourceChild.Name, StringComparison.Ordinal));
            if (targetChild != null && HasNamespaceCollision(sourceChild, targetChild))
                return true;
        }

        return false;
    }

    private static INamespaceSymbol? FindNamespace(INamespaceSymbol current, string fullName)
    {
        if (string.IsNullOrEmpty(fullName))
            return current;

        foreach (var segment in SplitNamespace(fullName))
        {
            var next = current.GetNamespaceMembers().FirstOrDefault(n => n.Name == segment);
            if (next == null)
                return null;
            current = next;
        }

        return current;
    }

    private async Task<(Solution Solution, int InactiveReferenceCount)> ComputeRenamedSolutionAsync(
        INamespaceSymbol namespaceSymbol,
        string oldFullName,
        string newFullName,
        bool renameInComments,
        bool renameInStrings,
        CancellationToken cancellationToken)
    {
        Solution solution;
        if (IsLastSegmentRename(oldFullName, newFullName))
        {
            var options = new SymbolRenameOptions(
                RenameOverloads: false,
                RenameInStrings: renameInStrings,
                RenameInComments: renameInComments,
                RenameFile: false);

            solution = await Renamer.RenameSymbolAsync(
                Context.Solution,
                namespaceSymbol,
                options,
                GetLastSegment(newFullName),
                cancellationToken);
        }
        else
        {
            solution = await RewriteFullNamespaceAsync(namespaceSymbol, oldFullName, newFullName, cancellationToken);
        }

        // Renamer / GetSymbolInfo only see the active preprocessor configuration.
        // Rewrite using OldNs; and OldNs.… still sitting in disabled #else / #if !DEBUG text (#2941).
        return await RewriteInactiveNamespaceTextAsync(solution, oldFullName, newFullName, cancellationToken);
    }

    /// <summary>
    /// Rewrites <paramref name="oldFullName"/> to <paramref name="newFullName"/>
    /// inside disabled preprocessor trivia so Release-only <c>using</c> and
    /// qualified names do not stay stale.
    /// </summary>
    private static async Task<(Solution Solution, int EditCount)> RewriteInactiveNamespaceTextAsync(
        Solution solution,
        string oldFullName,
        string newFullName,
        CancellationToken cancellationToken)
    {
        var editCount = 0;
        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (!document.SupportsSyntaxTree)
                    continue;

                var root = await document.GetSyntaxRootAsync(cancellationToken);
                if (root == null)
                    continue;

                var originals = new List<SyntaxTrivia>();
                var replacements = new List<SyntaxTrivia>();
                foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
                {
                    if (!trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                        continue;

                    var original = trivia.ToFullString();
                    var rewritten = ReplaceNamespaceReferences(
                        original,
                        oldFullName,
                        newFullName,
                        GetEnclosingNamespaceNames(trivia),
                        out var triviaEdits);
                    if (rewritten == original)
                        continue;

                    editCount += triviaEdits;

                    originals.Add(trivia);
                    replacements.Add(SyntaxFactory.DisabledText(rewritten));
                }

                if (originals.Count == 0)
                    continue;

                var index = 0;
                root = root.ReplaceTrivia(originals, (_, _) => replacements[index++]);
                solution = solution.WithDocumentSyntaxRoot(document.Id, root);
            }
        }

        return (solution, editCount);
    }

    /// <summary>
    /// Full names of the active namespace declarations enclosing
    /// <paramref name="trivia"/>, innermost first (e.g. <c>A.D</c>, <c>A</c>).
    /// </summary>
    private static List<string> GetEnclosingNamespaceNames(SyntaxTrivia trivia)
    {
        var parts = trivia.Token.Parent?
            .AncestorsAndSelf()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .Select(n => n.Name.ToString())
            .Reverse()
            .ToList() ?? new List<string>();

        var names = new List<string>();
        var current = string.Empty;
        foreach (var part in parts)
        {
            current = current.Length == 0 ? part : current + "." + part;
            names.Insert(0, current);
        }

        return names;
    }

    /// <summary>
    /// Lexes disabled text and rewrites only dotted identifier sequences that
    /// name <paramref name="oldFullName"/>: the full name (not as the suffix of
    /// another qualified name such as <c>X.OldNs</c>), or a name relative to an
    /// enclosing namespace (<c>using B;</c> / <c>B.Type</c> inside
    /// <c>namespace A</c> for <c>A.B</c>). Comments and string/char literals are
    /// separate tokens/trivia and are never touched.
    /// </summary>
    internal static string ReplaceNamespaceReferences(
        string text,
        string oldFullName,
        string newFullName,
        IReadOnlyList<string> enclosingNamespaces) =>
        ReplaceNamespaceReferences(text, oldFullName, newFullName, enclosingNamespaces, out _);

    internal static string ReplaceNamespaceReferences(
        string text,
        string oldFullName,
        string newFullName,
        IReadOnlyList<string> enclosingNamespaces,
        out int editCount)
    {
        editCount = 0;
        // Candidate (old segments, replacement) pairs: full name first, then
        // forms relative to each enclosing namespace.
        var candidates = new List<(string[] Segments, string Replacement, bool Relative)>
        {
            (oldFullName.Split('.'), newFullName, false)
        };
        foreach (var enclosing in enclosingNamespaces)
        {
            var prefix = enclosing + ".";
            if (!oldFullName.StartsWith(prefix, StringComparison.Ordinal) ||
                oldFullName.Length == prefix.Length)
            {
                continue;
            }

            var relative = oldFullName.Substring(prefix.Length);
            var replacement = newFullName.StartsWith(prefix, StringComparison.Ordinal) &&
                              newFullName.Length > prefix.Length
                ? newFullName.Substring(prefix.Length)
                : newFullName;
            candidates.Add((relative.Split('.'), replacement, true));
        }

        if (!candidates.Any(c => text.Contains(c.Segments[0], StringComparison.Ordinal)))
            return text;

        var tokens = SyntaxFactory.ParseTokens(text)
            .Where(t => !t.IsKind(SyntaxKind.EndOfFileToken))
            .ToList();

        var edits = new List<(TextSpan Span, string Replacement)>();
        // A hole edit is one span that may carry several reference rewrites;
        // holeEditCount adds the extra rewrites to editCount.
        var holeEditCount = 0;
        var i = 0;
        while (i < tokens.Count)
        {
            var matched = false;
            if (tokens[i].IsKind(SyntaxKind.IdentifierToken) &&
                (i == 0 || !tokens[i - 1].IsKind(SyntaxKind.DotToken)))
            {
                foreach (var (segments, replacement, relative) in candidates)
                {
                    var end = MatchDottedName(tokens, i, segments);
                    if (end < 0)
                        continue;

                    // A relative name is only treated as the namespace in a
                    // using/namespace directive or as a qualifier (B.Type), never
                    // as a bare identifier (a local or member named B).
                    if (relative && !IsRelativeNamespaceContext(tokens, i, end))
                        continue;

                    edits.Add((TextSpan.FromBounds(tokens[i].SpanStart, tokens[end].Span.End), replacement));
                    i = end + 1;
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                if (tokens[i].IsKind(SyntaxKind.InterpolatedStringToken))
                {
                    AddInterpolationHoleEdits(
                        tokens[i], oldFullName, newFullName, enclosingNamespaces, edits, ref holeEditCount);
                }

                i++;
            }
        }

        editCount = edits.Count + holeEditCount;
        if (edits.Count == 0)
            return text;

        var builder = new System.Text.StringBuilder(text);
        for (var e = edits.Count - 1; e >= 0; e--)
        {
            builder.Remove(edits[e].Span.Start, edits[e].Span.Length);
            builder.Insert(edits[e].Span.Start, edits[e].Replacement);
        }

        return builder.ToString();
    }

    /// <summary>
    /// <c>ParseTokens</c> lexes a whole interpolated string (<c>$"…"</c>,
    /// <c>$@"…"</c>, <c>@$"…"</c>, raw <c>$"""…"""</c> / <c>$$"""…"""</c>) as
    /// one token, so namespace references inside its holes were invisible to
    /// the disabled-text scan (#2941). Re-parses the token and rewrites each
    /// hole expression and alignment through
    /// <see cref="ReplaceNamespaceReferences(string, string, string, IReadOnlyList{string}, out int)"/>,
    /// which recurses into nested interpolated strings. A token that does not
    /// re-parse cleanly is left untouched.
    /// </summary>
    private static void AddInterpolationHoleEdits(
        SyntaxToken token,
        string oldFullName,
        string newFullName,
        IReadOnlyList<string> enclosingNamespaces,
        List<(TextSpan Span, string Replacement)> edits,
        ref int holeEditCount)
    {
        var tokenText = token.Text;
        if (SyntaxFactory.ParseExpression(tokenText) is not InterpolatedStringExpressionSyntax interpolated ||
            interpolated.FullSpan.Length != tokenText.Length ||
            interpolated.ContainsDiagnostics)
        {
            return;
        }

        var extra = 0;
        foreach (var hole in interpolated.Contents.OfType<InterpolationSyntax>())
        {
            AddHolePartEdit(hole.Expression);
            if (hole.AlignmentClause != null)
                AddHolePartEdit(hole.AlignmentClause.Value);
        }

        holeEditCount += extra;

        void AddHolePartEdit(ExpressionSyntax part)
        {
            var partText = part.ToString();
            var rewritten = ReplaceNamespaceReferences(
                partText, oldFullName, newFullName, enclosingNamespaces, out var partEdits);
            if (partEdits == 0)
                return;

            edits.Add((new TextSpan(token.SpanStart + part.SpanStart, partText.Length), rewritten));
            extra += partEdits - 1;
        }
    }

    private static bool IsRelativeNamespaceContext(List<SyntaxToken> tokens, int start, int end)
    {
        if (start > 0)
        {
            var previous = tokens[start - 1];
            if (previous.IsKind(SyntaxKind.ColonColonToken))
                return false;
            if (previous.IsKind(SyntaxKind.UsingKeyword) || previous.IsKind(SyntaxKind.NamespaceKeyword))
                return true;
            // Alias target: `using Alias = B;`
            if (previous.IsKind(SyntaxKind.EqualsToken) && start >= 3 &&
                tokens[start - 2].IsKind(SyntaxKind.IdentifierToken) &&
                tokens[start - 3].IsKind(SyntaxKind.UsingKeyword))
            {
                return true;
            }
        }

        return end + 1 < tokens.Count && tokens[end + 1].IsKind(SyntaxKind.DotToken);
    }

    /// <summary>
    /// Returns the index of the last identifier token when the tokens starting
    /// at <paramref name="start"/> spell <paramref name="segments"/> joined by
    /// dots; otherwise -1.
    /// </summary>
    private static int MatchDottedName(List<SyntaxToken> tokens, int start, string[] segments)
    {
        var index = start;
        for (var s = 0; s < segments.Length; s++)
        {
            if (s > 0)
            {
                if (index >= tokens.Count || !tokens[index].IsKind(SyntaxKind.DotToken))
                    return -1;
                index++;
            }

            if (index >= tokens.Count ||
                !tokens[index].IsKind(SyntaxKind.IdentifierToken) ||
                !string.Equals(tokens[index].ValueText, segments[s], StringComparison.Ordinal))
            {
                return -1;
            }

            index++;
        }

        return index - 1;
    }

    /// <summary>
    /// Rewrites namespace declarations and references in <paramref name="root"/>.
    /// Exposed for tests that must exercise the rewriter without MSBuild.
    /// </summary>
    internal static SyntaxNode RewriteNamespaceNames(
        SemanticModel semanticModel,
        SyntaxNode root,
        INamespaceSymbol target,
        string oldFullName,
        string newFullName)
    {
        var rewriter = new NamespaceNameRewriter(semanticModel, target, oldFullName, newFullName);
        return rewriter.Visit(root) ?? root;
    }

    private async Task<Solution> RewriteFullNamespaceAsync(
        INamespaceSymbol namespaceSymbol,
        string oldFullName,
        string newFullName,
        CancellationToken cancellationToken)
    {
        var documentIds = await CollectDocumentsToRewriteAsync(namespaceSymbol, cancellationToken);
        // Bind every document against the original compilation. Updating the
        // solution incrementally would produce a new compilation whose
        // INamespaceSymbols no longer equal the resolved source symbol.
        var originalSolution = Context.Solution;
        var updates = new List<(DocumentId Id, SyntaxNode Root)>();

        foreach (var documentId in documentIds)
        {
            var document = originalSolution.GetDocument(documentId);
            if (document == null)
                continue;

            DocumentEditableHelpers.ValidateDocumentIsEditable(document, Context.Workspace);

            var root = await document.GetSyntaxRootAsync(cancellationToken);
            var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
            if (root == null || semanticModel == null)
                continue;

            var rewriter = new NamespaceNameRewriter(semanticModel, namespaceSymbol, oldFullName, newFullName);
            var newRoot = rewriter.Visit(root);
            if (newRoot != null && newRoot != root)
                updates.Add((documentId, newRoot));
        }

        var solution = originalSolution;
        foreach (var (documentId, newRoot) in updates)
            solution = solution.WithDocumentSyntaxRoot(documentId, newRoot);

        return solution;
    }

    private async Task<HashSet<DocumentId>> CollectDocumentsToRewriteAsync(
        INamespaceSymbol namespaceSymbol,
        CancellationToken cancellationToken)
    {
        var documentIds = new HashSet<DocumentId>();

        foreach (var project in Context.Solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (document.SupportsSyntaxTree)
                    documentIds.Add(document.Id);
            }
        }

        foreach (var symbol in EnumerateSelfAndDescendants(namespaceSymbol))
        {
            foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
            {
                var document = Context.Solution.GetDocument(syntaxRef.SyntaxTree);
                if (document != null)
                    documentIds.Add(document.Id);
            }
        }

        var references = await SymbolFinder.FindReferencesAsync(
            namespaceSymbol,
            Context.Solution,
            cancellationToken);

        foreach (var referenced in references)
        {
            foreach (var location in referenced.Locations)
            {
                if (location.Document != null)
                    documentIds.Add(location.Document.Id);
            }
        }

        return documentIds;
    }

    private static IEnumerable<INamespaceSymbol> EnumerateSelfAndDescendants(INamespaceSymbol symbol)
    {
        yield return symbol;
        foreach (var child in symbol.GetNamespaceMembers())
        {
            foreach (var descendant in EnumerateSelfAndDescendants(child))
                yield return descendant;
        }
    }

    private void ValidateChangedDocumentsAreEditable(Solution oldSolution, Solution newSolution)
    {
        foreach (var projectChange in newSolution.GetChanges(oldSolution).GetProjectChanges())
        {
            foreach (var documentId in projectChange.GetChangedDocuments())
            {
                var document = oldSolution.GetDocument(documentId);
                if (document != null)
                    DocumentEditableHelpers.ValidateDocumentIsEditable(document, Context.Workspace);
            }
        }
    }

    private static RefactoringResult CreatePreviewResult(
        Guid operationId,
        Solution oldSolution,
        Solution newSolution,
        string oldFullName,
        string newFullName,
        FolderMovePlan? folderPlan = null)
    {
        var pending = new List<PendingChange>();
        foreach (var projectChange in newSolution.GetChanges(oldSolution).GetProjectChanges())
        {
            foreach (var documentId in projectChange.GetChangedDocuments())
            {
                var document = oldSolution.GetDocument(documentId);
                pending.Add(new PendingChange
                {
                    File = document?.FilePath ?? document?.Name ?? "(unknown)",
                    ChangeType = ChangeKind.Modify,
                    Description = $"Rename namespace '{oldFullName}' to '{newFullName}'"
                });
            }
        }

        if (folderPlan != null)
        {
            foreach (var folder in folderPlan.Folders)
            {
                pending.Add(new PendingChange
                {
                    File = folder.SourceFolder,
                    ChangeType = ChangeKind.Delete,
                    Description = $"Move folder to match namespace '{newFullName}'"
                });
                pending.Add(new PendingChange
                {
                    File = folder.DestinationFolder,
                    ChangeType = ChangeKind.Create,
                    Description = $"Move '{folder.SourceFolder}' to '{folder.DestinationFolder}'"
                });
            }

            foreach (var projectPath in folderPlan.ProjectTexts.Keys)
            {
                pending.Add(new PendingChange
                {
                    File = projectPath,
                    ChangeType = ChangeKind.Modify,
                    Description = "Update explicit Compile items to the moved folder"
                });
            }
        }

        if (pending.Count == 0)
        {
            pending.Add(new PendingChange
            {
                File = "(solution)",
                ChangeType = ChangeKind.Modify,
                Description = $"Rename namespace '{oldFullName}' to '{newFullName}'"
            });
        }

        return RefactoringResult.PreviewResult(operationId, pending);
    }

    private static Contracts.Models.SymbolInfo CreateSymbolInfo(
        INamespaceSymbol symbol,
        string oldFullName,
        string newFullName,
        string? sourceFile)
    {
        var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
        FileLinePositionSpan? lineSpan = null;
        if (location is { IsInSource: true })
        {
            try
            {
                lineSpan = location.GetLineSpan();
            }
            catch (InvalidOperationException)
            {
                // Location can be invalid after some workspace states.
            }
        }

        SymbolLocation? previous = null;
        SymbolLocation? next = null;
        if (sourceFile != null && lineSpan.HasValue)
        {
            previous = new SymbolLocation
            {
                File = sourceFile,
                Line = lineSpan.Value.StartLinePosition.Line + 1,
                Column = lineSpan.Value.StartLinePosition.Character + 1
            };
            next = new SymbolLocation
            {
                File = sourceFile,
                Line = previous.Line,
                Column = previous.Column
            };
        }

        return new Contracts.Models.SymbolInfo
        {
            Name = GetLastSegment(newFullName),
            FullyQualifiedName = newFullName,
            Kind = Contracts.Enums.SymbolKind.Namespace,
            PreviousLocation = previous,
            NewLocation = next,
            PreviousNamespace = oldFullName,
            NewNamespace = newFullName
        };
    }

    /// <summary>
    /// Finds a directory whose trailing segments equal the namespace parts
    /// by walking from <paramref name="filePath"/>'s directory toward the root.
    /// When <paramref name="stopAtDirectory"/> is set, that directory and its
    /// ancestors are not considered (so the project root is never a match).
    /// </summary>
    internal static string? TryFindMatchingFolder(
        string filePath,
        string namespaceName,
        string? stopAtDirectory = null)
    {
        var parts = SplitNamespace(namespaceName);
        if (parts.Length == 0)
            return null;

        var stop = string.IsNullOrWhiteSpace(stopAtDirectory)
            ? null
            : PathResolver.NormalizePath(stopAtDirectory);

        var directory = Path.GetDirectoryName(PathResolver.NormalizePath(filePath));
        while (!string.IsNullOrEmpty(directory))
        {
            var normalized = PathResolver.NormalizePath(directory);
            if (stop != null && string.Equals(normalized, stop, StringComparison.OrdinalIgnoreCase))
                break;

            if (DirectoryTrailingSegmentsMatch(directory, parts))
                return normalized;

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    /// <summary>
    /// True when the last <paramref name="namespaceParts"/>.Length segments of
    /// <paramref name="directory"/> equal those identifiers.
    /// </summary>
    internal static bool DirectoryTrailingSegmentsMatch(string directory, IReadOnlyList<string> namespaceParts)
    {
        var current = PathResolver.NormalizePath(directory);
        for (var i = namespaceParts.Count - 1; i >= 0; i--)
        {
            var segment = Path.GetFileName(current);
            if (string.IsNullOrEmpty(segment))
                return false;
            if (!string.Equals(segment, namespaceParts[i], StringComparison.OrdinalIgnoreCase))
                return false;

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent))
                return false;
            current = parent;
        }

        return true;
    }

    /// <summary>
    /// Replaces the trailing namespace segments of <paramref name="sourceFolder"/>
    /// with the parts of <paramref name="newNamespace"/>.
    /// </summary>
    internal static string GetDestinationFolder(string sourceFolder, string oldNamespace, string newNamespace)
    {
        var oldParts = SplitNamespace(oldNamespace);
        var current = PathResolver.NormalizePath(sourceFolder);
        for (var i = 0; i < oldParts.Length; i++)
        {
            current = Path.GetDirectoryName(current)
                ?? throw new RefactoringException(
                    ErrorCodes.FolderDoesNotMatchNamespace,
                    $"Folder path '{sourceFolder}' does not correspond to namespace '{oldNamespace}'.");
        }

        var newParts = SplitNamespace(newNamespace);
        return PathResolver.NormalizePath(Path.Combine(new[] { current }.Concat(newParts).ToArray()));
    }

    /// <summary>
    /// Maps a path under <paramref name="sourceFolder"/> onto <paramref name="destFolder"/>.
    /// </summary>
    internal static string RemapPathUnderFolder(string path, string sourceFolder, string destFolder)
    {
        var normalized = PathResolver.NormalizePath(path);
        var sourceNorm = PathResolver.NormalizePath(sourceFolder);
        if (string.Equals(normalized, sourceNorm, StringComparison.OrdinalIgnoreCase))
            return PathResolver.NormalizePath(destFolder);

        var prefix = sourceNorm.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return normalized;

        return PathResolver.NormalizePath(Path.Combine(destFolder, normalized[prefix.Length..]));
    }

    /// <summary>
    /// True when both paths identify the same existing directory, including
    /// case-only differences on a case-insensitive volume.
    /// </summary>
    internal static bool ReferToSameDirectory(string left, string right)
    {
        var leftFull = PathResolver.NormalizePath(left);
        var rightFull = PathResolver.NormalizePath(right);
        if (string.Equals(leftFull, rightFull, StringComparison.Ordinal))
            return true;

        if (!string.Equals(leftFull, rightFull, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Directory.Exists(leftFull) || !Directory.Exists(rightFull))
            return false;

        var parent = Path.GetDirectoryName(leftFull);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            return OperatingSystem.IsWindows();

        var name = Path.GetFileName(leftFull);
        var distinctMatches = Directory.EnumerateDirectories(parent)
            .Select(Path.GetFileName)
            .Where(n => n != null && string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .Count();
        return distinctMatches == 1;
    }

    /// <summary>
    /// True when <paramref name="destFolder"/> exists as a different directory
    /// than <paramref name="sourceFolder"/>.
    /// </summary>
    internal static bool IsDestinationOccupiedByDifferentDirectory(string sourceFolder, string destFolder)
    {
        if (!Directory.Exists(destFolder))
            return false;
        return !ReferToSameDirectory(sourceFolder, destFolder);
    }

    /// <summary>
    /// True when <paramref name="destFolder"/> is a strict descendant of
    /// <paramref name="sourceFolder"/> (moving the folder into itself).
    /// </summary>
    internal static bool IsDestinationNestedInSource(string sourceFolder, string destFolder)
    {
        var sourceNorm = PathResolver.NormalizePath(sourceFolder);
        var destNorm = PathResolver.NormalizePath(destFolder);
        if (string.Equals(sourceNorm, destNorm, StringComparison.OrdinalIgnoreCase))
            return false;
        return IsUnderOrEqual(destNorm, sourceNorm);
    }

    /// <summary>
    /// True when <paramref name="spec"/> is an MSBuild glob (<c>*</c> or <c>?</c>).
    /// </summary>
    internal static bool ContainsMsBuildGlob(string spec) =>
        spec.Contains('*') || spec.Contains('?');

    /// <summary>
    /// Directory prefix of a compile item before the first wildcard, or the
    /// full spec when it is a literal path.
    /// </summary>
    internal static string GetGlobDirectoryPrefix(string spec)
    {
        var trimmed = spec.Trim();
        var globIndex = trimmed.IndexOfAny(['*', '?']);
        if (globIndex < 0)
            return trimmed.TrimEnd('/', '\\');

        var before = trimmed[..globIndex];
        var lastSep = Math.Max(before.LastIndexOf('/'), before.LastIndexOf('\\'));
        return lastSep < 0 ? string.Empty : before[..lastSep];
    }

    /// <summary>
    /// Moves <paramref name="sourceFolder"/> to <paramref name="destFolder"/>.
    /// Case-only renames go through a temporary name so case-insensitive
    /// volumes actually change the on-disk casing.
    /// </summary>
    internal static void MoveFolder(string sourceFolder, string destFolder)
    {
        if (RenameFileToMatchTypeOperation.PathsDifferOnlyByCase(sourceFolder, destFolder))
        {
            var parent = Path.GetDirectoryName(sourceFolder)
                ?? throw new RefactoringException(ErrorCodes.InvalidSourcePath, "Folder has no parent directory.");
            string tempPath;
            do
            {
                tempPath = Path.Combine(parent, ".roslynmcp_rename_" + Guid.NewGuid().ToString("N"));
            } while (Directory.Exists(tempPath));

            Directory.Move(sourceFolder, tempPath);
            try
            {
                Directory.Move(tempPath, destFolder);
            }
            catch
            {
                if (Directory.Exists(tempPath) && !Directory.Exists(sourceFolder))
                    Directory.Move(tempPath, sourceFolder);
                throw;
            }

            return;
        }

        var destParent = Path.GetDirectoryName(destFolder);
        if (!string.IsNullOrEmpty(destParent) && !Directory.Exists(destParent))
            Directory.CreateDirectory(destParent);

        Directory.Move(sourceFolder, destFolder);
    }

    /// <summary>
    /// Rewrites explicit <c>Compile Include</c>/<c>Update</c> items that point at
    /// moved files so they point at the destination paths. Wildcard and
    /// semicolon lists are rewritten at the folder-pattern level, or rejected
    /// when they would drop sources after the move.
    /// </summary>
    internal static string UpdateExplicitCompileItemsForMoves(
        string projectXml,
        string projectDirectory,
        IReadOnlyList<(string SourceFile, string NewFilePath)> moves,
        IReadOnlyList<(string SourceFolder, string DestinationFolder)>? folderMoves = null)
    {
        if (moves.Count == 0 && (folderMoves == null || folderMoves.Count == 0))
            return projectXml;

        XDocument document;
        try
        {
            document = XDocument.Parse(projectXml, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }
        catch (System.Xml.XmlException)
        {
            return projectXml;
        }

        var ns = document.Root?.Name.Namespace ?? XNamespace.None;
        var changed = false;
        var folders = folderMoves ?? [];

        foreach (var compile in document.Descendants(ns + "Compile").ToList())
        {
            changed |= TryRewriteMovedProjectItemAttribute(compile, "Include", projectDirectory, moves, folders);
            changed |= TryRewriteMovedProjectItemAttribute(compile, "Update", projectDirectory, moves, folders);
        }

        if (!changed)
            return projectXml;

        return ProjectXmlHelpers.SerializeProjectXml(document, projectXml);
    }

    /// <summary>
    /// Rewrites a compile item spec (literal, glob, or semicolon list) for
    /// folder moves. Throws <see cref="ErrorCodes.UnsupportedCompileItem"/>
    /// when a pattern would cover moved files but cannot be remapped.
    /// </summary>
    internal static string RewriteCompileItemSpec(
        string spec,
        string projectDirectory,
        IReadOnlyList<(string SourceFolder, string DestinationFolder)> folderMoves)
    {
        if (spec.Contains(';'))
        {
            var parts = spec.Split(';');
            for (var i = 0; i < parts.Length; i++)
                parts[i] = RewriteSingleCompileItemSpec(parts[i], projectDirectory, folderMoves);
            return string.Join(';', parts);
        }

        return RewriteSingleCompileItemSpec(spec, projectDirectory, folderMoves);
    }

    /// <summary>
    /// Builds a project-item path for <paramref name="newFilePath"/> that keeps
    /// the rootedness and separator style of <paramref name="includeOrUpdate"/>.
    /// </summary>
    internal static string RewriteProjectItemToTarget(
        string includeOrUpdate,
        string projectDirectory,
        string newFilePath)
    {
        var trimmed = includeOrUpdate.Trim();
        var separator = trimmed.Contains('\\') && !trimmed.Contains('/')
            ? '\\'
            : trimmed.Contains('/') && !trimmed.Contains('\\')
                ? '/'
                : Path.DirectorySeparatorChar;

        var native = trimmed
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var replacement = Path.IsPathRooted(native)
            ? PathResolver.NormalizePath(newFilePath)
            : Path.GetRelativePath(projectDirectory, PathResolver.NormalizePath(newFilePath));

        return replacement
            .Replace(Path.DirectorySeparatorChar, separator)
            .Replace(Path.AltDirectorySeparatorChar, separator);
    }

    private FolderMovePlan PlanFolderMoves(
        Document sourceDocument,
        string oldFullName,
        string newFullName,
        Solution solution,
        Microsoft.CodeAnalysis.Workspace workspace)
    {
        if (string.IsNullOrWhiteSpace(sourceDocument.FilePath) || !File.Exists(sourceDocument.FilePath))
        {
            throw new RefactoringException(
                ErrorCodes.SourceFileNotFound,
                $"Source file not found: {sourceDocument.FilePath}");
        }

        var sourceProjectDirectory = Path.GetDirectoryName(sourceDocument.Project.FilePath);
        var sourceFolder = TryFindMatchingFolder(sourceDocument.FilePath, oldFullName, sourceProjectDirectory);
        if (sourceFolder == null)
        {
            var unconstrained = TryFindMatchingFolder(sourceDocument.FilePath, oldFullName);
            if (unconstrained != null && ProjectFileIsUnderFolder(unconstrained, solution))
            {
                throw new RefactoringException(
                    ErrorCodes.FolderContainsProjectFile,
                    $"Cannot move folder '{unconstrained}' because it contains a project file.");
            }

            throw new RefactoringException(
                ErrorCodes.FolderDoesNotMatchNamespace,
                $"Folder path '{Path.GetDirectoryName(sourceDocument.FilePath)}' does not correspond to namespace '{oldFullName}'.");
        }

        if (!workspace.CanApplyChange(ApplyChangesKind.ChangeDocument) &&
            !workspace.CanApplyChange(ApplyChangesKind.ChangeDocumentInfo))
        {
            throw new RefactoringException(
                ErrorCodes.DocumentNotEditable,
                $"Project '{sourceDocument.Project.Name}' is not editable (workspace cannot apply document path changes).");
        }

        var matchingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            sourceFolder
        };

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (string.IsNullOrWhiteSpace(document.FilePath))
                    continue;

                var projectDirectory = Path.GetDirectoryName(document.Project.FilePath);
                var folder = TryFindMatchingFolder(document.FilePath, oldFullName, projectDirectory);
                if (folder != null)
                    matchingFolders.Add(PathResolver.NormalizePath(folder));
            }
        }

        var folderMoves = SelectRootFolders(matchingFolders)
            .Select(folder => new FolderMove(folder, GetDestinationFolder(folder, oldFullName, newFullName)))
            .ToList();

        foreach (var folder in folderMoves)
        {
            if (ProjectFileIsUnderFolder(folder.SourceFolder, solution))
            {
                throw new RefactoringException(
                    ErrorCodes.FolderContainsProjectFile,
                    $"Cannot move folder '{folder.SourceFolder}' because it contains a project file.");
            }

            if (IsDestinationNestedInSource(folder.SourceFolder, folder.DestinationFolder))
            {
                throw new RefactoringException(
                    ErrorCodes.DestinationNestedInSource,
                    $"Destination folder '{folder.DestinationFolder}' is nested inside the source folder '{folder.SourceFolder}'.");
            }

            if (IsDestinationOccupiedByDifferentDirectory(folder.SourceFolder, folder.DestinationFolder))
            {
                throw new RefactoringException(
                    ErrorCodes.DestinationFolderExists,
                    $"Destination folder already exists: {folder.DestinationFolder}");
            }
        }

        var fileMoves = new List<FileMove>();
        var destToSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in folderMoves)
        {
            if (!Directory.Exists(folder.SourceFolder))
            {
                throw new RefactoringException(
                    ErrorCodes.SourceFileNotFound,
                    $"Source file not found: {folder.SourceFolder}");
            }

            foreach (var file in Directory.GetFiles(folder.SourceFolder, "*", SearchOption.AllDirectories))
            {
                var destFile = RemapPathUnderFolder(file, folder.SourceFolder, folder.DestinationFolder);
                if (RenameFileToMatchTypeOperation.IsDestinationOccupiedByDifferentFile(file, destFile))
                {
                    throw new RefactoringException(
                        ErrorCodes.TargetFileExists,
                        $"Destination file already exists: {destFile}");
                }

                if (destToSource.TryGetValue(destFile, out var other)
                    && !RenameFileToMatchTypeOperation.ReferToSameFile(other, file))
                {
                    throw new RefactoringException(
                        ErrorCodes.TargetFileExists,
                        $"File name collision after move: {destFile}");
                }

                destToSource[destFile] = file;
                fileMoves.Add(new FileMove(PathResolver.NormalizePath(file), destFile));
            }
        }

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (string.IsNullOrWhiteSpace(document.FilePath))
                    continue;
                if (!TryRemapDocumentPath(document.FilePath, folderMoves, out _))
                    continue;

                if (!File.Exists(document.FilePath))
                {
                    throw new RefactoringException(
                        ErrorCodes.SourceFileNotFound,
                        $"Source file not found: {document.FilePath}");
                }

                DocumentEditableHelpers.ValidateDocumentIsEditable(document, workspace);
            }
        }

        var projectTexts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var compileMoves = fileMoves
            .Select(file => (file.SourceFile, file.DestinationFile))
            .ToList();

        foreach (var project in solution.Projects)
        {
            if (string.IsNullOrWhiteSpace(project.FilePath) || !File.Exists(project.FilePath))
                continue;

            var projectDirectory = Path.GetDirectoryName(project.FilePath);
            if (string.IsNullOrEmpty(projectDirectory))
                continue;

            var original = File.ReadAllText(project.FilePath);
            var folderPairs = folderMoves
                .Select(folder => (folder.SourceFolder, folder.DestinationFolder))
                .ToList();
            var updated = UpdateExplicitCompileItemsForMoves(original, projectDirectory, compileMoves, folderPairs);
            if (string.Equals(original, updated, StringComparison.Ordinal))
                continue;

            if (new FileInfo(project.FilePath).IsReadOnly)
            {
                throw new RefactoringException(
                    ErrorCodes.DocumentNotEditable,
                    $"Project '{project.Name}' is not editable.");
            }

            projectTexts[project.FilePath] = updated;
        }

        return new FolderMovePlan
        {
            Folders = folderMoves,
            Files = fileMoves,
            ProjectTexts = projectTexts
        };
    }

    private static List<string> SelectRootFolders(IEnumerable<string> folders)
    {
        var list = folders.Select(PathResolver.NormalizePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list
            .Where(folder => !list.Any(other =>
                !string.Equals(other, folder, StringComparison.OrdinalIgnoreCase)
                && IsUnderOrEqual(folder, other)))
            .ToList();
    }

    private static bool IsUnderOrEqual(string path, string folder)
    {
        var pathNorm = PathResolver.NormalizePath(path);
        var folderNorm = PathResolver.NormalizePath(folder);
        if (string.Equals(pathNorm, folderNorm, StringComparison.OrdinalIgnoreCase))
            return true;

        var prefix = folderNorm.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return pathNorm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryRemapDocumentPath(string path, IReadOnlyList<FolderMove> folders, out string remapped)
    {
        foreach (var folder in folders)
        {
            if (!IsUnderOrEqual(path, folder.SourceFolder))
                continue;

            remapped = RemapPathUnderFolder(path, folder.SourceFolder, folder.DestinationFolder);
            return true;
        }

        remapped = path;
        return false;
    }

    private static string RemapCommittedPath(string path, FolderMovePlan plan) =>
        TryRemapDocumentPath(path, plan.Folders, out var remapped) ? remapped : path;

    private static void ApplyFolderMoves(FolderMovePlan plan)
    {
        try
        {
            foreach (var folder in plan.Folders)
                MoveFolder(folder.SourceFolder, folder.DestinationFolder);
        }
        catch (IOException ex)
        {
            throw new RefactoringException(
                ErrorCodes.FilesystemError,
                $"Failed to move folder: {ex.Message}",
                ex);
        }
    }

    private static Solution ApplyDocumentPathUpdates(Solution solution, FolderMovePlan plan)
    {
        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (string.IsNullOrWhiteSpace(document.FilePath))
                    continue;
                if (!TryRemapDocumentPath(document.FilePath, plan.Folders, out var newPath))
                    continue;
                if (string.Equals(PathResolver.NormalizePath(document.FilePath), newPath, StringComparison.Ordinal))
                    continue;

                solution = solution.WithDocumentFilePath(document.Id, newPath);
            }
        }

        return solution;
    }

    private static void WriteProjectUpdates(FolderMovePlan plan) =>
        WriteProjectUpdates(plan.ProjectTexts);

    private static void WriteProjectUpdates(IReadOnlyDictionary<string, string> projectTexts)
    {
        foreach (var (projectPath, text) in projectTexts)
        {
            try
            {
                TextFileEncoding.WriteAllText(projectPath, text);
            }
            catch (IOException ex)
            {
                throw new RefactoringException(
                    ErrorCodes.FilesystemError,
                    $"Failed to update project file: {ex.Message}",
                    ex);
            }
        }
    }

    private static bool ProjectFileIsUnderFolder(string folder, Solution solution)
    {
        foreach (var project in solution.Projects)
        {
            if (string.IsNullOrWhiteSpace(project.FilePath))
                continue;
            if (IsUnderOrEqual(project.FilePath, folder))
                return true;
        }

        return false;
    }

    private static string RewriteSingleCompileItemSpec(
        string spec,
        string projectDirectory,
        IReadOnlyList<(string SourceFolder, string DestinationFolder)> folderMoves)
    {
        if (!ContainsMsBuildGlob(spec))
            return spec;

        var prefix = GetGlobDirectoryPrefix(spec);
        string resolvedPrefix;
        try
        {
            resolvedPrefix = string.IsNullOrEmpty(prefix)
                ? PathResolver.NormalizePath(projectDirectory)
                : ResolveProjectItemPath(projectDirectory, prefix);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new RefactoringException(
                ErrorCodes.UnsupportedCompileItem,
                $"Explicit Compile item '{spec}' cannot be updated for the folder move.");
        }

        foreach (var (sourceFolder, destinationFolder) in folderMoves)
        {
            if (IsUnderOrEqual(resolvedPrefix, sourceFolder))
                return ReplaceGlobDirectoryPrefix(spec, prefix, projectDirectory, sourceFolder, destinationFolder);

            if (IsUnderOrEqual(sourceFolder, resolvedPrefix) && !IsUnderOrEqual(destinationFolder, resolvedPrefix))
            {
                throw new RefactoringException(
                    ErrorCodes.UnsupportedCompileItem,
                    $"Explicit Compile item '{spec}' cannot be updated for the folder move.");
            }
        }

        return spec;
    }

    private static string ReplaceGlobDirectoryPrefix(
        string spec,
        string oldPrefix,
        string projectDirectory,
        string sourceFolder,
        string destinationFolder)
    {
        var resolvedOld = string.IsNullOrEmpty(oldPrefix)
            ? PathResolver.NormalizePath(projectDirectory)
            : ResolveProjectItemPath(projectDirectory, oldPrefix);
        var resolvedNew = RemapPathUnderFolder(resolvedOld, sourceFolder, destinationFolder);
        var dummyName = "dummy.cs";
        var dummyOld = string.IsNullOrEmpty(oldPrefix)
            ? dummyName
            : oldPrefix.TrimEnd('/', '\\') + (oldPrefix.Contains('\\') && !oldPrefix.Contains('/') ? '\\' : '/') + dummyName;
        var rewrittenDummy = RewriteProjectItemToTarget(
            dummyOld,
            projectDirectory,
            Path.Combine(resolvedNew, dummyName));
        var newPrefix = rewrittenDummy.EndsWith(dummyName, StringComparison.Ordinal)
            ? rewrittenDummy[..^dummyName.Length].TrimEnd('/', '\\')
            : rewrittenDummy;
        return newPrefix + spec[oldPrefix.Length..];
    }

    private static string ResolveProjectItemPath(string projectDirectory, string includeOrUpdate)
    {
        var withNativeSeps = includeOrUpdate.Trim()
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(withNativeSeps)
            ? PathResolver.NormalizePath(withNativeSeps)
            : PathResolver.NormalizePath(Path.Combine(projectDirectory, withNativeSeps));
    }

    private static bool TryRewriteMovedProjectItemAttribute(
        XElement compile,
        string attributeName,
        string projectDirectory,
        IReadOnlyList<(string SourceFile, string NewFilePath)> moves,
        IReadOnlyList<(string SourceFolder, string DestinationFolder)> folderMoves)
    {
        var attribute = compile.Attribute(attributeName);
        if (attribute == null)
            return false;

        if (attribute.Value.Contains(';') || ContainsMsBuildGlob(attribute.Value))
        {
            var rewrittenGlob = RewriteCompileItemSpec(attribute.Value, projectDirectory, folderMoves);
            if (string.Equals(attribute.Value, rewrittenGlob, StringComparison.Ordinal))
                return false;

            attribute.Value = rewrittenGlob;
            return true;
        }

        foreach (var (sourceFile, newFilePath) in moves)
        {
            if (!RenameFileToMatchTypeOperation.ProjectItemRefersToFile(projectDirectory, attribute.Value, sourceFile))
                continue;

            var rewritten = RewriteProjectItemToTarget(attribute.Value, projectDirectory, newFilePath);
            if (string.Equals(attribute.Value, rewritten, StringComparison.Ordinal))
                return false;

            attribute.Value = rewritten;
            return true;
        }

        return false;
    }

    private sealed record FolderMove(string SourceFolder, string DestinationFolder);

    private sealed record FileMove(string SourceFile, string DestinationFile);

    private sealed class FolderMovePlan
    {
        public required IReadOnlyList<FolderMove> Folders { get; init; }
        public required IReadOnlyList<FileMove> Files { get; init; }
        public required IReadOnlyDictionary<string, string> ProjectTexts { get; init; }
    }

    private sealed class NamespaceNameRewriter : CSharpSyntaxRewriter
    {
        private readonly SemanticModel _semanticModel;
        private readonly INamespaceSymbol _target;
        private readonly string _oldFullName;
        private readonly string _newFullName;

        public NamespaceNameRewriter(
            SemanticModel semanticModel,
            INamespaceSymbol target,
            string oldFullName,
            string newFullName)
        {
            _semanticModel = semanticModel;
            _target = target;
            _oldFullName = oldFullName;
            _newFullName = newFullName;
        }

        public override SyntaxNode? VisitFileScopedNamespaceDeclaration(FileScopedNamespaceDeclarationSyntax node)
        {
            var writeName = TryGetDeclarationWriteName(node);
            var members = VisitList(node.Members);
            if (writeName != null)
                node = node.WithName(SyntaxFactory.ParseName(writeName).WithTriviaFrom(node.Name));
            return node.WithMembers(members);
        }

        public override SyntaxNode? VisitNamespaceDeclaration(NamespaceDeclarationSyntax node)
        {
            var writeName = TryGetDeclarationWriteName(node);
            var members = VisitList(node.Members);
            var usings = VisitList(node.Usings);
            var externs = VisitList(node.Externs);
            if (writeName != null)
                node = node.WithName(SyntaxFactory.ParseName(writeName).WithTriviaFrom(node.Name));
            return node.WithMembers(members).WithUsings(usings).WithExterns(externs);
        }

        public override SyntaxNode? VisitUsingDirective(UsingDirectiveSyntax node)
        {
            if (node.Name == null)
                return base.VisitUsingDirective(node);

            var symbol = _semanticModel.GetSymbolInfo(node.Name).Symbol as INamespaceSymbol;
            if (IsTargetOrDescendant(symbol))
            {
                var rewritten = RewriteFullName(GetFullName(symbol!), _oldFullName, _newFullName);
                return node.WithName(SyntaxFactory.ParseName(rewritten).WithTriviaFrom(node.Name));
            }

            return base.VisitUsingDirective(node);
        }

        public override SyntaxNode? VisitQualifiedName(QualifiedNameSyntax node)
        {
            if (node.Parent is BaseNamespaceDeclarationSyntax or UsingDirectiveSyntax)
                return node;

            // Rewrite the containing qualified name. A dotted replacement must
            // never be substituted into Right (a SimpleNameSyntax slot).
            if (TryRewriteReferencedName(node) is { } rewritten)
                return rewritten;

            return base.VisitQualifiedName(node);
        }

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            if (TryRewriteReferencedName(node) is { } rewritten)
                return rewritten;

            return base.VisitMemberAccessExpression(node);
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            if (node.Parent is QualifiedNameSyntax or MemberAccessExpressionSyntax)
                return node;
            if (node.Parent is BaseNamespaceDeclarationSyntax or UsingDirectiveSyntax)
                return node;

            var symbol = GetReferencedSymbol(node);
            if (symbol is INamespaceSymbol nsSymbol && SymbolEqualityComparer.Default.Equals(nsSymbol, _target))
            {
                var replacement = SyntaxFactory.ParseName(_newFullName);
                // IdentifierName is a SimpleName slot: only a single identifier fits.
                if (replacement is SimpleNameSyntax simple)
                    return simple.WithTriviaFrom(node);
                return node;
            }

            return base.VisitIdentifierName(node);
        }

        /// <summary>
        /// Replaces the namespace prefix of a qualified type or namespace name.
        /// Uses the bound symbol's containing namespace because intermediate
        /// name nodes often have no <see cref="INamespaceSymbol"/> of their own.
        /// </summary>
        private NameSyntax? TryRewriteReferencedName(ExpressionSyntax node)
        {
            var symbol = GetReferencedSymbol(node);
            var ns = symbol as INamespaceSymbol ?? symbol?.ContainingNamespace;
            if (!IsTargetOrDescendant(ns))
                return null;

            var written = GetDottedNameText(node);
            var rewritten = RewriteFullName(written, _oldFullName, _newFullName);
            if (string.Equals(rewritten, written, StringComparison.Ordinal))
            {
                if (symbol is not INamespaceSymbol onlyNs)
                    return null;

                rewritten = RewriteFullName(GetFullName(onlyNs), _oldFullName, _newFullName);
                if (string.Equals(rewritten, GetFullName(onlyNs), StringComparison.Ordinal))
                    return null;
            }

            return SyntaxFactory.ParseName(rewritten).WithTriviaFrom(node);
        }

        private ISymbol? GetReferencedSymbol(SyntaxNode node)
        {
            var info = _semanticModel.GetSymbolInfo(node);
            if (info.Symbol != null)
                return info.Symbol;
            if (info.CandidateSymbols.Length > 0)
                return info.CandidateSymbols[0];

            var type = _semanticModel.GetTypeInfo(node).Type;
            if (type is { SpecialType: not SpecialType.System_Void } and not IErrorTypeSymbol)
                return type;

            return _semanticModel.GetDeclaredSymbol(node);
        }

        private static string GetDottedNameText(ExpressionSyntax node) =>
            string.Join(".", node.ToString().Split('.', StringSplitOptions.TrimEntries));

        private string? TryGetDeclarationWriteName(BaseNamespaceDeclarationSyntax node)
        {
            if (_semanticModel.GetDeclaredSymbol(node) is not INamespaceSymbol declared)
                return null;

            var declaredFull = GetFullName(declared);
            string newFull;
            if (IsTargetOrDescendant(declared))
                newFull = RewriteFullName(declaredFull, _oldFullName, _newFullName);
            else if (IsPrefixOfNamespace(declaredFull, _oldFullName))
                newFull = GetCorrespondingPrefix(_oldFullName, _newFullName, declaredFull);
            else
                return null;

            var enclosing = node.Parent as BaseNamespaceDeclarationSyntax;
            var enclosingNew = GetEnclosingNewFullName(enclosing);
            return GetRelativeNamespaceName(newFull, enclosingNew);
        }

        private string GetEnclosingNewFullName(BaseNamespaceDeclarationSyntax? enclosing)
        {
            if (enclosing == null)
                return string.Empty;

            if (_semanticModel.GetDeclaredSymbol(enclosing) is not INamespaceSymbol declared)
                return string.Empty;

            var declaredFull = GetFullName(declared);
            if (IsTargetOrDescendant(declared))
                return RewriteFullName(declaredFull, _oldFullName, _newFullName);
            if (IsPrefixOfNamespace(declaredFull, _oldFullName))
                return GetCorrespondingPrefix(_oldFullName, _newFullName, declaredFull);
            return declaredFull;
        }

        private bool IsTargetOrDescendant(INamespaceSymbol? symbol)
        {
            if (symbol == null || symbol.IsGlobalNamespace)
                return false;

            var full = GetFullName(symbol);
            if (string.Equals(full, _oldFullName, StringComparison.Ordinal)
                || IsPrefixOfNamespace(_oldFullName, full))
            {
                return true;
            }

            for (var current = symbol; current is { IsGlobalNamespace: false }; current = current.ContainingNamespace)
            {
                if (SymbolEqualityComparer.Default.Equals(current, _target))
                    return true;
            }

            return false;
        }
    }
}
