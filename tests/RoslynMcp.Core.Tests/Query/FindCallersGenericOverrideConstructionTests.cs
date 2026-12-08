using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Regression tests for #3427: <c>find_callers</c> on an override declared in a type that derives
/// from a constructed generic base reported calls made through other constructions of that base.
/// </summary>
public partial class FindCallersOperationTests
{
    private const string GenericOverrideSource = """
        using System;
        public class Handler<T> { public virtual string Handle(T x) => "base"; }
        public sealed class IntHandler : Handler<int> { public override string Handle(int x) => "int"; }
        public sealed class TextHandler : Handler<string> { public override string Handle(string x) => "text"; }
        class P {
            static void Main() {
                Handler<int> h = new IntHandler();
                Console.WriteLine(h.Handle(1));
                Console.WriteLine(new IntHandler().Handle(2));
                Handler<string> t = new TextHandler();
                Console.WriteLine(t.Handle("x"));
            }
        }
        """;

    private const string DeepChainSource = """
        public class Base<T> { public virtual void Run(T x) { } }
        public class Deep<U> : Base<U> { public override void Run(U x) { } }
        public class Deeper : Deep<long> { public override void Run(long x) { } }
        class P {
            static void M(Base<int> b, Base<long> l) {
                b.Run(1);
                l.Run(2);
            }
        }
        """;

