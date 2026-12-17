using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #2973: introduce_field / extract_variable accepted a static
/// class type name used as a member-access receiver (e.g. <c>Console</c> in
/// <c>Console.WriteLine(...)</c>) and emitted a field or local of that static type,
/// which is illegal (CS0723) while the tool reported success.
/// </summary>
public class IntroduceFieldStaticClassTypeTests
{
    private const string ConsoleSource = """
        using System;

        public class C
        {
            public void Run()
            {
                Console.WriteLine("hi");
            }
        }
        """;

    private const string UserStaticSource = """
        public static class Util
        {
            public static int Value => 3;
        }

        public class C
        {
            public int Run()
            {
                return Util.Value;
            }
        }
        """;

    private const string InstanceSource = """
        using System.Text;

        public class C
        {
            public int Run()
            {
                return new StringBuilder().Append("hi").Length;
            }
        }
        """;

    [SkippableFact]
    public async Task IntroduceField_ConsoleTypeName_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConsoleSource);
        var span = FindSpan(ConsoleSource, "Console");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                FieldName = "_console"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("static type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Console", ex.Message, StringComparison.Ordinal);
        Assert.Equal(ConsoleSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_ConsoleTypeName_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConsoleSource);
        var span = FindSpan(ConsoleSource, "Console");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                FieldName = "_console",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(ConsoleSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_UserStaticClassTypeName_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UserStaticSource);
        var span = FindSpan(UserStaticSource, "Util.Value");
        span = (span.StartLine, span.StartColumn, span.StartLine, span.StartColumn + "Util".Length);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                FieldName = "_util"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("Util", ex.Message, StringComparison.Ordinal);
        Assert.Equal(UserStaticSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ConsoleTypeName_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConsoleSource);
        var span = FindSpan(ConsoleSource, "Console");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ExtractVariableOperation(workspace.Context).ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "console"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("static type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Console", ex.Message, StringComparison.Ordinal);
        Assert.Equal(ConsoleSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ConsoleTypeName_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConsoleSource);
        var span = FindSpan(ConsoleSource, "Console");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ExtractVariableOperation(workspace.Context).ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "console",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(ConsoleSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_UserStaticClassTypeName_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UserStaticSource);
        var span = FindSpan(UserStaticSource, "Util.Value");
        span = (span.StartLine, span.StartColumn, span.StartLine, span.StartColumn + "Util".Length);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ExtractVariableOperation(workspace.Context).ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "util"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(UserStaticSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_InstanceExpression_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InstanceSource);
        var span = FindSpan(InstanceSource, "new StringBuilder()");

        var result = await new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            FieldName = "_sb"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("_sb", text, StringComparison.Ordinal);
        Assert.Contains("StringBuilder", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractVariable_InstanceExpression_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InstanceSource);
        var span = FindSpan(InstanceSource, "new StringBuilder()");

        var result = await new ExtractVariableOperation(workspace.Context).ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "sb"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("sb = new StringBuilder()", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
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

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string ProjectPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpStaticClassType_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");

            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(sourcePath, source);

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = projectPath,
                    SourcePath = sourcePath,
                    Context = context
                };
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
            var project = document.WithText(text).Project;
            var compilation = await project.GetCompilationAsync();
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
}
