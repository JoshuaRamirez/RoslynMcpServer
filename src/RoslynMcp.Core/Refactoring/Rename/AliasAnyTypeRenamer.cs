using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Core.Refactoring.Utilities;

namespace RoslynMcp.Core.Refactoring.Rename;

/// <summary>
/// Renames a C# 12 "alias any type" using alias (#3317). <c>Renamer.RenameSymbolAsync</c> finds the
/// uses of an alias through the aliased type's references, which does not work when the target is a
/// tuple, array, pointer, function pointer, <c>dynamic</c> or nullable value type: a tuple alias only
/// had its directive renamed (every use then failed with CS0246) and an array alias was a silent
/// no-op reported as success. This pass rewrites the alias identifier in its using directive and
/// every identifier whose <c>SemanticModel.GetAliasInfo</c>
/// is that alias, across the solution (so <c>global using</c> and namespace-block aliases are covered).
/// Aliases of named types and namespaces keep going through <c>Renamer</c>.
/// </summary>
internal static class AliasAnyTypeRenamer
{
    /// <summary>
    /// True when <paramref name="symbol"/> is a using alias whose target <c>Renamer</c> cannot follow.
    /// </summary>
    internal static bool AppliesTo(ISymbol symbol) =>
        symbol is IAliasSymbol { Target: { } target } &&
        target switch
        {
            IArrayTypeSymbol or IPointerTypeSymbol or IFunctionPointerTypeSymbol or IDynamicTypeSymbol => true,
            INamedTypeSymbol named => named.IsTupleType || named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T,
            _ => false
        };

    /// <summary>
    /// Returns <paramref name="solution"/> with the alias and its uses renamed, plus the number of
    /// use sites rewritten (the directive excluded).
    /// </summary>
    internal static async Task<(Solution Solution, int ReferencesUpdated)> RenameAsync(
        Solution solution,
        IAliasSymbol alias,
        string newName,
        CancellationToken cancellationToken)
    {
        var declaration = alias.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax(cancellationToken))
            .OfType<UsingDirectiveSyntax>()
            .FirstOrDefault(directive => directive.Alias != null)
            ?? throw new RefactoringException(
                ErrorCodes.SymbolNotFound,
                $"Could not find the using directive that declares alias '{alias.Name}'.");

        var declarationPath = declaration.SyntaxTree.FilePath;
        var declarationSpan = declaration.Alias!.Name.Span;
        var replacement = SyntaxGenerationHelper.EscapedIdentifier(
            SyntaxIdentifierValidation.NormalizeIdentifier(newName)).Text;
        var newBareName = SyntaxIdentifierValidation.NormalizeIdentifier(newName);

