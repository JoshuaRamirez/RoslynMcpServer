using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #945: safe_delete <c>GetDeclarationIdentifier</c>
/// omitted indexer <c>this</c> and operator tokens, so selecting an unused
/// interface indexer or operator returned 2003 SymbolNotFound.
/// </summary>
public class SafeDeleteIndexerOperatorTests
{
    private const string IndexerSource = """
        public interface ICell
        {
            int this[int i] { get; set; }
            int Count { get; }
        }
        """;

    private const string OperatorSource = """
        public sealed class Cell
        {
            public int Value { get; set; }
            public static Cell operator +(Cell a, Cell b) => new Cell { Value = a.Value + b.Value };
            public static implicit operator int(Cell c) => c.Value;
        }
        """;

    [SkippableFact]
    public async Task SafeDelete_UnusedInterfaceIndexer_Deletes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IndexerSource, "RoslynMcpSafeDeleteIndexer_");
        var span = FindSpan(IndexerSource, "this");
        var result = await Delete(workspace, span);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("this[int i]", after, StringComparison.Ordinal);
        Assert.Contains("int Count", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SafeDelete_UnusedOperator_Deletes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OperatorSource, "RoslynMcpSafeDeleteOperator_");
        var span = FindSpan(OperatorSource, "operator +");
        var result = await Delete(workspace, span);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("operator +", after, StringComparison.Ordinal);
        Assert.Contains("implicit operator int", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SafeDelete_UnusedConversionOperator_Deletes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OperatorSource, "RoslynMcpSafeDeleteConv_");
        var span = FindSpan(OperatorSource, "operator int");
        var result = await Delete(workspace, span);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("implicit operator int", after, StringComparison.Ordinal);
        Assert.Contains("operator +", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SafeDelete_Indexer_Preview_DoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IndexerSource, "RoslynMcpSafeDeleteIndexerPrev_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var span = FindSpan(IndexerSource, "this");
        var result = await Delete(workspace, span, preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string ImplicitConversionUseReturnSource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Get(Cell c) => c;
        }
        """;

    private const string ImplicitConversionUseLocalSource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long FromLocal(Cell c)
            {
                long x = c;
                return x;
            }
        }
        """;

    private const string ImplicitConversionUseArgumentSource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static void Consume(long value) { }
            public static void Call(Cell c) => Consume(c);
        }
        """;

    private const string ImplicitConversionUseGenericSource = """
        public interface IToInt<T> where T : IToInt<T>
        {
            static abstract implicit operator int(T t);
        }

        public static class Use
        {
            public static int Get<T>(T t) where T : IToInt<T> => t;
        }
        """;

    private const string NamedConversionTypeSource = """
        public class @class { }

        public sealed class Cell
        {
            public static implicit operator @class(Cell c) => new @class();
        }
        """;

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_Return_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseReturnSource, "operator long", "RoslynMcpSafeDeleteImplRet_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_Local_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseLocalSource, "operator long", "RoslynMcpSafeDeleteImplLoc_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_Argument_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseArgumentSource, "operator long", "RoslynMcpSafeDeleteImplArg_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_GenericStaticAbstract_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseGenericSource, "operator int", "RoslynMcpSafeDeleteImplGen_");
    }

    private const string ImplicitConversionUseForeachArraySource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Sum(Cell[] cells)
            {
                long total = 0;
                foreach (long x in cells)
                    total += x;
                return total;
            }
        }
        """;

    private const string ImplicitConversionUseForeachListSource = """
        using System.Collections.Generic;

        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Sum(List<Cell> cells)
            {
                long total = 0;
                foreach (long x in cells)
                    total += x;
                return total;
            }
        }
        """;

    private const string ImplicitConversionUseCoalesceSource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Get(Cell? c) => c ?? 1L;
        }
        """;

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_ForeachArray_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseForeachArraySource, "operator long", "RoslynMcpSafeDeleteImplFeArr_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_ForeachList_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseForeachListSource, "operator long", "RoslynMcpSafeDeleteImplFeList_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_Coalesce_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(ImplicitConversionUseCoalesceSource, "operator long", "RoslynMcpSafeDeleteImplCoal_");
    }

    private const string ImplicitConversionUseForeachDeconstructionSource = """
        using System.Collections.Generic;

        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Sum(IEnumerable<(Cell, int)> items)
            {
                long total = 0;
                foreach ((long x, int y) in items)
                    total += x + y;
                return total;
            }
        }
        """;

    private const string ImplicitConversionUseForeachNestedDeconstructionSource = """
        using System.Collections.Generic;

        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Sum(IEnumerable<(int, (Cell, int))> items)
            {
                long total = 0;
                foreach ((int a, (long x, int y)) in items)
                    total += a + x + y;
                return total;
            }
        }
        """;

    private const string ImplicitConversionUseDeconstructionAssignmentSource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
        }

        public static class Use
        {
            public static long Get((Cell, int) pair)
            {
                (long a, int b) = pair;
                return a + b;
            }
        }
        """;

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_ForeachDeconstruction_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(
            ImplicitConversionUseForeachDeconstructionSource, "operator long", "RoslynMcpSafeDeleteImplFeDecon_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_ForeachNestedDeconstruction_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(
            ImplicitConversionUseForeachNestedDeconstructionSource, "operator long", "RoslynMcpSafeDeleteImplFeNest_");
    }

    [SkippableFact]
    public async Task SafeDelete_ImplicitConversion_DeconstructionAssignment_ThrowsMemberHasUsages()
    {
        await AssertUsedConversionRefused(
            ImplicitConversionUseDeconstructionAssignmentSource, "operator long", "RoslynMcpSafeDeleteImplDeconAs_");
    }

    private const string UnusedLongConversionSource = """
        public sealed class Cell
        {
            public static implicit operator long(Cell c) => 0;
            public int Value { get; set; }
        }
        """;

    [SkippableFact]
    public async Task SafeDelete_Conversion_NarrowSelection_Long_DeletesUnused()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnusedLongConversionSource, "RoslynMcpSafeDeleteConvLong_");
        var span = FindSpan(UnusedLongConversionSource, "long");
        var result = await Delete(workspace, span);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("implicit operator long", after, StringComparison.Ordinal);
        Assert.Contains("public int Value", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SafeDelete_Conversion_NarrowSelection_OperatorKeyword_DeletesUnused()
    {
        // "operator +" is a different operator; select the conversion's own operator keyword
        // by starting at "operator int".
        await AssertUnusedConversionDeletesAt(OperatorSource, "operator int", "RoslynMcpSafeDeleteConvOpKw_", token: "operator");
    }

    [SkippableFact]
    public async Task SafeDelete_Conversion_NarrowSelection_ImplicitKeyword_DeletesUnused()
    {
        await AssertUnusedConversionDeletesAt(OperatorSource, "implicit", "RoslynMcpSafeDeleteConvImpl_");
    }

    [SkippableFact]
    public async Task SafeDelete_Conversion_NamedType_DeletesUnused()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamedConversionTypeSource, "RoslynMcpSafeDeleteConvClass_");
        // Select the conversion target `@class`, not the type declaration.
        var typeSpan = FindSpan(NamedConversionTypeSource, "@class(Cell");
        var result = await Delete(workspace, typeSpan);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("implicit operator @class", after, StringComparison.Ordinal);
        Assert.Contains("public class @class", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static async Task AssertUsedConversionRefused(string source, string snippet, string prefix)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, prefix);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var span = FindSpan(source, snippet);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Delete(workspace, span));

        Assert.Equal(ErrorCodes.MemberHasUsages, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));

        var preview = await Assert.ThrowsAsync<RefactoringException>(() =>
            Delete(workspace, span, preview: true));
        Assert.Equal(ErrorCodes.MemberHasUsages, preview.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static async Task AssertUnusedConversionDeletesAt(
        string source, string snippet, string prefix, string? token = null)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, prefix);
        var span = FindSpan(source, snippet);
        if (token != null)
        {
            // Narrow the already-located span to just the leading token text.
            var index = source.IndexOf(snippet, StringComparison.Ordinal);
            span = (GetLineColumn(source, index).Line, GetLineColumn(source, index).Column,
                GetLineColumn(source, index + token.Length).Line, GetLineColumn(source, index + token.Length).Column);
        }

        var result = await Delete(workspace, span);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("implicit operator int", after, StringComparison.Ordinal);
        Assert.Contains("operator +", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Delete(
        TempWorkspace workspace, (int StartLine, int StartColumn, int EndLine, int EndColumn) span, bool preview = false) =>
        new SafeDeleteOperation(workspace.Context).ExecuteAsync(new SafeDeleteParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string prefix)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
                    <ImplicitUsings>disable</ImplicitUsings>
                    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(sourcePath, source);

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace { DirectoryPath = directory, SourcePath = sourcePath, Context = context };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { /* ignore */ }
                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async Task<IReadOnlyList<string>> GetErrorDiagnosticsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(SourcePath));
            var compilation = await document.WithText(text).Project.GetCompilationAsync();
            Assert.NotNull(compilation);
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .Select(d => d.ToString())
                .ToList();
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

    private static int FindLine(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");
        var line = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
                line++;
        }
        return line;
    }

    private static (int StartLine, int StartColumn, int EndLine, int EndColumn) FindSpan(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");

        return (GetLineColumn(source, index).Line, GetLineColumn(source, index).Column,
            GetLineColumn(source, index + snippet.Length).Line, GetLineColumn(source, index + snippet.Length).Column);
    }

    private static (int Line, int Column) GetLineColumn(string source, int index)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }

        return (line, column);
    }
}
