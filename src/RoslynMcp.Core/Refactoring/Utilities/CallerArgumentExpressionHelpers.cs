using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Detects syntax that sits inside an argument whose source text is captured by a
/// <c>[CallerArgumentExpression]</c> parameter of the invoked method / constructor
/// (#3389). Rewriting such a span silently changes the captured text (for example
/// the <c>ParamName</c> of <c>ArgumentOutOfRangeException.ThrowIfNegative</c>).
/// </summary>
internal static class CallerArgumentExpressionHelpers
{
    /// <summary>
    /// True when <paramref name="node"/> is inside an <see cref="ArgumentSyntax"/>
    /// bound to a parameter that some <c>[CallerArgumentExpression]</c> parameter of
    /// the invoked method or constructor names, or inside the receiver of a reduced
    /// extension-method invocation whose <c>this</c> (receiver) parameter is captured
    /// the same way.
    /// </summary>
    public static bool IsInsideCapturedArgument(SyntaxNode node, SemanticModel model)
    {
        for (SyntaxNode? current = node; current != null; current = current.Parent)
        {
            if (current is ArgumentSyntax argument)
            {
                if (IsCapturedExplicitArgument(argument, model))
                    return true;

                continue;
            }

            if (IsCapturedExtensionReceiver(current, model))
                return true;
        }

        return false;
    }

