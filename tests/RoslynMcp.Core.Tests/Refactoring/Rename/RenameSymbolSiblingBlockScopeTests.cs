using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3478: rename_symbol refused a valid rename of a
/// local function in one block to a name used only in a sibling block,
/// after the #2962 / #3457 method-wide conflict scan.
/// </summary>
public class RenameSymbolSiblingBlockScopeTests
{
    private const string SiblingSource = """
        public static class Program
        {
            public static void M()
            {
                {
                    int x = 1;
                    System.Console.WriteLine(x);
                }
                {
                    string Fn() => "ok";
                    System.Console.WriteLine(Fn());
                }
            }
        }
        """;

    private const string NestedSource = """
        public static class Program
        {
            public static void M()
            {
                int x = 1;
                {
                    string Fn() => "ok";
                    System.Console.WriteLine(Fn() + x);
                }
            }
        }
        """;

    private const string SameBlockSource = """
        public static class Program
        {
            public static void M()
            {
                int x = 1;
                string Fn() => "ok";
                System.Console.WriteLine(Fn() + x);
            }
        }
        """;

    [SkippableFact]
    public async Task RenameSymbol_LocalFunctionToSiblingBlockName_Succeeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SiblingSource);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Fn",
            NewName = "x",
            Line = FindLine(SiblingSource, "string Fn()")
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("string x() => \"ok\";", after, StringComparison.Ordinal);
        Assert.Contains("int x = 1;", after, StringComparison.Ordinal);
        Assert.Contains("WriteLine(x())", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task RenameSymbol_LocalFunctionToEnclosingLocal_ThrowsNameConflictScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Fn",
                NewName = "x",
                Line = FindLine(NestedSource, "string Fn()")
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_LocalFunctionToSameBlockLocal_ThrowsNameConflictScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameBlockSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Fn",
                NewName = "x"
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_Preview_SiblingBlockRename_SucceedsWithoutWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SiblingSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Fn",
            NewName = "x",
            Line = FindLine(SiblingSource, "string Fn()"),
            Preview = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_AllFiles_RenamesSiblingBlockAndSkipsSameBlock()
    {
        const string combined = """
            public static class Program
            {
                public static void Sibling()
                {
                    {
                        int x = 1;
                        System.Console.WriteLine(x);
                    }
                    {
                        string Fn() => "ok";
                        System.Console.WriteLine(Fn());
                    }
                }

                public static void Same()
                {
                    int x = 1;
                    string Fn() => "ok";
                    System.Console.WriteLine(Fn() + x);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(combined);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "Fn",
            NewName = "x"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("string x() => \"ok\";", after, StringComparison.Ordinal);
        Assert.Contains("WriteLine(x())", after, StringComparison.Ordinal);
        // Same-block conflict is skipped, not thrown.
        Assert.Contains("string Fn() => \"ok\";", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string fileName = "Program.cs")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpBatch7_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, fileName);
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
            var errors = new List<string>();
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var document = Context.GetDocumentByPath(path);
                if (document == null)
                    continue;
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                var compilation = await document.WithText(text).Project.GetCompilationAsync();
                Assert.NotNull(compilation);
                errors.AddRange(compilation.GetDiagnostics()
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => d.ToString()));
                break;
            }

            return errors;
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
