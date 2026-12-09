using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;

namespace RoslynMcp.Core.Query.Utilities;

/// <summary>
/// Finds source sites that bind <c>GetEnumerator</c>, <c>MoveNext</c>, or <c>Current</c>
/// through a C# 12 collection-expression spread (<c>..</c>), which Roslyn's
/// <c>SymbolFinder.FindReferencesAsync</c> / <c>FindCallersAsync</c> do not report.
/// Foreach sites for the same members are already reported by Roslyn and are not added here. #3428
/// <list type="bullet">
/// <item>The enumerator members are bound by the compiler: a speculative
/// <c>foreach (var _ in operand)</c> at the spread position, read with
/// <c>GetForEachStatementInfo</c>, so instance, extension (with the usings in scope, source or
/// metadata), and interface pattern lookup match what the compiler picks.</item>
/// <item>A spread is reported only when the compiler's lowering calls the pattern enumerator; a
/// spread it copies or hands to a bulk helper is skipped (see <c>OperandIsEnumerated</c>; checked
/// against the IL of .NET SDK 9.0.320, C# compiler 4.14.0-3.26064.1).</item>
/// <item>An explicit interface implementation is a target too (it is judged by the member it
/// implements). The target matches the bound member through the same inheritance hierarchy Roslyn's
/// reference search cascades through: up to overridden and implemented interface members, and down
/// to overrides and implementations.</item>
/// </list>
/// </summary>
internal static class CollectionSpreadEnumeratorSiteFinder
{
    private const string SpeculativeItemName = "__roslynMcpSpreadItem";

    internal sealed record SpreadEnumeratorSite(Document Document, Location Location, ISymbol? EnclosingSymbol);

