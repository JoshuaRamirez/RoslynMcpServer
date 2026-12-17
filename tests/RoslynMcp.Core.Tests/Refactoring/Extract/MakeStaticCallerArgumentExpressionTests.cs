using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3389: <c>make_static</c> / <c>make_non_static</c> rewrote
/// call-site receivers inside arguments captured by <c>[CallerArgumentExpression]</c>,
/// silently changing the captured text while reporting success.
/// </summary>
public partial class MakeStaticOperationTests
{
    private const string CaeGuard = """
        using System.Runtime.CompilerServices;
        public static class Guard
        {
            public static void That(bool ok, [CallerArgumentExpression(nameof(ok))] string expr = "")
                => System.Console.WriteLine("checked: " + expr);
        }
        """;

    private const string MakeStaticCaeSource = CaeGuard + """

        public class Calc { public int Double(int v) => v * 2; }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() => Guard.That(_calc.Double(3) == 6);
        }
        """;

    private const string MakeStaticBclSource = """
        namespace App;
        public class Calc
        {
            public int Offset(int v) => v - 10;
        }
        public static class Program
        {
            public static void Main()
            {
                var calc = new Calc();
                try { System.ArgumentOutOfRangeException.ThrowIfNegative(calc.Offset(3)); }
                catch (System.ArgumentOutOfRangeException e) { System.Console.WriteLine("ParamName=" + e.ParamName); }
            }
        }
        """;

    private const string MakeStaticControlSource = CaeGuard + """

        public class Calc { public int Double(int v) => v * 2; }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() { Guard.That(true); System.Console.WriteLine(_calc.Double(3)); }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeStatic_CallSiteInsideCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeStaticCaeSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeStaticOperation(workspace.Context);
        var span = FindSpan(MakeStaticCaeSource, "Double");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Double",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task MakeStatic_AllFiles_SkipsCallerArgumentExpressionCallSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeStaticCaeSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeStaticOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            AllFiles = true
        });

        Assert.True(result.Success);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task MakeStatic_BclThrowIfNegativeCapturedArgument_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeStaticBclSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeStaticOperation(workspace.Context);
        var span = FindSpan(MakeStaticBclSource, "Offset");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Offset"
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("CallerArgumentExpression", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task MakeStatic_CallSiteOutsideCallerArgumentExpression_StillRewrites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeStaticControlSource);
        var operation = new MakeStaticOperation(workspace.Context);
        var span = FindSpan(MakeStaticControlSource, "Double");

        var result = await operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Double"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public static int Double(int v)", updated);
        Assert.Contains("Calc.Double(3)", updated);
    }

    private const string MakeStaticExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static void Chk(this int v, [CallerArgumentExpression(nameof(v))] string e = "")
                => System.Console.WriteLine("checked: " + e);
        }
        public class Calc { public int Double(int v) => v * 2; }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() => _calc.Double(3).Chk();
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeStatic_CallSiteInsideExtensionReceiverCapturedByCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeStaticExtensionReceiverSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeStaticOperation(workspace.Context);
        var span = FindSpan(MakeStaticExtensionReceiverSource, "Double");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Double",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string MakeStaticConditionalExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static void Chk(this string v, [CallerArgumentExpression(nameof(v))] string e = "")
                => System.Console.WriteLine("checked: " + e);
        }
        public class Calc { public string Name(int v) => v.ToString(); }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() => _calc.Name(3)?.Chk();
        }
        """;

    private const string MakeStaticParenthesizedConditionalExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static void Chk(this string v, [CallerArgumentExpression(nameof(v))] string e = "")
                => System.Console.WriteLine("checked: " + e);
        }
        public class Calc { public string Name(int v) => v.ToString(); }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() => (_calc.Name(3))?.Chk();
        }
        """;

    [SkippableTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MakeStatic_CallSiteInsideConditionalExtensionReceiverCapturedByCallerArgumentExpression_Refuses(bool preview, bool parenthesized)
    {
        var source = parenthesized
            ? MakeStaticParenthesizedConditionalExtensionReceiverSource
            : MakeStaticConditionalExtensionReceiverSource;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeStaticOperation(workspace.Context);
        var span = FindSpan(source, "Name");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Name",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string MakeStaticChainedConditionalExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static string? ChkR(this string v, [CallerArgumentExpression(nameof(v))] string e = "")
            {
                System.Console.WriteLine("chkR: " + e);
                return v;
            }

            public static string? OtherR(this string v) => v;
        }
        public class Calc { public string Name(int v) => v.ToString(); }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() => _calc.Name(3)?.ChkR()?.OtherR();
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeStatic_CallSiteInsideChainedConditionalExtensionReceiverCapturedByCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeStaticChainedConditionalExtensionReceiverSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeStaticOperation(workspace.Context);
        var span = FindSpan(MakeStaticChainedConditionalExtensionReceiverSource, "Name");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Name",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

}

public partial class MakeNonStaticOperationTests
{
    private const string MakeNonStaticCaeSource = """
        using System.Runtime.CompilerServices;
        public static class Guard
        {
            public static void That(bool ok, [CallerArgumentExpression(nameof(ok))] string expr = "")
                => System.Console.WriteLine("checked: " + expr);
        }
        public class Calc
        {
            public static int Triple(int v) => v * 3;
            public void Run() { Guard.That(Calc.Triple(2) == 6); }
        }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() { Guard.That(Calc.Triple(3) == 9); }
        }
        """;

    private const string MakeNonStaticControlSource = """
        using System.Runtime.CompilerServices;
        public static class Guard
        {
            public static void That(bool ok, [CallerArgumentExpression(nameof(ok))] string expr = "")
                => System.Console.WriteLine("checked: " + expr);
        }
        public class Calc
        {
            public static int Triple(int v) => v * 3;
            public void Run() { Guard.That(true); System.Console.WriteLine(Calc.Triple(2)); }
        }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() { System.Console.WriteLine(Calc.Triple(3)); }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeNonStatic_CallSiteInsideCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeNonStaticCaeSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeNonStaticOperation(workspace.Context);
        var span = FindSpan(MakeNonStaticCaeSource, "Triple");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeNonStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Triple",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task MakeNonStatic_AllFiles_SkipsCallerArgumentExpressionCallSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeNonStaticCaeSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeNonStaticOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new MakeNonStaticParams
        {
            SourceFile = workspace.SourcePath,
            AllFiles = true
        });

        Assert.True(result.Success);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task MakeNonStatic_CallSiteOutsideCallerArgumentExpression_StillRewrites()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeNonStaticControlSource);
        var operation = new MakeNonStaticOperation(workspace.Context);
        var span = FindSpan(MakeNonStaticControlSource, "Triple");

        var result = await operation.ExecuteAsync(new MakeNonStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Triple"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public int Triple(int v)", updated);
        Assert.Contains("this.Triple(2)", updated);
        Assert.Contains("_calc.Triple(3)", updated);
    }

    private const string MakeNonStaticExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static void Chk(this int v, [CallerArgumentExpression(nameof(v))] string e = "")
                => System.Console.WriteLine("checked: " + e);
        }
        public class Calc
        {
            public static int Triple(int v) => v * 3;
            public void Run() { Calc.Triple(2).Chk(); }
        }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() { Calc.Triple(3).Chk(); }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeNonStatic_CallSiteInsideExtensionReceiverCapturedByCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeNonStaticExtensionReceiverSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeNonStaticOperation(workspace.Context);
        var span = FindSpan(MakeNonStaticExtensionReceiverSource, "Triple");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeNonStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Triple",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string MakeNonStaticConditionalExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static void Chk(this string v, [CallerArgumentExpression(nameof(v))] string e = "")
                => System.Console.WriteLine("checked: " + e);
        }
        public class Calc
        {
            public static string Nm(int v) => v.ToString();
            public void Run() { Calc.Nm(2)?.Chk(); }
        }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() { Calc.Nm(3)?.Chk(); }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeNonStatic_CallSiteInsideConditionalExtensionReceiverCapturedByCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeNonStaticConditionalExtensionReceiverSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeNonStaticOperation(workspace.Context);
        var span = FindSpan(MakeNonStaticConditionalExtensionReceiverSource, "Nm");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeNonStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Nm",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string MakeNonStaticChainedConditionalExtensionReceiverSource = """
        using System.Runtime.CompilerServices;
        public static class Ext
        {
            public static string? ChkR(this string v, [CallerArgumentExpression(nameof(v))] string e = "")
            {
                System.Console.WriteLine("chkR: " + e);
                return v;
            }

            public static string? OtherR(this string v) => v;
        }
        public class Calc
        {
            public static string Nm(int v) => v.ToString();
            public void Run() { Calc.Nm(2)?.ChkR()?.OtherR(); }
        }
        public class Shop
        {
            private readonly Calc _calc = new();
            public void Run() { Calc.Nm(3)?.ChkR()?.OtherR(); }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MakeNonStatic_CallSiteInsideChainedConditionalExtensionReceiverCapturedByCallerArgumentExpression_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(MakeNonStaticChainedConditionalExtensionReceiverSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new MakeNonStaticOperation(workspace.Context);
        var span = FindSpan(MakeNonStaticChainedConditionalExtensionReceiverSource, "Nm");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new MakeNonStaticParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Nm",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }
}
