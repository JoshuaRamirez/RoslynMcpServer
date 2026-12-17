using System.Collections;
using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2965: safe_delete removed an interface member that
/// types still implement explicitly, leaving CS0539.
/// </summary>
public class SafeDeleteExplicitInterfaceImplementationTests
{
    private const string Source = """
        using System;

        public interface IRunner
        {
            void Run();
            int Speed { get; }
            event EventHandler Started;
        }

        public class Car : IRunner
        {
            void IRunner.Run() { }
            int IRunner.Speed => 0;
            event EventHandler IRunner.Started { add { } remove { } }
        }

        public interface IUnused
        {
            void Go();
        }

        public static class Spare
        {
            private static void UnusedGo() { }
        }
        """;

    [SkippableTheory]
    [InlineData("void Run();", "Run")]
    [InlineData("int Speed { get; }", "Speed")]
    [InlineData("Started;", "Started")]
    public async Task SafeDelete_ExplicitlyImplementedInterfaceMember_ThrowsMemberHasUsages(string snippet, string symbolName)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var span = FindSpan(Source, snippet);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new SafeDeleteOperation(workspace.Context).ExecuteAsync(new SafeDeleteParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                SymbolName = symbolName
            }));

        Assert.Equal(ErrorCodes.MemberHasUsages, ex.ErrorCode);
        Assert.True(ex.Details != null && ex.Details.ContainsKey("locations"));
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SafeDelete_InterfaceMemberWithNoImplementations_StillDeletes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var span = FindSpan(Source, "void Go();");

        var result = await new SafeDeleteOperation(workspace.Context).ExecuteAsync(new SafeDeleteParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            SymbolName = "Go"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("void Go();", after, StringComparison.Ordinal);
        Assert.Contains("void Run();", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task SafeDelete_Preview_ExplicitImplementation_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var span = FindSpan(Source, "void Run();");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new SafeDeleteOperation(workspace.Context).ExecuteAsync(new SafeDeleteParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                SymbolName = "Run",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.MemberHasUsages, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SafeDelete_AllFiles_SkipsImplementedInterfaceMembersAndDeletesUnused()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new SafeDeleteOperation(workspace.Context).ExecuteAsync(new SafeDeleteParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Run();", after, StringComparison.Ordinal);
        Assert.Contains("int Speed { get; }", after, StringComparison.Ordinal);
        Assert.Contains("event EventHandler Started;", after, StringComparison.Ordinal);
        Assert.Contains("void Go();", after, StringComparison.Ordinal);
        Assert.DoesNotContain("UnusedGo", after, StringComparison.Ordinal);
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
