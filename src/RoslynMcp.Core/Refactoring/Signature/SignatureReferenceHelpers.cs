using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace RoslynMcp.Core.Refactoring.Signature;

/// <summary>
/// Shared predicates for Signature-family reference filtering
/// (declaration name vs call-site name vs nameof argument).
/// </summary>
internal static class SignatureReferenceHelpers
{
    /// <summary>
    /// True when <paramref name="referenceSpan"/> intersects a
    /// <see cref="MethodDeclarationSyntax"/> identifier in the ancestor chain of
    /// <paramref name="node"/> (the method's own declaration name).
    /// </summary>
    internal static bool IsDeclarationName(SyntaxNode node, TextSpan referenceSpan)
    {
        return node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>()
            .Any(m => m.Identifier.Span.IntersectsWith(referenceSpan));
    }

    /// <summary>
    /// True when <paramref name="referenceSpan"/> hits the invoked method name /
    /// expression of <paramref name="invocation"/>, not an argument inside the
    /// argument list.
    /// </summary>
    internal static bool IsInvokedMethodName(InvocationExpressionSyntax invocation, TextSpan referenceSpan)
    {
        if (invocation.ArgumentList.Span.Contains(referenceSpan))
            return false;

        return invocation.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Span.IntersectsWith(referenceSpan),
            MemberAccessExpressionSyntax member => member.Name.Span.IntersectsWith(referenceSpan),
            MemberBindingExpressionSyntax binding => binding.Name.Span.IntersectsWith(referenceSpan),
            _ => invocation.Expression.Span.IntersectsWith(referenceSpan)
        };
    }

    /// <summary>
    /// True when <paramref name="node"/> sits inside a <c>nameof(...)</c>
    /// invocation (identifier expression named nameof).
    /// </summary>
    internal static bool IsNameOfArgument(SyntaxNode node)
    {
        foreach (var invocation in node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is IdentifierNameSyntax identifier &&
                identifier.Identifier.Text == "nameof")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="node"/> is (inside) the string literal of the
    /// <c>Target</c> argument of a <c>SuppressMessage</c> /
    /// <c>UnconditionalSuppressMessage</c> attribute, e.g. the documentation-ID
    /// <c>"~M:App.Pricing.Total(System.Int32,System.Int32)~System.Int32"</c> in
    /// <c>GlobalSuppressions.cs</c>. <c>SymbolFinder</c> reports that literal as a
    /// reference to the member, but it is not a call site (#3382).
    /// </summary>
    internal static bool IsSuppressionTargetLiteral(SyntaxNode node)
    {
        var literal = node.AncestorsAndSelf().OfType<LiteralExpressionSyntax>().FirstOrDefault();
        if (literal == null || !literal.IsKind(SyntaxKind.StringLiteralExpression))
            return false;

        if (literal.Parent is not AttributeArgumentSyntax argument)
            return false;

        if (argument.NameEquals?.Name.Identifier.ValueText != "Target")
            return false;

        var attribute = argument.Ancestors().OfType<AttributeSyntax>().FirstOrDefault();
        if (attribute == null)
            return false;

        var name = attribute.Name switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => attribute.Name.ToString()
        };

        return name is "SuppressMessage" or "SuppressMessageAttribute"
            or "UnconditionalSuppressMessage" or "UnconditionalSuppressMessageAttribute";
    }
}
