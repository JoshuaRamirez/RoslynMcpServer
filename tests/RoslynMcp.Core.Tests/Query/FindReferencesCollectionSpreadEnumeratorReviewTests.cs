using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Review follow-ups for #3428 (collection-spread enumerator sites in find_references /
/// find_callers): the calling symbol of a spread inside a lambda, extension GetEnumerator bound
/// with the usings in scope, operands the compiler copies instead of enumerating, and the
/// interface / override hierarchy. The types and the spread sites live in separate files.
/// </summary>
public class FindReferencesCollectionSpreadEnumeratorReviewTests
{
    private const string TypesFile = "Types.cs";
    private const string UsesFile = "Uses.cs";
    private const string TagsFile = "Tags.cs";

    private static readonly Dictionary<string, string> Files = new()
    {
        [TypesFile] = """
            using System.Collections;
            using System.Collections.Generic;

            namespace App;
            public struct Cur
            {
                private int _i;
                public int Current => _i;
                public bool MoveNext() => ++_i <= 2;
            }
            public class Seq { public Cur GetEnumerator() => new Cur(); }
            public interface ISeq { Cur GetEnumerator(); }
            public class Impl : ISeq { public Cur GetEnumerator() => new Cur(); }
            public class Other : ISeq { public Cur GetEnumerator() => new Cur(); }
            public class Base { public virtual Cur GetEnumerator() => new Cur(); }
            public class Derived : Base { public override Cur GetEnumerator() => new Cur(); }
            public class Bag : IEnumerable<int>
            {
                public void Add(int x) { }
                public IEnumerator<int> GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            """,
        [UsesFile] = """
            using System;
            using System.Collections.Generic;
            using System.Collections.Immutable;

            namespace App;
            public class Runner
            {
                public static int[] Field = [.. new Seq()];
                public int[] Prop { get { return [.. new Seq()]; } }
                public int[] Arrow => [.. new Seq()];
                public void Run()
                {
                    Func<int[]> lambdaSpread = () => [.. new Seq()];
                    Action anonSpread = delegate { int[] y = [.. new Seq()]; };
                    int[] Local() => [.. new Seq()];
                    Action lambdaForeach = () => { foreach (var q in new Seq()) { _ = q; } };
                    _ = Local();
                }
                public void Hier(ISeq iface, Impl impl, Base bs, Derived dv, Other other)
                {
                    int[] viaIface = [.. iface];
                    int[] viaImpl = [.. impl];
                    int[] viaBase = [.. bs];
                    int[] viaDerived = [.. dv];
                    int[] viaOther = [.. other];
                }
                public void Copied(Span<int> sp, ReadOnlySpan<int> ros, List<int> list, int[] arr, ImmutableArray<int> imm)
                {
                    int[] copySpan = [0, .. sp];
                    List<int> copyRos = [0, .. ros];
                    int[] copyList = [0, .. list];
                    IEnumerable<int> copyArr = [0, .. arr];
                    Bag copyArrIntoBag = [0, .. arr];
                    int[] copyImm = [0, .. imm];
                }
                public void Enumerated(Span<int> sp, ReadOnlySpan<int> ros, List<int> list)
                {
                    Bag enumSpan = [0, .. sp];
                    Bag enumRos = [0, .. ros];
                    HashSet<int> enumList = [0, .. list];
                }
                public void Targets(Span<int> sp, ReadOnlySpan<int> ros, List<int> list, int[] arr)
                {
                    _ = sp.GetEnumerator();
                    _ = ros.GetEnumerator();
                    _ = list.GetEnumerator();
                    _ = arr.GetEnumerator();
                }
            }
            """,
        [TagsFile] = """
            using System.Collections.Generic;
            using N2;

            namespace Lib
            {
                public class Tags { }
            }
            namespace N1
            {
                public static class FirstExt
                {
                    public static IEnumerator<string> GetEnumerator(this Lib.Tags t) { yield return "1"; }
                }
            }
            namespace N2
            {
                public static class SecondExt
                {
                    public static IEnumerator<string> GetEnumerator(this Lib.Tags t) { yield return "2"; }
                }
            }
            namespace UseSite
            {
                public class TagUser
                {
                    public string[] Spread(Lib.Tags t) => [.. t];
                    public void Loop(Lib.Tags t) { foreach (var s in t) { _ = s; } }
                }
            }
            """
    };

