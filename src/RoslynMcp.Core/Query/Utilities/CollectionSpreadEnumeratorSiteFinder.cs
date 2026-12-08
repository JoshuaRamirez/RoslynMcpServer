using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Query.Utilities;

/// <summary>
/// Finds source sites that bind <c>GetEnumerator</c>, <c>MoveNext</c>, or <c>Current</c>
/// through a C# 12 collection-expression spread (<c>..</c>), which Roslyn's
/// <c>SymbolFinder.FindReferencesAsync</c> / <c>FindCallersAsync</c> do not report.
/// Foreach sites for the same members are already reported by Roslyn and are not added here. #3428
/// </summary>
internal static class CollectionSpreadEnumeratorSiteFinder
{
    internal sealed record SpreadEnumeratorSite(Document Document, Location Location, ISymbol? EnclosingSymbol);

    internal static async Task<IReadOnlyList<SpreadEnumeratorSite>> FindAsync(
        ISymbol target,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var sites = new List<SpreadEnumeratorSite>();
        if (!IsEnumeratorPatternTarget(target))
            return sites;

        var seen = new HashSet<(string Path, int Start)>();
        foreach (var project in solution.Projects)
        {
            if (project.Language != LanguageNames.CSharp)
                continue;

            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = await document.GetSyntaxRootAsync(cancellationToken);
                var model = await document.GetSemanticModelAsync(cancellationToken);
                if (root == null || model == null)
                    continue;

                foreach (var spread in root.DescendantNodes().OfType<SpreadElementSyntax>())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!SpreadBindsTarget(model, spread, target, cancellationToken))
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
        if (target is IPropertySymbol { Name: "Current" })
            return true;

        if (target is not IMethodSymbol method)
            return false;

        if (method.Name is "GetEnumerator" or "MoveNext")
            return true;

        return method.AssociatedSymbol is IPropertySymbol { Name: "Current" }
            || method.Name == "get_Current";
    }

    private static bool SpreadBindsTarget(
        SemanticModel model,
        SpreadElementSyntax spread,
        ISymbol target,
        CancellationToken cancellationToken)
    {
        var operandType = model.GetTypeInfo(spread.Expression, cancellationToken).Type;
        if (operandType == null || operandType.TypeKind == TypeKind.Error || operandType.TypeKind == TypeKind.Pointer)
            return false;

        var compilation = model.Compilation;
        var getEnumerator = BindGetEnumerator(compilation, operandType, cancellationToken);
        if (getEnumerator == null)
            return false;

        if (target is IMethodSymbol && SameMethod(getEnumerator, target))
            return true;

        var enumeratorType = getEnumerator.ReturnType;
        if (enumeratorType.TypeKind == TypeKind.Error)
            return false;

        var moveNext = BindMoveNext(enumeratorType);
        if (moveNext != null && target is IMethodSymbol && SameMethod(moveNext, target))
            return true;

        var current = BindCurrent(enumeratorType);
        return current != null && SamePropertyOrGetter(current, target);
    }

