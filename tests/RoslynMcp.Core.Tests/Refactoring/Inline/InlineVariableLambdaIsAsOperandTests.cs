using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Inline;

/// <summary>
/// Regression tests for #3686: inline_variable reported SUCCESS when a local initialized with
/// a lambda or anonymous method was used as the operand of <c>is</c> / <c>as</c>, pasting
/// <c>(() => 7) as object</c> (CS0837) or <c>() => 7 is null</c> (CS0037). The #3326 gate only
/// covered receiver uses, so the single path now also refuses these with 3030 InvalidSelection
/// and allFiles skips the local.
/// </summary>
public class InlineVariableLambdaIsAsOperandTests
{
    private const string Source = """
        using System;

        namespace N;

        public static class C
        {
            public static void Run()
            {
                var asUse = () => 7;
                _ = asUse as object;
                var isNull = () => 7;
                _ = isNull is null;
                var isType = () => 7;
                _ = isType is object;
                var isPattern = delegate () { return 7; };
                _ = isPattern is not null;
                var parenAs = (() => 7);
                _ = (parenAs) as object;
            }
        }
        """;

    private const string ControlSource = """
        using System;

        namespace N;

        public static class C
        {
            private static int Apply(Func<int> f) => f();

            public static void Run()
            {
                var arg = () => 7;
                Console.WriteLine(Apply(arg));
                Func<int> typed = () => 7;
                _ = typed as object;
                _ = typed is null;
            }
        }
        """;

    [SkippableTheory]
    [InlineData("asUse")]
    [InlineData("isNull")]
    [InlineData("isType")]
    [InlineData("isPattern")]
    [InlineData("parenAs")]
    public async Task SingleSite_LambdaIsAsOperand_RefusesInvalidSelection(string name)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, name));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("lambda or anonymous method", ex.Message, StringComparison.Ordinal);
        Assert.Contains("is / as operand", ex.Message, StringComparison.Ordinal);
        Assert.Equal(Source, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LambdaIsAsOperand_Preview_RefusesInvalidSelection()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, "isNull", preview: true));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(Source, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LambdaUsedAsArgument_StillInlined_Control()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ControlSource);

        var result = await Inline(workspace, "arg");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Console.WriteLine(Apply(() => 7));", text, StringComparison.Ordinal);
        Assert.DoesNotContain("var arg", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_TypedDelegateIsAs_RefusesInvalidSelection()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ControlSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, "typed"));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(ControlSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task AllFiles_LambdaIsAsOperands_Skipped()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(Source, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    private static Task<RefactoringResult> Inline(TempWorkspace workspace, string variableName, bool preview = false) =>
        new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            SourceFile = workspace.SourcePath,
            VariableName = variableName,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineVarLambdaIsAs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "Case.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Library</OutputType>
                    <TargetFramework>net9.0</TargetFramework>
                    <ImplicitUsings>disable</ImplicitUsings>
                    <LangVersion>latest</LangVersion>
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
                try { Directory.Delete(directory, recursive: true); } catch { /* ignore cleanup failures */ }
                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        /// <summary>Compile errors of the project with every .cs file re-read from disk.</summary>
        public async Task<List<string>> GetDiskErrorsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var project = document.Project;
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var existing = project.Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.Ordinal));
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                project = existing != null
                    ? existing.WithText(text).Project
                    : project.AddDocument(Path.GetFileName(path), text, filePath: path).Project;
            }

            var compilation = await project.GetCompilationAsync();
            Assert.NotNull(compilation);
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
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
