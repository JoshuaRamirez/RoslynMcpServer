using Microsoft.CodeAnalysis;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Shared named-type helpers used by Generate-family operations.
/// </summary>
internal static class NamedTypeHelpers
{
    /// <summary>
    /// Returns true when <paramref name="typeSymbol"/> has no base type, or
    /// when its base is <see cref="SpecialType.System_Object"/> or
    /// <see cref="SpecialType.System_ValueType"/>. Same body as the two
    /// GenerateEqualsHashCode / GenerateToString private copies.
    /// </summary>
    internal static bool IsObjectOrValueTypeBase(INamedTypeSymbol typeSymbol)
    {
        var baseType = typeSymbol.BaseType;
        return baseType == null
            || baseType.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType;
    }

    /// <summary>
    /// Returns true when <paramref name="type"/> is
    /// <see cref="SpecialType.System_Object"/> or
    /// <see cref="SpecialType.System_ValueType"/>. Same body as the two
    /// EqualityMemberCollector / GenerateConstructor private copies.
    /// Distinct from <see cref="IsObjectOrValueTypeBase"/>, which inspects BaseType.
    /// </summary>
    internal static bool IsObjectOrValueType(INamedTypeSymbol type) =>
        type.SpecialType is SpecialType.System_Object or SpecialType.System_ValueType;

    /// <summary>
    /// True when <paramref name="typeSymbol"/> has
    /// <c>System.Runtime.CompilerServices.InlineArrayAttribute</c>.
    /// Inline array structs must declare exactly one instance field (CS9169).
    /// </summary>
    internal static bool IsInlineArray(INamedTypeSymbol typeSymbol)
    {
        foreach (var attribute in typeSymbol.GetAttributes())
        {
            var attributeType = attribute.AttributeClass;
            if (attributeType is null)
                continue;

            if (attributeType.Name == "InlineArrayAttribute" &&
                attributeType.ContainingNamespace.ToDisplayString() == "System.Runtime.CompilerServices")
            {
                return true;
            }
        }

        return false;
    }
}