    internal static async Task<IReadOnlyList<SpreadEnumeratorSite>> FindAsync(
        ISymbol target,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var sites = new List<SpreadEnumeratorSite>();
        if (!IsEnumeratorPatternTarget(target))
            return sites;

        // A Current getter is matched through its property; Current is bound as a property.
        var member = target is IMethodSymbol { AssociatedSymbol: IPropertySymbol property }
            && MemberName(property) == "Current"
            ? property
            : target;
        var targets = await GetHierarchyAsync(member, solution, cancellationToken);

        var seen = new HashSet<(string Path, int Start)>();
        foreach (var project in solution.Projects)
        {
            if (project.Language != LanguageNames.CSharp)
                continue;

            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = await document.GetSyntaxRootAsync(cancellationToken);
                if (root == null || !root.DescendantNodes().OfType<SpreadElementSyntax>().Any())
                    continue;

                var model = await document.GetSemanticModelAsync(cancellationToken);
                if (model == null)
                    continue;

                foreach (var spread in root.DescendantNodes().OfType<SpreadElementSyntax>())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!SpreadBindsTarget(model, spread, targets, cancellationToken))
                        continue;

                    var location = spread.OperatorToken.GetLocation();
                    var path = document.FilePath ?? location.SourceTree?.FilePath ?? string.Empty;
                    if (!seen.Add((path, location.SourceSpan.Start)))
                        continue;

                    var enclosing = model.GetEnclosingSymbol(location.SourceSpan.Start, cancellationToken);
                    sites.Add(new SpreadEnumeratorSite(document, location, enclosing));
                }
            }
        }

        return sites;
    }

    private static bool IsEnumeratorPatternTarget(ISymbol target)
    {
        if (target is IPropertySymbol property)
            return MemberName(property) == "Current";

        if (target is not IMethodSymbol method)
            return false;

        if (MemberName(method) is "GetEnumerator" or "MoveNext")
            return true;

        return method.AssociatedSymbol is IPropertySymbol associated && MemberName(associated) == "Current";
    }

    /// <summary>
    /// The name a member answers to in the enumerator pattern. An explicit interface implementation
    /// is named after its interface (<c>P.ISeq.GetEnumerator</c>), so it is judged by the member it
    /// implements.
    /// </summary>
    private static string MemberName(ISymbol symbol) => symbol switch
    {
        IMethodSymbol { ExplicitInterfaceImplementations.Length: > 0 } method => method.ExplicitInterfaceImplementations[0].Name,
        IPropertySymbol { ExplicitInterfaceImplementations.Length: > 0 } property => property.ExplicitInterfaceImplementations[0].Name,
        _ => symbol.Name
    };

    private static bool SpreadBindsTarget(
        SemanticModel model,
        SpreadElementSyntax spread,
        HashSet<ISymbol> targets,
        CancellationToken cancellationToken)
    {
        var info = BindSpreadAsForEach(model, spread);
        if (info == null || !OperandIsEnumerated(model, spread, info.Value, cancellationToken))
            return false;

        return Matches(info.Value.GetEnumeratorMethod, targets)
            || Matches(info.Value.MoveNextMethod, targets)
            || Matches(info.Value.CurrentProperty, targets)
            || Matches(info.Value.CurrentProperty?.GetMethod, targets);
    }

    private static bool Matches(ISymbol? bound, HashSet<ISymbol> targets)
    {
        if (bound == null)
            return false;

        if (bound is IMethodSymbol { ReducedFrom: { } reducedFrom })
            bound = reducedFrom;

        return targets.Contains(bound.OriginalDefinition);
    }

    /// <summary>
    /// Binds the spread operand the way the compiler binds a spread: as the collection of a
    /// <c>foreach</c> at the spread position. A statement is speculated where a statement can
    /// appear; in an expression-bodied member or a field / property / parameter initializer the
    /// <c>foreach</c> is speculated inside a lambda so the same scope (usings, locals, parameters)
    /// applies.
    /// </summary>
    private static ForEachStatementInfo? BindSpreadAsForEach(SemanticModel model, SpreadElementSyntax spread)
    {
        var position = spread.SpanStart;
        var statement = CreateForEach(spread);
        if (model.TryGetSpeculativeSemanticModel(position, statement, out var statementModel))
            return statementModel.GetForEachStatementInfo(statement);

        if (spread.FirstAncestorOrSelf<ArrowExpressionClauseSyntax>() != null)
        {
            var arrow = SyntaxFactory.ArrowExpressionClause(WrapInLambda(spread));
            if (model.TryGetSpeculativeSemanticModel(position, arrow, out var arrowModel))
                return arrowModel.GetForEachStatementInfo(arrow.DescendantNodes().OfType<ForEachStatementSyntax>().First());
        }

        var initializer = SyntaxFactory.EqualsValueClause(WrapInLambda(spread));
        if (model.TryGetSpeculativeSemanticModel(position, initializer, out var initializerModel))
            return initializerModel.GetForEachStatementInfo(initializer.DescendantNodes().OfType<ForEachStatementSyntax>().First());

        return null;
    }

    private static ExpressionSyntax WrapInLambda(SpreadElementSyntax spread) =>
        SyntaxFactory.ObjectCreationExpression(SyntaxFactory.ParseTypeName("global::System.Action"))
            .WithArgumentList(SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.Argument(SyntaxFactory.ParenthesizedLambdaExpression()
                    .WithBlock(SyntaxFactory.Block(CreateForEach(spread)))))));

    private static ForEachStatementSyntax CreateForEach(SpreadElementSyntax spread) =>
        SyntaxFactory.ForEachStatement(
            SyntaxFactory.IdentifierName("var"),
            SyntaxFactory.Identifier(SpeculativeItemName),
            SyntaxFactory.ParenthesizedExpression(spread.Expression.WithoutTrivia()),
            SyntaxFactory.Block());

    /// <summary>
    /// Whether the compiler's lowering of the spread calls the pattern enumerator (GetEnumerator /
    /// MoveNext / Current) rather than copying the operand or handing it to a bulk helper
    /// (<c>Enumerable.ToArray</c> / <c>ToList</c>, <c>List&lt;T&gt;.AddRange</c>, span <c>CopyTo</c>).
    /// Derived from what decides the lowering, and checked against the IL of a 357-case operand x
    /// target matrix on .NET SDK 9.0.320 (C# compiler 4.14.0-3.26064.1), with no false site:
    /// <list type="bullet">
    /// <item>An array or <c>[InlineArray]</c> operand is never enumerated (indexed loop or span copy).</item>
    /// <item>A target built element by element with <c>Add</c> (a collection-initializer type that is
    /// not an array, span, <c>List&lt;T&gt;</c>, interface, or <c>[CollectionBuilder]</c> type)
    /// enumerates every other operand, spans included.</item>
    /// <item>For an array / span / <c>List&lt;T&gt;</c> / interface / <c>[CollectionBuilder]</c> target:
    /// a <c>Span&lt;T&gt;</c> / <c>ReadOnlySpan&lt;T&gt;</c> operand is copied; an operand with no
    /// conversion to <c>IEnumerable</c> (pattern only, ref structs and type parameters constrained to
    /// such a type included) is enumerated.</item>
    /// <item>An <c>IEnumerable</c> operand into such a target can go to a bulk helper, so it is reported
    /// only when it cannot: it does not implement <c>ICollection&lt;T&gt;</c> / <c>ICollection</c> and
    /// its pattern enumerator is not an <c>IEnumerator</c>. Even then, a class operand whose pattern
    /// enumerator is also a class is lowered through <c>IEnumerable&lt;T&gt;.GetEnumerator</c>, not the
    /// pattern method (checked on a 4 enumerator x 2 operand x 11 target matrix), so it is reported
    /// only when the operand or its pattern enumerator is a value type. This is conservative: the compiler also
    /// enumerates some operands skipped here (for example <c>[0, .. hashSet]</c> or
    /// <c>['a', .. str]</c> into an array, or an operand typed as a type parameter constrained to
    /// <c>IEnumerable&lt;T&gt;</c>), and those sites are not reported.</item>
    /// </list>
    /// </summary>
    private static bool OperandIsEnumerated(
        SemanticModel model,
        SpreadElementSyntax spread,
        ForEachStatementInfo info,
        CancellationToken cancellationToken)
    {
        var operandType = model.GetTypeInfo(spread.Expression, cancellationToken).Type;
        if (operandType == null || operandType.TypeKind is TypeKind.Error or TypeKind.Pointer)
            return false;
        if (operandType is IArrayTypeSymbol || HasAttribute(operandType, "System.Runtime.CompilerServices.InlineArrayAttribute"))
            return false;

        var collection = spread.Parent as CollectionExpressionSyntax;
        var targetType = collection == null ? null : model.GetTypeInfo(collection, cancellationToken).ConvertedType;
        if (targetType == null || targetType.TypeKind == TypeKind.Error)
            return false;
        if (IsBuiltWithAdd(targetType))
            return true;
        if (IsSpan(operandType))
            return false;

        var compilation = model.Compilation;
        if (!compilation.HasImplicitConversion(operandType, compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable)))
            return true;
        if (ImplementsCollection(operandType))
            return false;

        var enumeratorType = info.GetEnumeratorMethod?.ReturnType;
        if (enumeratorType == null || enumeratorType.TypeKind == TypeKind.Error)
            return false;

        // A class operand with a class pattern enumerator goes through IEnumerable<T>.GetEnumerator.
        if (!operandType.IsValueType && !enumeratorType.IsValueType)
            return false;

        return !IsOrImplements(enumeratorType, SpecialType.System_Collections_IEnumerator);
    }

    private static bool IsSpan(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true } named
        && named.OriginalDefinition.ToDisplayString() is "System.Span<T>" or "System.ReadOnlySpan<T>";

    private static bool IsBuiltWithAdd(ITypeSymbol target)
    {
        if (target.TypeKind is TypeKind.Array or TypeKind.Interface)
            return false;
        if (IsSpan(target))
            return false;
        if (target is INamedTypeSymbol { IsGenericType: true } named
            && named.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>")
        {
            return false;
        }

        return !HasAttribute(target, "System.Runtime.CompilerServices.CollectionBuilderAttribute");
    }

    private static bool ImplementsCollection(ITypeSymbol type) =>
        IsCollectionInterface(type) || type.AllInterfaces.Any(IsCollectionInterface);

    private static bool IsCollectionInterface(ITypeSymbol type) =>
        type.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_ICollection_T
        || (type.TypeKind == TypeKind.Interface && type.ToDisplayString() == "System.Collections.ICollection");

    private static bool IsOrImplements(ITypeSymbol type, SpecialType specialType) =>
        type.SpecialType == specialType || type.AllInterfaces.Any(i => i.SpecialType == specialType);

    private static bool HasAttribute(ITypeSymbol type, string attributeName) =>
        type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attributeName);

    /// <summary>
    /// The target plus every member Roslyn's reference search cascades to for it: walking up through
    /// overridden members and implemented interface members (implicit and explicit), and down
    /// through overrides and implementations. Up and down do not mix, so a sibling implementation of
    /// the same interface member is not included. Compared by <c>OriginalDefinition</c>.
    /// </summary>
    private static async Task<HashSet<ISymbol>> GetHierarchyAsync(
        ISymbol member,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var root = member.OriginalDefinition;
        var set = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { root };

        var up = new Stack<ISymbol>([root]);
        while (up.TryPop(out var current))
        {
            foreach (var baseMember in BaseMembers(current))
            {
                if (set.Add(baseMember.OriginalDefinition))
                    up.Push(baseMember.OriginalDefinition);
            }
        }

        if (root.IsStatic)
            return set;

        var down = new Stack<ISymbol>([root]);
        while (down.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var derived = new List<ISymbol>(await SymbolFinder.FindOverridesAsync(current, solution, cancellationToken: cancellationToken));
            if (current.ContainingType?.TypeKind == TypeKind.Interface)
                derived.AddRange(await SymbolFinder.FindImplementationsAsync(current, solution, cancellationToken: cancellationToken));

            foreach (var symbol in derived)
            {
                if (set.Add(symbol.OriginalDefinition))
                    down.Push(symbol.OriginalDefinition);
            }
        }

        return set;
    }

    private static IEnumerable<ISymbol> BaseMembers(ISymbol member)
    {
        switch (member)
        {
            case IMethodSymbol method:
                if (method.OverriddenMethod != null)
                    yield return method.OverriddenMethod;
                foreach (var explicitImpl in method.ExplicitInterfaceImplementations)
                    yield return explicitImpl;
                break;
            case IPropertySymbol property:
                if (property.OverriddenProperty != null)
                    yield return property.OverriddenProperty;
                foreach (var explicitImpl in property.ExplicitInterfaceImplementations)
                    yield return explicitImpl;
                break;
            default:
                yield break;
        }

        if (member.IsStatic || member.ContainingType is not { } type)
            yield break;

        foreach (var iface in type.AllInterfaces)
        {
            foreach (var interfaceMember in iface.GetMembers(member.Name))
            {
                var implementation = type.FindImplementationForInterfaceMember(interfaceMember);
                if (implementation != null
                    && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, member))
                {
                    yield return interfaceMember;
                }
            }
        }
    }
}