    [SkippableFact]
    public async Task FindCallers_OverrideInClosedGenericDerived_ExcludesOtherConstructions()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = GenericOverrideSource });
        var operation = new FindCallersOperation(workspace.Context);
        var path = workspace.PathOf("Foo.cs");

        var text = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = path,
            SymbolName = "Handle",
            Line = 4,
            Column = 76
        });
        Assert.True(text.Success);
        Assert.Equal("TextHandler.Handle(string)", text.Data!.FullyQualifiedName);
        Assert.Equal(new[] { 11 }, text.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(1, text.Data.TotalCount);

        var intResult = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = path,
            SymbolName = "Handle",
            Line = 3,
            Column = 72
        });
        Assert.True(intResult.Success);
        Assert.Equal("IntHandler.Handle(int)", intResult.Data!.FullyQualifiedName);
        Assert.Equal(new[] { 8, 9 }, intResult.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(2, intResult.Data.TotalCount);
    }

    [SkippableFact]
    public async Task FindCallers_DeepGenericChain_ExcludesOtherConstructions()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = DeepChainSource });
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            SymbolName = "Run",
            Line = 3,
            Column = 57
        });
        Assert.True(result.Success);
        Assert.Equal("Deeper.Run(long)", result.Data!.FullyQualifiedName);
        Assert.Equal(new[] { 7 }, result.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(1, result.Data.TotalCount);
    }

    private const string NonGenericSiblingSource = """
        public abstract class Shape { public abstract double Area(); }
        public sealed class Circle : Shape { public override double Area() => 1; }
        public sealed class Square : Shape { public override double Area() => 2; }
        class P {
            static void M() {
                var sq = new Square();
                sq.Area();
                Shape s = new Circle();
                s.Area();
            }
        }
        """;

    [SkippableFact]
    public async Task FindCallers_NonGenericSealedSiblings_UnchangedByGenericOverrideFilter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = NonGenericSiblingSource });
        var operation = new FindCallersOperation(workspace.Context);
        var path = workspace.PathOf("Foo.cs");

        var circle = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = path,
            SymbolName = "Area",
            Line = 2,
            Column = 61
        });
        Assert.True(circle.Success);
        Assert.Equal("Circle.Area()", circle.Data!.FullyQualifiedName);
        Assert.Equal(new[] { 9 }, circle.Data.Callers.Select(c => c.Line).OrderBy(l => l));

        var square = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = path,
            SymbolName = "Area",
            Line = 3,
            Column = 61
        });
        Assert.True(square.Success);
        Assert.Equal("Square.Area()", square.Data!.FullyQualifiedName);
        Assert.Equal(new[] { 7, 9 }, square.Data.Callers.Select(c => c.Line).OrderBy(l => l));
    }

    [SkippableFact]
    public async Task FindCallers_GenericBaseDeclaration_StillReportsEveryConstruction()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = GenericOverrideSource });
        var operation = new FindCallersOperation(workspace.Context);

        // The base virtual itself is not an override, so no construction filter applies.
        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            SymbolName = "Handle",
            Line = 2,
            Column = 49
        });
        Assert.True(result.Success);
        Assert.Equal("Handler<T>.Handle(T)", result.Data!.FullyQualifiedName);
        Assert.Equal(new[] { 8, 9, 11 }, result.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(3, result.Data.TotalCount);
    }

    private const string MethodGenericSource = """
        public class B<T> { public virtual void G<U>(T t, U u) { } }
        public class D : B<int> { public override void G<U>(int t, U u) { } }
        class P {
            static void M(B<int> bi, B<string> bs) {
                bi.G<string>(1, "s");
                bs.G<int>("x", 1);
            }
        }
        """;

    private const string OpenBaseHelperSource = """
        public class B<T> {
            public virtual void M(T x) { }
            public void Helper(T x) { this.M(x); }
        }
        public class D : B<int> { public override void M(int x) { } }
        """;

    private const string OpenGenericMethodSource = """
        public class B<T> { public virtual void M(T x) { } }
        public class D : B<int> { public override void M(int x) { } }
        class P {
            static void Open<T>(B<T> b, T v) { b.M(v); }
            static void Run(D d) { Open<int>(d, 1); }
        }
        """;

    private const string MethodGroupArgumentSource = """
        using System;
        public class B<T> { public virtual void M(T x) { } }
        public class D : B<int> { public override void M(int x) { } }
        class P {
            static void UseS(Action<string> a) { }
            static void UseI(Action<int> a) { }
            static void Run(B<int> bi, B<string> bs) {
                UseS(bs.M);
                UseI(bi.M);
            }
        }
        """;

    [SkippableFact]
    public async Task FindCallers_MethodGenericOverride_KeepsSameContainingTypeConstruction()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = MethodGenericSource });
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            SymbolName = "G",
            Line = 2,
            Column = 48
        });
        Assert.True(result.Success);
        Assert.Equal("D.G<U>(int, U)", result.Data!.FullyQualifiedName);
        // bi.G<string>(1, "s") is a call through B<int> and must be kept even though G is
        // constructed with U=string. bs.G<int> is a different containing-type construction.
        Assert.Equal(new[] { 5 }, result.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task FindCallers_OpenGenericBaseHelper_KeepsThisCall()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = OpenBaseHelperSource });
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            SymbolName = "M",
            Line = 5,
            Column = 48
        });
        Assert.True(result.Success);
        Assert.Equal("D.M(int)", result.Data!.FullyQualifiedName);
        // this.M(x) in B<T>.Helper binds to unsubstituted B<T>.M and can dispatch to D when T is int.
        Assert.Equal(new[] { 3 }, result.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task FindCallers_OpenGenericMethod_KeepsCallOnOpenReceiver()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = OpenGenericMethodSource });
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            SymbolName = "M",
            Line = 2,
            Column = 48
        });
        Assert.True(result.Success);
        Assert.Equal("D.M(int)", result.Data!.FullyQualifiedName);
        // b.M(v) in Open<T> binds to unsubstituted B<T>.M; Open<int> can dispatch to D.M.
        Assert.Equal(new[] { 4 }, result.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task FindCallers_MethodGroupArgument_ExcludesOtherConstruction()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            new Dictionary<string, string> { ["Foo.cs"] = MethodGroupArgumentSource });
        var operation = new FindCallersOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new FindCallersParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            SymbolName = "M",
            Line = 3,
            Column = 48
        });
        Assert.True(result.Success);
        Assert.Equal("D.M(int)", result.Data!.FullyQualifiedName);
        // UseS(bs.M) is a method group on B<string> and must not be reported as a caller of D.M.
        // UseI(bi.M) is the same containing-type construction and is kept.
        Assert.Equal(new[] { 9 }, result.Data.Callers.Select(c => c.Line).OrderBy(l => l));
        Assert.Equal(1, result.Data.TotalCount);
    }
}
