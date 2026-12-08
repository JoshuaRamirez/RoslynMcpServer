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
