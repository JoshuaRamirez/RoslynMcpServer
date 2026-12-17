using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3619: inline_method compared parameter
/// <c>Identifier.Text</c> to <c>ISymbol.Name</c>, so inlining
/// <c>int @class(int @int) => @int + 1</c> wrote <c>@int + 1</c>
/// and failed with CS0103.
/// </summary>
public class InlineMethodVerbatimParameterTests
{
    private const string Source = """
        public class C
        {
            public int @class(int @int) => @int + 1;
            public int Use() => @class(3);
        }
        """;

    private const string NamedArgumentSource = """
        public class C
        {
            public int @class(int @int) => @int + 1;
            public int Use() => @class(@int: 3);
        }
        """;

    private const string DefaultSource = """
        public class C
        {
            public int @class(int @int = 1) => @int + 1;
            public int Use() => @class();
        }
        """;

    [SkippableFact]
    public async Task InlineMethod_VerbatimParameter_SubstitutesValueAndCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Inline(workspace, "@class");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Use() => 3 + 1;", after, StringComparison.Ordinal);
        Assert.DoesNotContain("@int", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int @class", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_VerbatimNamedArgument_SubstitutesValueAndCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamedArgumentSource);
        var result = await Inline(workspace, "class");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Use() => 3 + 1;", after, StringComparison.Ordinal);
        Assert.DoesNotContain("@int", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_VerbatimParameterDefault_SubstitutesDefaultAndCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DefaultSource);
        var result = await Inline(workspace, "@class");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Use() => 1 + 1;", after, StringComparison.Ordinal);
        Assert.DoesNotContain("@int", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Inline(TempWorkspace workspace, string methodName) =>
        new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = methodName
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineMethodVerbatimParam_" + Guid.NewGuid().ToString("N"));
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
}
