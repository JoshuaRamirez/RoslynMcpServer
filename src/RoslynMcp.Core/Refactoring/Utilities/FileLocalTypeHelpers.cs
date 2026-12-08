using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Core.FileSystem;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Shared file-local type walk for introduce_parameter (#3574) and
/// introduce_field (#2974). A type is file-local when it, an enclosing
/// type, an array/pointer element, a constructed type argument, or a
/// function-pointer parameter or return type is file-local. Roslyn reports
/// <see cref="INamedTypeSymbol.IsFileLocal"/> false on a nested type that
/// does not itself carry <c>file</c>, even when an enclosing type is
/// file-local; those nested types are still file-local (CS9051).
/// </summary>
internal static class FileLocalTypeHelpers
{
    /// <summary>
    /// True when <paramref name="type"/> or any enclosing type is file-local.
    /// </summary>
    internal static bool IsInFileLocalContainer(INamedTypeSymbol? type)
    {
        for (var current = type; current != null; current = current.ContainingType)
        {
            if (current.IsFileLocal)
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="type"/> is, is nested in, or nests a
    /// file-local type (arrays, pointers, function-pointer signatures, and
    /// constructed type arguments).
    /// </summary>
    internal static bool ContainsFileLocalType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            if (IsInFileLocalContainer(named))
                return true;

            foreach (var argument in named.TypeArguments)
            {
                if (ContainsFileLocalType(argument))
                    return true;
            }

            return false;
        }

        if (type is IArrayTypeSymbol array)
            return ContainsFileLocalType(array.ElementType);

        if (type is IPointerTypeSymbol pointer)
            return ContainsFileLocalType(pointer.PointedAtType);

        if (type is IFunctionPointerTypeSymbol functionPointer)
        {
            if (ContainsFileLocalType(functionPointer.Signature.ReturnType))
                return true;

            foreach (var parameter in functionPointer.Signature.Parameters)
            {
                if (ContainsFileLocalType(parameter.Type))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A display name for a file-local type reached from <paramref name="type"/>,
    /// or <c>null</c> when none is found.
    /// </summary>
    internal static string? FindFileLocalTypeName(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            if (IsInFileLocalContainer(named))
                return named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

            foreach (var argument in named.TypeArguments)
            {
                var found = FindFileLocalTypeName(argument);
                if (found != null)
                    return found;
            }

            return null;
        }

        if (type is IArrayTypeSymbol array)
            return FindFileLocalTypeName(array.ElementType);

        if (type is IPointerTypeSymbol pointer)
            return FindFileLocalTypeName(pointer.PointedAtType);

        if (type is IFunctionPointerTypeSymbol functionPointer)
        {
            var fromReturn = FindFileLocalTypeName(functionPointer.Signature.ReturnType);
            if (fromReturn != null)
                return fromReturn;

            foreach (var parameter in functionPointer.Signature.Parameters)
            {
                var found = FindFileLocalTypeName(parameter.Type);
                if (found != null)
                    return found;
            }
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="filePath"/> declares a file-local type with the same
    /// source name and arity in the namespace where a new top-level type for
    /// <paramref name="sourceType"/> would be placed. File-local types have mangled
    /// metadata names, so GetTypeByMetadataName misses them, yet a same-file top-level
    /// type of that name is CS9071 and an unqualified base-list reference in that file
    /// binds to the file-local type. Nested source types are excluded: the new type is
    /// nested beside them and shadows a top-level file-local type. #3323
    /// </summary>
    internal static async Task<bool> HasFileLocalTypeCollisionAsync(
        Solution solution,
        INamedTypeSymbol sourceType,
        string newTypeName,
        string? filePath,
        CancellationToken cancellationToken)
    {
        if (sourceType.ContainingType != null || string.IsNullOrWhiteSpace(filePath))
            return false;

        var name = SyntaxIdentifierValidation.NormalizeIdentifier(newTypeName);
        var arity = sourceType.Arity;
        var namespaceName = NamespaceKey(sourceType.ContainingNamespace);
        var wanted = PathResolver.GetPathComparisonKey(filePath);

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                if (!string.Equals(
                        PathResolver.GetPathComparisonKey(document.FilePath ?? string.Empty),
                        wanted,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                var root = await document.GetSyntaxRootAsync(cancellationToken);
                var model = await document.GetSemanticModelAsync(cancellationToken);
                if (root == null || model == null)
                    continue;

                foreach (var declaration in root.DescendantNodes().Where(IsTypeDeclaration))
                {
                    if (model.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol candidate ||
                        !candidate.IsFileLocal ||
                        candidate.ContainingType != null ||
                        candidate.Arity != arity ||
                        !string.Equals(candidate.Name, name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (string.Equals(NamespaceKey(candidate.ContainingNamespace), namespaceName, StringComparison.Ordinal))
                        return true;
                }
            }
        }

        return false;
    }

    private static bool IsTypeDeclaration(SyntaxNode node) =>
        node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax;


    private static string NamespaceKey(INamespaceSymbol? ns) =>
        ns == null || ns.IsGlobalNamespace ? string.Empty : ns.ToDisplayString();
}
