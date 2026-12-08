using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Refactoring.Signature;
using Xunit;
using Xunit.Abstractions;

namespace RoslynMcp.Core.Tests.Refactoring.Signature;

/// <summary>
/// Regression tests for #3382 / #3383: a SuppressMessage Target documentation-ID
/// string in GlobalSuppressions.cs is reported by SymbolFinder as a reference
/// but is not a call site, so the signature / inline tools must not refuse.
/// </summary>
public class GlobalSuppressionsSignatureTests
{
    private readonly ITestOutputHelper _o;
    public GlobalSuppressionsSignatureTests(ITestOutputHelper o) => _o = o;

    private const string Foo = """
        namespace App;

        public class Pricing
        {
            public int Total(int qty, int unit) => qty * unit;
        }

        public static class Program
        {
            public static void Main() => System.Console.WriteLine(new Pricing().Total(2, 3));
        }
        """;

    private const string Suppressions = """
        using System.Diagnostics.CodeAnalysis;

        [assembly: SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Instance API kept for mocking", Scope = "member", Target = "~M:App.Pricing.Total(System.Int32,System.Int32)~System.Int32")]
        """;

    private const string ReturnTypeFoo = """
        namespace App;
        public class Pricing
        {
            public int Total(int a, int b)
            {
                return a + b;
            }
            public static void Main()
            {
                long r = new Pricing().Total(1, 2);
                System.Console.WriteLine(r);
            }
        }
        """;

    private const string ReturnTypeSuppressions = """
        [assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0001", Justification = "x", Scope = "member", Target = "~M:App.Pricing.Total(System.Int32,System.Int32)~System.Int32")]
        """;

    private const string ConstantFoo = """
        namespace App;
        public class Pricing
        {
            private const int Rate = 7;
            public static int Scale(int a) => a * Rate;
            public static void Main()
            {
                System.Console.WriteLine(Scale(2));
            }
        }
        """;

    private const string ConstantSuppressions = """
        [assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0051:Remove unused private members", Justification = "kept for docs", Scope = "member", Target = "~F:App.Pricing.Rate")]
        """;

    private static async Task<(bool Success, string? Code, string Message, string Suppressions, string Source)> RunAsync(
        string foo,
        string? suppressions,
        Func<TempWorkspace, Task> run)
    {
        await using var ws = suppressions == null
            ? await TempWorkspace.CreateAsync(foo, "latest")
            : await TempWorkspace.CreateAsync(foo, "latest", ("GlobalSuppressions.cs", suppressions));
        var success = true;
        string? code = null;
        var message = "";
        try
        {
            await run(ws);
        }
        catch (RefactoringException ex)
        {
            success = false;
            code = ex.ErrorCode;
            message = ex.Message;
        }

        var suppPath = Path.Combine(ws.DirectoryPath, "GlobalSuppressions.cs");
        return (success, code, message,
            File.Exists(suppPath) ? await File.ReadAllTextAsync(suppPath) : "",
            await File.ReadAllTextAsync(ws.SourcePath));
    }

    private static string TargetLine(string suppressions) =>
        suppressions.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("Target =")) ?? "";

    public static IEnumerable<object[]> SignatureTools =>
    [
        ["reorder_parameters"],
        ["remove_parameter"],
        ["add_parameter"],
        ["change_signature"]
    ];

    private static Task RunToolAsync(string tool, TempWorkspace ws) => tool switch
    {
        "reorder_parameters" => new ReorderParametersOperation(ws.Context).ExecuteAsync(new ReorderParametersParams { SourceFile = ws.SourcePath, MethodName = "Total", NewOrder = [1, 0] }),
        "remove_parameter" => new RemoveParameterOperation(ws.Context).ExecuteAsync(new RemoveParameterParams { SourceFile = ws.SourcePath, MethodName = "Total", ParameterName = "unit", Force = true }),
        "add_parameter" => new AddParameterOperation(ws.Context).ExecuteAsync(new AddParameterParams { SourceFile = ws.SourcePath, MethodName = "Total", ParameterName = "discount", ParameterType = "int", DefaultValue = "0" }),
        "change_signature" => new ChangeSignatureOperation(ws.Context).ExecuteAsync(new ChangeSignatureParams
        {
            SourceFile = ws.SourcePath,
            MethodName = "Total",
            Parameters = [new ParameterChange { OriginalName = "unit", Name = "unit" }, new ParameterChange { OriginalName = "qty", Name = "qty" }]
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    [SkippableTheory]
    [MemberData(nameof(SignatureTools))]
    public async Task SignatureTool_MethodNamedInGlobalSuppressions_Succeeds(string tool)
    {
        var r = await RunAsync(Foo, Suppressions, ws => RunToolAsync(tool, ws));

        Assert.True(r.Success, $"{tool}: {r.Code} {r.Message}");
        Assert.DoesNotContain("public int Total(int qty, int unit) => qty * unit;", r.Source, StringComparison.Ordinal);
        _o.WriteLine($"{tool}: {TargetLine(r.Suppressions)}");
    }

    [SkippableFact]
    public async Task InlineMethod_MethodNamedInGlobalSuppressions_NotRefusedAsMethodGroup()
    {
        var with = await RunAsync(Foo, Suppressions, ws => new InlineMethodOperation(ws.Context).ExecuteAsync(new InlineMethodParams { SourceFile = ws.SourcePath, MethodName = "Total" }));
        var without = await RunAsync(Foo, null, ws => new InlineMethodOperation(ws.Context).ExecuteAsync(new InlineMethodParams { SourceFile = ws.SourcePath, MethodName = "Total" }));

        Assert.DoesNotContain("method group", with.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(without.Code, with.Code);
    }

    [SkippableFact]
    public async Task ChangeReturnType_MethodNamedInGlobalSuppressions_Succeeds()
    {
        var r = await RunAsync(ReturnTypeFoo, ReturnTypeSuppressions, ws => new ChangeReturnTypeOperation(ws.Context).ExecuteAsync(new ChangeReturnTypeParams { SourceFile = ws.SourcePath, MethodName = "Total", NewReturnType = "long" }));

        Assert.True(r.Success, $"{r.Code} {r.Message}");
        Assert.Contains("public long Total(int a, int b)", r.Source, StringComparison.Ordinal);
        _o.WriteLine(TargetLine(r.Suppressions));
    }

    [SkippableFact]
    public async Task InlineConstant_ConstantNamedInGlobalSuppressions_Succeeds()
    {
        var r = await RunAsync(ConstantFoo, ConstantSuppressions, ws => new InlineConstantOperation(ws.Context).ExecuteAsync(new InlineConstantParams { SourceFile = ws.SourcePath, ConstantName = "Rate", Line = 4, Column = 23 }));

        Assert.True(r.Success, $"{r.Code} {r.Message}");
        Assert.Contains("a * 7", r.Source, StringComparison.Ordinal);
        Assert.DoesNotContain("private const int Rate", r.Source, StringComparison.Ordinal);
    }
}