        var edits = new Dictionary<DocumentId, SortedDictionary<int, TextSpan>>();
        var referenceCount = 0;

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!document.SupportsSyntaxTree || document is SourceGeneratedDocument)
                    continue;

                var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (root == null)
                    continue;

                SemanticModel? model = null;
                foreach (var node in root.DescendantNodes(descendIntoTrivia: true))
                {
                    if (node is not UsingDirectiveSyntax && node is not IdentifierNameSyntax)
                        continue;

                    if (node is UsingDirectiveSyntax directive)
                    {
                        // The declaring directive (in every document that contains it, e.g. linked files).
                        if (directive.Alias != null &&
                            directive.SyntaxTree.FilePath == declarationPath &&
                            directive.Alias.Name.Span == declarationSpan)
                        {
                            AddEdit(edits, document.Id, directive.Alias.Name.Span);
                        }

                        continue;
                    }

                    var identifier = (IdentifierNameSyntax)node;
                    if (identifier.Identifier.ValueText != alias.Name)
                        continue;
                    if (identifier.Parent is UsingDirectiveSyntax { Alias.Name: var aliasName } && aliasName == identifier)
                        continue;

                    model ??= await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
                    if (model == null)
                        break;

                    IAliasSymbol? used;
                    try
                    {
                        used = model.GetAliasInfo(identifier, cancellationToken);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    if (used == null || !IsSameAlias(used, declarationPath, declarationSpan))
                        continue;

                    // A type, namespace or other alias already named newName visible at the use would
                    // capture or clash with the renamed alias.
                    if (model.LookupNamespacesAndTypes(identifier.SpanStart, name: newBareName).Length > 0)
                    {
                        throw new RefactoringException(
                            ErrorCodes.NameConflictScope,
                            $"Cannot rename '{alias.Name}' to '{newName}' because a type, namespace or alias with that name is already in scope at {Path.GetFileName(identifier.SyntaxTree.FilePath)}:{identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1}.");
                    }

                    if (AddEdit(edits, document.Id, identifier.Identifier.Span))
                        referenceCount++;
                }
            }
        }

        // Another alias already named newName in the declaring directive's scope. The scope of a
        // compilation-unit using (global or not) spans the whole project for global usings: a
        // `global using` in another file shares the compilation-unit scope (CS1537), while a using
        // inside a namespace (block or file-scoped) is a nested scope and never clashes with it.
        var declarationIsCompilationUnit = declaration.Parent is CompilationUnitSyntax;
        var declarationIsGlobal = declaration.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword);
        foreach (var other in await GetScopeAliasDirectivesAsync(solution, declaration, cancellationToken).ConfigureAwait(false))
        {
            if (other.Alias?.Name.Identifier.ValueText != newBareName)
                continue;

            var otherIsGlobal = other.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword);
            var sameContainer = other.SyntaxTree.FilePath == declaration.SyntaxTree.FilePath &&
                                    other.Parent?.Span == declaration.Parent?.Span;
            var sharesGlobalScope = declarationIsCompilationUnit &&
                                    other.Parent is CompilationUnitSyntax &&
                                    (declarationIsGlobal || otherIsGlobal);
            if (!sameContainer && !sharesGlobalScope)
                continue;

            throw new RefactoringException(
                ErrorCodes.NameConflictScope,
                $"Cannot rename '{alias.Name}' to '{newName}' because a using alias with that name already exists in the same scope{(other.SyntaxTree == declaration.SyntaxTree ? string.Empty : $" ({Path.GetFileName(other.SyntaxTree.FilePath)})")}.");
        }

        foreach (var (documentId, spans) in edits)
        {
            var document = solution.GetDocument(documentId)!;
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            var changes = spans.Values
                .Select(span => new TextChange(span, replacement))
                .ToList();
            solution = solution.WithDocumentText(documentId, text.WithChanges(changes));
        }

        return (solution, referenceCount);
    }

    /// <summary>
    /// Alias using directives that could share the declaring directive's scope: the sibling usings in
    /// its own container, plus, when the declaration is at compilation-unit level, every
    /// compilation-unit using alias in every document of the projects that contain it.
    /// The declaring directive itself is excluded.
    /// </summary>
    private static async Task<List<UsingDirectiveSyntax>> GetScopeAliasDirectivesAsync(
        Solution solution,
        UsingDirectiveSyntax declaration,
        CancellationToken cancellationToken)
    {
        var results = new List<UsingDirectiveSyntax>();

        if (declaration.Parent is CompilationUnitSyntax)
        {
            var projects = new List<Project>();
            foreach (var project in solution.Projects)
            {
                foreach (var document in project.Documents)
                {
                    if (!document.SupportsSyntaxTree)
                        continue;
                    var tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
                    if (tree == declaration.SyntaxTree)
                    {
                        projects.Add(project);
                        break;
                    }
                }
            }

            if (projects.Count == 0)
                projects.AddRange(solution.Projects);

            var seenTrees = new HashSet<SyntaxTree>();
            foreach (var project in projects)
            {
                foreach (var document in project.Documents)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!document.SupportsSyntaxTree)
                        continue;

                    var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                    if (root is not CompilationUnitSyntax unit || !seenTrees.Add(unit.SyntaxTree))
                        continue;

                    foreach (var directive in unit.Usings)
                    {
                        if (directive.Alias != null && !IsSameDirective(directive, declaration))
                            results.Add(directive);
                    }
                }
            }

            return results;
        }

        if (declaration.Parent is BaseNamespaceDeclarationSyntax ns)
        {
            results.AddRange(ns.Usings.Where(directive => directive.Alias != null && directive != declaration));
        }

        return results;
    }

    private static bool IsSameDirective(UsingDirectiveSyntax left, UsingDirectiveSyntax right) =>
        left == right ||
        (left.SyntaxTree.FilePath == right.SyntaxTree.FilePath && left.Span == right.Span);

    private static bool AddEdit(
        Dictionary<DocumentId, SortedDictionary<int, TextSpan>> edits,
        DocumentId documentId,
        TextSpan span)
    {
        if (!edits.TryGetValue(documentId, out var spans))
        {
            spans = new SortedDictionary<int, TextSpan>();
            edits[documentId] = spans;
        }

        return spans.TryAdd(span.Start, span);
    }

    private static bool IsSameAlias(IAliasSymbol used, string declarationPath, TextSpan declarationSpan) =>
        used.Locations.Any(location =>
            location.IsInSource &&
            location.SourceTree?.FilePath == declarationPath &&
            location.SourceSpan == declarationSpan);
}