    private static IMethodSymbol? BindGetEnumerator(
        Compilation compilation,
        ITypeSymbol type,
        CancellationToken cancellationToken)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var instance = FirstPublicInstanceMethod(current, "GetEnumerator", requireBool: false);
            if (instance != null && compilation.IsSymbolAccessibleWithin(instance, compilation.Assembly))
                return instance;
        }

        var enumerable = FindEnumerable(type);
        if (enumerable != null)
        {
            var interfaceMethod = FirstPublicInstanceMethod(enumerable, "GetEnumerator", requireBool: false);
            if (interfaceMethod != null)
                return interfaceMethod;
        }

        return BindExtensionGetEnumerator(compilation, type, cancellationToken);
    }

    private static IMethodSymbol? BindExtensionGetEnumerator(
        Compilation compilation,
        ITypeSymbol type,
        CancellationToken cancellationToken)
    {
        var candidates = new List<(IMethodSymbol Method, bool Identity)>();
        foreach (var symbol in compilation.GetSymbolsWithName("GetEnumerator", SymbolFilter.Member, cancellationToken))
        {
            if (symbol is not IMethodSymbol method || !method.IsExtensionMethod || method.Parameters.Length == 0)
                continue;
            if (method.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (method.Parameters.Skip(1).Any(p => !p.IsOptional && !p.IsParams))
                continue;
            if (!compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
                continue;

            var conversion = compilation.ClassifyConversion(type, method.Parameters[0].Type);
            if (!conversion.Exists || !conversion.IsImplicit)
                continue;

            candidates.Add((method, conversion.IsIdentity));
        }

        if (candidates.Count == 0)
            return null;
        if (candidates.Count == 1)
            return candidates[0].Method;

        return candidates
            .OrderByDescending(c => c.Identity)
            .ThenBy(c => c.Method.Parameters[0].Type, TypeSpecificityComparer.Instance)
            .First().Method;
    }

    private static INamedTypeSymbol? FindEnumerable(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol self)
        {
            if (self.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                || self.SpecialType == SpecialType.System_Collections_IEnumerable)
            {
                return self;
            }
        }

        INamedTypeSymbol? generic = null;
        INamedTypeSymbol? nongeneric = null;
        foreach (var iface in type.AllInterfaces)
        {
            if (generic == null && iface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                generic = iface;
            else if (nongeneric == null && iface.SpecialType == SpecialType.System_Collections_IEnumerable)
                nongeneric = iface;
        }

        return generic ?? nongeneric;
    }

    private static IMethodSymbol? BindMoveNext(ITypeSymbol enumeratorType)
    {
        for (var current = enumeratorType; current != null; current = current.BaseType)
        {
            var method = FirstPublicInstanceMethod(current, "MoveNext", requireBool: true);
            if (method != null)
                return method;
        }

        foreach (var iface in enumeratorType.AllInterfaces)
        {
            var method = FirstPublicInstanceMethod(iface, "MoveNext", requireBool: true);
            if (method != null)
                return method;
        }

        return null;
    }

    private static IPropertySymbol? BindCurrent(ITypeSymbol enumeratorType)
    {
        for (var current = enumeratorType; current != null; current = current.BaseType)
        {
            var property = FirstPublicInstanceProperty(current, "Current");
            if (property != null)
                return property;
        }

        foreach (var iface in enumeratorType.AllInterfaces)
        {
            var property = FirstPublicInstanceProperty(iface, "Current");
            if (property != null)
                return property;
        }

        return null;
    }

    private static IMethodSymbol? FirstPublicInstanceMethod(ITypeSymbol type, string name, bool requireBool)
    {
        foreach (var member in type.GetMembers(name).OfType<IMethodSymbol>())
        {
            if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (member.Parameters.Any(p => !p.IsOptional && !p.IsParams))
                continue;
            if (requireBool && member.ReturnType.SpecialType != SpecialType.System_Boolean)
                continue;
            return member;
        }

        return null;
    }

    private static IPropertySymbol? FirstPublicInstanceProperty(ITypeSymbol type, string name)
    {
        foreach (var member in type.GetMembers(name).OfType<IPropertySymbol>())
        {
            if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (member.Parameters.Length != 0)
                continue;
            return member;
        }

        return null;
    }

    private static bool SameMethod(IMethodSymbol bound, ISymbol target)
    {
        if (target is not IMethodSymbol method)
            return false;

        if (SymbolEqualityComparer.Default.Equals(bound, method)
            || SymbolEqualityComparer.Default.Equals(bound.OriginalDefinition, method.OriginalDefinition))
        {
            return true;
        }

        var boundUnreduced = bound.ReducedFrom ?? bound;
        var targetUnreduced = method.ReducedFrom ?? method;
        return SymbolEqualityComparer.Default.Equals(boundUnreduced, targetUnreduced)
            || SymbolEqualityComparer.Default.Equals(boundUnreduced.OriginalDefinition, targetUnreduced.OriginalDefinition);
    }

    private static bool SamePropertyOrGetter(IPropertySymbol bound, ISymbol target)
    {
        if (target is IPropertySymbol property)
        {
            return SymbolEqualityComparer.Default.Equals(bound, property)
                || SymbolEqualityComparer.Default.Equals(bound.OriginalDefinition, property.OriginalDefinition);
        }

        return bound.GetMethod != null && SameMethod(bound.GetMethod, target);
    }

    /// <summary>
    /// Sorts types so a more specific first-parameter type (derived, or the operand itself) wins
    /// when several extension <c>GetEnumerator</c> methods are applicable.
    /// </summary>
    private sealed class TypeSpecificityComparer : IComparer<ITypeSymbol>
    {
        internal static readonly TypeSpecificityComparer Instance = new();

        public int Compare(ITypeSymbol? x, ITypeSymbol? y)
        {
            if (ReferenceEquals(x, y) || SymbolEqualityComparer.Default.Equals(x, y))
                return 0;
            if (x == null)
                return 1;
            if (y == null)
                return -1;
            if (InheritsOrImplements(x, y))
                return -1;
            if (InheritsOrImplements(y, x))
                return 1;
            return StringComparer.Ordinal.Compare(x.ToDisplayString(), y.ToDisplayString());
        }

        private static bool InheritsOrImplements(ITypeSymbol derived, ITypeSymbol baseType)
        {
            for (var current = derived.BaseType; current != null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, baseType)
                    || SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType.OriginalDefinition))
                    return true;
            }

            foreach (var iface in derived.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(iface, baseType)
                    || SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, baseType.OriginalDefinition))
                    return true;
            }

            return false;
        }
    }
}
