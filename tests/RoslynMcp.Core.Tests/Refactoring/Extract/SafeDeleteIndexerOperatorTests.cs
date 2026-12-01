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
