using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Regression tests for #3363: find_callers and find_references reported no uses of a
/// DisposeAsync() called implicitly by await using, and no uses of an enumerator's Dispose()
/// called implicitly at the end of a foreach, while plain using and foreach MoveNext/Current
/// were reported.
/// </summary>
public class FindReferencesImplicitDisposeTests
{
    private const string Source = """
        using System;
        using System.Threading.Tasks;

        public sealed class Res : IDisposable, IAsyncDisposable
        {
            public void Dispose() { Console.Write("D"); }
            public ValueTask DisposeAsync() { Console.Write("A"); return default; }
        }
        public sealed class Bag
        {
            public En GetEnumerator() => new En();
        }
        public sealed class En : IDisposable
        {
            int i;
            public int Current => i;
            public bool MoveNext() => i++ < 2;
            public void Dispose() { Console.Write("E"); }
        }
        public sealed class ABag { public AEn GetAsyncEnumerator(System.Threading.CancellationToken ct = default) => new AEn(); }
        public sealed class AEn : IAsyncDisposable
        {
            public int Current => 0;
            public ValueTask<bool> MoveNextAsync() => new ValueTask<bool>(false);
            public ValueTask DisposeAsync() { return default; }
        }
        public static class Program
        {
            static void UseSync() { using (var r = new Res()) { } }
            static void UseDecl() { using var r = new Res(); }
            static async Task UseAsync() { await using var r = new Res(); }
            static async Task UseAsyncStmt() { await using (Res r = new Res()) { } }
            static void Loop() { foreach (var x in new Bag()) { } }
            static async Task ALoop() { await foreach (var x in new ABag()) { } }
        }
        """;

