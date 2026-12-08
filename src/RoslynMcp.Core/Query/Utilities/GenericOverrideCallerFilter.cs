using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Query.Utilities;

/// <summary>
/// Filters indirect (override-mediated) call sites reported by <c>SymbolFinder.FindCallersAsync</c>
/// when the queried symbol is an override in a type that derives from a constructed generic base
/// (#3427). Roslyn cascades such an override to the overridden member's original definition
/// (<c>Handler{T}.Handle(T)</c>), so every invocation of any construction is returned as an
/// indirect caller. A call whose bound method is a <i>different</i> construction of the same generic
/// member (<c>Handler{int}.Handle(int)</c> for <c>TextHandler : Handler{string}</c>) can never
/// dispatch to the queried override and is dropped. Direct callers, and overrides whose overridden
/// chain does not involve a constructed generic member, are left unchanged.
/// </summary>
internal sealed class GenericOverrideCallerFilter
{
    private readonly HashSet<ISymbol> _accepted;

    private GenericOverrideCallerFilter(HashSet<ISymbol> accepted)
    {
        _accepted = accepted;
    }

    /// <summary>
    /// Builds the filter for <paramref name="queried"/>, or <see langword="null"/> when no filtering
    /// applies (the queried symbol is not an overriding method, or none of its overridden members is
    /// a constructed generic method).
    /// </summary>
    public static GenericOverrideCallerFilter? Create(ISymbol queried)
    {
        if (queried is not IMethodSymbol method || !method.IsOverride)
            return null;

        var accepted = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { method, method.OriginalDefinition };
        var sawConstructedGeneric = false;

        for (var overridden = method.OverriddenMethod; overridden != null; overridden = overridden.OverriddenMethod)
        {
            accepted.Add(overridden);
            if (IsConstructedGenericMember(overridden))
                sawConstructedGeneric = true;
        }

        return sawConstructedGeneric ? new GenericOverrideCallerFilter(accepted) : null;
    }

    private static bool IsConstructedGenericMember(IMethodSymbol method)
    {
        if (!SymbolEqualityComparer.Default.Equals(method, method.OriginalDefinition))
            return true;

        // A non-generic method declared in a constructed generic type (e.g. Box<int>.M()).
        for (var type = method.ContainingType; type != null; type = type.ContainingType)
        {
            if (!SymbolEqualityComparer.Default.Equals(type, type.OriginalDefinition))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns <see langword="true"/> when the indirect call site at <paramref name="location"/> binds to
    /// the queried override or to one of the constructed members it overrides. Returns
    /// <see langword="true"/> (keep) when the site cannot be bound to a method, and when the bound method
    /// is not a construction of the same generic family, so only provably different constructions are
    /// removed.
    /// </summary>
    public async Task<bool> KeepsIndirectSiteAsync(Solution solution, Location location, CancellationToken cancellationToken)
    {
        var document = solution.GetDocument(location.SourceTree);
        if (document == null)
            return true;

        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model == null)
            return true;

        var root = await location.SourceTree!.GetRootAsync(cancellationToken).ConfigureAwait(false);
        var node = root.FindNode(location.SourceSpan, getInnermostNodeForTie: true);

        var bound = BindCalledMethod(model, node, cancellationToken);
        if (bound == null)
            return true;

        // Compare only the containing-type construction. Method type arguments (B<int>.G<string>
        // vs accepted B<int>.G<U>) are not a different construction.
        if (_accepted.Contains(bound) || _accepted.Contains(bound.ConstructedFrom))
            return true;

        // An unsubstituted (open) containing type can still be the queried override when type
        // arguments are later supplied (this.M in B<T>.Helper, or b.M in Open<T>).
        if (ContainsTypeParameters(bound.ContainingType))
            return true;

        return !IsSameGenericFamily(bound);
    }

    private bool IsSameGenericFamily(IMethodSymbol bound)
    {
        var boundOriginal = bound.OriginalDefinition;
        foreach (var accepted in _accepted)
        {
            if (SymbolEqualityComparer.Default.Equals(accepted.OriginalDefinition, boundOriginal))
                return true;
        }

        return false;
    }

    private static IMethodSymbol? BindCalledMethod(SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
    {
        // The location usually covers the called name. Walk outward to the enclosing invocation
        // only when that name is the invocation's callee (its Expression), so a method group
        // passed as an argument (UseS(bs.M)) is bound as the group itself, not as UseS.
        for (SyntaxNode? current = node; current != null; current = current.Parent)
        {
            if (current is StatementSyntax or MemberDeclarationSyntax)
                break;

            if (current is InvocationExpressionSyntax invocation && IsCalleeOf(node, invocation.Expression))
            {
                var method = AsMethod(model.GetSymbolInfo(invocation, cancellationToken));
                if (method != null)
                    return method;
            }

            if (current is ObjectCreationExpressionSyntax creation && IsCalleeOf(node, creation))
            {
                var method = AsMethod(model.GetSymbolInfo(creation, cancellationToken));
                if (method != null)
                    return method;
            }
        }

        // Bind the method group / member access at the location (or the nearest enclosing one).
        for (SyntaxNode? current = node; current != null; current = current.Parent)
        {
            if (current is StatementSyntax or MemberDeclarationSyntax)
                break;

            if (current is IdentifierNameSyntax or GenericNameSyntax or MemberAccessExpressionSyntax
                or MemberBindingExpressionSyntax or ConditionalAccessExpressionSyntax)
            {
                var method = AsMethod(model.GetSymbolInfo(current, cancellationToken));
                if (method != null)
                    return method;
            }
        }

        return AsMethod(model.GetSymbolInfo(node, cancellationToken));
    }

    private static bool IsCalleeOf(SyntaxNode name, ExpressionSyntax expression)
    {
        for (SyntaxNode? current = name; current != null; current = current.Parent)
        {
            if (current == expression)
                return true;

            if (current is InvocationExpressionSyntax or ObjectCreationExpressionSyntax
                or StatementSyntax or MemberDeclarationSyntax)
            {
                return false;
            }
        }

        return false;
    }

    private static bool ContainsTypeParameters(ITypeSymbol type)
    {
        switch (type)
        {
            case ITypeParameterSymbol:
                return true;
            case INamedTypeSymbol named:
                if (named.IsUnboundGenericType || named.TypeArguments.Any(ContainsTypeParameters))
                    return true;

                return named.ContainingType != null && ContainsTypeParameters(named.ContainingType);
            case IArrayTypeSymbol array:
                return ContainsTypeParameters(array.ElementType);
            case IPointerTypeSymbol pointer:
                return ContainsTypeParameters(pointer.PointedAtType);
            default:
                return false;
        }
    }

    private static IMethodSymbol? AsMethod(SymbolInfo info)
    {
        var symbol = info.Symbol;
        if (symbol == null && info.CandidateSymbols.Length == 1)
            symbol = info.CandidateSymbols[0];

        return symbol is IMethodSymbol method ? method.ReducedFrom ?? method : null;
    }
}
