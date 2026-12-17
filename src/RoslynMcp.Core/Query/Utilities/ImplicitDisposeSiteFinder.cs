using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Query.Utilities;

/// <summary>
/// Finds source sites that call a <c>Dispose</c> / <c>DisposeAsync</c> method implicitly, which
/// Roslyn's <c>SymbolFinder.FindReferencesAsync</c> / <c>FindCallersAsync</c> do not report:
/// <list type="bullet">
/// <item><c>await using</c> statements and declarations call the resource type's <c>DisposeAsync()</c>.</item>
/// <item><c>foreach</c> calls the enumerator's <c>Dispose()</c> in its finally block when the enumerator
/// is disposable, and <c>await foreach</c> calls <c>DisposeAsync()</c> on an async enumerator.</item>
/// </list>
/// Plain <c>using</c> sites are already reported by Roslyn and are not added here. #3363
/// </summary>
internal static class ImplicitDisposeSiteFinder
{
    internal sealed record ImplicitDisposeSite(Document Document, Location Location, ISymbol? EnclosingSymbol);

    internal static async Task<IReadOnlyList<ImplicitDisposeSite>> FindAsync(
        ISymbol target,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var sites = new List<ImplicitDisposeSite>();
        if (target is not IMethodSymbol method ||
            method.Name is not ("Dispose" or "DisposeAsync") ||
            method.Parameters.Length != 0)
        {
            return sites;
        }

        var seen = new HashSet<(string Path, int Start)>();
        foreach (var project in solution.Projects)
        {
            foreach (var document in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = await document.GetSyntaxRootAsync(cancellationToken);
                var model = await document.GetSemanticModelAsync(cancellationToken);
                if (root == null || model == null)
                    continue;

                foreach (var node in root.DescendantNodes())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var matches = node switch
                    {
                        CommonForEachStatementSyntax forEach => ForEachDisposes(model, forEach, method),
                        UsingStatementSyntax usingStatement when !usingStatement.AwaitKeyword.IsKind(SyntaxKind.None) =>
                            UsingDisposes(model, usingStatement, method),
                        LocalDeclarationStatementSyntax declaration
                            when !declaration.UsingKeyword.IsKind(SyntaxKind.None) &&
                                 !declaration.AwaitKeyword.IsKind(SyntaxKind.None) =>
                            AwaitUsingDeclarationDisposes(model, declaration, method),
                        _ => false
                    };

                    if (!matches)
                        continue;

                    var location = GetSiteLocation(node);
                    var path = document.FilePath ?? location.SourceTree?.FilePath ?? string.Empty;
                    if (!seen.Add((path, location.SourceSpan.Start)))
                        continue;

                    var enclosing = model.GetEnclosingSymbol(location.SourceSpan.Start, cancellationToken);
                    sites.Add(new ImplicitDisposeSite(document, location, enclosing));
                }
            }
        }

        return sites;
    }

    private static Location GetSiteLocation(SyntaxNode node) => node switch
    {
        CommonForEachStatementSyntax forEach => forEach.ForEachKeyword.GetLocation(),
        UsingStatementSyntax usingStatement => usingStatement.UsingKeyword.GetLocation(),
        LocalDeclarationStatementSyntax declaration => declaration.UsingKeyword.GetLocation(),
        _ => node.GetLocation()
    };

    private static bool ForEachDisposes(SemanticModel model, CommonForEachStatementSyntax forEach, IMethodSymbol target)
    {
        var info = model.GetForEachStatementInfo(forEach);
        var dispose = info.DisposeMethod;
        if (dispose == null)
            return false;

        if (SameMethod(dispose, target))
            return true;

        // Roslyn reports the interface method (IDisposable.Dispose) for a class enumerator that
        // implements it; the call dispatches to the enumerator's implementation.
        if (dispose.ContainingType?.TypeKind != TypeKind.Interface)
            return false;

        var enumeratorType = info.GetEnumeratorMethod?.ReturnType as INamedTypeSymbol;
        if (enumeratorType == null)
            return false;

        for (var type = enumeratorType; type != null; type = type.BaseType)
        {
            foreach (var iface in type.AllInterfaces.Append(type))
            {
                if (!SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, dispose.ContainingType.OriginalDefinition))
                    continue;

                var implementation = type.FindImplementationForInterfaceMember(dispose);
                if (implementation is IMethodSymbol implementationMethod && SameMethod(implementationMethod, target))
                    return true;
            }

            if (type.GetMembers(dispose.Name).OfType<IMethodSymbol>().Any(m => SameMethod(m, target)))
                return true;
        }

        return false;
    }

    private static bool UsingDisposes(SemanticModel model, UsingStatementSyntax usingStatement, IMethodSymbol target)
    {
        var resourceTypes = new List<ITypeSymbol>();
        if (usingStatement.Declaration != null)
        {
            foreach (var declarator in usingStatement.Declaration.Variables)
            {
                if (model.GetDeclaredSymbol(declarator) is ILocalSymbol local)
                    resourceTypes.Add(local.Type);
            }
        }
        else if (usingStatement.Expression != null)
        {
            var type = model.GetTypeInfo(usingStatement.Expression).Type;
            if (type != null)
                resourceTypes.Add(type);
        }

        return resourceTypes.Any(type => ResourceDisposesAsync(type, target));
    }

    private static bool AwaitUsingDeclarationDisposes(
        SemanticModel model,
        LocalDeclarationStatementSyntax declaration,
        IMethodSymbol target)
    {
        foreach (var declarator in declaration.Declaration.Variables)
        {
            if (model.GetDeclaredSymbol(declarator) is ILocalSymbol local &&
                ResourceDisposesAsync(local.Type, target))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ResourceDisposesAsync(ITypeSymbol resourceType, IMethodSymbol target)
    {
        if (resourceType is not INamedTypeSymbol named)
            return false;

        for (var type = named; type != null; type = type.BaseType)
        {
            foreach (var candidate in type.GetMembers("DisposeAsync").OfType<IMethodSymbol>())
            {
                if (candidate.Parameters.Length == 0 && !candidate.IsStatic && SameMethod(candidate, target))
                    return true;
            }
        }

        // Interface-typed resource: the call goes through IAsyncDisposable.DisposeAsync.
        foreach (var iface in named.AllInterfaces)
        {
            foreach (var candidate in iface.GetMembers("DisposeAsync").OfType<IMethodSymbol>())
            {
                if (candidate.Parameters.Length != 0)
                    continue;
                if (SameMethod(candidate, target))
                    return true;
                var implementation = named.FindImplementationForInterfaceMember(candidate);
                if (implementation is IMethodSymbol implementationMethod && SameMethod(implementationMethod, target))
                    return true;
            }
        }

        return false;
    }

    private static bool SameMethod(IMethodSymbol a, IMethodSymbol b) =>
        SymbolEqualityComparer.Default.Equals(a.OriginalDefinition, b.OriginalDefinition) ||
        SymbolEqualityComparer.Default.Equals(a, b);
}