    private static (int Line, int Column) Position(string file, string marker, string token, int occurrence = 0)
    {
        var lines = Files[file].Replace("\r\n", "\n").Split('\n');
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

    private static (int Line, int Column) Spread(string marker) => Position(UsesFile, marker, "..");

    private static async Task<List<(string File, int Line, int Column)>> ReferencesAsync(
        TempWorkspace workspace, string file, (int Line, int Column) target)
    {
        var result = await new FindReferencesOperation(workspace.Context).ExecuteAsync(new FindReferencesParams
        {
            SourceFile = workspace.PathOf(file),
            Line = target.Line,
            Column = target.Column
        });
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!.References.Where(r => !r.IsDefinition)
            .Select(r => (Path.GetFileName(r.File), r.Line, r.Column)).ToList();
    }

    private static async Task<List<CallerInfo>> CallersAsync(
        TempWorkspace workspace, string file, (int Line, int Column) target,
        string? nameFilter = null, string? kindFilter = null)
    {
        var result = await new FindCallersOperation(workspace.Context).ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf(file),
            Line = target.Line,
            Column = target.Column,
            NameFilter = nameFilter,
            KindFilter = kindFilter
        });
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!.Callers.ToList();
    }

    private static (int Line, int Column) SeqGetEnumerator() => Position(TypesFile, "public class Seq", "GetEnumerator");

    private static string? CallerAt(List<CallerInfo> callers, (int Line, int Column) site) =>
        callers.SingleOrDefault(c => c.Line == site.Line && c.Column == site.Column
            && Path.GetFileName(c.File) == UsesFile)?.CallerName;

    [SkippableFact]
    public async Task FindCallers_SpreadInLambda_ReportsContainingMemberLikeRoslyn()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var callers = await CallersAsync(workspace, TypesFile, SeqGetEnumerator());

        var roslynForeachCaller = CallerAt(callers, Position(UsesFile, "lambdaForeach", "foreach"));
        Assert.Equal("Run", roslynForeachCaller);
        Assert.Equal(roslynForeachCaller, CallerAt(callers, Spread("lambdaSpread")));
        Assert.Equal("Run", CallerAt(callers, Spread("anonSpread")));
        Assert.Equal("Local", CallerAt(callers, Spread("int[] Local()")));
        Assert.Equal("Prop", CallerAt(callers, Spread("public int[] Prop")));
        Assert.Equal("Arrow", CallerAt(callers, Spread("public int[] Arrow")));
        Assert.Equal("Field", CallerAt(callers, Spread("public static int[] Field")));
        Assert.DoesNotContain(callers, c => string.IsNullOrEmpty(c.CallerName));
    }

    [SkippableFact]
    public async Task FindCallers_SpreadInLambda_NameFilterJudgesContainingMember()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var callers = await CallersAsync(workspace, TypesFile, SeqGetEnumerator(), nameFilter: "Run");

        var sites = callers.Select(c => (c.Line, c.Column)).ToList();
        Assert.Contains(Spread("lambdaSpread"), sites);
        Assert.Contains(Spread("anonSpread"), sites);
        Assert.Contains(Position(UsesFile, "lambdaForeach", "foreach"), sites);
        Assert.Equal(3, callers.Count);
        Assert.All(callers, c => Assert.Equal("Run", c.CallerName));
    }

    [SkippableFact]
    public async Task FindCallers_SpreadInLambda_KindFilterJudgesContainingMember()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);

        var methods = await CallersAsync(workspace, TypesFile, SeqGetEnumerator(), kindFilter: "Method");
        var methodSites = methods.Select(c => (c.Line, c.Column)).ToList();
        Assert.Contains(Spread("lambdaSpread"), methodSites);
        Assert.Contains(Spread("anonSpread"), methodSites);
        Assert.Contains(Spread("int[] Local()"), methodSites);

        var properties = await CallersAsync(workspace, TypesFile, SeqGetEnumerator(), kindFilter: "Property");
        Assert.Equal(
            new[] { Spread("public int[] Prop"), Spread("public int[] Arrow") }.OrderBy(s => s.Line),
            properties.Select(c => (c.Line, c.Column)).OrderBy(s => s.Line));
    }

    [SkippableFact]
    public async Task FindReferences_ExtensionGetEnumerator_UsesOnlyTheExtensionInScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var spreadSite = (TagsFile, Position(TagsFile, "public string[] Spread", "..").Line,
            Position(TagsFile, "public string[] Spread", "..").Column);

        var second = await ReferencesAsync(workspace, TagsFile, Position(TagsFile, "yield return \"2\"", "GetEnumerator"));
        Assert.Contains(spreadSite, second);

        var first = await ReferencesAsync(workspace, TagsFile, Position(TagsFile, "yield return \"1\"", "GetEnumerator"));
        Assert.DoesNotContain(spreadSite, first);
        Assert.DoesNotContain(first, r => r.File == TagsFile && r.Line == spreadSite.Item2);
    }

    [SkippableFact]
    public async Task FindCallers_ExtensionGetEnumerator_UsesOnlyTheExtensionInScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var spread = Position(TagsFile, "public string[] Spread", "..");

        var second = await CallersAsync(workspace, TagsFile, Position(TagsFile, "yield return \"2\"", "GetEnumerator"));
        Assert.Contains(second, c => c.Line == spread.Line && c.Column == spread.Column && c.CallerName == "Spread");

        var first = await CallersAsync(workspace, TagsFile, Position(TagsFile, "yield return \"1\"", "GetEnumerator"));
        Assert.DoesNotContain(first, c => c.Line == spread.Line);
    }

    [SkippableTheory]
    [InlineData("_ = sp.GetEnumerator()", "copySpan", "enumSpan")]
    [InlineData("_ = ros.GetEnumerator()", "copyRos", "enumRos")]
    [InlineData("_ = list.GetEnumerator()", "copyList", "enumList")]
    public async Task FindReferences_SpanCopiedOperand_NotReported_AddBuiltTarget_Reported(
        string targetMarker, string copiedMarker, string enumeratedMarker)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var refs = await ReferencesAsync(workspace, UsesFile, Position(UsesFile, targetMarker, "GetEnumerator"));

        Assert.DoesNotContain((UsesFile, Spread(copiedMarker).Line, Spread(copiedMarker).Column), refs);
        Assert.Contains((UsesFile, Spread(enumeratedMarker).Line, Spread(enumeratedMarker).Column), refs);
        Assert.DoesNotContain(refs, r => r.File == UsesFile && r.Line == Spread("copyImm").Line);
    }

    [SkippableTheory]
    [InlineData("_ = sp.GetEnumerator()", "copySpan")]
    [InlineData("_ = ros.GetEnumerator()", "copyRos")]
    [InlineData("_ = list.GetEnumerator()", "copyList")]
    [InlineData("_ = arr.GetEnumerator()", "copyArr")]
    [InlineData("_ = arr.GetEnumerator()", "copyArrIntoBag")]
    public async Task FindCallers_CopiedOperand_NotReported(string targetMarker, string copiedMarker)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var callers = await CallersAsync(workspace, UsesFile, Position(UsesFile, targetMarker, "GetEnumerator"));

        Assert.DoesNotContain(callers, c => c.Line == Spread(copiedMarker).Line);
        Assert.Contains(callers, c => c.Line == Position(UsesFile, targetMarker, "GetEnumerator").Line);
    }

    [SkippableFact]
    public async Task FindReferences_ArrayOperand_NeverReported()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var refs = await ReferencesAsync(workspace, UsesFile, Position(UsesFile, "_ = arr.GetEnumerator()", "GetEnumerator"));

        Assert.DoesNotContain(refs, r => r.File == UsesFile && r.Line == Spread("copyArr").Line);
        Assert.DoesNotContain(refs, r => r.File == UsesFile && r.Line == Spread("copyArrIntoBag").Line);
    }

    [SkippableTheory]
    [InlineData("public interface ISeq", "viaIface,viaImpl,viaOther", "viaBase,viaDerived")]
    [InlineData("public class Impl", "viaIface,viaImpl", "viaOther,viaBase,viaDerived")]
    [InlineData("public class Base", "viaBase,viaDerived", "viaIface,viaImpl,viaOther")]
    [InlineData("public class Derived", "viaBase,viaDerived", "viaIface,viaImpl,viaOther")]
    public async Task FindReferencesAndCallers_Hierarchy_MatchesInterfaceAndOverrideChains(
        string typeMarker, string expected, string unexpected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var target = Position(TypesFile, typeMarker, "GetEnumerator");
        var refs = await ReferencesAsync(workspace, TypesFile, target);
        var callers = await CallersAsync(workspace, TypesFile, target);

        foreach (var marker in expected.Split(','))
        {
            var site = Spread(marker);
            Assert.Contains((UsesFile, site.Line, site.Column), refs);
            Assert.Contains(callers, c => c.Line == site.Line && c.Column == site.Column && c.CallerName == "Hier");
        }

        foreach (var marker in unexpected.Split(','))
        {
            var site = Spread(marker);
            Assert.DoesNotContain((UsesFile, site.Line, site.Column), refs);
            Assert.DoesNotContain(callers, c => c.Line == site.Line && c.Column == site.Column);
        }
    }

    [SkippableFact]
    public async Task FindReferences_Current_MatchesSpreadSitesInOtherFile()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var refs = await ReferencesAsync(workspace, TypesFile, Position(TypesFile, "public int Current", "Current"));

        foreach (var marker in new[] { "lambdaSpread", "anonSpread", "viaIface", "viaDerived" })
            Assert.Contains((UsesFile, Spread(marker).Line, Spread(marker).Column), refs);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public string PathOf(string file) => Path.Combine(DirectoryPath, file);

        public static async Task<TempWorkspace> CreateAsync(IReadOnlyDictionary<string, string> files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpSpreadReview_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
                  </PropertyGroup>
                </Project>
                """);
            foreach (var (name, text) in files)
                await File.WriteAllTextAsync(Path.Combine(directory, name), text);

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                foreach (var name in files.Keys)
                {
                    if (context.GetDocumentByPath(Path.Combine(directory, name)) == null)
                    {
                        context.Dispose();
                        throw new InvalidOperationException($"Workspace loaded but did not include {name}.");
                    }
                }

                return new TempWorkspace { DirectoryPath = directory, Context = context };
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
