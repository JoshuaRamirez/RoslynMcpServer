using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace RoslynMcp.Core.Query.Utilities;

/// <summary>
/// Supplemental usage search for user-defined <c>operator true</c> / <c>operator false</c>, which the
/// language invokes implicitly and with no token of their own, so <c>SymbolFinder</c> never reports
/// them (#3362):
/// <list type="bullet">
/// <item>the implicit "is true" test in a boolean context (<c>if (flag)</c>, <c>flag ? a : b</c>,
/// <c>while</c> / <c>do</c> / <c>for</c> conditions) is an implicit <see cref="IUnaryOperation"/>
/// with <see cref="UnaryOperatorKind.True"/> whose <c>OperatorMethod</c> is <c>op_True</c>;</item>
/// <item>a user-defined conditional logical <c>&amp;&amp;</c> (<c>IBinaryOperation</c> with
/// <see cref="BinaryOperatorKind.ConditionalAnd"/> and a user-defined <c>OperatorMethod</c>)
/// evaluates <c>op_False(left)</c> to decide whether to short-circuit;</item>
/// <item>a user-defined conditional logical <c>||</c> evaluates <c>op_True(left)</c>.</item>
/// </list>
/// The short-circuit tests are not represented in the <c>IOperation</c> tree, so they are derived
/// from the binary operator's containing type. Callers gate on
/// <see cref="IsTrueOrFalseOperator"/> so ordinary queries pay nothing.
/// </summary>
internal static class ImplicitTrueFalseOperatorUsages
{
    internal static bool IsTrueOrFalseOperator(ISymbol symbol) =>
        symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator, Name: "op_True" or "op_False" };

    /// <summary>
    /// Returns the source locations (with their document) at which <paramref name="target"/>
    /// (<c>op_True</c> or <c>op_False</c>) is invoked implicitly.
    /// </summary>
    internal static async Task<List<(Document Document, Location Location)>> FindAsync(
        ISymbol target,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var results = new List<(Document Document, Location Location)>();
        if (!IsTrueOrFalseOperator(target))
            return results;

        var original = target.OriginalDefinition;
        var seen = new HashSet<(SyntaxTree Tree, int Start)>();
        var operatorCache = new Dictionary<(INamedTypeSymbol Type, string Name), IMethodSymbol?>();

        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!document.SupportsSyntaxTree || document is SourceGeneratedDocument)
                    continue;

                var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
                if (root == null || model == null)
                    continue;

                foreach (var node in root.DescendantNodes())
                {
                    if (node is not Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax)
                        continue;

                    IOperation? operation;
                    try
                    {
                        operation = model.GetOperation(node, cancellationToken);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    if (operation == null || operation.Syntax != node)
                        continue;

                    // One node can invoke both operators, e.g. `if (on && off)`: op_False(on) for the
                    // short-circuit test and op_True(result) for the if condition.
                    var invokedOperators = new List<IMethodSymbol>();
                    if (FindImplicitTrueTest(operation) is { OperatorMethod: { } trueTestMethod })
                        invokedOperators.Add(trueTestMethod);

                    if (operation is IBinaryOperation
                        {
                            OperatorMethod: { MethodKind: MethodKind.UserDefinedOperator } binaryOperator
                        })
                    {
                        var shortCircuit = ((IBinaryOperation)operation).OperatorKind switch
                        {
                            BinaryOperatorKind.ConditionalAnd => FindLogicalTestOperator(binaryOperator, "op_False", operatorCache),
                            BinaryOperatorKind.ConditionalOr => FindLogicalTestOperator(binaryOperator, "op_True", operatorCache),
                            _ => null
                        };
                        if (shortCircuit != null)
                            invokedOperators.Add(shortCircuit);
                    }

                    if (!invokedOperators.Any(invoked => Matches(invoked, original)))
                        continue;

                    // Nested short-circuits (`a && b && a`) put two genuine invocations on nodes that
                    // start at the same position; report one site per start position (#3362).
                    var location = node.GetLocation();
                    if (!location.IsInSource || !seen.Add((location.SourceTree!, location.SourceSpan.Start)))
                        continue;

                    results.Add((document, location));
                }
            }
        }

        return results;
    }

    /// <summary>
    /// The implicit "is true" test applied to <paramref name="operation"/>'s node, if any.
    /// <c>GetOperation</c> on a condition returns the condition's own operation (a local reference, an
    /// explicit user-defined <c>!f</c> / <c>-f</c>, ...); the compiler-inserted test sits above it, possibly
    /// behind an implicit conversion (<c>Derived</c> to the <c>Base</c> declaring <c>operator true</c>).
    /// Walk up through implicit parents (conversions, parentheses-only wrappers) and stop at the first
    /// non-implicit one, so an explicit user operator is never mistaken for the test (the operand of an
    /// explicit <c>!f</c> stops at that <c>!</c>; the <c>!f</c> node itself reaches the test above it).
    /// Parentheses have no operation of their own, so the test's syntax may be a parenthesized
    /// expression around this node.
    /// </summary>
    private static IUnaryOperation? FindImplicitTrueTest(IOperation operation)
    {
        for (IOperation? current = operation; current != null; current = current.Parent)
        {
            if (current is IUnaryOperation { IsImplicit: true, OperatorKind: UnaryOperatorKind.True } trueTest)
                return trueTest;
            if (current != operation && !current.IsImplicit)
                return null;
        }

        return null;
    }

    private static bool Matches(IMethodSymbol invoked, ISymbol target) =>
        SymbolEqualityComparer.Default.Equals(invoked.OriginalDefinition, target) ||
        SymbolEqualityComparer.Default.Equals(invoked.ReducedFrom?.OriginalDefinition ?? invoked, target);

    /// <summary>
    /// The <c>op_True</c> / <c>op_False</c> declared by the containing type of a user-defined
    /// <c>&amp;</c> / <c>|</c> operator (walking base types), matched by the operator's parameter type
    /// so lifted / generic forms line up.
    /// </summary>
    private static IMethodSymbol? FindLogicalTestOperator(
        IMethodSymbol binaryOperator,
        string name,
        Dictionary<(INamedTypeSymbol Type, string Name), IMethodSymbol?> cache)
    {
        var type = binaryOperator.ContainingType;
        if (type == null)
            return null;

        var key = (type.OriginalDefinition, name);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        IMethodSymbol? found = null;
        for (var current = type; current != null && found == null; current = current.BaseType)
        {
            found = current.GetMembers(name)
                .OfType<IMethodSymbol>()
                .FirstOrDefault(method => method.MethodKind == MethodKind.UserDefinedOperator && method.Parameters.Length == 1);
        }

        cache[key] = found;
        return found;
    }
}
