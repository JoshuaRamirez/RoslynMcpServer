using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2585: generate_constructor inserted the new
/// constructor before a closing <c>#endif</c> when the last field sat
/// under an open <c>#if</c>, so Release had no constructor.
/// </summary>
public class GenerateConstructorEndifPlacementTests
{
    private const string LastFieldUnderIf = """
        public class Logger
        {
            private readonly string _name;
        #if DEBUG
            private readonly string _debugTag;
        #endif
        }
        """;

    private const string LastFieldUnderIfThenMethod = """
        public class Logger
        {
            private readonly string _name;
        #if DEBUG
            private readonly string _debugTag;
        #endif
            public string Name => _name;
        }
        """;

    private const string IfElseLastField = """
        public class Logger
        {
            private readonly string _name;
        #if DEBUG
            private readonly string _debugTag;
        #else
            private readonly string _releaseTag;
        #endif
        }
        """;

    [SkippableFact]
    public async Task GenerateConstructor_LastFieldUnderIf_InsertsAfterEndif()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LastFieldUnderIf);
        var result = await Generate(workspace);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertConstructorAfterLastEndif(after);
        Assert.Contains("public Logger(string name)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("_debugTag = ", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateConstructor_LastFieldUnderIf_BeforeExistingMethod_InsertsAfterEndif()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LastFieldUnderIfThenMethod);
        var result = await Generate(workspace);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertConstructorAfterLastEndif(after);
        var ctor = after.IndexOf("public Logger(string name)", StringComparison.Ordinal);
        var method = after.IndexOf("public string Name", StringComparison.Ordinal);
        Assert.True(ctor >= 0 && method > ctor, after);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateConstructor_IfElseLastField_InsertsAfterEndif()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfElseLastField);
        var result = await Generate(workspace);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertConstructorAfterLastEndif(after);
        Assert.Contains("public Logger(string name)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static void AssertConstructorAfterLastEndif(string after)
    {
        var endif = after.LastIndexOf("#endif", StringComparison.Ordinal);
        var ctor = after.IndexOf("public Logger(", StringComparison.Ordinal);
        Assert.True(endif >= 0 && ctor > endif, after);
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static Task<RefactoringResult> Generate(TempWorkspace workspace) =>
        new GenerateConstructorOperation(workspace.Context).ExecuteAsync(new GenerateConstructorParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Logger",
            Members = new[] { "_name" }
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpGenCtorEndif_" + Guid.NewGuid().ToString("N"));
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
