using Microsoft.CodeAnalysis;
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
    /// the invoked method or constructor names.
    /// </summary>
    public static bool IsInsideCapturedArgument(SyntaxNode node, SemanticModel model)
    {
        for (SyntaxNode? current = node; current != null; current = current.Parent)
        {
            if (current is not ArgumentSyntax argument)
                continue;

            if (argument.Parent is not BaseArgumentListSyntax argumentList)
                continue;

            var invocation = argumentList.Parent;
            if (invocation == null)
                continue;

            var operation = model.GetOperation(invocation);
            var (arguments, parameters) = operation switch
            {
                IInvocationOperation call => (call.Arguments, call.TargetMethod.OriginalDefinition.Parameters),
                IObjectCreationOperation creation when creation.Constructor != null =>
                    (creation.Arguments, creation.Constructor.OriginalDefinition.Parameters),
                _ => (default, default)
            };

            if (arguments.IsDefault || parameters.IsDefault)
                continue;

            foreach (var argumentOperation in arguments)
            {
                if (argumentOperation.Syntax != argument || argumentOperation.Parameter == null)
                    continue;

                var boundName = argumentOperation.Parameter.OriginalDefinition.Name;
                if (IsCaptured(parameters, boundName))
                    return true;
            }
        }

        return false;
    }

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
