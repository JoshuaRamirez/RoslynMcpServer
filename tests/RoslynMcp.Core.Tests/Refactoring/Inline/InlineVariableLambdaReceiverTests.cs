using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Inline;

/// <summary>
/// Regression tests for #3326: inline_variable reported SUCCESS when a local initialized
/// with a lambda or anonymous method was used as an invocation or member-access receiver,
/// pasting <c>(() => 7)()</c> / <c>(delegate { ... }).Invoke()</c> (CS0149 / CS0023).
/// Parentheses alone cannot fix this, and natural-type <c>var</c> lambdas cannot always be
/// cast, so the single path now refuses with 3030 InvalidSelection and allFiles skips the local.
/// </summary>
public class InlineVariableLambdaReceiverTests
{
    private const string NaturalLambdaSource = """
        using System;

        namespace N;

        public static class C
        {
            public static void Run()
            {
                var f = (int x = 3) => x * 2;
                Console.WriteLine(f());
                var g = (params int[] xs) => xs.Length;
                Console.WriteLine(g(1, 2, 3));
                var h = () => 7;
                Console.WriteLine(h());
                var m = Math.Abs;
                Console.WriteLine(m(-2));
            }
        }
        """;

    private const string TypedDelegateSource = """
        using System;

        namespace N;

        public static class C
        {
            public static void Run()
            {
                Func<int, int> sq = x => x * x;
                Console.WriteLine(sq(5));
                Func<int> seven = delegate { return 7; };
                Console.WriteLine(seven.Invoke());
            }
        }
        """;

    private const string ConditionalAccessSource = """
        using System;

        namespace N;

        public static class C
        {
            public static void Run()
            {
                var h = () => 7;
                Console.WriteLine(h?.Invoke());
            }
        }
        """;

    private const string ParenthesizedUseSource = """
        using System;

        namespace N;

        public static class C
        {
            public static void Run()
            {
                var h = (() => 7);
                Console.WriteLine(h());
            }
        }
        """;

    private const string LambdaArgumentSource = """
        using System;

        namespace N;

        public static class C
        {
            private static int Apply(Func<int> f) => f();

            public static void Run()
            {
                var h = () => 7;
                Console.WriteLine(Apply(h));
            }
        }
        """;

    [SkippableTheory]
    [InlineData("f")]
    [InlineData("g")]
    [InlineData("h")]
    public async Task SingleSite_NaturalLambdaInvoked_RefusesInvalidSelection(string name)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NaturalLambdaSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, name));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("lambda or anonymous method", ex.Message, StringComparison.Ordinal);
        Assert.Equal(NaturalLambdaSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_NaturalLambdaInvoked_Preview_RefusesInvalidSelection()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NaturalLambdaSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, "h", preview: true));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(NaturalLambdaSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableTheory]
    [InlineData("sq")]
    [InlineData("seven")]
    public async Task SingleSite_TypedDelegateReceiver_RefusesInvalidSelection(string name)
    {
        await using var workspace = await TempWorkspace.CreateAsync(TypedDelegateSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, name));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(TypedDelegateSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LambdaConditionalAccessReceiver_RefusesInvalidSelection()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConditionalAccessSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, "h"));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(ConditionalAccessSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_ParenthesizedLambdaInitializer_RefusesInvalidSelection()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ParenthesizedUseSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, "h"));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(ParenthesizedUseSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_MethodGroupReceiver_StillInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NaturalLambdaSource);

        var result = await Inline(workspace, "m");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Console.WriteLine(Math.Abs(-2));", text, StringComparison.Ordinal);
        Assert.DoesNotContain("var m", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_LambdaUsedAsArgument_StillInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LambdaArgumentSource);

        var result = await Inline(workspace, "h");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Apply(() => 7)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("var h", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task AllFiles_LambdaReceivers_SkippedAndMethodGroupInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NaturalLambdaSource);

        var result = await new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("var f = (int x = 3) => x * 2;", text, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(f());", text, StringComparison.Ordinal);
        Assert.Contains("var g = (params int[] xs) => xs.Length;", text, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(g(1, 2, 3));", text, StringComparison.Ordinal);
        Assert.Contains("var h = () => 7;", text, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(h());", text, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(Math.Abs(-2));", text, StringComparison.Ordinal);
        Assert.DoesNotContain("var m", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task AllFiles_TypedDelegateReceivers_Skipped()
    {
        await using var workspace = await TempWorkspace.CreateAsync(TypedDelegateSource);

        var result = await new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(TypedDelegateSource, await File.ReadAllTextAsync(workspace.SourcePath));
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineVarLambdaReceiver_" + Guid.NewGuid().ToString("N"));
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
