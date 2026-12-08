using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Regression tests for #3428: find_callers and find_references missed GetEnumerator,
/// MoveNext, and Current bound by a collection-expression spread (<c>..</c>), while
/// foreach on the same type was already reported.
/// </summary>
public class FindReferencesCollectionSpreadEnumeratorTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;

        namespace App;
        public class Seq
        {
            public Cursor GetEnumerator() { return new Cursor(); }
        }
        public class Cursor
        {
            private int _i;
            public int Current => _i;
            public bool MoveNext() => ++_i <= 2;
        }
        public class Tags { }
        public static class TagsExt
        {
            public static IEnumerator<string> GetEnumerator(this Tags t) { yield return "a"; }
        }
        public static class Program
        {
            public static void Main()
            {
                int[] a = [0, .. new Seq()];
                List<int> seqList = [.. new Seq()];
                Span<int> seqSpan = [.. new Seq()];
                List<string> l = [.. new Tags()];
                string[] tagsArr = [.. new Tags()];
                Span<string> tagsSpan = [.. new Tags()];
                foreach (var x in new Seq()) { _ = x; }
            }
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
            if (index < 0)
                throw new InvalidOperationException($"token not found: {token} on {marker}");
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

    private static IReadOnlyList<(int Line, int Column)> SeqSpreadSites() =>
    [
        Position("int[] a =", ".."),
        Position("List<int> seqList =", ".."),
        Position("Span<int> seqSpan =", "..")
    ];

    private static IReadOnlyList<(int Line, int Column)> TagsSpreadSites() =>
    [
        Position("List<string> l =", ".."),
        Position("string[] tagsArr =", ".."),
        Position("Span<string> tagsSpan =", "..")
    ];

    private static (int Line, int Column) ForeachSite() => Position("foreach (var x in new Seq())", "foreach");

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
    public async Task FindReferences_InstanceGetEnumerator_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class Seq", "GetEnumerator"));

        foreach (var site in SeqSpreadSites())
            Assert.Contains(site, refs);
        Assert.Contains(ForeachSite(), refs);
        Assert.Equal(4, refs.Count);
    }

    [SkippableFact]
    public async Task FindCallers_InstanceGetEnumerator_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class Seq", "GetEnumerator"));

        foreach (var site in SeqSpreadSites())
            Assert.Contains(site, callers);
        Assert.Contains(ForeachSite(), callers);
        Assert.Equal(4, callers.Count);
    }

    [SkippableFact]
    public async Task FindReferences_MoveNext_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class Cursor", "MoveNext"));

        foreach (var site in SeqSpreadSites())
            Assert.Contains(site, refs);
        Assert.Contains(ForeachSite(), refs);
        Assert.Equal(4, refs.Count);
    }

    [SkippableFact]
    public async Task FindCallers_MoveNext_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class Cursor", "MoveNext"));

        foreach (var site in SeqSpreadSites())
            Assert.Contains(site, callers);
        Assert.Contains(ForeachSite(), callers);
        Assert.Equal(4, callers.Count);
    }

    [SkippableFact]
    public async Task FindReferences_Current_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class Cursor", "Current"));

        foreach (var site in SeqSpreadSites())
            Assert.Contains(site, refs);
        Assert.Contains(ForeachSite(), refs);
        Assert.Equal(4, refs.Count);
    }

    [SkippableFact]
    public async Task FindCallers_Current_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class Cursor", "Current"));

        foreach (var site in SeqSpreadSites())
            Assert.Contains(site, callers);
        Assert.Contains(ForeachSite(), callers);
        Assert.Equal(4, callers.Count);
    }

    [SkippableFact]
    public async Task FindReferences_ExtensionGetEnumerator_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class TagsExt", "GetEnumerator"));

        foreach (var site in TagsSpreadSites())
            Assert.Contains(site, refs);
        Assert.Equal(3, refs.Count);
    }

    [SkippableFact]
    public async Task FindCallers_ExtensionGetEnumerator_ReportsSpreadSites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class TagsExt", "GetEnumerator"));

        foreach (var site in TagsSpreadSites())
            Assert.Contains(site, callers);
        Assert.Equal(3, callers.Count);
    }

    [SkippableFact]
    public async Task FindReferences_InstanceGetEnumerator_ForeachStillReported_Control()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var refs = await ReferencesAsync(workspace, MethodPosition("class Seq", "GetEnumerator"));

        Assert.Single(refs, r => r == ForeachSite());
    }

    [SkippableFact]
    public async Task FindCallers_InstanceGetEnumerator_ForeachStillReported_Control()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var callers = await CallersAsync(workspace, MethodPosition("class Seq", "GetEnumerator"));

        Assert.Single(callers, r => r == ForeachSite());
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpCollectionSpread_" + Guid.NewGuid().ToString("N"));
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