    private static (int Line, int Column) Position(string marker, string token, int occurrence = 0)
    {
        var lines = Source.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains(marker, StringComparison.Ordinal))
                continue;
            var index = -1;
            for (var k = 0; k <= occurrence; k++)
                index = lines[i].IndexOf(token, index + 1, StringComparison.Ordinal);
            return (i + 1, index + 1);
        }

        throw new InvalidOperationException($"marker not found: {marker}");
    }

    private static (int Line, int Column) MethodPosition(string classMarker, string methodName)
    {
        var lines = Source.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.Contains(classMarker, StringComparison.Ordinal));
        for (var i = start; i < lines.Length; i++)
        {
            var index = 0;
            while ((index = lines[i].IndexOf(methodName, index, StringComparison.Ordinal)) >= 0)
            {
                var after = index + methodName.Length;
                var beforeOk = index == 0 || !char.IsLetterOrDigit(lines[i][index - 1]);
                var afterOk = after >= lines[i].Length || !char.IsLetterOrDigit(lines[i][after]);
                if (beforeOk && afterOk)
                    return (i + 1, index + 1);
                index++;
            }
        }

        throw new InvalidOperationException($"method not found: {methodName}");
    }

    private static async Task<List<(int Line, int Column)>> ReferencesAsync(TempWorkspace workspace, (int Line, int Column) target)
    {
        var result = await new FindReferencesOperation(workspace.Context).ExecuteAsync(new FindReferencesParams
        {
            SourceFile = workspace.SourcePath,
            Line = target.Line,
            Column = target.Column
        });
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!.References.Where(r => !r.IsDefinition).Select(r => (r.Line, r.Column)).ToList();
    }

    private static async Task<List<(int Line, int Column)>> CallersAsync(TempWorkspace workspace, (int Line, int Column) target)
    {
        var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.SourcePath,
            Line = target.Line,
            Column = target.Column
        });
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!.Callers.Select(c => (c.Line, c.Column)).ToList();
    }

    [SkippableFact]
    public async Task FindReferences_DisposeAsync_ReportsAwaitUsingSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class Res", "DisposeAsync"));

        var decl = Position("static async Task UseAsync()", "using");
        var stmt = Position("static async Task UseAsyncStmt()", "using");
        Assert.Contains(decl, refs);
        Assert.Contains(stmt, refs);
    }

    [SkippableFact]
    public async Task FindCallers_DisposeAsync_ReportsAwaitUsingSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class Res", "DisposeAsync"));

        Assert.Contains(Position("static async Task UseAsync()", "using"), callers);
        Assert.Contains(Position("static async Task UseAsyncStmt()", "using"), callers);
    }

    [SkippableFact]
    public async Task FindReferences_EnumeratorDispose_ReportsForeachSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class En ", "Dispose"));

        Assert.Contains(Position("static void Loop()", "foreach"), refs);
    }

    [SkippableFact]
    public async Task FindCallers_EnumeratorDispose_ReportsForeachSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class En ", "Dispose"));

        Assert.Contains(Position("static void Loop()", "foreach"), callers);
    }

    [SkippableFact]
    public async Task FindReferences_AsyncEnumeratorDisposeAsync_ReportsAwaitForeachSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class AEn", "DisposeAsync"));

        Assert.Contains(Position("static async Task ALoop()", "foreach"), refs);
    }

    [SkippableFact]
    public async Task FindCallers_AsyncEnumeratorDisposeAsync_ReportsAwaitForeachSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class AEn", "DisposeAsync"));

        Assert.Contains(Position("static async Task ALoop()", "foreach"), callers);
    }

    [SkippableFact]
    public async Task FindReferences_SyncDispose_PlainUsingReportedOnce_Control()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class Res", "Dispose"));

        var sync = Position("static void UseSync()", "using");
        var decl = Position("static void UseDecl()", "using");
        Assert.Single(refs, r => r == sync);
        Assert.Single(refs, r => r == decl);
        Assert.DoesNotContain(Position("static void Loop()", "foreach"), refs);
    }

    [SkippableFact]
    public async Task FindCallers_SyncDispose_PlainUsingReportedOnce_Control()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class Res", "Dispose"));

        Assert.Single(callers, r => r == Position("static void UseSync()", "using"));
        Assert.Single(callers, r => r == Position("static void UseDecl()", "using"));
    }

    // Calling-symbol shapes for #3363: the same shapes hold an explicit `Dispose()` call and an
    // implicit `foreach` / `await using` site. find_callers must report the same CallerName for both.
    private const string ShapesSource = """
        using System;
        using System.Threading.Tasks;

        public sealed class Bag { public En GetEnumerator() => new En(); }
        public sealed class En : IDisposable
        {
            int i;
            public int Current => i;
            public bool MoveNext() => i++ < 1;
            public void Dispose() { }
        }
        public sealed class ARes : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => default;
        }
        public class Shapes
        {
            public Action FieldLambda = () => { foreach (var x in new Bag()) { } /*FL-implicit*/ new En().Dispose(); /*FL-explicit*/ };

            public Shapes()
            {
                foreach (var x in new Bag()) { } /*C-implicit*/
                new En().Dispose(); /*C-explicit*/
            }

            public int Total
            {
                get
                {
                    foreach (var x in new Bag()) { } /*P-implicit*/
                    new En().Dispose(); /*P-explicit*/
                    return 0;
                }
            }

            public int this[int index]
            {
                get
                {
                    foreach (var x in new Bag()) { } /*I-implicit*/
                    new En().Dispose(); /*I-explicit*/
                    return index;
                }
            }

            public event Action Ev
            {
                add
                {
                    foreach (var x in new Bag()) { } /*E-implicit*/
                    new En().Dispose(); /*E-explicit*/
                }
                remove { }
            }

            public void Local()
            {
                void Inner()
                {
                    foreach (var x in new Bag()) { } /*LF-implicit*/
                    new En().Dispose(); /*LF-explicit*/
                }
                Inner();
            }

            public async Task AsyncMethod()
            {
                Func<Task> a = async () =>
                {
                    foreach (var x in new Bag()) { } /*L-implicit*/
                    await using var r = new ARes(); /*L-implicit-await*/
                    new En().Dispose(); /*L-explicit*/
                };
                await a();
            }
        }
        """;

    private static (int Line, int Column) Marker(string source, string marker, string token)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var comment = lines[i].IndexOf("/*" + marker + "*/", StringComparison.Ordinal);
            if (comment < 0)
                continue;
            var index = lines[i].LastIndexOf(token, comment, StringComparison.Ordinal);
            return (i + 1, index + 1);
        }

        throw new InvalidOperationException($"marker not found: {marker}");
    }

    private static async Task<(List<(string Name, int Line, int Column)> Callers, int Total)> CallersDetailedAsync(
        TempWorkspace workspace,
        (int Line, int Column) target,
        string? nameFilter = null,
        string? kindFilter = null)
    {
        var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.SourcePath,
            Line = target.Line,
            Column = target.Column,
            NameFilter = nameFilter,
            KindFilter = kindFilter
        });
        Assert.True(result.Success, result.Error?.Message);
        return (result.Data!.Callers.Select(c => (c.CallerName, c.Line, c.Column)).ToList(), result.Data.TotalCount);
    }

    private static (int Line, int Column) EnDisposeTarget() => TargetOn("public void Dispose()", "Dispose");

    private static (int Line, int Column) TargetOn(string declaration, string name)
    {
        var (line, column) = PositionIn(ShapesSource, declaration);
        return (line, column + declaration.IndexOf(name, StringComparison.Ordinal));
    }

    private static (int Line, int Column) PositionIn(string source, string marker)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var index = lines[i].IndexOf(marker, StringComparison.Ordinal);
            if (index >= 0)
                return (i + 1, index + 1);
        }

        throw new InvalidOperationException($"marker not found: {marker}");
    }

    [SkippableFact]
    public async Task FindCallers_ImplicitForeachSites_ReportSameCallerNameAsExplicitDisposeCalls()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ShapesSource);
        var (callers, _) = await CallersDetailedAsync(workspace, EnDisposeTarget());

        string NameAt(string marker, string token)
        {
            var (line, column) = Marker(ShapesSource, marker, token);
            var matches = callers.Where(c => c.Line == line && c.Column == column).ToList();
            Assert.Single(matches);
            return matches[0].Name;
        }

        var shapes = new[] { "FL", "C", "P", "I", "E", "LF", "L" };
        foreach (var shape in shapes)
        {
            var explicitName = NameAt(shape + "-explicit", "Dispose");
            var implicitName = NameAt(shape + "-implicit", "foreach");
            Assert.Equal(explicitName, implicitName);
        }

        Assert.Equal("FieldLambda", NameAt("FL-implicit", "foreach"));
        Assert.Equal(".ctor", NameAt("C-implicit", "foreach"));
        Assert.Equal("Total", NameAt("P-implicit", "foreach"));
        Assert.Equal("this[]", NameAt("I-implicit", "foreach"));
        Assert.Equal("Ev", NameAt("E-implicit", "foreach"));
        Assert.Equal("Inner", NameAt("LF-implicit", "foreach"));
        Assert.Equal("AsyncMethod", NameAt("L-implicit", "foreach"));
        Assert.Equal(14, callers.Count);
    }

    [SkippableTheory]
    [InlineData("Total", null, new[] { "P-explicit", "P-implicit" })]
    [InlineData("this[]", null, new[] { "I-explicit", "I-implicit" })]
    [InlineData("Ev", null, new[] { "E-explicit", "E-implicit" })]
    [InlineData("AsyncMethod", null, new[] { "L-explicit", "L-implicit" })]
    [InlineData("FieldLambda", null, new[] { "FL-explicit", "FL-implicit" })]
    [InlineData("get_", null, new string[] { })]
    [InlineData("add_", null, new string[] { })]
    [InlineData(null, "Property", new[] { "P-explicit", "P-implicit", "I-explicit", "I-implicit" })]
    [InlineData(null, "Event", new[] { "E-explicit", "E-implicit" })]
    [InlineData(null, "Field", new[] { "FL-explicit", "FL-implicit" })]
    public async Task FindCallers_ImplicitSites_NameAndKindFiltersJudgeCallingSymbol(
        string? nameFilter, string? kindFilter, string[] expectedMarkers)
    {
        await using var workspace = await TempWorkspace.CreateAsync(ShapesSource);
        var (callers, total) = await CallersDetailedAsync(
            workspace, EnDisposeTarget(), nameFilter, kindFilter);

        var expected = expectedMarkers
            .Select(m => Marker(ShapesSource, m, m.EndsWith("implicit", StringComparison.Ordinal) ? "foreach" : "Dispose"))
            .OrderBy(p => p.Line).ThenBy(p => p.Column)
            .ToList();
        var actual = callers.Select(c => (c.Line, c.Column)).OrderBy(p => p.Line).ThenBy(p => p.Column).ToList();
        Assert.Equal(expected, actual);
        Assert.Equal(expected.Count, total);
    }

    [SkippableFact]
    public async Task FindCallers_AwaitUsingInLambda_ReportsEnclosingMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ShapesSource);
        var target = TargetOn("public ValueTask DisposeAsync()", "DisposeAsync");
        var (callers, _) = await CallersDetailedAsync(workspace, target);

        var site = Marker(ShapesSource, "L-implicit-await", "using");
        var match = Assert.Single(callers, c => (c.Line, c.Column) == site);
        Assert.Equal("AsyncMethod", match.Name);

        var (filtered, _) = await CallersDetailedAsync(workspace, target, nameFilter: "AsyncMethod");
        Assert.Contains(filtered, c => (c.Line, c.Column) == site);
    }

    // Lambdas / anonymous methods nested inside accessors (#3363 review): the calling symbol must be
    // the property / indexer / event, the same as for an explicit Dispose() call in the same lambda.
    private const string AccessorLambdaSource = """
        using System;
        using System.Threading.Tasks;

        public sealed class Bag { public En GetEnumerator() => new En(); }
        public sealed class En : IDisposable
        {
            int i;
            public int Current => i;
            public bool MoveNext() => i++ < 1;
            public void Dispose() { }
        }
        public sealed class ARes : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => default;
        }
        public class AccessorLambdas
        {
            public int GetterProp
            {
                get
                {
                    Action a = () => { foreach (var x in new Bag()) { } /*GL-implicit*/ new En().Dispose(); /*GL-explicit*/ };
                    Func<Task> b = async () => { await using var r = new ARes(); /*GL-await*/ };
                    return 0;
                }
            }

            public int SetterProp
            {
                set
                {
                    Action a = delegate { foreach (var x in new Bag()) { } /*SL-implicit*/ new En().Dispose(); /*SL-explicit*/ };
                    Func<Task> b = async delegate { await using var r = new ARes(); /*SL-await*/ };
                    foreach (var x in new Bag()) { } /*SD-implicit*/
                }
            }

            public int this[int index]
            {
                get
                {
                    Action a = () => { foreach (var x in new Bag()) { } /*IL-implicit*/ new En().Dispose(); /*IL-explicit*/ };
                    Func<Task> b = async () => { await using var r = new ARes(); /*IL-await*/ };
                    return index;
                }
                set
                {
                    foreach (var x in new Bag()) { } /*ISD-implicit*/
                }
            }

            public event Action Ev
            {
                add
                {
                    Action a = () => { foreach (var x in new Bag()) { } /*EAL-implicit*/ new En().Dispose(); /*EAL-explicit*/ };
                    Func<Task> b = async () => { await using var r = new ARes(); /*EAL-await*/ };
                }
                remove
                {
                    Action a = delegate { foreach (var x in new Bag()) { } /*ERL-implicit*/ new En().Dispose(); /*ERL-explicit*/ };
                    Func<Task> b = async delegate { await using var r = new ARes(); /*ERL-await*/ };
                    foreach (var x in new Bag()) { } /*ERD-implicit*/
                }
            }

            public static int StaticProp
            {
                get
                {
                    foreach (var x in new Bag()) { } /*SP-implicit*/
                    return 0;
                }
            }
        }
        """;

    private static (int Line, int Column) AccessorTarget(string declaration, string name)
    {
        var (line, column) = PositionIn(AccessorLambdaSource, declaration);
        return (line, column + declaration.IndexOf(name, StringComparison.Ordinal));
    }

    private static string CallerNameAt(
        List<(string Name, int Line, int Column)> callers, string marker, string token)
    {
        var site = Marker(AccessorLambdaSource, marker, token);
        var match = Assert.Single(callers, c => (c.Line, c.Column) == site);
        return match.Name;
    }

    [SkippableFact]
    public async Task FindCallers_ImplicitForeachInLambdaInsideAccessor_ReportsPropertyIndexerOrEvent()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorLambdaSource);
        var (callers, _) = await CallersDetailedAsync(
            workspace, AccessorTarget("public void Dispose()", "Dispose"));

        foreach (var (shape, expected) in new[]
                 {
                     ("GL", "GetterProp"), ("SL", "SetterProp"), ("IL", "this[]"),
                     ("EAL", "Ev"), ("ERL", "Ev")
                 })
        {
            Assert.Equal(expected, CallerNameAt(callers, shape + "-explicit", "Dispose"));
            Assert.Equal(expected, CallerNameAt(callers, shape + "-implicit", "foreach"));
        }

        // Direct (non-lambda) sites in a setter, an indexer setter, and an event remove accessor.
        Assert.Equal("SetterProp", CallerNameAt(callers, "SD-implicit", "foreach"));
        Assert.Equal("this[]", CallerNameAt(callers, "ISD-implicit", "foreach"));
        Assert.Equal("Ev", CallerNameAt(callers, "ERD-implicit", "foreach"));
        Assert.Equal("StaticProp", CallerNameAt(callers, "SP-implicit", "foreach"));
    }

    [SkippableFact]
    public async Task FindCallers_AwaitUsingInLambdaInsideAccessor_ReportsPropertyIndexerOrEvent()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorLambdaSource);
        var (callers, _) = await CallersDetailedAsync(
            workspace, AccessorTarget("public ValueTask DisposeAsync()", "DisposeAsync"));

        Assert.Equal("GetterProp", CallerNameAt(callers, "GL-await", "using"));
        Assert.Equal("SetterProp", CallerNameAt(callers, "SL-await", "using"));
        Assert.Equal("this[]", CallerNameAt(callers, "IL-await", "using"));
        Assert.Equal("Ev", CallerNameAt(callers, "EAL-await", "using"));
        Assert.Equal("Ev", CallerNameAt(callers, "ERL-await", "using"));
        Assert.Equal(5, callers.Count);
    }

    [SkippableTheory]
    [InlineData(true, new[] { "SP-implicit" })]
    [InlineData(false, new[]
    {
        "GL-implicit", "GL-explicit", "SL-implicit", "SL-explicit", "SD-implicit",
        "IL-implicit", "IL-explicit", "ISD-implicit",
        "EAL-implicit", "EAL-explicit", "ERL-implicit", "ERL-explicit", "ERD-implicit"
    })]
    public async Task FindCallers_ImplicitSitesInAccessors_StaticFilterJudgesPropertyOrEvent(
        bool staticFilter, string[] expectedMarkers)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorLambdaSource);
        var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.SourcePath,
            Line = AccessorTarget("public void Dispose()", "Dispose").Line,
            Column = AccessorTarget("public void Dispose()", "Dispose").Column,
            StaticFilter = staticFilter
        });
        Assert.True(result.Success, result.Error?.Message);

        var expected = expectedMarkers
            .Select(m => Marker(AccessorLambdaSource, m, m.EndsWith("explicit", StringComparison.Ordinal) ? "Dispose" : "foreach"))
            .OrderBy(p => p.Line).ThenBy(p => p.Column)
            .ToList();
        var actual = result.Data!.Callers.Select(c => (c.Line, c.Column)).OrderBy(p => p.Line).ThenBy(p => p.Column).ToList();
        Assert.Equal(expected, actual);
        Assert.Equal(expected.Count, result.Data.TotalCount);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpImplicitDispose_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Foo.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(sourcePath, source);

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace { DirectoryPath = directory, SourcePath = sourcePath, Context = context };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { /* ignore */ }
                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try { Directory.Delete(DirectoryPath, recursive: true); } catch { /* ignore locked temp files */ }
            });
        }
    }
}
