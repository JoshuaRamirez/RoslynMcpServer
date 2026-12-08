using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Regression tests for #3362: find_references / find_callers reported zero
/// uses for user-defined operator true / operator false invoked implicitly
/// (if (flag), flag ? a : b, flag &amp;&amp; other, flag || other).
/// </summary>
public class FindImplicitTrueFalseOperatorTests
{
    private const string Source = """
        public readonly struct Flag
        {
            private readonly bool _on;
            public Flag(bool on) => _on = on;
            public static bool operator true(Flag f) => f._on;          // L5
            public static bool operator false(Flag f) => !f._on;        // L6
            public static Flag operator &(Flag a, Flag b) => new(a._on & b._on);
            public static Flag operator |(Flag a, Flag b) => new(a._on | b._on);
        }
        public static class Program
        {
            public static void Main()
            {
                var on = new Flag(true);
                var off = new Flag(false);
                if (on) System.Console.WriteLine("if");                  // L16: op_True(on)
                System.Console.WriteLine(off ? "yes" : "no");            // L17: op_True(off)
                if (on && off) System.Console.WriteLine("and");          // L18: op_False(on), op_BitwiseAnd, op_True(result)
                if (off || on) System.Console.WriteLine("or");           // L19: op_True(off), op_BitwiseOr, op_True(result)
            }
        }
        """;

    private static string Sites(IEnumerable<ReferenceLocationInfo> refs) =>
        string.Join(", ", refs.Select(r => $"{r.Line}:{r.Column}{(r.IsDefinition ? "d" : "")}"));

    [SkippableTheory]
    [InlineData("op_True", new[] { 5, 16, 17, 18, 19 })]
    [InlineData("op_False", new[] { 6, 18 })]
    [InlineData("op_BitwiseAnd", new[] { 7, 18 })]
    [InlineData("op_BitwiseOr", new[] { 8, 19 })]
    public async Task FindReferences_TrueFalseOperators_IncludeImplicitUses(string symbolName, int[] expectedLines)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new FindReferencesOperation(workspace.Context).ExecuteAsync(new FindReferencesParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbolName
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.Data);
        var lines = result.Data.References.Select(r => r.Line).OrderBy(l => l).ToArray();
        Assert.True(expectedLines.SequenceEqual(lines), $"{symbolName}: {Sites(result.Data.References)}");
        Assert.Equal(expectedLines.Length, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("op_True", 4)]
    [InlineData("op_False", 1)]
    [InlineData("op_BitwiseAnd", 1)]
    [InlineData("op_BitwiseOr", 1)]
    public async Task FindCallers_TrueFalseOperators_IncludeImplicitUses(string symbolName, int expectedCount)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbolName
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.Data);
        var sites = string.Join(", ", result.Data.Callers.Select(c => $"{c.CallerName}@{c.Line}:{c.Column}"));
        Assert.True(expectedCount == result.Data.TotalCount, $"{symbolName}: {sites}");
        Assert.All(result.Data.Callers, c => Assert.Equal("Main", c.CallerName));
    }
}
