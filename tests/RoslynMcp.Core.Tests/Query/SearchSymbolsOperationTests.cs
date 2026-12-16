using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Operation-level tests for <see cref="SearchSymbolsOperation"/> optional <c>sourceFile</c>
/// filtering (peer of <see cref="GetDiagnosticsOperation"/>), optional <c>caseSensitive</c>
/// name matching, optional <c>exactMatch</c> whole-name matching, optional
/// <c>namespaceFilter</c> namespace scoping, optional <c>projectPath</c> project scoping, and optional
/// <c>accessibilityFilter</c> declared-accessibility filtering, optional <c>staticFilter</c>
/// static / instance filtering, and optional <c>abstractFilter</c> abstract / non-abstract filtering.
/// </summary>
public class SearchSymbolsOperationTests
{
    private static string AbsoluteTestPath(string extension = ".cs") =>
        OperatingSystem.IsWindows()
            ? $"C:\\test\\file{extension}"
            : $"/test/file{extension}";

    #region Input Validation

    [Fact]
    public void SourceFile_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.SourceFile);
    }

    [SkippableFact]
    public async Task Validate_RelativeSourceFile_ThrowsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                SourceFile = "file.cs"
            }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task Validate_NonCsSourceFile_ThrowsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                SourceFile = AbsoluteTestPath(".txt")
            }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task Validate_MissingSourceFile_ThrowsSourceFileNotFound()
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                SourceFile = AbsoluteTestPath()
            }));

        Assert.Equal(ErrorCodes.SourceFileNotFound, ex.ErrorCode);
    }

    [SkippableTheory]
    [InlineData("6")]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("Class, Method")]
    public async Task Execute_NumericUndefinedOrCombinedKindFilter_ThrowsInvalidSymbolKind(string kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                KindFilter = kindFilter
            }));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.StartsWith($"Invalid kindFilter '{kindFilter}'. Valid values: ", ex.Message);
    }

    #endregion

    #region Execute filtering

    [SkippableFact]
    public async Task SearchSymbols_OmittedSourceFile_ReturnsMatchesAcrossFiles()
    {
        await using var workspace = await TempWorkspace.CreateMultiFileAsync(
            ("Alpha.cs", "class UniqueAlpha {}\n"),
            ("Beta.cs", "class UniqueBeta {}\n"));

        var operation = new SearchSymbolsOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Unique"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Contains(result.Data.Symbols, s => s.Name == "UniqueAlpha");
        Assert.Contains(result.Data.Symbols, s => s.Name == "UniqueBeta");
        Assert.True(result.Data.TotalCount >= 2);
    }

    [SkippableFact]
    public async Task SearchSymbols_WithSourceFile_LimitsToThatFile()
    {
        await using var workspace = await TempWorkspace.CreateMultiFileAsync(
            ("Alpha.cs", "class UniqueAlpha {}\n"),
            ("Beta.cs", "class UniqueBeta {}\n"));

        var alphaPath = workspace.SourcePaths["Alpha.cs"];
        var operation = new SearchSymbolsOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Unique",
            SourceFile = alphaPath
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Contains(result.Data.Symbols, s => s.Name == "UniqueAlpha");
        Assert.DoesNotContain(result.Data.Symbols, s => s.Name == "UniqueBeta");
        Assert.All(result.Data.Symbols, s =>
            Assert.True(
                string.Equals(s.File, alphaPath, StringComparison.OrdinalIgnoreCase),
                $"Expected file {alphaPath}, got {s.File}"));
    }

    [SkippableFact]
    public async Task SearchSymbols_WithSourceFile_MatchesPartialDeclaredInRequestedFile()
    {
        // First location is PartA; request PartB so FirstOrDefault-only would wrongly miss.
        await using var workspace = await TempWorkspace.CreateMultiFileAsync(
            ("PartA.cs", "partial class UniquePartial { public void A() { } }\n"),
            ("PartB.cs", "partial class UniquePartial { public void B() { } }\n"));

        var partB = workspace.SourcePaths["PartB.cs"];
        var operation = new SearchSymbolsOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "UniquePartial",
            SourceFile = partB
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Contains(result.Data.Symbols, s => s.Name == "UniquePartial");
        Assert.All(result.Data.Symbols.Where(s => s.Name == "UniquePartial"), s =>
            Assert.True(
                string.Equals(s.File, partB, StringComparison.OrdinalIgnoreCase),
                $"Expected file {partB}, got {s.File}"));
    }

    [SkippableFact]
    public async Task SearchSymbols_WithSourceFile_CaseInsensitivePathMatch()
    {
        await using var workspace = await TempWorkspace.CreateMultiFileAsync(
            ("Alpha.cs", "class UniqueAlpha {}\n"),
            ("Beta.cs", "class UniqueBeta {}\n"));

        var alphaPath = workspace.SourcePaths["Alpha.cs"];
        var flipped = FlipAsciiCase(Path.GetFileName(alphaPath));
        var queryPath = Path.Combine(Path.GetDirectoryName(alphaPath)!, flipped);
        // File.Exists must succeed; on case-sensitive FS the flipped path may not exist.
        // Only run the case-flip path when the OS resolves it to the same file.
        if (!File.Exists(queryPath))
        {
            queryPath = alphaPath;
        }

        var operation = new SearchSymbolsOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "UniqueAlpha",
            SourceFile = queryPath
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Contains(result.Data.Symbols, s => s.Name == "UniqueAlpha");
    }

    [SkippableFact]
    public async Task SearchSymbols_WithSourceFile_ExistingOutsideWorkspace_ReturnsSuccessEmpty()
    {
        // Existing absolute .cs outside the loaded workspace is valid: File.Exists
        // passes and path filtering yields no declarations (not SourceNotInWorkspace).
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var outsideDir = Path.Combine(Path.GetTempPath(), "RoslynMcpSearchSymbols_Outside_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        var outsidePath = Path.Combine(outsideDir, "Outside.cs");

        try
        {
            await File.WriteAllTextAsync(outsidePath, "class OutsideUnique { }\n");

            var operation = new SearchSymbolsOperation(workspace.Context);
            var result = await operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                SourceFile = outsidePath
            });

            Assert.True(result.Success);
            Assert.NotNull(result.Data);
            Assert.Empty(result.Data.Symbols);
            Assert.Equal(0, result.Data.TotalCount);
        }
        finally
        {
            try
            {
                Directory.Delete(outsideDir, recursive: true);
            }
            catch
            {
                // ignore cleanup failures
            }
        }
    }

    #endregion

    #region caseSensitive

    // Mixed-case names: case-insensitive "ID" matches all of Ids/Id/ID/Identity/Validate/Width/IDGenerator;
    // case-sensitive "ID" matches only ID and IDGenerator.
    private const string MixedCaseSource = """
        class Ids
        {
            public int Id;
            public int ID;
            public int Identity;
            public void Validate() { }
            public int Width;
        }
        class IDGenerator { }
        """;

    private static readonly string[] CaseInsensitiveIdNames =
        ["Ids", "Id", "ID", "Identity", "Validate", "Width", "IDGenerator"];

    [Fact]
    public void CaseSensitive_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.CaseSensitive);
    }

    [SkippableFact]
    public async Task SearchSymbols_OmittedCaseSensitive_MatchesCaseInsensitively()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedCaseSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "ID" });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var names = result.Data.Symbols.Select(s => s.Name).ToList();
        Assert.All(CaseInsensitiveIdNames, n => Assert.Contains(n, names));
        Assert.Equal(CaseInsensitiveIdNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_CaseSensitiveFalse_MatchesOmitted()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedCaseSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "ID" });
        var explicitFalse = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "ID", CaseSensitive = false });

        Assert.True(omitted.Success);
        Assert.True(explicitFalse.Success);
        Assert.NotNull(omitted.Data);
        Assert.NotNull(explicitFalse.Data);
        Assert.Equal(omitted.Data.TotalCount, explicitFalse.Data.TotalCount);
        Assert.Equal(omitted.Data.Truncated, explicitFalse.Data.Truncated);
        Assert.Equal(
            omitted.Data.Symbols.Select(s => (s.FullyQualifiedName, s.Kind, s.Line, s.Column)),
            explicitFalse.Data.Symbols.Select(s => (s.FullyQualifiedName, s.Kind, s.Line, s.Column)));
    }

    [SkippableFact]
    public async Task SearchSymbols_CaseSensitiveTrue_MatchesExactCaseOnly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedCaseSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "ID", CaseSensitive = true });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[] { "ID", "IDGenerator" },
            result.Data.Symbols.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(2, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_CaseSensitiveTrue_LowercaseQuery_MatchesLowercaseSubstringOnly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedCaseSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "id", CaseSensitive = true });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[] { "Validate", "Width" },
            result.Data.Symbols.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(2, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_CaseSensitiveTrue_WithKindFilter_AppliesBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedCaseSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var fields = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "ID",
            CaseSensitive = true,
            KindFilter = "Field"
        });
        var classes = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "ID",
            CaseSensitive = true,
            KindFilter = "Class"
        });

        Assert.True(fields.Success);
        Assert.NotNull(fields.Data);
        var field = Assert.Single(fields.Data.Symbols);
        Assert.Equal("ID", field.Name);
        Assert.Equal(1, fields.Data.TotalCount);

        Assert.True(classes.Success);
        Assert.NotNull(classes.Data);
        var type = Assert.Single(classes.Data.Symbols);
        Assert.Equal("IDGenerator", type.Name);
        Assert.Equal(1, classes.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_CaseSensitiveTrue_WithMaxResults_TotalCountReflectsCaseSensitiveSet()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedCaseSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var sensitive = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "ID",
            CaseSensitive = true,
            MaxResults = 1
        });
        var insensitive = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "ID",
            MaxResults = 1
        });

        Assert.True(sensitive.Success);
        Assert.NotNull(sensitive.Data);
        var only = Assert.Single(sensitive.Data.Symbols);
        Assert.Contains(only.Name, new[] { "ID", "IDGenerator" });
        Assert.Equal(2, sensitive.Data.TotalCount);
        Assert.True(sensitive.Data.Truncated);

        Assert.True(insensitive.Success);
        Assert.NotNull(insensitive.Data);
        Assert.Single(insensitive.Data.Symbols);
        Assert.Equal(CaseInsensitiveIdNames.Length, insensitive.Data.TotalCount);
        Assert.True(insensitive.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_CaseSensitiveTrue_WithSourceFile_AppliesBoth()
    {
        await using var workspace = await TempWorkspace.CreateMultiFileAsync(
            ("Alpha.cs", "class IDAlpha { public int Id; }\n"),
            ("Beta.cs", "class IDBeta { public int ID; }\n"));

        var alphaPath = workspace.SourcePaths["Alpha.cs"];
        var operation = new SearchSymbolsOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "ID",
            CaseSensitive = true,
            SourceFile = alphaPath
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var only = Assert.Single(result.Data.Symbols);
        Assert.Equal("IDAlpha", only.Name);
        Assert.True(
            string.Equals(only.File, alphaPath, StringComparison.OrdinalIgnoreCase),
            $"Expected file {alphaPath}, got {only.File}");
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    #endregion

    #region exactMatch

    // Substring "Add" matches Add/AddRange/TryAdd/Padding/add/Adder; exact (case-insensitive)
    // matches Add and add; exact + caseSensitive matches only Add.
    private const string ExactMatchSource = """
        class Adder
        {
            public void Add() { }
            public void AddRange() { }
            public bool TryAdd() => true;
            public int Padding;
            public int add;
        }
        class Add { }
        """;

    private static readonly string[] SubstringAddNames =
        ["Adder", "Add", "AddRange", "TryAdd", "Padding", "add"];

    [Fact]
    public void ExactMatch_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.ExactMatch);
    }

    [SkippableFact]
    public async Task SearchSymbols_OmittedExactMatch_MatchesSubstrings()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add" });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var names = result.Data.Symbols.Select(s => s.Name).ToList();
        Assert.All(SubstringAddNames, n => Assert.Contains(n, names));
        // Method Add and class Add are distinct symbols.
        Assert.Equal(SubstringAddNames.Length + 1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchFalse_MatchesOmitted()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add" });
        var explicitFalse = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", ExactMatch = false });

        Assert.True(omitted.Success);
        Assert.True(explicitFalse.Success);
        Assert.NotNull(omitted.Data);
        Assert.NotNull(explicitFalse.Data);
        Assert.Equal(omitted.Data.TotalCount, explicitFalse.Data.TotalCount);
        Assert.Equal(omitted.Data.Truncated, explicitFalse.Data.Truncated);
        Assert.Equal(
            omitted.Data.Symbols.Select(s => (s.FullyQualifiedName, s.Kind, s.Line, s.Column)),
            explicitFalse.Data.Symbols.Select(s => (s.FullyQualifiedName, s.Kind, s.Line, s.Column)));
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchTrue_MatchesWholeNameCaseInsensitively()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "add", ExactMatch = true });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[] { "Add", "Add", "add" },
            result.Data.Symbols.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(3, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchTrue_CaseSensitiveTrue_MatchesExactNameAndCaseOnly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var upper = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", ExactMatch = true, CaseSensitive = true });
        var lower = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "add", ExactMatch = true, CaseSensitive = true });

        Assert.True(upper.Success);
        Assert.NotNull(upper.Data);
        Assert.All(upper.Data.Symbols, s => Assert.Equal("Add", s.Name));
        Assert.Equal(
            new[] { "Add", "Adder.Add()" },
            upper.Data.Symbols.Select(s => s.FullyQualifiedName).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(2, upper.Data.TotalCount);
        Assert.False(upper.Data.Truncated);

        Assert.True(lower.Success);
        Assert.NotNull(lower.Data);
        var field = Assert.Single(lower.Data.Symbols);
        Assert.Equal("add", field.Name);
        Assert.Equal(1, lower.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchTrue_WithKindFilter_AppliesBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var methods = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", ExactMatch = true, KindFilter = "Method" });
        var classes = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", ExactMatch = true, KindFilter = "Class" });

        Assert.True(methods.Success);
        Assert.NotNull(methods.Data);
        var method = Assert.Single(methods.Data.Symbols);
        Assert.Equal("Add", method.Name);
        Assert.Equal(1, methods.Data.TotalCount);

        Assert.True(classes.Success);
        Assert.NotNull(classes.Data);
        var type = Assert.Single(classes.Data.Symbols);
        Assert.Equal("Add", type.Name);
        Assert.Equal("Add", type.FullyQualifiedName);
        Assert.Equal(1, classes.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchTrue_WithMaxResults_TotalCountReflectsExactSet()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var exact = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", ExactMatch = true, MaxResults = 1 });
        var exactAboveCount = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", ExactMatch = true, MaxResults = 3 });

        Assert.True(exact.Success);
        Assert.NotNull(exact.Data);
        var only = Assert.Single(exact.Data.Symbols);
        Assert.Equal("add", only.Name, ignoreCase: true);
        Assert.Equal(3, exact.Data.TotalCount);
        Assert.True(exact.Data.Truncated);

        Assert.True(exactAboveCount.Success);
        Assert.NotNull(exactAboveCount.Data);
        Assert.Equal(3, exactAboveCount.Data.Symbols.Count);
        Assert.Equal(3, exactAboveCount.Data.TotalCount);
        Assert.False(exactAboveCount.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchTrue_WithSourceFile_AppliesBoth()
    {
        await using var workspace = await TempWorkspace.CreateMultiFileAsync(
            ("Alpha.cs", "class Alpha { public void Run() { } public void RunAll() { } }\n"),
            ("Beta.cs", "class Beta { public void Run() { } }\n"));

        var alphaPath = workspace.SourcePaths["Alpha.cs"];
        var operation = new SearchSymbolsOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Run",
            ExactMatch = true,
            SourceFile = alphaPath
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var only = Assert.Single(result.Data.Symbols);
        Assert.Equal("Alpha.Run()", only.FullyQualifiedName);
        Assert.True(
            string.Equals(only.File, alphaPath, StringComparison.OrdinalIgnoreCase),
            $"Expected file {alphaPath}, got {only.File}");
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_ExactMatchTrue_NoWholeNameMatch_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // "Ad" is a substring of several names but the whole name of none.
        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Ad", ExactMatch = true });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    #endregion

    #region namespaceFilter

    // "Widget" is declared in App.Services, App.Services.Orders (also as a nested-type member),
    // App.ServicesExtra, App, app.services (different case) and the global namespace.
    private const string NamespaceFilterSource = """
        namespace App.Services
        {
            class Widget { }
            class Factory { public void Widget() { } }
        }
        namespace App.Services.Orders
        {
            class Widget { }
            class Outer { class Inner { public int Widget; } }
        }
        namespace App.ServicesExtra
        {
            class Widget { }
        }
        namespace App
        {
            class Widget { }
        }
        namespace app.services
        {
            class Widget { }
        }
        class Widget { }
        """;

    private static readonly string[] AllWidgetNames =
    [
        "App.Services.Widget",
        "App.Services.Factory.Widget()",
        "App.Services.Orders.Widget",
        "App.Services.Orders.Outer.Inner.Widget",
        "App.ServicesExtra.Widget",
        "App.Widget",
        "app.services.Widget",
        "Widget"
    ];

    private static readonly string[] AppServicesWidgetNames =
    [
        "App.Services.Factory.Widget()",
        "App.Services.Orders.Outer.Inner.Widget",
        "App.Services.Orders.Widget",
        "App.Services.Widget"
    ];

    private static List<string> SortedFqns(SearchSymbolsResult data) =>
        data.Symbols.Select(s => s.FullyQualifiedName).OrderBy(n => n, StringComparer.Ordinal).ToList();

    [Fact]
    public void NamespaceFilter_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.NamespaceFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchSymbols_OmittedOrBlankNamespaceFilter_SearchesAllNamespaces(string? namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            CaseSensitive = true,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(AllWidgetNames.OrderBy(n => n, StringComparer.Ordinal), SortedFqns(result.Data));
        Assert.Equal(AllWidgetNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilter_IncludesExactAndNestedNamespacesOnly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            NamespaceFilter = "App.Services"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Excludes App.ServicesExtra (sibling prefix), App (parent), app.services (case) and global.
        Assert.Equal(AppServicesWidgetNames, SortedFqns(result.Data));
        Assert.Equal(AppServicesWidgetNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilter_NestedTypeMemberUsesEnclosingNamespace()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            KindFilter = "Field",
            NamespaceFilter = "App.Services.Orders"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var field = Assert.Single(result.Data.Symbols);
        Assert.Equal("App.Services.Orders.Outer.Inner.Widget", field.FullyQualifiedName);
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilter_IsCaseSensitive()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            NamespaceFilter = "app.services"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var only = Assert.Single(result.Data.Symbols);
        Assert.Equal("app.services.Widget", only.FullyQualifiedName);
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("global::App.Services")]
    [InlineData("  App.Services  ")]
    [InlineData(" global::App.Services ")]
    public async Task SearchSymbols_NamespaceFilter_TrimsAndAcceptsGlobalPrefix(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(AppServicesWidgetNames, SortedFqns(result.Data));
        Assert.Equal(AppServicesWidgetNames.Length, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilter_ParentNamespaceIncludesAllDescendants()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            NamespaceFilter = "App"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var expected = AllWidgetNames
            .Where(n => n.StartsWith("App.", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.DoesNotContain("Widget", SortedFqns(result.Data));
        Assert.Equal(expected.Count, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilter_WithKindFilter_AppliesBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            KindFilter = "Method",
            NamespaceFilter = "App.Services"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var method = Assert.Single(result.Data.Symbols);
        Assert.Equal("App.Services.Factory.Widget()", method.FullyQualifiedName);
        Assert.Equal(1, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilter_WithMaxResults_TotalCountReflectsFilteredSet()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var capped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            NamespaceFilter = "App.Services",
            MaxResults = 1
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        var only = Assert.Single(capped.Data.Symbols);
        Assert.Contains(only.FullyQualifiedName, AppServicesWidgetNames);
        Assert.Equal(AppServicesWidgetNames.Length, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("App.Missing")]
    [InlineData("App.Serv")]
    [InlineData("Services")]
    public async Task SearchSymbols_NamespaceFilter_NoMatch_ReturnsEmptySuccess(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // Partial segments ("App.Serv") and inner segments ("Services") are not namespace prefixes.
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_NamespaceFilterBareGlobalPrefix_SearchesAllNamespaces()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // "global::" names the root namespace, which every namespace is nested in.
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ExactMatch = true,
            CaseSensitive = true,
            NamespaceFilter = "global::"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(AllWidgetNames.OrderBy(n => n, StringComparer.Ordinal), SortedFqns(result.Data));
        Assert.Equal(AllWidgetNames.Length, result.Data.TotalCount);
    }

    #endregion

    #region projectPath

    [Fact]
    public void ProjectPath_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.ProjectPath);
    }

    [SkippableFact]
    public async Task Validate_ProjectPathRelative_ThrowsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                ProjectPath = Path.Combine("Lib", "Lib.csproj")
            }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
        Assert.Equal("projectPath must be an absolute path.", ex.Message);
    }

    [SkippableTheory]
    [InlineData("C:Lib.csproj")]
    [InlineData("\\Lib\\Lib.csproj")]
    public async Task Validate_ProjectPathDriveOrRootRelative_ThrowsInvalidSourcePath(string projectPath)
    {
        // Windows drive-relative / root-relative forms pass Path.IsPathRooted but are not fully
        // qualified; on non-Windows they are plain relative paths. Both must be InvalidSourcePath.
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams { Query = "UniqueAlpha", ProjectPath = projectPath }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
        Assert.Equal("projectPath must be an absolute path.", ex.Message);
    }

    [SkippableFact]
    public async Task Validate_ProjectPathNotCsproj_ThrowsInvalidSourcePath()
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "UniqueAlpha",
                ProjectPath = workspace.SourcePath
            }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
        Assert.Equal("projectPath must be a .csproj file.", ex.Message);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathNotInWorkspace_ThrowsSourceNotInWorkspace()
    {
        await using var workspace = await TempWorkspace.CreateAsync("class UniqueAlpha {}");
        var operation = new SearchSymbolsOperation(workspace.Context);
        var missing = Path.Combine(workspace.DirectoryPath, "Other", "Other.csproj");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams { Query = "UniqueAlpha", ProjectPath = missing }));

        Assert.Equal(ErrorCodes.SourceNotInWorkspace, ex.ErrorCode);
        Assert.Equal($"Project not found in workspace: {missing}", ex.Message);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathOmittedOrBlank_ReturnsEveryProject()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new SearchSymbolsOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "SharedName" });
        var blank = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "SharedName", ProjectPath = "  " });

        Assert.True(omitted.Success);
        Assert.True(blank.Success);
        Assert.Contains(omitted.Data!.Symbols, s => s.FullyQualifiedName == "Lib.SharedName");
        Assert.Contains(omitted.Data.Symbols, s => s.FullyQualifiedName == "App.SharedName");
        Assert.Equal(2, omitted.Data.TotalCount);
        Assert.Equal(
            omitted.Data.Symbols.Select(s => s.FullyQualifiedName),
            blank.Data!.Symbols.Select(s => s.FullyQualifiedName));
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPath_RestrictsToThatProject()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new SearchSymbolsOperation(workspace.Context);

        var lib = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SharedName",
            ProjectPath = workspace.LibProjectPath
        });

        Assert.True(lib.Success);
        var libSymbol = Assert.Single(lib.Data!.Symbols);
        Assert.Equal("Lib.SharedName", libSymbol.FullyQualifiedName);
        Assert.Equal(workspace.LibSourcePath, libSymbol.File);
        Assert.Equal(1, lib.Data.TotalCount);
        Assert.False(lib.Data.Truncated);

        var app = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SharedName",
            ProjectPath = workspace.AppProjectPath
        });

        Assert.True(app.Success);
        var appSymbol = Assert.Single(app.Data!.Symbols);
        Assert.Equal("App.SharedName", appSymbol.FullyQualifiedName);
        Assert.Equal(workspace.AppSourcePath, appSymbol.File);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPath_ExcludesReferencedProjectDeclarations()
    {
        // App references Lib, but App's compilation only yields symbols declared in App's sources.
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Animal",
            ProjectPath = workspace.AppProjectPath
        });

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathDifferentCasing_MatchesOnlyOnCaseInsensitiveVolume()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new SearchSymbolsOperation(workspace.Context);
        var wrongCased = Path.Combine(Path.GetDirectoryName(workspace.LibProjectPath)!, "LIB.CSPROJ");
        var caseInsensitiveVolume = File.Exists(wrongCased);

        var @params = new SearchSymbolsParams { Query = "SharedName", ProjectPath = wrongCased };

        if (caseInsensitiveVolume)
        {
            // Windows / default macOS: the wrong-cased alias is the same physical project.
            var result = await operation.ExecuteAsync(@params);
            Assert.True(result.Success);
            var symbol = Assert.Single(result.Data!.Symbols);
            Assert.Equal("Lib.SharedName", symbol.FullyQualifiedName);
        }
        else
        {
            // Case-sensitive volume (Linux): LIB.CSPROJ is a different, nonexistent project.
            var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(@params));
            Assert.Equal(ErrorCodes.SourceNotInWorkspace, ex.ErrorCode);
        }
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathWithMaxResults_CapsAfterProjectFilter()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync(
            libSource: "namespace Lib { public class Widget1 {} public class Widget2 {} public class Widget3 {} }\n",
            appSource: "namespace App { public class Widget4 {} public class Widget5 {} }\n");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var uncappedAll = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Widget" });
        Assert.True(uncappedAll.Success);
        Assert.Equal(5, uncappedAll.Data!.TotalCount);

        var capped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ProjectPath = workspace.LibProjectPath,
            MaxResults = 2
        });

        Assert.True(capped.Success);
        Assert.Equal(3, capped.Data!.TotalCount);
        Assert.Equal(2, capped.Data.Symbols.Count);
        Assert.True(capped.Data.Truncated);
        Assert.All(capped.Data.Symbols, s => Assert.Equal(workspace.LibSourcePath, s.File));
    }

    [SkippableFact]
    public async Task SearchSymbols_SymbolInSeveralCompilations_CountedOnceEvenPastMaxResults()
    {
        // Linked.cs is compiled into both Lib and App, so each Gizmo appears in two compilations.
        // Duplicates must be tracked independently of the capped output so TotalCount stays 3.
        await using var workspace = await TwoProjectWorkspace.CreateAsync(
            linkedSource: "namespace Linked { public class Gizmo1 {} public class Gizmo2 {} public class Gizmo3 {} }\n");
        var operation = new SearchSymbolsOperation(workspace.Context);

        var uncapped = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Gizmo" });
        Assert.True(uncapped.Success);
        Assert.Equal(3, uncapped.Data!.TotalCount);
        Assert.Equal(3, uncapped.Data.Symbols.Count);
        Assert.False(uncapped.Data.Truncated);

        var capped = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Gizmo", MaxResults = 2 });
        Assert.True(capped.Success);
        Assert.Equal(3, capped.Data!.TotalCount);
        Assert.Equal(2, capped.Data.Symbols.Count);
        Assert.True(capped.Data.Truncated);

        var scoped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gizmo",
            ProjectPath = workspace.AppProjectPath,
            MaxResults = 2
        });
        Assert.True(scoped.Success);
        Assert.Equal(3, scoped.Data!.TotalCount);
        Assert.Equal(2, scoped.Data.Symbols.Count);
        Assert.True(scoped.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathWithSourceFile_AndsTheScopes()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new SearchSymbolsOperation(workspace.Context);

        var otherProject = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SharedName",
            ProjectPath = workspace.LibProjectPath,
            SourceFile = workspace.AppSourcePath
        });

        Assert.True(otherProject.Success);
        Assert.Empty(otherProject.Data!.Symbols);
        Assert.Equal(0, otherProject.Data.TotalCount);
        Assert.False(otherProject.Data.Truncated);

        var sameProject = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SharedName",
            ProjectPath = workspace.AppProjectPath,
            SourceFile = workspace.AppSourcePath
        });

        Assert.True(sameProject.Success);
        var symbol = Assert.Single(sameProject.Data!.Symbols);
        Assert.Equal("App.SharedName", symbol.FullyQualifiedName);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathWithKindAndNamespaceFilters_AndsTheFilters()
    {
        await using var workspace = await TwoProjectWorkspace.CreateAsync();
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Speak",
            KindFilter = "Method",
            NamespaceFilter = "Lib",
            ProjectPath = workspace.LibProjectPath
        });

        Assert.True(result.Success);
        var symbol = Assert.Single(result.Data!.Symbols);
        Assert.Equal("Speak", symbol.Name);

        var wrongNamespace = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Speak",
            NamespaceFilter = "App",
            ProjectPath = workspace.LibProjectPath
        });

        Assert.True(wrongNamespace.Success);
        Assert.Empty(wrongNamespace.Data!.Symbols);
    }

    [SkippableFact]
    public async Task SearchSymbols_ProjectPathSingleProject_MatchesOmitted()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceFilterSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Widget" });
        var scoped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            ProjectPath = workspace.ProjectPath
        });

        Assert.True(omitted.Success);
        Assert.True(scoped.Success);
        Assert.True(scoped.Data!.TotalCount >= 2);
        Assert.Equal(omitted.Data!.TotalCount, scoped.Data.TotalCount);
        Assert.Equal(
            omitted.Data.Symbols.Select(s => s.FullyQualifiedName),
            scoped.Data.Symbols.Select(s => s.FullyQualifiedName));
    }

    #endregion

    #region accessibilityFilter

    // Every symbol below except Host contains "Widget". Implicit defaults: IntWidget is internal
    // (top-level), ImplicitPrivWidget / NestedImplicitPrivWidget are private (class members), and
    // IWidgetSource.FetchWidget is public (interface member). WidgetSpace is a namespace.
    private const string AccessibilitySource = """
        namespace Acc
        {
            public class PubWidget { }
            class IntWidget { }
            internal class ExplicitIntWidget { }
            public class Host
            {
                public int PubWidgetField;
                int ImplicitPrivWidget;
                private void PrivWidget() { }
                protected void ProtWidget() { }
                internal void IntWidgetMethod() { }
                protected internal void ProtIntWidget() { }
                private protected void PrivProtWidget() { }
                public class NestedPubWidget { }
                class NestedImplicitPrivWidget { }
            }
            public interface IWidgetSource { void FetchWidget(); }
        }
        namespace WidgetSpace
        {
            class Unrelated { }
        }
        """;

    private static string[] ExpectedAccessibilityNames(string accessibilityFilter) => accessibilityFilter switch
    {
        "public" =>
        [
            "Acc.Host.NestedPubWidget",
            "Acc.Host.PubWidgetField",
            "Acc.IWidgetSource",
            "Acc.IWidgetSource.FetchWidget()",
            "Acc.PubWidget"
        ],
        "internal" => ["Acc.ExplicitIntWidget", "Acc.Host.IntWidgetMethod()", "Acc.IntWidget"],
        "private" => ["Acc.Host.ImplicitPrivWidget", "Acc.Host.NestedImplicitPrivWidget", "Acc.Host.PrivWidget()"],
        "protected" => ["Acc.Host.ProtWidget()"],
        "protected internal" => ["Acc.Host.ProtIntWidget()"],
        "private protected" => ["Acc.Host.PrivProtWidget()"],
        _ => throw new ArgumentOutOfRangeException(nameof(accessibilityFilter))
    };

    private static readonly string[] AllAccessibilityValues =
        ["public", "internal", "protected", "private", "protected internal", "private protected"];

    [Fact]
    public void AccessibilityFilter_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.AccessibilityFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchSymbols_OmittedOrBlankAccessibilityFilter_ReturnsEveryAccessibility(string? accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            CaseSensitive = true,
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var expected = AllAccessibilityValues
            .SelectMany(ExpectedAccessibilityNames)
            .Append("WidgetSpace")
            .OrderBy(n => n, StringComparer.Ordinal);
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.Equal(result.Data.Symbols.Count, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_AccessibilityFilter_SelectsExactlyEachDeclaredAccessibility()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        foreach (var accessibilityFilter in AllAccessibilityValues)
        {
            var result = await operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "Widget",
                CaseSensitive = true,
                AccessibilityFilter = accessibilityFilter
            });

            Assert.True(result.Success, accessibilityFilter);
            Assert.NotNull(result.Data);
            // Implicit defaults count, compound accessibilities are exact (protected / internal /
            // private never pick up protected internal or private protected), namespaces never match.
            var expected = ExpectedAccessibilityNames(accessibilityFilter);
            Assert.Equal(expected, SortedFqns(result.Data));
            Assert.Equal(expected.Length, result.Data.TotalCount);
            Assert.False(result.Data.Truncated);
        }
    }

    [SkippableTheory]
    [InlineData("PUBLIC", "public")]
    [InlineData("  Private  ", "private")]
    [InlineData("Protected   Internal", "protected internal")]
    [InlineData("internal protected", "protected internal")]
    [InlineData("protected private", "private protected")]
    public async Task SearchSymbols_AccessibilityFilter_IsCaseInsensitiveAndAcceptsEitherModifierOrder(
        string accessibilityFilter,
        string canonical)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            CaseSensitive = true,
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(ExpectedAccessibilityNames(canonical), SortedFqns(result.Data));
    }

    [SkippableFact]
    public async Task SearchSymbols_AccessibilityFilter_CombinesWithKindFilterAndMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var classes = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            CaseSensitive = true,
            KindFilter = "Class",
            AccessibilityFilter = "public"
        });

        Assert.True(classes.Success);
        Assert.NotNull(classes.Data);
        Assert.Equal(["Acc.Host.NestedPubWidget", "Acc.PubWidget"], SortedFqns(classes.Data));
        Assert.Equal(2, classes.Data.TotalCount);

        // maxResults caps the accessibility-filtered set; TotalCount / Truncated reflect it.
        var capped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Widget",
            CaseSensitive = true,
            AccessibilityFilter = "private",
            MaxResults = 2
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(2, capped.Data.Symbols.Count);
        Assert.Equal(3, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.All(capped.Data.Symbols, s =>
            Assert.Contains(s.FullyQualifiedName, ExpectedAccessibilityNames("private")));
    }

    [SkippableFact]
    public async Task SearchSymbols_AccessibilityFilterWithNoMatch_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // Namespaces have no accessibility, so a namespace kindFilter never matches a named filter.
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "WidgetSpace",
            KindFilter = "Namespace",
            AccessibilityFilter = "public"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("friend")]
    [InlineData("ProtectedOrInternal")]
    [InlineData("public, internal")]
    public async Task Execute_UnknownAccessibilityFilter_ThrowsInvalidVisibility(string accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessibilitySource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = "Widget",
                AccessibilityFilter = accessibilityFilter
            }));

        Assert.Equal(ErrorCodes.InvalidVisibility, ex.ErrorCode);
        Assert.StartsWith($"Invalid accessibilityFilter '{accessibilityFilter}'. Valid values: ", ex.Message);
    }

    #endregion

    #region staticFilter

    private const string StaticSource = """
        namespace GadgetSpace
        {
            public static class GadgetUtil
            {
                public static int GadgetCount;
                public const int MaxGadget = 3;
                public static void MakeGadget() { }
                public static int GadgetExt(this string s) => s.Length;
                public static int GadgetProp { get; set; }
                public static event System.Action? GadgetEvent;
            }

            public class GadgetHost
            {
                public int GadgetField;
                public void UseGadget() { }
                public string GadgetName { get; set; } = "";
                public event System.Action? GadgetChanged;
                public class NestedGadget { }
                public static class NestedStaticGadget { }
            }

            public struct GadgetStruct { }
            public interface IGadget { }
            public enum GadgetKind { GadgetA }
            public delegate void GadgetHandler();
            public record GadgetRecord;
        }
        """;

    private static readonly string[] StaticGadgetNames =
    [
        "GadgetSpace.GadgetHost.NestedStaticGadget",
        "GadgetSpace.GadgetKind.GadgetA",
        "GadgetSpace.GadgetUtil",
        "GadgetSpace.GadgetUtil.GadgetCount",
        "GadgetSpace.GadgetUtil.GadgetEvent",
        "GadgetSpace.GadgetUtil.GadgetExt(string)",
        "GadgetSpace.GadgetUtil.GadgetProp",
        "GadgetSpace.GadgetUtil.MakeGadget()",
        "GadgetSpace.GadgetUtil.MaxGadget"
    ];

    private static readonly string[] InstanceGadgetNames =
    [
        "GadgetSpace.GadgetHandler",
        "GadgetSpace.GadgetHost",
        "GadgetSpace.GadgetHost.GadgetChanged",
        "GadgetSpace.GadgetHost.GadgetField",
        "GadgetSpace.GadgetHost.GadgetName",
        "GadgetSpace.GadgetHost.NestedGadget",
        "GadgetSpace.GadgetHost.UseGadget()",
        "GadgetSpace.GadgetKind",
        "GadgetSpace.GadgetRecord",
        "GadgetSpace.GadgetStruct",
        "GadgetSpace.IGadget"
    ];

    private static string[] Sorted(IEnumerable<string> names) =>
        names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

    [Fact]
    public void StaticFilter_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.StaticFilter);
    }

    [SkippableFact]
    public async Task SearchSymbols_OmittedStaticFilter_ReturnsStaticInstanceAndNamespaceSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var expected = Sorted(StaticGadgetNames.Concat(InstanceGadgetNames).Append("GadgetSpace"));
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_StaticFilterTrue_KeepsOnlyStaticSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true,
            StaticFilter = true
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Static classes (top-level and nested), static fields / properties / events / methods,
        // extension methods, const fields and enum members all report IsStatic; namespaces never match.
        Assert.Equal(Sorted(StaticGadgetNames), SortedFqns(result.Data));
        Assert.Equal(StaticGadgetNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_StaticFilterFalse_KeepsOnlyInstanceSymbolsAndNonStaticTypes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true,
            StaticFilter = false
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Instance members and every non-static type; namespaces are neither static nor instance.
        Assert.Equal(Sorted(InstanceGadgetNames), SortedFqns(result.Data));
        Assert.Equal(InstanceGadgetNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_StaticFilter_NeverMatchesNamespaces(bool staticFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "GadgetSpace",
            KindFilter = "Namespace",
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_StaticFilter_CombinesWithKindFilterAndMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var staticMethods = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true,
            KindFilter = "Method",
            StaticFilter = true
        });

        Assert.True(staticMethods.Success);
        Assert.NotNull(staticMethods.Data);
        Assert.Equal(
            ["GadgetSpace.GadgetUtil.GadgetExt(string)", "GadgetSpace.GadgetUtil.MakeGadget()"],
            SortedFqns(staticMethods.Data));

        var instanceClasses = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true,
            KindFilter = "Class",
            StaticFilter = false
        });

        Assert.True(instanceClasses.Success);
        Assert.NotNull(instanceClasses.Data);
        Assert.Equal(
            ["GadgetSpace.GadgetHost", "GadgetSpace.GadgetHost.NestedGadget"],
            SortedFqns(instanceClasses.Data));

        // maxResults caps the static-filtered set; TotalCount / Truncated reflect it.
        var capped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true,
            StaticFilter = true,
            MaxResults = 2
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(2, capped.Data.Symbols.Count);
        Assert.Equal(StaticGadgetNames.Length, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.All(capped.Data.Symbols, s => Assert.Contains(s.FullyQualifiedName, StaticGadgetNames));
    }

    [SkippableFact]
    public async Task SearchSymbols_StaticFilterWithNoMatch_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // Interfaces are never static.
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Gadget",
            CaseSensitive = true,
            KindFilter = "Interface",
            StaticFilter = true
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }


    private const string NeverReturnedSource = """
        namespace App
        {
            public interface ISpinner
            {
                void Spin();
                int Turns { get; }
            }

            public interface IMaker<T> where T : IMaker<T>
            {
                static abstract T Make();
            }

            public class Widget : ISpinner, IMaker<Widget>
            {
                static Widget() { }
                public Widget() { }
                ~Widget() { }
                public static Widget operator +(Widget a, Widget b) => a;
                public static implicit operator int(Widget w) => 0;
                public int this[int i] => i;
                public int Value { get; set; }
                void ISpinner.Spin()
                {
                    int LocalHelper() => 1;
                    LocalHelper();
                }
                int ISpinner.Turns => 0;
                static Widget IMaker<Widget>.Make() => new Widget();
                public class NestedWidgetPlain { }
                public static class NestedWidgetStatic { }
                public delegate void NestedWidgetCallback();
            }
        }
        """;

    [SkippableTheory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_StaticFilter_NeverReturnsOperatorsConstructorsIndexersAccessorsExplicitImplsOrLocalFunctions(
        bool? staticFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NeverReturnedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // Queries that match the names (source or metadata) of Widget's operators, conversion operator,
        // instance / static constructors, indexer, property accessors, explicit interface
        // implementations (instance and static abstract) and local function.
        string[] queries =
        [
            "op_", "operator", ".ctor", ".cctor", "Widget()", "this[]", "Item",
            "get_", "set_", "Spin", "Turns", "Make", "LocalHelper"
        ];

        foreach (var query in queries)
        {
            var result = await operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = query,
                StaticFilter = staticFilter
            });

            Assert.True(result.Success, query);
            Assert.NotNull(result.Data);
            Assert.DoesNotContain(result.Data.Symbols, s => s.FullyQualifiedName.StartsWith("App.Widget", StringComparison.Ordinal));
            Assert.DoesNotContain(result.Data.Symbols, s => s.Name.Contains("LocalHelper", StringComparison.Ordinal));
        }

        // The finalizer is not excluded: it is returned as an instance method named Finalize.
        var finalizer = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Finalize",
            StaticFilter = staticFilter
        });
        string[] expectedFinalizer = staticFilter == true ? [] : ["App.Widget.~Widget()"];
        Assert.Equal(expectedFinalizer, SortedFqns(finalizer.Data!));

        // A delegate declared inside a type is returned and counts as instance (non-static type).
        var nestedDelegate = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "NestedWidgetCallback",
            ExactMatch = true,
            StaticFilter = staticFilter
        });
        string[] expectedDelegate = staticFilter == true ? [] : ["App.Widget.NestedWidgetCallback"];
        Assert.Equal(expectedDelegate, SortedFqns(nestedDelegate.Data!));

        // The interface's own members are ordinary symbols and still returned (Make is static abstract).
        var interfaceMembers = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Spin",
            ExactMatch = true,
            StaticFilter = staticFilter
        });
        string[] expectedSpin = staticFilter == true ? [] : ["App.ISpinner.Spin()"];
        Assert.Equal(expectedSpin, SortedFqns(interfaceMembers.Data!));

        var staticAbstract = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Make",
            ExactMatch = true,
            StaticFilter = staticFilter
        });
        string[] expectedMake = staticFilter == false ? [] : ["App.IMaker<T>.Make()"];
        Assert.Equal(expectedMake, SortedFqns(staticAbstract.Data!));

        // Nested types (including the nested delegate) are returned and judged by IsStatic.
        var nested = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "NestedWidget",
            StaticFilter = staticFilter
        });
        string[] expectedNested = staticFilter switch
        {
            true => ["App.Widget.NestedWidgetStatic"],
            false => ["App.Widget.NestedWidgetCallback", "App.Widget.NestedWidgetPlain"],
            null => ["App.Widget.NestedWidgetCallback", "App.Widget.NestedWidgetPlain", "App.Widget.NestedWidgetStatic"]
        };
        Assert.Equal(expectedNested, SortedFqns(nested.Data!));
        Assert.Equal(expectedNested.Length, nested.Data!.TotalCount);
    }

    #endregion

    #region abstractFilter

    private const string AbstractSource = """
        namespace ToolSpace
        {
            public interface IToolA
            {
                void ToolRun();
                int ToolSize { get; }
                event System.Action ToolEvent;
                void ToolDefault() { }
                static abstract void ToolMake();
                static void ToolHelp() { }
            }

            public interface IToolB : IToolA
            {
                abstract void IToolA.ToolDefault();
            }

            public abstract class ToolBase
            {
                public abstract void ToolAbstract();
                public virtual void ToolVirtual() { }
                public abstract int ToolAbsProp { get; }
                public void ToolConcrete() { }
                public int ToolField;
                public const int ToolConst = 1;
            }

            public abstract class ToolMid : ToolBase
            {
                public abstract override void ToolVirtual();
            }

            public sealed class ToolLeaf : ToolMid
            {
                public override void ToolAbstract() { }
                public override void ToolVirtual() { }
                public override int ToolAbsProp => 1;
            }

            public static class ToolStatics
            {
                public static void ToolStatic() { }
            }

            public abstract record ToolRecordBase;
            public record ToolRecord : ToolRecordBase;
            public struct ToolStruct { }
            public enum ToolKind { ToolA }
            public delegate void ToolHandler();

            public class ToolExtern
            {
                public extern void ToolNative();
            }
        }
        """;

    private static readonly string[] AbstractToolNames =
    [
        "ToolSpace.IToolA",
        "ToolSpace.IToolA.ToolEvent",
        "ToolSpace.IToolA.ToolMake()",
        "ToolSpace.IToolA.ToolRun()",
        "ToolSpace.IToolA.ToolSize",
        "ToolSpace.IToolB",
        "ToolSpace.ToolBase",
        "ToolSpace.ToolBase.ToolAbsProp",
        "ToolSpace.ToolBase.ToolAbstract()",
        "ToolSpace.ToolMid",
        "ToolSpace.ToolMid.ToolVirtual()",
        "ToolSpace.ToolRecordBase"
    ];

    private static readonly string[] NonAbstractToolNames =
    [
        "ToolSpace.IToolA.ToolDefault()",
        "ToolSpace.IToolA.ToolHelp()",
        "ToolSpace.ToolBase.ToolConcrete()",
        "ToolSpace.ToolBase.ToolConst",
        "ToolSpace.ToolBase.ToolField",
        "ToolSpace.ToolBase.ToolVirtual()",
        "ToolSpace.ToolExtern",
        "ToolSpace.ToolExtern.ToolNative()",
        "ToolSpace.ToolHandler",
        "ToolSpace.ToolKind",
        "ToolSpace.ToolKind.ToolA",
        "ToolSpace.ToolLeaf",
        "ToolSpace.ToolLeaf.ToolAbsProp",
        "ToolSpace.ToolLeaf.ToolAbstract()",
        "ToolSpace.ToolLeaf.ToolVirtual()",
        "ToolSpace.ToolRecord",
        "ToolSpace.ToolStatics",
        "ToolSpace.ToolStatics.ToolStatic()",
        "ToolSpace.ToolStruct"
    ];

    [Fact]
    public void AbstractFilter_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.AbstractFilter);
    }

    [SkippableFact]
    public async Task SearchSymbols_OmittedAbstractFilter_ReturnsAbstractNonAbstractAndNamespaceSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var expected = Sorted(AbstractToolNames.Concat(NonAbstractToolNames).Append("ToolSpace"));
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_AbstractFilterTrue_KeepsOnlyAbstractSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            AbstractFilter = true,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Interfaces, abstract classes / records, abstract and abstract override members, and body-less
        // interface members (including static abstract) report IsAbstract. The explicit re-abstraction
        // in IToolB is never returned by search_symbols; namespaces never match.
        Assert.Equal(Sorted(AbstractToolNames), SortedFqns(result.Data));
        Assert.Equal(AbstractToolNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_AbstractFilterFalse_KeepsOnlyNonAbstractSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            AbstractFilter = false,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Static classes, sealed / concrete types, virtual / override / extern members, default
        // interface methods, non-abstract static interface members, fields, consts and enum members.
        Assert.Equal(Sorted(NonAbstractToolNames), SortedFqns(result.Data));
        Assert.Equal(NonAbstractToolNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_AbstractFilter_NeverMatchesNamespaces(bool abstractFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "ToolSpace",
            KindFilter = "Namespace",
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_AbstractFilter_CombinesWithStaticFilter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var staticAbstract = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            StaticFilter = true,
            AbstractFilter = true
        });

        Assert.True(staticAbstract.Success);
        Assert.NotNull(staticAbstract.Data);
        Assert.Equal(["ToolSpace.IToolA.ToolMake()"], SortedFqns(staticAbstract.Data));
        Assert.Equal(1, staticAbstract.Data.TotalCount);

        var staticConcrete = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            StaticFilter = true,
            AbstractFilter = false
        });

        Assert.True(staticConcrete.Success);
        Assert.NotNull(staticConcrete.Data);
        Assert.Equal(
            [
                "ToolSpace.IToolA.ToolHelp()",
                "ToolSpace.ToolBase.ToolConst",
                "ToolSpace.ToolKind.ToolA",
                "ToolSpace.ToolStatics",
                "ToolSpace.ToolStatics.ToolStatic()"
            ],
            SortedFqns(staticConcrete.Data));
    }

    [SkippableFact]
    public async Task SearchSymbols_AbstractFilter_CombinesWithKindFilterAndMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var abstractClasses = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            KindFilter = "Class",
            AbstractFilter = true
        });

        Assert.True(abstractClasses.Success);
        Assert.NotNull(abstractClasses.Data);
        // Records map to Record, not Class, so ToolRecordBase is excluded by kindFilter.
        Assert.Equal(["ToolSpace.ToolBase", "ToolSpace.ToolMid"], SortedFqns(abstractClasses.Data));

        var abstractMethods = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            KindFilter = "Method",
            AbstractFilter = true
        });

        Assert.True(abstractMethods.Success);
        Assert.NotNull(abstractMethods.Data);
        Assert.Equal(
            [
                "ToolSpace.IToolA.ToolMake()",
                "ToolSpace.IToolA.ToolRun()",
                "ToolSpace.ToolBase.ToolAbstract()",
                "ToolSpace.ToolMid.ToolVirtual()"
            ],
            SortedFqns(abstractMethods.Data));

        // maxResults caps the abstract-filtered set; TotalCount / Truncated reflect it.
        var capped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            AbstractFilter = true,
            MaxResults = 3
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(3, capped.Data.Symbols.Count);
        Assert.Equal(AbstractToolNames.Length, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.All(capped.Data.Symbols, s => Assert.Contains(s.FullyQualifiedName, AbstractToolNames));
    }

    [SkippableFact]
    public async Task SearchSymbols_AbstractFilterWithNoMatch_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // Every interface is abstract.
        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Tool",
            CaseSensitive = true,
            KindFilter = "Interface",
            AbstractFilter = false
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    // Edge kinds: a generic definition (no constructed PzGen<int> is ever returned, even though PzHolder
    // uses one), a sealed override, an abstract event beside a field-like event, static virtual / private /
    // static abstract interface members, an abstract class with no abstract members, a nested abstract
    // type, and record struct / readonly struct. The abstract indexer and the static abstract operator are
    // never returned (CanBeReferencedByName is false).
    private const string AbstractEdgeSource = """
        namespace PzSpace
        {
            public abstract class PzGen<T>
            {
                public abstract void PzGenRun(T t);
                public virtual void PzGenVirt() { }
                public abstract int this[int i] { get; }
            }

            public class PzGenMid : PzGen<int>
            {
                public override void PzGenRun(int t) { }
                public sealed override void PzGenVirt() { }
                public override int this[int i] => i;
            }

            public abstract class PzEvents
            {
                public abstract event System.Action PzAbsEvent;
                public event System.Action? PzFieldEvent;
            }

            public interface IPzOps<TSelf> where TSelf : IPzOps<TSelf>
            {
                static abstract TSelf operator +(TSelf a, TSelf b);
                static virtual void PzStaticVirt() { }
                private void PzPrivate() { }
                static abstract int PzStaticAbsProp { get; }
            }

            public abstract class PzEmptyAbs { }
            public class PzOuter { public abstract class PzNestedAbs { } }
            public record struct PzRecStruct;
            public readonly struct PzReadonly { }
            public class PzHolder { public PzGen<int>? PzField; }
        }
        """;

    private static readonly string[] AbstractEdgeNames =
    [
        "PzSpace.IPzOps<TSelf>",
        "PzSpace.IPzOps<TSelf>.PzStaticAbsProp",
        "PzSpace.PzEmptyAbs",
        "PzSpace.PzEvents",
        "PzSpace.PzEvents.PzAbsEvent",
        "PzSpace.PzGen<T>",
        "PzSpace.PzGen<T>.PzGenRun(T)",
        "PzSpace.PzOuter.PzNestedAbs"
    ];

    private static readonly string[] NonAbstractEdgeNames =
    [
        "PzSpace.IPzOps<TSelf>.PzPrivate()",
        "PzSpace.IPzOps<TSelf>.PzStaticVirt()",
        "PzSpace.PzEvents.PzFieldEvent",
        "PzSpace.PzGen<T>.PzGenVirt()",
        "PzSpace.PzGenMid",
        "PzSpace.PzGenMid.PzGenRun(int)",
        "PzSpace.PzGenMid.PzGenVirt()",
        "PzSpace.PzHolder",
        "PzSpace.PzHolder.PzField",
        "PzSpace.PzOuter",
        "PzSpace.PzReadonly",
        "PzSpace.PzRecStruct"
    ];

    [SkippableTheory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_AbstractFilter_EdgeKinds_JudgedOnEachSymbol(bool? abstractFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractEdgeSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Pz",
            CaseSensitive = true,
            AbstractFilter = abstractFilter,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var expected = abstractFilter switch
        {
            true => Sorted(AbstractEdgeNames),
            false => Sorted(NonAbstractEdgeNames),
            null => Sorted(AbstractEdgeNames.Concat(NonAbstractEdgeNames).Append("PzSpace"))
        };
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
        Assert.DoesNotContain(result.Data.Symbols, s => s.FullyQualifiedName.Contains("PzGen<int>", StringComparison.Ordinal));
    }

    [SkippableTheory]
    [InlineData(null, new[] { "PzSpace.IPzOps<TSelf>.PzStaticAbsProp", "PzSpace.IPzOps<TSelf>.PzStaticVirt()" })]
    [InlineData(true, new[] { "PzSpace.IPzOps<TSelf>.PzStaticAbsProp" })]
    [InlineData(false, new[] { "PzSpace.IPzOps<TSelf>.PzStaticVirt()" })]
    public async Task SearchSymbols_AbstractFilter_StaticAbstractProperty_MatchesWithStaticFilterTrue(
        bool? abstractFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractEdgeSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Pz",
            CaseSensitive = true,
            StaticFilter = true,
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    // Indexers (named this[]) and operators (op_Addition) fail CanBeReferencedByName, so neither the
    // abstract indexer nor the static abstract operator is ever returned, whatever the filters.
    [SkippableTheory]
    [InlineData("this", null, null)]
    [InlineData("this", true, null)]
    [InlineData("this", false, null)]
    [InlineData("op_", null, null)]
    [InlineData("op_", true, null)]
    [InlineData("op_", false, null)]
    [InlineData("op_", true, true)]
    public async Task SearchSymbols_AbstractFilter_NeverReturnsAbstractIndexerOrStaticAbstractOperator(
        string query, bool? abstractFilter, bool? staticFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractEdgeSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = query,
            AbstractFilter = abstractFilter,
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
    }

    // Source only: a metadata type such as System.IDisposable is never returned, so abstractFilter true
    // (an interface is abstract) still gives an empty success.
    [SkippableTheory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_AbstractFilter_NeverReturnsMetadataSymbols(bool? abstractFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractEdgeSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "IDisposable",
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    #endregion


    private static string FlipAsciiCase(string name)
    {
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (char.IsLetter(chars[i]))
            {
                chars[i] = char.IsUpper(chars[i]) ? char.ToLowerInvariant(chars[i]) : char.ToUpperInvariant(chars[i]);
                break;
            }
        }
        return new string(chars);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required IReadOnlyDictionary<string, string> SourcePaths { get; init; }
        public required WorkspaceContext Context { get; init; }

        public string ProjectPath => Path.Combine(DirectoryPath, "TestApp.csproj");

        public static Task<TempWorkspace> CreateAsync(string source, string fileName = "Foo.cs") =>
            CreateMultiFileAsync((fileName, source));

        public static Task<TempWorkspace> CreateMultiFileAsync(params (string FileName, string Source)[] files) =>
            CreateMultiFileCoreAsync(files);

        private static async Task<TempWorkspace> CreateMultiFileCoreAsync(params (string FileName, string Source)[] files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpSearchSymbols_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);

            var sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? firstPath = null;
            foreach (var (fileName, source) in files)
            {
                var relative = fileName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
                var path = Path.Combine(directory, relative);
                var parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                await File.WriteAllTextAsync(path, source);
                sourcePaths[fileName] = path;
                firstPath ??= path;
            }

            firstPath ??= Path.Combine(directory, "Foo.cs");

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(firstPath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {firstPath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    SourcePath = firstPath,
                    SourcePaths = sourcePaths,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore locked temp files
                }
            });
        }
    }

    private sealed class TwoProjectWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string LibProjectPath { get; init; }
        public required string AppProjectPath { get; init; }
        public required string LibSourcePath { get; init; }
        public required string AppSourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TwoProjectWorkspace> CreateAsync(
            string libSource = "namespace Lib { public class Animal { public void Speak() { } } public class SharedName {} }\n",
            string appSource = "namespace App { public class Dog : Lib.Animal {} public class SharedName {} }\n",
            string? linkedSource = null)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpSearchSymbolsXP_" + Guid.NewGuid().ToString("N"));
            var libDir = Path.Combine(directory, "Lib");
            var appDir = Path.Combine(directory, "App");
            Directory.CreateDirectory(libDir);
            Directory.CreateDirectory(appDir);

            var libProject = Path.Combine(libDir, "Lib.csproj");
            var appProject = Path.Combine(appDir, "App.csproj");
            var libSourcePath = Path.Combine(libDir, "Lib.cs");
            var appSourcePath = Path.Combine(appDir, "App.cs");

            // Optional source file outside both project directories, linked into both projects, so the
            // same symbols are declared in two compilations.
            var linkedItem = linkedSource == null
                ? string.Empty
                : """<ItemGroup><Compile Include="..\Linked\Linked.cs" /></ItemGroup>""";
            if (linkedSource != null)
            {
                var linkedDir = Path.Combine(directory, "Linked");
                Directory.CreateDirectory(linkedDir);
                await File.WriteAllTextAsync(Path.Combine(linkedDir, "Linked.cs"), linkedSource);
            }

            await File.WriteAllTextAsync(libProject, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  {linkedItem}
                </Project>
                """);
            await File.WriteAllTextAsync(appProject, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Lib\Lib.csproj" />
                  </ItemGroup>
                  {linkedItem}
                </Project>
                """);
            await File.WriteAllTextAsync(libSourcePath, libSource);
            await File.WriteAllTextAsync(appSourcePath, appSource);

            var solutionPath = Path.Combine(directory, "TestApp.sln");
            await File.WriteAllTextAsync(solutionPath, """
                Microsoft Visual Studio Solution File, Format Version 12.00
                # Visual Studio Version 17
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Lib", "Lib\Lib.csproj", "{11111111-1111-1111-1111-111111111111}"
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "App", "App\App.csproj", "{22222222-2222-2222-2222-222222222222}"
                EndProject
                Global
                	GlobalSection(SolutionConfigurationPlatforms) = preSolution
                		Debug|Any CPU = Debug|Any CPU
                	EndGlobalSection
                	GlobalSection(ProjectConfigurationPlatforms) = postSolution
                		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.Build.0 = Debug|Any CPU
                		{22222222-2222-2222-2222-222222222222}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                		{22222222-2222-2222-2222-222222222222}.Debug|Any CPU.Build.0 = Debug|Any CPU
                	EndGlobalSection
                EndGlobal
                """);

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(solutionPath);
                if (context.GetDocumentByPath(libSourcePath) == null || context.GetDocumentByPath(appSourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException("Workspace loaded but did not include Lib/App sources.");
                }

                return new TwoProjectWorkspace
                {
                    DirectoryPath = directory,
                    LibProjectPath = libProject,
                    AppProjectPath = appProject,
                    LibSourcePath = libSourcePath,
                    AppSourcePath = appSourcePath,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore locked temp files
                }
            });
        }
    }

    #region sealedFilter

    private const string SealedSource = """
        namespace SealSpace
        {
            public sealed class SealLeaf { }
            public class SealOpen
            {
                public virtual void SealVirt() { }
                public void SealPlain() { }
                public int SealField;
                public const int SealConst = 1;
                public int SealProp { get; set; }
                public virtual int SealVirtProp { get; set; }
                public event System.Action? SealEvt;
            }
            public class SealDerived : SealOpen
            {
                public sealed override void SealVirt() { }
                public override int SealVirtProp { get; set; }
            }
            public abstract class SealAbs { public abstract void SealAbsM(); }
            public static class SealStatics { public static void SealHelper() { } }
            public struct SealStruct { public void SealStructM() { } }
            public readonly struct SealRoStruct { }
            public record struct SealRecStruct(int SealX);
            public sealed record SealRecord;
            public record SealOpenRecord;
            public enum SealKind { SealA }
            public delegate void SealHandler();
            public interface ISealIface { void SealRun(); void SealDefault() { } sealed void SealLocked() { } static abstract void SealMake(); }
            public class SealOuter { private sealed class SealNested { } }
            public sealed class SealGen<T> { }
        }
        """;

    private static readonly string[] SealedSealNames =
    [
        "SealSpace.SealDerived.SealVirt()",
        "SealSpace.SealGen<T>",
        "SealSpace.SealHandler",
        "SealSpace.SealKind",
        "SealSpace.SealLeaf",
        "SealSpace.SealOuter.SealNested",
        "SealSpace.SealRecStruct",
        "SealSpace.SealRecord",
        "SealSpace.SealRoStruct",
        "SealSpace.SealStruct"
    ];

    private static readonly string[] UnsealedSealNames =
    [
        "SealSpace.ISealIface",
        "SealSpace.ISealIface.SealDefault()",
        "SealSpace.ISealIface.SealLocked()",
        "SealSpace.ISealIface.SealMake()",
        "SealSpace.ISealIface.SealRun()",
        "SealSpace.SealAbs",
        "SealSpace.SealAbs.SealAbsM()",
        "SealSpace.SealDerived",
        "SealSpace.SealDerived.SealVirtProp",
        "SealSpace.SealKind.SealA",
        "SealSpace.SealOpen",
        "SealSpace.SealOpen.SealConst",
        "SealSpace.SealOpen.SealEvt",
        "SealSpace.SealOpen.SealField",
        "SealSpace.SealOpen.SealPlain()",
        "SealSpace.SealOpen.SealProp",
        "SealSpace.SealOpen.SealVirt()",
        "SealSpace.SealOpen.SealVirtProp",
        "SealSpace.SealOpenRecord",
        "SealSpace.SealOuter",
        "SealSpace.SealRecStruct.SealX",
        "SealSpace.SealStatics",
        "SealSpace.SealStatics.SealHelper()",
        "SealSpace.SealStruct.SealStructM()"
    ];

    [Fact]
    public void SealedFilter_DefaultsToNull()
    {
        var @params = new SearchSymbolsParams { Query = "Foo" };
        Assert.Null(@params.SealedFilter);
    }

    [SkippableFact]
    public async Task SearchSymbols_OmittedSealedFilter_ReturnsSealedUnsealedAndNamespaceSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var expected = Sorted(SealedSealNames.Concat(UnsealedSealNames).Append("SealSpace"));
        Assert.Equal(expected, SortedFqns(result.Data));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_SealedFilterTrue_KeepsOnlySealedSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            SealedFilter = true,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Sealed classes / records (nested and generic definitions too), structs, readonly structs, record
        // structs, enums, delegates and sealed override members report IsSealed; namespaces never match.
        Assert.Equal(Sorted(SealedSealNames), SortedFqns(result.Data));
        Assert.Equal(SealedSealNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_SealedFilterFalse_KeepsOnlyUnsealedSymbols()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            SealedFilter = false,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        // Static classes, abstract classes, interfaces and their members (including an explicitly
        // `sealed` default interface method, which Roslyn reports as non-virtual rather than sealed),
        // struct members, non-sealed overrides, fields, consts and enum members report IsSealed = false;
        // namespaces never match.
        Assert.Equal(Sorted(UnsealedSealNames), SortedFqns(result.Data));
        Assert.Equal(UnsealedSealNames.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_SealedFilter_NeverMatchesNamespaces(bool sealedFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SealSpace",
            KindFilter = "Namespace",
            SealedFilter = sealedFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task SearchSymbols_SealedFilter_CombinesWithStaticAndAbstractFilters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // No symbol is both abstract and sealed.
        var abstractSealed = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            AbstractFilter = true,
            SealedFilter = true
        });
        Assert.True(abstractSealed.Success);
        Assert.NotNull(abstractSealed.Data);
        Assert.Empty(abstractSealed.Data.Symbols);
        Assert.Equal(0, abstractSealed.Data.TotalCount);

        // A static class is static but not sealed, so staticFilter = true with sealedFilter = true is empty.
        var staticSealed = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            StaticFilter = true,
            SealedFilter = true
        });
        Assert.True(staticSealed.Success);
        Assert.NotNull(staticSealed.Data);
        Assert.Empty(staticSealed.Data.Symbols);

        var staticUnsealed = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            StaticFilter = true,
            SealedFilter = false
        });
        Assert.True(staticUnsealed.Success);
        Assert.NotNull(staticUnsealed.Data);
        Assert.Equal(
            [
                "SealSpace.ISealIface.SealMake()",
                "SealSpace.SealKind.SealA",
                "SealSpace.SealOpen.SealConst",
                "SealSpace.SealStatics",
                "SealSpace.SealStatics.SealHelper()"
            ],
            SortedFqns(staticUnsealed.Data));
    }

    [SkippableFact]
    public async Task SearchSymbols_SealedFilter_CombinesWithKindFilterAndMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var structs = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            KindFilter = "Struct",
            SealedFilter = true
        });
        Assert.True(structs.Success);
        Assert.NotNull(structs.Data);
        Assert.Equal(
            ["SealSpace.SealRecStruct", "SealSpace.SealRoStruct", "SealSpace.SealStruct"],
            SortedFqns(structs.Data));

        var methods = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            KindFilter = "Method",
            SealedFilter = true
        });
        Assert.True(methods.Success);
        Assert.NotNull(methods.Data);
        Assert.Equal(["SealSpace.SealDerived.SealVirt()"], SortedFqns(methods.Data));

        var capped = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Seal",
            CaseSensitive = true,
            SealedFilter = true,
            MaxResults = 3
        });
        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(3, capped.Data.Symbols.Count);
        Assert.Equal(SealedSealNames.Length, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.All(capped.Data.Symbols, s => Assert.Contains(s.FullyQualifiedName, SealedSealNames));
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_SealedFilter_NeverReturnsMetadataSymbols(bool? sealedFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "String",
            ExactMatch = true,
            SealedFilter = sealedFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    // Named members for the symbol kinds search_symbols never returns (indexers, including a sealed override
    // indexer; operators and conversion operators; property accessors; constructors, including a static
    // constructor; explicit interface implementations) and for the finalizer, which is returned and unsealed.
    private const string SealedEdgeSource = """
        namespace SealEdge
        {
            public interface ISealEdgeRun { void SealEdgeRun(); }
            public abstract class SealEdgeBase
            {
                public abstract int this[int i] { get; }
                public virtual void SealEdgeVirt() { }
            }
            public class SealEdgeHost : SealEdgeBase, ISealEdgeRun
            {
                public SealEdgeHost() { }
                static SealEdgeHost() { }
                ~SealEdgeHost() { }
                public sealed override int this[int i] => i;
                public sealed override void SealEdgeVirt() { }
                public int SealEdgeProp { get; set; }
                public static SealEdgeHost operator +(SealEdgeHost a, SealEdgeHost b) => a;
                public static implicit operator int(SealEdgeHost h) => 0;
                void ISealEdgeRun.SealEdgeRun() { }
            }
            public static class SealEdgeStatics { }
            public struct SealEdgeStruct { }
            public enum SealEdgeKind { SealEdgeA }
            public delegate void SealEdgeHandler();
        }
        """;

    [SkippableTheory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchSymbols_SealedFilter_NamedMembers_IndexerOperatorExplicitImplAbsent_FinalizerUnsealed(
        bool? sealedFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedEdgeSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        // Indexers (this[], including the sealed override indexer), operators (op_Addition) and conversion
        // operators (op_Implicit), accessors (get_ / set_), constructors (.ctor / .cctor) are never returned.
        foreach (var query in new[] { "this", "op_", "get_", "set_", "ctor" })
        {
            var absent = await operation.ExecuteAsync(new SearchSymbolsParams
            {
                Query = query,
                SealedFilter = sealedFilter
            });
            Assert.True(absent.Success);
            Assert.NotNull(absent.Data);
            Assert.Empty(absent.Data.Symbols);
            Assert.Equal(0, absent.Data.TotalCount);
        }

        // The explicit implementation ISealEdgeRun.SealEdgeRun is never returned; only the interface member
        // itself is, and it is unsealed.
        var run = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SealEdgeRun",
            ExactMatch = true,
            CaseSensitive = true,
            SealedFilter = sealedFilter
        });
        Assert.True(run.Success);
        Assert.NotNull(run.Data);
        string[] expectedRun = sealedFilter == true ? [] : ["SealEdge.ISealEdgeRun.SealEdgeRun()"];
        Assert.Equal(expectedRun, SortedFqns(run.Data));

        // The finalizer is returned (as an instance method named Finalize) and counts as unsealed.
        var finalizer = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Finalize",
            SealedFilter = sealedFilter
        });
        Assert.True(finalizer.Success);
        Assert.NotNull(finalizer.Data);
        string[] expectedFinalizer = sealedFilter == true ? [] : ["SealEdge.SealEdgeHost.~SealEdgeHost()"];
        Assert.Equal(expectedFinalizer, SortedFqns(finalizer.Data));

        // A sealed override method is returned, unlike the sealed override indexer beside it.
        var sealedMembers = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SealEdge",
            CaseSensitive = true,
            KindFilter = "Method",
            SealedFilter = sealedFilter
        });
        Assert.True(sealedMembers.Success);
        Assert.NotNull(sealedMembers.Data);
        string[] expectedMethods = sealedFilter switch
        {
            true => ["SealEdge.SealEdgeHost.SealEdgeVirt()"],
            false => ["SealEdge.ISealEdgeRun.SealEdgeRun()", "SealEdge.SealEdgeBase.SealEdgeVirt()"],
            null =>
            [
                "SealEdge.ISealEdgeRun.SealEdgeRun()",
                "SealEdge.SealEdgeBase.SealEdgeVirt()",
                "SealEdge.SealEdgeHost.SealEdgeVirt()"
            ]
        };
        Assert.Equal(expectedMethods, SortedFqns(sealedMembers.Data));
    }

    // Versus abstractFilter: interfaces and body-less interface members are abstract but not sealed; static
    // classes are neither; structs, enums and delegates are sealed but not abstract.
    [SkippableTheory]
    [InlineData(true, false, new[] { "SealEdge.ISealEdgeRun", "SealEdge.ISealEdgeRun.SealEdgeRun()", "SealEdge.SealEdgeBase" })]
    [InlineData(true, true, new string[0])]
    [InlineData(false, true, new[] { "SealEdge.SealEdgeHandler", "SealEdge.SealEdgeHost.SealEdgeVirt()", "SealEdge.SealEdgeKind", "SealEdge.SealEdgeStruct" })]
    [InlineData(false, false, new[] { "SealEdge.SealEdgeBase.SealEdgeVirt()", "SealEdge.SealEdgeHost", "SealEdge.SealEdgeHost.SealEdgeProp", "SealEdge.SealEdgeKind.SealEdgeA", "SealEdge.SealEdgeStatics" })]
    public async Task SearchSymbols_SealedFilter_VersusAbstractFilter_NamedTypes(
        bool abstractFilter, bool sealedFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedEdgeSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SealEdge",
            CaseSensitive = true,
            AbstractFilter = abstractFilter,
            SealedFilter = sealedFilter,
            MaxResults = 100
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(Sorted(expected), SortedFqns(result.Data));
        Assert.Equal(expected.Length, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_SealedFilterWithNoMatch_ReturnsEmptySuccess()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SealedSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "SealOpen",
            ExactMatch = true,
            KindFilter = "Class",
            SealedFilter = true
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    #endregion

    #region summary

    [Fact]
    public void Summary_DefaultsToNull()
    {
        Assert.Null(new SearchSymbolsParams { Query = "Foo" }.Summary);
    }

    [SkippableFact]
    public async Task SearchSymbols_Summary_CountsPerKindWithoutRows()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", Summary = true });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Symbols);
        Assert.False(result.Data.Truncated);
        Assert.Equal(7, result.Data.TotalCount);
        Assert.NotNull(result.Data.Kinds);
        // Most symbols first, ties by kind name: 3 methods, then 2 classes and 2 fields.
        Assert.Equal(
            new[] { ("Method", 3), ("Class", 2), ("Field", 2) },
            result.Data.Kinds.Select(k => (k.Kind.ToString(), k.Count)).ToArray());
        Assert.Equal(3, result.Data.KindCount);
        Assert.Equal(result.Data.TotalCount, result.Data.Kinds.Sum(k => k.Count));
    }

    [SkippableFact]
    public async Task SearchSymbols_Summary_IgnoresMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", Summary = true, MaxResults = 1 });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(7, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
        Assert.Equal(7, result.Data.Kinds!.Sum(k => k.Count));
    }

    [SkippableFact]
    public async Task SearchSymbols_Summary_StillAppliesFilters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var exact = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Add",
            ExactMatch = true,
            CaseSensitive = true,
            Summary = true
        });
        var methods = await operation.ExecuteAsync(new SearchSymbolsParams
        {
            Query = "Add",
            KindFilter = "Method",
            Summary = true
        });

        Assert.NotNull(exact.Data);
        Assert.Equal(2, exact.Data.TotalCount);
        Assert.Equal(
            new[] { ("Class", 1), ("Method", 1) },
            exact.Data.Kinds!.Select(k => (k.Kind.ToString(), k.Count)).ToArray());
        Assert.NotNull(methods.Data);
        Assert.Equal(3, methods.Data.TotalCount);
        var only = Assert.Single(methods.Data.Kinds!);
        Assert.Equal("Method", only.Kind.ToString());
        Assert.Equal(3, only.Count);
    }

    [SkippableFact]
    public async Task SearchSymbols_Summary_NoMatch_GivesEmptyKinds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "NoSuchName", Summary = true });

        Assert.NotNull(result.Data);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.Empty(result.Data.Kinds!);
        Assert.Equal(0, result.Data.KindCount);
    }

    [SkippableFact]
    public async Task SearchSymbols_SummaryFalse_LeavesResultUnchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExactMatchSource);
        var operation = new SearchSymbolsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SearchSymbolsParams { Query = "Add", Summary = false });

        Assert.NotNull(result.Data);
        Assert.Equal(7, result.Data.Symbols.Count);
        Assert.Null(result.Data.Kinds);
        Assert.Null(result.Data.KindCount);
    }

    #endregion
}
