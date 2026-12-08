using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3317: rename_symbol on a C# 12 alias-any-type
/// using alias (tuple / array target) left its uses unrenamed.
/// </summary>
public class RenameSymbolAliasAnyTypeTests
{
    private const string TupleSource = """
        using Pt = (int X, int Y);
        public static class Program
        {
            static Pt Make() => (3, 4);
            public static void Main()
            {
                Pt p = Make();
                System.Console.WriteLine(p.X * 10 + p.Y);
            }
        }
        """;

    private const string ArraySource = """
        using Big = System.Int64;
        using Nums = int[];
        public static class Program
        {
            static Big Make() => 34;
            static Nums Arr() => new int[] { 1 };
            public static void Main()
            {
                Big p = Make();
                Nums a = Arr();
                System.Console.WriteLine(p + a.Length);
            }
        }
        """;

    [SkippableFact]
    public async Task RenameSymbol_TupleAlias_RenamesDirectiveAndUses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(TupleSource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Pt",
            NewName = "Point2"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Point2 = (int X, int Y);", after, StringComparison.Ordinal);
        Assert.Contains("static Point2 Make()", after, StringComparison.Ordinal);
        Assert.Contains("Point2 p = Make();", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Pt", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_ArrayAlias_RenamesDirectiveAndUses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ArraySource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Nums",
            NewName = "Ints"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Ints = int[];", after, StringComparison.Ordinal);
        Assert.Contains("static Ints Arr()", after, StringComparison.Ordinal);
        Assert.Contains("Ints a = Arr();", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Nums", after, StringComparison.Ordinal);
        Assert.NotEmpty(result.Changes?.FilesModified ?? []);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_NamedTypeAlias_StillRenamesDirectiveAndUses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ArraySource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Big",
            NewName = "Huge"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Huge = System.Int64;", after, StringComparison.Ordinal);
        Assert.Contains("static Huge Make()", after, StringComparison.Ordinal);
        Assert.Contains("Huge p = Make();", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_GlobalTupleAlias_RenamesDirectiveAndUses()
    {
        const string source = """
            global using Pt = (int X, int Y);
            public static class Program
            {
                static Pt Make() => (3, 4);
                public static void Main()
                {
                    Pt p = Make();
                    System.Console.WriteLine(p.X * 10 + p.Y + nameof(Pt).Length);
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Pt",
            NewName = "Point2"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("global using Point2 = (int X, int Y);", after, StringComparison.Ordinal);
        Assert.Contains("nameof(Point2)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Pt", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_NamespaceBlockArrayAlias_RenamesOnlyThatScope()
    {
        const string source = """
            namespace A
            {
                using Nums = int[];
                public static class One { public static Nums Make() => new int[] { 1 }; }
            }
            namespace B
            {
                using Nums = long[];
                public static class Two { public static Nums Make() => new long[] { 1 }; }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Nums",
            Line = 3,
            Column = 11,
            NewName = "Ints"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Ints = int[];", after, StringComparison.Ordinal);
        Assert.Contains("public static Ints Make() => new int[]", after, StringComparison.Ordinal);
        Assert.Contains("using Nums = long[];", after, StringComparison.Ordinal);
        Assert.Contains("public static Nums Make() => new long[]", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_ArrayAlias_NewNameCollidesWithOtherAlias_IsRefused()
    {
        const string source = """
            using Nums = int[];
            using Ints = long[];
            public static class Program
            {
                static Nums Arr() => new int[] { 1 };
                static Ints Other() => new long[] { 1 };
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var exception = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Nums",
                NewName = "Ints"
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, exception.ErrorCode);
        Assert.Equal(source, (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n"));
    }
}
