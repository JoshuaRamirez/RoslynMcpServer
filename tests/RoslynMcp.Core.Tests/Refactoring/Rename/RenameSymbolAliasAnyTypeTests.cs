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
        Assert.Equal(source, (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n"), ignoreLineEndingDifferences: true);
    }
}

/// <summary>
/// Follow-up regression tests for the review of #3678: allFiles on alias-any-type aliases,
/// global aliases used from another file, cross-file global alias collisions and use-site starts.
/// </summary>
public class RenameSymbolAliasAnyTypeCrossFileTests
{
    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private const string GlobalTupleG1 = """
        global using Pt = (int X, int Y);
        public static class One
        {
            public static Pt Make() => (3, 4);
        }
        """;

    private const string GlobalTupleG2 = """
        public static class Two
        {
            public static int Sum(Pt p) => p.X + p.Y + nameof(Pt).Length;
        }
        """;

    private const string GlobalArrayG1 = """
        global using Nums = int[];
        public static class One
        {
            public static Nums Make() => new int[] { 1 };
        }
        """;

    private const string GlobalArrayG2 = """
        public static class Two
        {
            public static int Count(Nums a) => a.Length;
        }
        """;

    [SkippableFact]
    public async Task AllFiles_GlobalTupleAlias_RenamesUsesAcrossFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("G1.cs", GlobalTupleG1), ("G2.cs", GlobalTupleG2));
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "Pt",
            NewName = "Point2"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("""
            global using Point2 = (int X, int Y);
            public static class One
            {
                public static Point2 Make() => (3, 4);
            }
            """, Normalize(await File.ReadAllTextAsync(workspace.PathOf("G1.cs"))), ignoreLineEndingDifferences: true);
        Assert.Equal("""
            public static class Two
            {
                public static int Sum(Point2 p) => p.X + p.Y + nameof(Point2).Length;
            }
            """, Normalize(await File.ReadAllTextAsync(workspace.PathOf("G2.cs"))), ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task AllFiles_GlobalArrayAlias_RenamesUsesAcrossFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("G1.cs", GlobalArrayG1), ("G2.cs", GlobalArrayG2));
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "Nums",
            NewName = "Ints"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("""
            global using Ints = int[];
            public static class One
            {
                public static Ints Make() => new int[] { 1 };
            }
            """, Normalize(await File.ReadAllTextAsync(workspace.PathOf("G1.cs"))), ignoreLineEndingDifferences: true);
        Assert.Equal("""
            public static class Two
            {
                public static int Count(Ints a) => a.Length;
            }
            """, Normalize(await File.ReadAllTextAsync(workspace.PathOf("G2.cs"))), ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_GlobalTupleAliasUsedInAnotherFile_RenamesUsesThere()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("G1.cs", GlobalTupleG1), ("G2.cs", GlobalTupleG2));
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.PathOf("G1.cs"),
            SymbolName = "Pt",
            NewName = "Point2"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(3, result.ReferencesUpdated);
        Assert.Equal("""
            global using Point2 = (int X, int Y);
            public static class One
            {
                public static Point2 Make() => (3, 4);
            }
            """, Normalize(await File.ReadAllTextAsync(workspace.PathOf("G1.cs"))), ignoreLineEndingDifferences: true);
        Assert.Equal("""
            public static class Two
            {
                public static int Sum(Point2 p) => p.X + p.Y + nameof(Point2).Length;
            }
            """, Normalize(await File.ReadAllTextAsync(workspace.PathOf("G2.cs"))), ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_CrossFileGlobalAliasCollision_IsRefusedWith3010()
    {
        const string g2 = """
            global using Point2 = int[];
            public static class Two
            {
                public static int Count(Point2 a) => a.Length;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(("G1.cs", GlobalTupleG1), ("G2.cs", g2));
        var exception = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.PathOf("G1.cs"),
                SymbolName = "Pt",
                NewName = "Point2"
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, exception.ErrorCode);
        Assert.Equal(Normalize(GlobalTupleG1), Normalize(await File.ReadAllTextAsync(workspace.PathOf("G1.cs"))));
        Assert.Equal(Normalize(g2), Normalize(await File.ReadAllTextAsync(workspace.PathOf("G2.cs"))));
    }

    [SkippableFact]
    public async Task AllFiles_CrossFileGlobalAliasCollision_SkipsAndChangesNothing()
    {
        const string g2 = """
            global using Point2 = int[];
            public static class Two
            {
                public static int Count(Point2 a) => a.Length;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(("G1.cs", GlobalTupleG1), ("G2.cs", g2));
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "Pt",
            NewName = "Point2"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(Normalize(GlobalTupleG1), Normalize(await File.ReadAllTextAsync(workspace.PathOf("G1.cs"))));
        Assert.Equal(Normalize(g2), Normalize(await File.ReadAllTextAsync(workspace.PathOf("G2.cs"))));
    }

    [SkippableFact]
    public async Task SingleSite_FileLevelTupleAlias_CollidesWithGlobalAliasInAnotherFile_IsRefusedWith3010()
    {
        const string g1 = """
            using Pt = (int X, int Y);
            public static class One
            {
                public static Pt Make() => (3, 4);
            }
            """;
        const string g2 = """
            global using Point2 = int[];
            public static class Two
            {
                public static int Count(Point2 a) => a.Length;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(("G1.cs", g1), ("G2.cs", g2));
        var exception = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.PathOf("G1.cs"),
                SymbolName = "Pt",
                NewName = "Point2"
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, exception.ErrorCode);
        Assert.Equal(Normalize(g1), Normalize(await File.ReadAllTextAsync(workspace.PathOf("G1.cs"))));
        Assert.Equal(Normalize(g2), Normalize(await File.ReadAllTextAsync(workspace.PathOf("G2.cs"))));
    }

    [SkippableFact]
    public async Task SingleSite_UseSiteStart_IsRefusedWith2003()
    {
        const string source = """
            using Pt = (int X, int Y);
            public static class Program
            {
                static Pt Make() => (3, 4);
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var exception = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Pt",
                Line = 4,
                Column = 12,
                NewName = "Point2"
            }));

        Assert.Equal(ErrorCodes.SymbolNotFound, exception.ErrorCode);
        Assert.Equal(Normalize(source), Normalize(await File.ReadAllTextAsync(workspace.SourcePath)));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleSite_UnusedGlobalTupleAlias_CrossFileGlobalAliasCollision_IsRefusedWith3010(bool preview)
    {
        const string a = "global using Pt = (int X, int Y);\n";
        const string b = "global using Point2 = long[];\n";
        await using var workspace = await TempWorkspace.CreateAsync(("A.cs", a), ("B.cs", b));
        var beforeA = await File.ReadAllBytesAsync(workspace.PathOf("A.cs"));
        var beforeB = await File.ReadAllBytesAsync(workspace.PathOf("B.cs"));

        var exception = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.PathOf("A.cs"),
                SymbolName = "Pt",
                NewName = "Point2",
                Preview = preview
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, exception.ErrorCode);
        Assert.Equal(beforeA, await File.ReadAllBytesAsync(workspace.PathOf("A.cs")));
        Assert.Equal(beforeB, await File.ReadAllBytesAsync(workspace.PathOf("B.cs")));
    }
}
