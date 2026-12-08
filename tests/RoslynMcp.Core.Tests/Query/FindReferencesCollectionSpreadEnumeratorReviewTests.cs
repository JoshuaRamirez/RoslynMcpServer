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
    private const string MoreFile = "More.cs";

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
            """,
        [MoreFile] = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Runtime.CompilerServices;

            namespace App;
            public struct PCur { private int _i; public int Current => _i; public bool MoveNext() => ++_i <= 2; }
            public class PSeq { public PCur GetEnumerator() => new PCur(); }
            public ref struct RSeq { public PCur GetEnumerator() => new PCur(); }
            public class PPat : IEnumerable<int>
            {
                public PCur GetEnumerator() => new PCur(); // PPat pattern
                IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() { yield break; }
            }
            public struct PPatS : IEnumerable<int>
            {
                public PCur GetEnumerator() => new PCur(); // PPatS pattern
                IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() { yield break; }
            }
            public class CurC { public int Current => 0; public bool MoveNext() => false; }
            public class PubC : IEnumerable<int>
            {
                public CurC GetEnumerator() => new CurC(); // PubC pattern
                IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() { yield break; }
            }
            public class PubD : IEnumerable<int>
            {
                public CurC GetEnumerator() => new CurC(); // PubD pattern
                IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() { yield break; }
            }
            public struct PubS : IEnumerable<int>
            {
                public CurC GetEnumerator() => new CurC(); // PubS pattern
                IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() { yield break; }
            }
            public class PubImpl : IEnumerable<int>
            {
                public IEnumerator<int> GetEnumerator() { yield break; } // PubImpl public
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public interface ICur { int Current { get; } bool MoveNext(); }
            public interface IXSeq { ICur GetEnumerator(); }
            public class XCur : ICur
            {
                int ICur.Current => 0;
                bool ICur.MoveNext() => false;
            }
            public class XSeq : IXSeq { ICur IXSeq.GetEnumerator() => new XCur(); }
            public class EIE : IEnumerable<int>
            {
                IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield break; } // EIE explicit
                IEnumerator IEnumerable.GetEnumerator() { yield break; }
            }
            [CollectionBuilder(typeof(MyCollBuilder), nameof(MyCollBuilder.Create))]
            public class MyColl<T> : IEnumerable<T>
            {
                public IEnumerator<T> GetEnumerator() { yield break; }
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public static class MyCollBuilder { public static MyColl<T> Create<T>(ReadOnlySpan<T> items) => new MyColl<T>(); }
            public class More
            {
                public More(int[] x) { }
                public More() : this([.. new PSeq()]) { } // ctorSpread
                public int[] this[int i] => [.. new PSeq()]; // indexerSpread
                public static int[] operator +(More a, More b) => [.. new PSeq()]; // operatorSpread
                public void InterfaceTargets(List<int> list, PPat pp, PPatS ps)
                {
                    IEnumerable<int> ifaceSeq = [0, .. new PSeq()];
                    IList<int> ilistSeq = [0, .. new PSeq()];
                    IEnumerable<int> ifaceList = [0, .. list];
                    IList<int> ilistList = [0, .. list];
                    IEnumerable<int> ifacePat = [0, .. pp];
                    int[] patArr = [.. pp];
                    IEnumerable<int> ifacePatS = [0, .. ps];
                    int[] patSArr = [.. ps];
                }
                public void ClassEnumeratorNonAdd(PubD pd)
                {
                    int[] pdArr = [.. pd];
                    int[] pdArrPre = [0, .. pd];
                    List<int> pdList = [0, .. pd];
                    IEnumerable<int> pdIface = [0, .. pd];
                    IList<int> pdIlist = [0, .. pd];
                    Span<int> pdSpan = [0, .. pd];
                }
                public void ClassEnumeratorAdd(PubC pc)
                {
                    HashSet<int> pcSet = [.. pc];
                    Bag pcBag = [0, .. pc];
                }
                public void StructOperandClassEnumerator(PubS ps)
                {
                    int[] psArr = [.. ps];
                    List<int> psList = [0, .. ps];
                }
                public void Builders(List<int> list, ImmutableArray<int> imm)
                {
                    MyColl<int> builtSeq = [0, .. new PSeq()];
                    MyColl<int> builtList = [0, .. list];
                    ImmutableArray<int> builtImm = [0, .. list];
                    Bag immBag = [0, .. imm];
                    _ = imm.GetEnumerator();
                    _ = list.GetEnumerator();
                }
                public void Strings(string str)
                {
                    HashSet<char> strSet = [.. str];
                    char[] strArr = [.. str];
                    List<char> strList = [.. str];
                    _ = str.GetEnumerator();
                }
                public void Collections(PubImpl pi, HashSet<int> hs)
                {
                    int[] pubSolo = [.. pi];
                    int[] pubPre = [0, .. pi];
                    List<int> pubList = [.. pi];
                    Bag pubBag = [0, .. pi];
                    int[] hsArr = [.. hs];
                    List<int> hsList = [.. hs];
                    Bag hsBag = [.. hs];
                    _ = hs.GetEnumerator();
                }
                public void RefStructs(RSeq rs)
                {
                    int[] refArr = [.. rs];
                    Bag refBag = [.. rs];
                }
                public void Gen<TS, TE>(TS s, TE e) where TS : PSeq where TE : IEnumerable<int>
                {
                    int[] genSeq = [.. s];
                    int[] genEnum = [.. e];
                    Bag genBag = [.. e];
                }
                public void Explicit(IXSeq xs, XSeq ex, IEnumerable<int> ie)
                {
                    int[] explViaIface = [.. xs];
                    int[] explViaCast = [.. (IXSeq)ex];
                    foreach (var x in xs) { _ = x; }
                    Bag explIe = [.. ie];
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

    /// <summary>Every spread (<c>..</c>) token in every file, so asserts can compare exact site sets.</summary>
    private static List<(string File, int Line, int Column)> AllSpreadTokens()
    {
        var sites = new List<(string File, int Line, int Column)>();
        foreach (var (file, text) in Files)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var index = -1;
                while ((index = lines[i].IndexOf("[..", index + 1, StringComparison.Ordinal)) >= 0)
                    sites.Add((file, i + 1, index + 2));
                index = -1;
                while ((index = lines[i].IndexOf(", ..", index + 1, StringComparison.Ordinal)) >= 0)
                    sites.Add((file, i + 1, index + 3));
            }
        }

        return sites;
    }

    private static (string File, int Line, int Column) MoreSpread(string marker)
    {
        var position = Position(MoreFile, marker, "..");
        return (MoreFile, position.Line, position.Column);
    }

    private static async Task AssertExactSpreadSitesAsync(
        string targetFile, (int Line, int Column) target, string expectedMarkers, string? expectedCallerNames = null)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var spreads = AllSpreadTokens();
        var expected = expectedMarkers.Length == 0
            ? new List<(string File, int Line, int Column)>()
            : expectedMarkers.Split(',').Select(MoreSpread).OrderBy(s => s.Line).ToList();

        var refs = await ReferencesAsync(workspace, targetFile, target);
        Assert.Equal(expected, refs.Where(spreads.Contains).OrderBy(s => s.File).ThenBy(s => s.Line).ToList());

        var callers = await CallersAsync(workspace, targetFile, target);
        var callerSites = callers
            .Select(c => (File: Path.GetFileName(c.File), c.Line, c.Column, c.CallerName))
            .Where(c => spreads.Contains((c.File, c.Line, c.Column)))
            .OrderBy(c => c.File).ThenBy(c => c.Line).ToList();
        Assert.Equal(expected, callerSites.Select(c => (c.File, c.Line, c.Column)).ToList());
        if (expectedCallerNames != null)
            Assert.Equal(expectedCallerNames.Split(','), callerSites.Select(c => c.CallerName).ToArray());
    }

    [SkippableTheory]
    [InlineData("ICur IXSeq.GetEnumerator()", "GetEnumerator")]
    [InlineData("bool ICur.MoveNext()", "MoveNext")]
    [InlineData("int ICur.Current", "Current")]
    public async Task ExplicitImplementationTarget_ReportsSpreadsThroughTheInterface(string marker, string token)
    {
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, marker, token),
            "explViaIface,explViaCast", "Explicit,Explicit");

        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var refs = await ReferencesAsync(workspace, MoreFile, Position(MoreFile, marker, token));
        var foreachSite = Position(MoreFile, "foreach (var x in xs)", "foreach");
        Assert.Contains((MoreFile, foreachSite.Line, foreachSite.Column), refs);
    }

    [SkippableFact]
    public async Task ExplicitIEnumerableOfTImplementationTarget_ReportsAddBuiltInterfaceSpreadsOnly() =>
        // [.. ie] / [.. e] into Bag (Add-built) enumerate through IEnumerable<int>.GetEnumerator.
        // [.. e] into int[] (TE : IEnumerable<int>) is a conservative miss: an IEnumerable operand
        // whose enumerator is an IEnumerator may go to a bulk helper, so it is not reported.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// EIE explicit", "GetEnumerator"),
            "genBag,explIe", "Gen,Explicit");

    [SkippableFact]
    public async Task PatternOperand_InterfaceBuilderConstrainedGenericAndFallbackPositions_Reported() =>
        // IEnumerable<T> / IList<T> targets, a [CollectionBuilder] target, a TS : PSeq operand, and the
        // constructor-initializer / indexer / operator positions (speculative lambda fallback).
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "public class PSeq", "GetEnumerator"),
            "ctorSpread,indexerSpread,operatorSpread,ifaceSeq,ilistSeq,builtSeq,genSeq",
            ".ctor,this[],op_Addition,InterfaceTargets,InterfaceTargets,Builders,Gen");

    [SkippableFact]
    public async Task StructOperandWithNonIEnumeratorPattern_ReportedIntoInterfaceAndArrayTargets() =>
        // A struct that implements IEnumerable<int> and also has a public pattern GetEnumerator
        // returning a non-IEnumerator type (PCur): [0, .. ps] / [.. ps] call the pattern method.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// PPatS pattern", "GetEnumerator"),
            "ifacePatS,patSArr", "InterfaceTargets,InterfaceTargets");

    [SkippableFact]
    public async Task ClassOperandWithNonIEnumeratorPattern_ReportedIntoInterfaceAndArrayTargets() =>
        // The class counterpart of the struct case. Run on .NET SDK 9.0.320 (compiler 4.14.0-3.26064.1)
        // against int[], List<int>, IEnumerable<int>, IList<int>, Span<int> and HashSet<int> targets, a
        // class operand with a public pattern GetEnumerator also has that method called (never the
        // IEnumerable<int> one, never Enumerable.ToArray / ToList), so [0, .. pp] / [.. pp] are sites.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// PPat pattern", "GetEnumerator"),
            "ifacePat,patArr", "InterfaceTargets,InterfaceTargets");

    [SkippableFact]
    public async Task ClassOperandWithClassEnumerator_NotReportedIntoNonAddTargets() =>
        // PubD: an IEnumerable<int> class whose public pattern GetEnumerator returns a class (CurC) that is
        // not an IEnumerator. Into int[], List<int> (with a prefix element), IEnumerable<int>, IList<int>
        // and Span<int> the compiler calls IEnumerable<int>.GetEnumerator, never the pattern method.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// PubD pattern", "GetEnumerator"), "");

    [SkippableFact]
    public async Task ClassOperandWithClassEnumerator_ReportedIntoAddBuiltTargets() =>
        // PubC: same shape as PubD. HashSet<int> and Bag are built with Add, which enumerates the pattern.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// PubC pattern", "GetEnumerator"),
            "pcSet,pcBag", "ClassEnumeratorAdd,ClassEnumeratorAdd");

    [SkippableFact]
    public async Task StructOperandWithClassEnumerator_ReportedIntoArrayAndListTargets() =>
        // PubS: a struct operand always uses the pattern method, whatever the enumerator type.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// PubS pattern", "GetEnumerator"),
            "psArr,psList", "StructOperandClassEnumerator,StructOperandClassEnumerator");

    [SkippableFact]
    public async Task ListOperand_IntoInterfaceAndBuilderTargets_NotReported()
    {
        // List<T> into IEnumerable<T> / IList<T> / MyColl / ImmutableArray targets is a span copy; only
        // the Add-built HashSet<int> target in Uses.cs enumerates it.
        await using var workspace = await TempWorkspace.CreateAsync(Files);
        var refs = await ReferencesAsync(workspace, MoreFile, Position(MoreFile, "_ = list.GetEnumerator()", "GetEnumerator"));
        var spreads = AllSpreadTokens();
        var enumList = Spread("enumList");
        Assert.Equal(new[] { (UsesFile, enumList.Line, enumList.Column) }, refs.Where(spreads.Contains).ToArray());
    }

    [SkippableFact]
    public async Task ImmutableArrayOperand_ReportedOnlyIntoAddBuiltTarget() =>
        // copyImm in Uses.cs (int[] target) is a span copy and is not reported.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "_ = imm.GetEnumerator()", "GetEnumerator"),
            "immBag", "Builders");

    [SkippableFact]
    public async Task StringOperand_ReportedOnlyIntoAddBuiltTarget() =>
        // char[] / List<char> = [.. str] lower to Enumerable.ToArray / ToList.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "_ = str.GetEnumerator()", "GetEnumerator"),
            "strSet", "Strings");

    [SkippableFact]
    public async Task IEnumerableImplementerOperand_BulkLoweredIntoArrayAndList_NotReported() =>
        // [.. pi] -> Enumerable.ToArray, [0, .. pi] -> List<int>.AddRange, List<int> = [.. pi] -> ToList.
        // PubImpl.GetEnumerator implements IEnumerable<int>.GetEnumerator, so (as for foreach) the
        // Add-built [.. e] / [.. ie] spreads that bind the interface member are reported too.
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "// PubImpl public", "GetEnumerator"),
            "pubBag,genBag,explIe", "Collections,Gen,Explicit");

    [SkippableFact]
    public async Task HashSetOperand_BulkLoweredIntoArrayAndList_NotReported() =>
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "_ = hs.GetEnumerator()", "GetEnumerator"),
            "hsBag", "Collections");

    [SkippableFact]
    public async Task RefStructReceiver_Reported() =>
        await AssertExactSpreadSitesAsync(MoreFile, Position(MoreFile, "public ref struct RSeq", "GetEnumerator"),
            "refArr,refBag", "RefStructs,RefStructs");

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
