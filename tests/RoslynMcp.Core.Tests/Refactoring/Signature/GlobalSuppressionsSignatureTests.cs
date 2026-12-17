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
/// Uses the internal test workspace helper from ExtractConstantOperationTests.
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

    private const string TotalTarget = "Target = \"~M:App.Pricing.Total(System.Int32,System.Int32)~System.Int32\")]";

    private const string StaticFoo = """
        namespace App;

        public static class Pricing
        {
            public static int Total(int qty, int unit) => qty * unit;
        }

        public static class Program
        {
            public static void Main() => System.Console.WriteLine(Pricing.Total(2, 3));
        }
        """;

    private const string MethodGroupFoo = """
        namespace App;

        public class Pricing
        {
            public int Total(int qty, int unit) => qty * unit;
        }

        public static class Program
        {
            public static void Main()
            {
                System.Func<int, int, int> f = new Pricing().Total;
                System.Console.WriteLine(f(2, 3));
            }
        }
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

    private const string ConstantAttributeFoo = """
        namespace App;
        public class Pricing
        {
            private const int Rate = 7;
            public static int Scale(int a) => a * Rate;
        }

        [Pricing.Code(Pricing.Rate)]
        public class Widget
        {
        }

        public class CodeAttribute : System.Attribute
        {
            public CodeAttribute(int code) { }
        }
        """;

    private const string ConstantSuppressions = """
        [assembly: System.Diagnostics.CodeAnalysis.SuppressMessage("Style", "IDE0051:Remove unused private members", Justification = "kept for docs", Scope = "member", Target = "~F:App.Pricing.Rate")]
        """;

    private const string RateTarget = "Target = \"~F:App.Pricing.Rate\")]";

    private sealed record RunResult(bool Success, string? Code, string Message, string Source, string Suppressions, List<string> Errors, RefactoringResult? Result);

    private static async Task<RunResult> RunAsync(
        string foo,
        string? suppressions,
        Func<Extract.ExtractConstantOperationTests.TempWorkspace, Task<RefactoringResult>> run)
    {
        await using var ws = suppressions == null
            ? await Extract.ExtractConstantOperationTests.TempWorkspace.CreateWithFilesAsync(("Program.cs", foo))
            : await Extract.ExtractConstantOperationTests.TempWorkspace.CreateWithFilesAsync(("Program.cs", foo), ("GlobalSuppressions.cs", suppressions));
        var success = true;
        string? code = null;
        var message = "";
        RefactoringResult? result = null;
        try
        {
            result = await run(ws);
            success = result.Success;
            code = result.Error?.Code;
            message = result.Error?.Message ?? "";
        }
        catch (RefactoringException ex)
        {
            success = false;
            code = ex.ErrorCode;
            message = ex.Message;
        }

        var suppPath = Path.Combine(ws.DirectoryPath, "GlobalSuppressions.cs");
        return new RunResult(
            success, code, message,
            await File.ReadAllTextAsync(ws.SourcePath),
            File.Exists(suppPath) ? await File.ReadAllTextAsync(suppPath) : "",
            await GetDiskErrorsAsync(ws),
            result);
    }

    /// <summary>Compile errors of the project with every .cs file re-read from disk.</summary>
    private static async Task<List<string>> GetDiskErrorsAsync(Extract.ExtractConstantOperationTests.TempWorkspace ws)
    {
        var document = ws.Context.GetDocumentByPath(ws.SourcePath);
        Assert.NotNull(document);
        var project = document.Project;
        foreach (var path in Directory.GetFiles(ws.DirectoryPath, "*.cs"))
        {
            var existing = project.Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.Ordinal));
            var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
            project = existing != null
                ? existing.WithText(text).Project
                : project.AddDocument(Path.GetFileName(path), text, filePath: path).Project;
        }

        var compilation = await project.GetCompilationAsync();
        Assert.NotNull(compilation);
        return compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToList();
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").TrimEnd();

    public static IEnumerable<object[]> SignatureTools =>
    [
        ["reorder_parameters", "    public int Total(int unit, int qty) => qty * unit;\n", "System.Console.WriteLine(new Pricing().Total(3, 2));"],
        ["remove_parameter", "    public int Total(int qty) => qty * default(int);\n", "System.Console.WriteLine(new Pricing().Total(2));"],
        ["add_parameter", "    public int Total(int qty, int unit, int discount = 0) => qty * unit;\n", "System.Console.WriteLine(new Pricing().Total(2, 3, 0));"],
        ["change_signature", "    public int Total(int unit,int qty)=> qty * unit;\n", "System.Console.WriteLine(new Pricing().Total(3,2));"]
    ];

    private static Task<RefactoringResult> RunToolAsync(string tool, Extract.ExtractConstantOperationTests.TempWorkspace ws, bool preview = false) => tool switch
    {
        "reorder_parameters" => new ReorderParametersOperation(ws.Context).ExecuteAsync(new ReorderParametersParams { SourceFile = ws.SourcePath, MethodName = "Total", NewOrder = [1, 0], Preview = preview }),
        "remove_parameter" => new RemoveParameterOperation(ws.Context).ExecuteAsync(new RemoveParameterParams { SourceFile = ws.SourcePath, MethodName = "Total", ParameterName = "unit", Force = true, Preview = preview }),
        "add_parameter" => new AddParameterOperation(ws.Context).ExecuteAsync(new AddParameterParams { SourceFile = ws.SourcePath, MethodName = "Total", ParameterName = "discount", ParameterType = "int", DefaultValue = "0", Preview = preview }),
        "change_signature" => new ChangeSignatureOperation(ws.Context).ExecuteAsync(new ChangeSignatureParams
        {
            SourceFile = ws.SourcePath,
            MethodName = "Total",
            Preview = preview,
            Parameters = [new ParameterChange { OriginalName = "unit", Name = "unit" }, new ParameterChange { OriginalName = "qty", Name = "qty" }]
        }),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    [SkippableTheory]
    [MemberData(nameof(SignatureTools))]
    public async Task SignatureTool_MethodNamedInGlobalSuppressions_RewritesDeclarationAndCallSite(string tool, string declaration, string callSite)
    {
        var r = await RunAsync(Foo, Suppressions, ws => RunToolAsync(tool, ws));

        Assert.True(r.Success, $"{tool}: {r.Code} {r.Message}");
        var expected =
            "namespace App;\n" +
            "\n" +
            "public class Pricing\n" +
            "{\n" +
            declaration +
            "}\n" +
            "\n" +
            "public static class Program\n" +
            "{\n" +
            "    public static void Main() => " + callSite + "\n" +
            "}";
        Assert.Equal(Normalize(expected), Normalize(r.Source));
        Assert.Contains(TotalTarget, r.Suppressions, StringComparison.Ordinal);
        Assert.Empty(r.Errors);
    }

    [SkippableTheory]
    [MemberData(nameof(SignatureTools))]
    public async Task SignatureTool_MethodNamedInGlobalSuppressions_PreviewSucceedsWithoutWriting(string tool, string declaration, string callSite)
    {
        var r = await RunAsync(Foo, Suppressions, ws => RunToolAsync(tool, ws, preview: true));

        Assert.True(r.Success, $"{tool}: {r.Code} {r.Message}");
        Assert.NotNull(r.Result);
        Assert.True(r.Result.Preview, $"{tool}: preview flag not set");
        Assert.Equal(Normalize(Foo), Normalize(r.Source));
        Assert.Contains(TotalTarget, r.Suppressions, StringComparison.Ordinal);
        var pending = Assert.Single(r.Result.PendingChanges ?? []);
        _o.WriteLine($"{tool} preview before:\n{pending.BeforeSnippet}\n{tool} preview after:\n{pending.AfterSnippet}");
        if (tool == "change_signature")
        {
            // change_signature previews the signature only.
            Assert.Equal("Total(int qty, int unit)", (pending.BeforeSnippet ?? "").Trim());
            Assert.Equal("Total(int unit, int qty)", (pending.AfterSnippet ?? "").Trim());
        }
        else
        {
            Assert.Contains("public int Total(int qty, int unit) => qty * unit;", pending.BeforeSnippet ?? "", StringComparison.Ordinal);
            Assert.Contains("new Pricing().Total(2, 3)", pending.BeforeSnippet ?? "", StringComparison.Ordinal);
            Assert.Contains(declaration.Trim(), pending.AfterSnippet ?? "", StringComparison.Ordinal);
            Assert.Contains(callSite, pending.AfterSnippet ?? "", StringComparison.Ordinal);
        }
        Assert.DoesNotContain(TotalTarget, pending.AfterSnippet ?? "", StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task InlineMethod_StaticMethodNamedInGlobalSuppressions_InlinesCallSite()
    {
        var r = await RunAsync(StaticFoo, Suppressions, ws => new InlineMethodOperation(ws.Context).ExecuteAsync(new InlineMethodParams { SourceFile = ws.SourcePath, MethodName = "Total" }));

        Assert.True(r.Success, $"{r.Code} {r.Message}");
        const string expected = """
            namespace App;

            public static class Pricing
            {
            }

            public static class Program
            {
                public static void Main() => System.Console.WriteLine(2 * 3);
            }
            """;
        Assert.Equal(Normalize(expected), Normalize(r.Source));
        Assert.Contains(TotalTarget, r.Suppressions, StringComparison.Ordinal);
        Assert.Empty(r.Errors);
    }

    [SkippableFact]
    public async Task ReorderParameters_RealMethodGroupNamedInGlobalSuppressions_StillRefused()
    {
        var r = await RunAsync(MethodGroupFoo, Suppressions, ws => new ReorderParametersOperation(ws.Context).ExecuteAsync(new ReorderParametersParams { SourceFile = ws.SourcePath, MethodName = "Total", NewOrder = [1, 0] }));

        Assert.False(r.Success);
        Assert.Equal("3130", r.Code);
        Assert.Equal(Normalize(MethodGroupFoo), Normalize(r.Source));
    }

    [SkippableFact]
    public async Task InlineMethod_RealMethodGroupNamedInGlobalSuppressions_StillRefused()
    {
        var r = await RunAsync(MethodGroupFoo, Suppressions, ws => new InlineMethodOperation(ws.Context).ExecuteAsync(new InlineMethodParams { SourceFile = ws.SourcePath, MethodName = "Total" }));

        Assert.False(r.Success);
        Assert.Equal("3030", r.Code);
        Assert.Contains("method group", r.Message, StringComparison.Ordinal);
        Assert.Equal(Normalize(MethodGroupFoo), Normalize(r.Source));
    }

    [SkippableFact]
    public async Task ChangeReturnType_MethodNamedInGlobalSuppressions_RewritesReturnType()
    {
        var r = await RunAsync(ReturnTypeFoo, ReturnTypeSuppressions, ws => new ChangeReturnTypeOperation(ws.Context).ExecuteAsync(new ChangeReturnTypeParams { SourceFile = ws.SourcePath, MethodName = "Total", NewReturnType = "long" }));

        Assert.True(r.Success, $"{r.Code} {r.Message}");
        const string expected = """
            namespace App;
            public class Pricing
            {
                public long Total(int a, int b)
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
        Assert.Equal(Normalize(expected), Normalize(r.Source));
        Assert.Contains(TotalTarget, r.Suppressions, StringComparison.Ordinal);
        Assert.Empty(r.Errors);
    }

    [SkippableFact]
    public async Task InlineConstant_ConstantNamedInGlobalSuppressions_InlinesLiteral()
    {
        var r = await RunAsync(ConstantFoo, ConstantSuppressions, ws => new InlineConstantOperation(ws.Context).ExecuteAsync(new InlineConstantParams { SourceFile = ws.SourcePath, ConstantName = "Rate", Line = 4, Column = 23 }));

        Assert.True(r.Success, $"{r.Code} {r.Message}");
        const string expected = """
            namespace App;
            public class Pricing
            {
                public static int Scale(int a) => a * 7;
                public static void Main()
                {
                    System.Console.WriteLine(Scale(2));
                }
            }
            """;
        Assert.Equal(Normalize(expected), Normalize(r.Source));
        Assert.Contains(RateTarget, r.Suppressions, StringComparison.Ordinal);
        Assert.Empty(r.Errors);
    }

    [SkippableFact]
    public async Task InlineConstant_RealAttributeUseNamedInGlobalSuppressions_StillRefused()
    {
        var r = await RunAsync(ConstantAttributeFoo, ConstantSuppressions, ws => new InlineConstantOperation(ws.Context).ExecuteAsync(new InlineConstantParams { SourceFile = ws.SourcePath, ConstantName = "Rate", Line = 4, Column = 23 }));

        Assert.False(r.Success);
        Assert.Equal("3059", r.Code);
        Assert.Equal(Normalize(ConstantAttributeFoo), Normalize(r.Source));
    }
}
