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
}
