using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Organize;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Organize;

/// <summary>
/// Regression for #2902 / PR #3682 review: <c>remove_unused_usings</c> re-sorts with the default
/// <c>systemFirst</c> and must not move a non-System <c>global::</c> using (e.g. <c>global::Beta</c>)
/// relative to other non-System usings.
/// </summary>
public partial class RemoveUnusedUsingsOperationTests
{
    private const string UnusedLinqWithNonSystemGlobal = """
        using global::Beta;
        using Alpha;
        using Gamma;
        using System.Linq;

        namespace Alpha { public class A { } }
        namespace Beta { public class B { } }
        namespace Gamma { public class G { } }

        class P
        {
            static void M()
            {
                var a = new A();
                var b = new B();
                var g = new G();
            }
        }
        """;

    [SkippableFact]
    public async Task RemoveUnusedUsings_NonSystemGlobalQualified_KeepsMasterOrder()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnusedLinqWithNonSystemGlobal);
        var operation = new RemoveUnusedUsingsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new RemoveUnusedUsingsParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        Assert.Equal(1, result.UsingDirectivesRemoved);
        var usings = CSharpSyntaxTree.ParseText(await File.ReadAllTextAsync(workspace.SourcePath))
            .GetCompilationUnitRoot()
            .Usings
            .Select(u => u.Name!.ToString())
            .ToList();
        Assert.Equal(new[] { "Alpha", "Gamma", "global::Beta" }, usings);
    }
}
