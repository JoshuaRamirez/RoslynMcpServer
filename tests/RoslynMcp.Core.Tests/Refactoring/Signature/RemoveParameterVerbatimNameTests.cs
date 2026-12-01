using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3605: ParameterHostName compared Identifier.Text
/// to MethodName, so MethodName "class" missed <c>public int @class(int x)</c>
/// (Text is "@class", ValueText is "class") and returned 2006.
/// </summary>
public class RemoveParameterVerbatimNameTests
{
    private const string VerbatimMethodSource = """
        public class C
        {
            public int @class(int unused, int used) => used;
        }
        """;

    [Fact]
    public void FindParameterHost_LogicalName_MatchesVerbatimMethod()
    {
        var root = CSharpSyntaxTree.ParseText(VerbatimMethodSource).GetRoot();
        var found = RemoveParameterOperation.FindParameterHostDeclaration(root, "class", line: null, column: null);

        Assert.Equal("@class", ((Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax)found).Identifier.Text);
    }

    [Fact]
    public void FindParameterHost_VerbatimMethodName_MatchesVerbatimMethod()
    {
        var root = CSharpSyntaxTree.ParseText(VerbatimMethodSource).GetRoot();
        var found = RemoveParameterOperation.FindParameterHostDeclaration(root, "@class", line: null, column: null);

        Assert.Equal("@class", ((Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax)found).Identifier.Text);
    }

    [Fact]
    public void FindParameterHost_OrdinaryName_StillMatches()
    {
        const string source = """
            public class C
            {
                public void M(int unused, int used) { }
            }
            """;
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var found = RemoveParameterOperation.FindParameterHostDeclaration(root, "M", line: null, column: null);

        Assert.Equal("M", ((Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax)found).Identifier.Text);
    }

    [SkippableFact]
    public async Task RemoveParameter_MethodNameClass_RemovesFromVerbatimMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimMethodSource);
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "class",
            ParameterName = "unused"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int @class(int used)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("unused", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_MethodNameAtClass_RemovesFromVerbatimMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimMethodSource);
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "@class",
            ParameterName = "unused"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int @class(int used)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRemoveParamVerbatim_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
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
