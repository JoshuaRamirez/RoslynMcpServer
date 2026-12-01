using Microsoft.CodeAnalysis;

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
}
