using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Detects expressions that are conditionally evaluated because they sit in an
/// interpolation hole of an interpolated string lowered through an
/// <c>[InterpolatedStringHandler]</c> that can skip holes (#3319): either its
/// constructor has an <c>out bool shouldAppend</c> parameter, or one of its
/// accessible <c>AppendLiteral</c> / <c>AppendFormatted</c> methods returns
/// <see langword="bool"/> (a <see langword="false"/> result skips every later part).
/// Hoisting such a hole into a local / field initializer makes it run unconditionally.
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
            if (convertedType is INamedTypeSymbol named &&
                IsConditionalInterpolatedStringHandler(named, semanticModel, interpolatedString.SpanStart))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConditionalInterpolatedStringHandler(
        INamedTypeSymbol type,
        SemanticModel semanticModel,
        int position)
    {
        if (!HasInterpolatedStringHandlerAttribute(type))
            return false;

        return HasShouldAppendConstructor(type) ||
               HasBoolReturningAppendMethod(type, semanticModel, position);
    }

    private static bool HasShouldAppendConstructor(INamedTypeSymbol type)
    {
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

    /// <summary>
    /// True when an accessible instance <c>AppendLiteral</c> or <c>AppendFormatted</c>
    /// method declared on <paramref name="type"/> or a base type returns
    /// <see langword="bool"/> by value. The compiler resolves the append calls by
    /// member lookup on the handler type (extension methods are not permitted), so
    /// only declared instance methods are considered.
    /// </summary>
    private static bool HasBoolReturningAppendMethod(
        INamedTypeSymbol type,
        SemanticModel semanticModel,
        int position)
    {
        for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IMethodSymbol method ||
                    method.MethodKind != MethodKind.Ordinary ||
                    method.IsStatic ||
                    method.Name is not ("AppendLiteral" or "AppendFormatted") ||
                    method.ReturnsByRef ||
                    method.ReturnsByRefReadonly ||
                    method.ReturnType.SpecialType != SpecialType.System_Boolean)
                {
                    continue;
                }

                if (semanticModel.IsAccessible(position, method))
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