    private static bool IsCapturedExplicitArgument(ArgumentSyntax argument, SemanticModel model)
    {
        if (argument.Parent is not BaseArgumentListSyntax argumentList)
            return false;

        var invocation = argumentList.Parent;
        if (invocation == null)
            return false;

        var operation = model.GetOperation(invocation);
        var (arguments, parameters) = operation switch
        {
            IInvocationOperation call => (call.Arguments, GetDeclaredParameters(call.TargetMethod)),
            IObjectCreationOperation creation when creation.Constructor != null =>
                (creation.Arguments, creation.Constructor.OriginalDefinition.Parameters),
            _ => (default, default)
        };

        if (arguments.IsDefault || parameters.IsDefault)
            return false;

        foreach (var argumentOperation in arguments)
        {
            // The compiler-supplied [CallerArgumentExpression] value is a DefaultValue
            // argument whose syntax is the whole invocation; it is not a captured argument.
            if (argumentOperation.ArgumentKind == ArgumentKind.DefaultValue)
                continue;

            if (argumentOperation.Syntax != argument || argumentOperation.Parameter == null)
                continue;

            var boundName = argumentOperation.Parameter.OriginalDefinition.Name;
            if (IsCaptured(parameters, boundName))
                return true;
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="current"/> is (looking through parentheses and
    /// null-forgiving <c>!</c>) the receiver expression of a reduced extension-method
    /// invocation, for example <c>_calc.Double(3)</c> in <c>_calc.Double(3).Chk()</c>,
    /// and the extension's receiver parameter is named by a
    /// <c>[CallerArgumentExpression]</c> parameter.
    /// </summary>
    private static bool IsCapturedExtensionReceiver(SyntaxNode current, SemanticModel model)
    {
        var receiver = SkipWrappersUp(current);
        if (receiver is not ExpressionSyntax)
            return false;

        IMethodSymbol? method;
        if (receiver.Parent is MemberAccessExpressionSyntax memberAccess && memberAccess.Expression == receiver)
        {
            // receiver.Ext(...)
            var outer = SkipWrappersUp(memberAccess);
            if (outer.Parent is not InvocationExpressionSyntax invocation || SkipWrappersDown(invocation.Expression) != memberAccess)
                return false;

            method = GetMethodSymbol(model.GetSymbolInfo(invocation));
        }
        else if (receiver.Parent is ConditionalAccessExpressionSyntax conditional && conditional.Expression == receiver)
        {
            // receiver?.Ext(...): the WhenNotNull side starts with a MemberBindingExpression.
            var binding = FindLeadingMemberBinding(conditional.WhenNotNull);
            method = binding == null ? null : GetMethodSymbol(model.GetSymbolInfo(binding));
        }
        else
        {
            return false;
        }

        return method != null && IsReceiverParameterCaptured(method);
    }

    /// <summary>
    /// Finds the <see cref="MemberBindingExpressionSyntax"/> that a conditional-access
    /// <c>WhenNotNull</c> expression starts with, for example <c>.Chk()</c> in
    /// <c>x?.Chk()</c> or <c>x?.Chk().Other()</c>, looking through parentheses and <c>!</c>.
    /// </summary>
    private static MemberBindingExpressionSyntax? FindLeadingMemberBinding(ExpressionSyntax whenNotNull)
    {
        ExpressionSyntax current = SkipWrappersDown(whenNotNull);
        while (true)
        {
            switch (current)
            {
                case MemberBindingExpressionSyntax binding:
                    return binding;
                case InvocationExpressionSyntax invocation:
                    current = SkipWrappersDown(invocation.Expression);
                    continue;
                case MemberAccessExpressionSyntax memberAccess:
                    current = SkipWrappersDown(memberAccess.Expression);
                    continue;
                case ElementAccessExpressionSyntax elementAccess:
                    current = SkipWrappersDown(elementAccess.Expression);
                    continue;
                case ConditionalAccessExpressionSyntax conditional:
                    // Chained null-conditional, for example x?.Ext()?.Other(): the
                    // WhenNotNull side is itself a conditional access whose Expression
                    // is the leading binding (.Ext()).
                    current = SkipWrappersDown(conditional.Expression);
                    continue;
                default:
                    return null;
            }
        }
    }

    private static IMethodSymbol? GetMethodSymbol(SymbolInfo info)
    {
        if (info.Symbol is IMethodSymbol method)
            return method;

        return info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] as IMethodSymbol : null;
    }

    /// <summary>
    /// True when <paramref name="method"/> is a reduced classic extension method (or a
    /// C# 14 extension-block member) whose receiver parameter is named by a
    /// <c>[CallerArgumentExpression]</c> parameter.
    /// </summary>
    private static bool IsReceiverParameterCaptured(IMethodSymbol method)
    {
        string receiverParameterName;
        if (method.ReducedFrom is { } reducedFrom)
        {
            var declared = reducedFrom.OriginalDefinition.Parameters;
            if (declared.Length == 0)
                return false;

            receiverParameterName = declared[0].Name;
        }
        else if (method.ContainingType is { IsExtension: true, ExtensionParameter: { } extensionParameter })
        {
            // C# 14 extension block: the receiver is the extension parameter.
            receiverParameterName = extensionParameter.Name;
        }
        else
        {
            return false;
        }

        return IsCaptured(GetDeclaredParameters(method), receiverParameterName);
    }

    /// <summary>
    /// Parameters of the declared method, including the <c>this</c> parameter of a
    /// classic extension method (which the reduced form drops).
    /// </summary>
    private static System.Collections.Immutable.ImmutableArray<IParameterSymbol> GetDeclaredParameters(IMethodSymbol method) =>
        (method.ReducedFrom ?? method).OriginalDefinition.Parameters;

    private static SyntaxNode SkipWrappersUp(SyntaxNode node)
    {
        while (node.Parent != null && IsWrapperOf(node.Parent, node))
            node = node.Parent;

        return node;
    }

    private static ExpressionSyntax SkipWrappersDown(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    expression = postfix.Operand;
                    continue;
                default:
                    return expression;
            }
        }
    }

    private static bool IsWrapperOf(SyntaxNode parent, SyntaxNode child) =>
        parent is ParenthesizedExpressionSyntax parenthesized && parenthesized.Expression == child ||
        parent is PostfixUnaryExpressionSyntax postfix &&
        postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) &&
        postfix.Operand == child;

    private static bool IsCaptured(System.Collections.Immutable.ImmutableArray<IParameterSymbol> parameters, string boundName)
    {
        foreach (var parameter in parameters)
        {
            foreach (var attribute in parameter.GetAttributes())
            {
                if (!IsCallerArgumentExpressionAttribute(attribute.AttributeClass))
                    continue;

                if (attribute.ConstructorArguments is [{ Value: string name }] && name == boundName)
                    return true;
            }
        }

        return false;
    }

    private static bool IsCallerArgumentExpressionAttribute(INamedTypeSymbol? type) =>
        type is
        {
            Name: "CallerArgumentExpressionAttribute",
            ContainingNamespace.Name: "CompilerServices",
            ContainingNamespace.ContainingNamespace.Name: "Runtime",
            ContainingNamespace.ContainingNamespace.ContainingNamespace.Name: "System"
        };
}
