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
            public static bool operator true(Flag f) => f._on;
            public static bool operator false(Flag f) => !f._on;
            public static Flag operator &(Flag a, Flag b) => new(a._on & b._on);
            public static Flag operator |(Flag a, Flag b) => new(a._on | b._on);
        }
        public static class Program
        {
            public static void Main()
            {
                var on = new Flag(true);
                var off = new Flag(false);
                if (on) System.Console.WriteLine("if");
                System.Console.WriteLine(off ? "yes" : "no");
                if (on && off) System.Console.WriteLine("and");
                if (off || on) System.Console.WriteLine("or");
            }
        }
        """;

    // User-defined ! / - under the implicit is-true test, and parenthesized conditions.
    private const string UnaryConditionSource = """
        public readonly struct Flag
        {
            private readonly bool _on;
            public Flag(bool on) => _on = on;
            public static bool operator true(Flag f) => f._on;
            public static bool operator false(Flag f) => !f._on;
            public static Flag operator !(Flag f) => new(!f._on);
            public static Flag operator -(Flag f) => new(!f._on);
        }
        public static class Program
        {
            public static void Main()
            {
                var f = new Flag(true);
                if (!f) { }
                if (-f) { }
                var x = f ? !f ? 1 : 2 : 3;
                if ((!f)) { }
                if (((f))) { }
            }
        }
        """;

    // Derived-to-base implicit conversion under the implicit is-true test.
    private const string DerivedSource = """
        public class Base
        {
            public static bool operator true(Base b) => true;
            public static bool operator false(Base b) => false;
            public static Base operator &(Base a, Base b) => a;
            public static Base operator |(Base a, Base b) => a;
        }
        public class Derived : Base { }
        public static class Program
        {
            public static void Main()
            {
                Derived d = new();
                if (d) { }
                if (d && d) { }
            }
        }
        """;

    // Implicit sites inside lambdas: the caller is the member / field declaring the lambda, as for
    // an ordinary call. A local function stays its own caller.
    private const string LambdaSource = """
        public readonly struct Flag
        {
            private readonly bool _on;
            public Flag(bool on) => _on = on;
            public static bool operator true(Flag f) => f._on;
            public static bool operator false(Flag f) => !f._on;
        }
        public static class Program
        {
            static System.Func<Flag, int> L = f => f ? 1 : 2;
            static System.Func<Flag, int> L2 = f => G(f);
            static int G(Flag f) => 0;
            public static void Main()
            {
                System.Func<int> lam = () => new Flag(true) ? 1 : 0;
                System.Func<int> lam2 = () => G(default);
                int Local(Flag f)
                {
                    System.Func<int> l = () => f ? 1 : 0;
                    return l();
                }
            }
        }
        """;

    private const string NestedAndSource = """
        public readonly struct Flag
        {
            private readonly bool _on;
            public Flag(bool on) => _on = on;
            public static bool operator true(Flag f) => f._on;
            public static bool operator false(Flag f) => !f._on;
            public static Flag operator &(Flag a, Flag b) => new(a._on & b._on);
            public static Flag operator |(Flag a, Flag b) => new(a._on | b._on);
        }
        public static class Program
        {
            public static void Main()
            {
                var f = new Flag(true);
                var g = new Flag(false);
                if (f && g && f) { }
            }
        }
        """;

    // Implicit sites in accessor bodies (and a lambda inside a getter): the caller is the property /
    // event / indexer, as SymbolFinder reports an ordinary call in the same accessor.
    private const string AccessorSource = """
        public readonly struct Flag
        {
            private readonly bool _on;
            public Flag(bool on) => _on = on;
            public static bool operator true(Flag f) => f._on;
            public static bool operator false(Flag f) => !f._on;
        }
        public class Holder
        {
            public int P
            {
                get { Flag f = new(true); return f ? 1 : 2; }
                set { Flag f = new(true); if (f) { } }
            }
            public event System.Action E
            {
                add { Flag f = new(true); if (f) { } }
                remove { Flag f = new(true); if (f) { } }
            }
            public int this[int i]
            {
                get { Flag f = new(true); return f ? i : 0; }
                set { Flag f = new(true); if (f) { } }
            }
            public int Q
            {
                get { System.Func<Flag, int> l = f => f ? 1 : 2; return l(new Flag(true)); }
            }
            public int R
            {
                get { G(); return 0; }
            }
            static void G() { }
        }
        """;

    private static string Sites(IEnumerable<ReferenceLocationInfo> refs) =>
        string.Join(", ", refs.Select(r => $"{r.Line}:{r.Column}{(r.IsDefinition ? "d" : "")}"));

    private static async Task<string> ReferenceSitesAsync(TempWorkspace workspace, string symbolName)
    {
        var result = await new FindReferencesOperation(workspace.Context).ExecuteAsync(new FindReferencesParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbolName
        });
        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.Data);
        Assert.Equal(result.Data.References.Count, result.Data.TotalCount);
        return string.Join(", ", result.Data.References
            .Select(r => $"{r.Line}:{r.Column}{(r.IsDefinition ? "d" : "")}")
            .OrderBy(s => s, StringComparer.Ordinal));
    }

    private static async Task<string> CallerSitesAsync(TempWorkspace workspace, string symbolName)
    {
        var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbolName
        });
        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.Data);
        Assert.Equal(result.Data.Callers.Count, result.Data.TotalCount);
        return string.Join(", ", result.Data.Callers
            .Select(c => $"{c.CallerName}@{c.Line}:{c.Column}")
            .OrderBy(s => s, StringComparer.Ordinal));
    }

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

    [SkippableFact]
    public async Task FindReferences_UnaryConditionAndParentheses_ReportImplicitTrueTest()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnaryConditionSource);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
        // L7 (!f) and L8 (-f) are the explicit operators' own definitions / bodies; the implicit
        // is-true tests are on L15, L16, L17 (f and !f), L18 and L19.
        Assert.Equal("15:13, 16:13, 17:17, 17:21, 18:14, 19:15, 5:33d", await ReferenceSitesAsync(workspace, "op_True"));
    }

    [SkippableFact]
    public async Task FindReferences_DerivedToBaseConversion_ReportsBaseImplicitTrueTest()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedSource);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
        Assert.Equal("14:13, 15:13, 3:33d", await ReferenceSitesAsync(workspace, "op_True"));
        Assert.Equal("15:13, 4:33d", await ReferenceSitesAsync(workspace, "op_False"));
    }

    [SkippableFact]
    public async Task FindCallers_LambdaSites_ReportDeclaringMemberOrField()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LambdaSource);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
        // Ordinary calls: field lambda -> L2, lambda in Main -> Main.
        Assert.Equal("L2@11:45, Main@16:39", await CallerSitesAsync(workspace, "G"));
        // Implicit op_True sites: field lambda -> L, lambdas in Main / local function -> Main / Local.
        Assert.Equal("L@10:44, Local@19:40, Main@15:38", await CallerSitesAsync(workspace, "op_True"));
    }

    [SkippableFact]
    public async Task FindReferences_NestedConditionalAnd_ReportsOneSitePerPosition()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedAndSource);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
        Assert.Equal("16:13, 6:33d", await ReferenceSitesAsync(workspace, "op_False"));
    }

    [SkippableFact]
    public async Task FindCallers_AccessorSites_ReportPropertyEventOrIndexer()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
        // Ordinary call in the R getter -> R.
        Assert.Equal("R@31:15", await CallerSitesAsync(workspace, "G"));
        // Implicit op_True sites: P get / set -> P, E add / remove -> E, indexer get / set -> this[],
        // lambda in Q getter -> Q.
        Assert.Equal("E@17:39, E@18:42, P@12:42, P@13:39, Q@27:47, this[]@22:42, this[]@23:39", await CallerSitesAsync(workspace, "op_True"));
    }
}
