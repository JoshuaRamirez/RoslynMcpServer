using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3205: remove_parameter left a string-literal
/// [CallerArgumentExpression("removed")] on a sibling parameter, reporting
/// success while silently dropping the compiler-supplied caller text (CS8963).
/// </summary>
public class RemoveParameterCallerArgumentExpressionTests
{
    private const string LiteralSource = """
        using System;
        using System.Runtime.CompilerServices;

        public static class Guard
        {
            public static void Check(bool condition, [CallerArgumentExpression("condition")] string? message = null)
            {
                Console.WriteLine("checked: " + message);
            }

            public static void Plain(bool condition, string? message = null)
            {
                Console.WriteLine(message);
            }
        }

        public static class Program
        {
            public static void Main()
            {
                int count = 3;
                Guard.Check(count > 0);
                Guard.Plain(count > 0);
            }
        }
        """;

    private const string NameofSource = """
        using System;
        using System.Runtime.CompilerServices;

        public static class Guard
        {
            public static void Check(bool condition, [CallerArgumentExpression(nameof(condition))] string? message = null)
            {
                Console.WriteLine("checked: " + message);
            }
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_LiteralCallerArgumentExpression_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LiteralSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Check",
                ParameterName = "condition"
            }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("CallerArgumentExpression", ex.Message, StringComparison.Ordinal);
        Assert.Contains("condition", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_NameofCallerArgumentExpression_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Check",
                ParameterName = "condition"
            }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("CallerArgumentExpression", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_LiteralCallerArgumentExpression_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LiteralSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Check",
                ParameterName = "condition",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_AllFiles_SkipsCallerArgumentExpressionAndStillRemovesOrdinary()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LiteralSource);

        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            AllFiles = true,
            ParameterName = "condition"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("[CallerArgumentExpression(\"condition\")]", after, StringComparison.Ordinal);
        Assert.Contains("public static void Check(bool condition,", after, StringComparison.Ordinal);
        Assert.Contains("public static void Plain(", after, StringComparison.Ordinal);
        Assert.DoesNotContain("public static void Plain(bool condition", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task RemoveParameter_OrdinaryParameter_StillRemoves()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LiteralSource);

        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Plain",
            ParameterName = "condition"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("public static void Plain(bool condition", after, StringComparison.Ordinal);
        Assert.Contains("[CallerArgumentExpression(\"condition\")]", after, StringComparison.Ordinal);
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
