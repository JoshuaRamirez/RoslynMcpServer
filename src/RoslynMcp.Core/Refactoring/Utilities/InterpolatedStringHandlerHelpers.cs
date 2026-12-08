using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Detects expressions that are conditionally evaluated because they sit in an
/// interpolation hole of an interpolated string lowered through an
/// <c>[InterpolatedStringHandler]</c> whose constructor has an
/// <c>out bool shouldAppend</c> parameter (#3319). Hoisting such a hole into a
/// local / field initializer makes it run unconditionally.
/// </summary>
internal static class InterpolatedStringHandlerHelpers
{
    public static bool IsInConditionallyEvaluatedInterpolationHole(SyntaxNode expression, SemanticModel semanticModel)
    {
        for (SyntaxNode? current = expression; current != null; current = current.Parent)
        {
            if (current is not InterpolationSyntax interpolation)
                continue;

            if (interpolation.Parent is not InterpolatedStringExpressionSyntax interpolatedString)
                continue;

            var convertedType = semanticModel.GetTypeInfo(interpolatedString).ConvertedType;
            if (convertedType is INamedTypeSymbol named && IsConditionalInterpolatedStringHandler(named))
                return true;
        }

        return false;
    }

    private static bool IsConditionalInterpolatedStringHandler(INamedTypeSymbol type)
    {
        if (!HasInterpolatedStringHandlerAttribute(type))
            return false;

        foreach (var constructor in type.InstanceConstructors)
        {
            var parameters = constructor.Parameters;
            if (parameters.Length > 0 &&
                parameters[^1].RefKind == RefKind.Out &&
                parameters[^1].Type.SpecialType == SpecialType.System_Boolean)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasInterpolatedStringHandlerAttribute(INamedTypeSymbol type)
    {
        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass is
                {
                    Name: "InterpolatedStringHandlerAttribute",
                    ContainingNamespace.Name: "CompilerServices",
                    ContainingNamespace.ContainingNamespace.Name: "Runtime",
                    ContainingNamespace.ContainingNamespace.ContainingNamespace.Name: "System"
                })
            {
                return true;
            }
        }

        return false;
    }
}
