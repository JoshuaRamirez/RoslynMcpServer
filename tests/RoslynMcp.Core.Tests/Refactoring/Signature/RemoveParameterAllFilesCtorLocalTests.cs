using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3608: remove_parameter allFiles walked only
/// <c>MethodDeclarationSyntax</c>, so constructors and local functions
/// were left unchanged.
/// </summary>
public class RemoveParameterAllFilesCtorLocalTests
{
    private const string CtorAndMethodSource = """
        public class C
        {
            public C(int x, int y) { }
            public void M(int x, int y) { }
            public static C Make() => new C(1, 2);
            public static void Run() => new C(1, 2).M(3, 4);
        }
        """;

    private const string LocalAndMethodSource = """
        public class C
        {
            public void Outer()
            {
                void Inner(int x, int y) { }
                Inner(1, 2);
            }

            public void M(int x, int y) { }
            public void Run() => M(3, 4);
        }
        """;

    [Fact]
    public void CollectAllFilesParameterHosts_IncludesConstructorAndLocalFunction()
    {
        var root = CSharpSyntaxTree.ParseText(CtorAndMethodSource + """
            public class D
            {
                public void Outer()
                {
                    void Inner(int x, int y) { }
                }
            }
            """).GetRoot();
        var hosts = RemoveParameterOperation.CollectAllFilesParameterHosts(root);
        Assert.Contains(hosts, n => n is Microsoft.CodeAnalysis.CSharp.Syntax.ConstructorDeclarationSyntax);
        Assert.Contains(hosts, n => n is Microsoft.CodeAnalysis.CSharp.Syntax.LocalFunctionStatementSyntax);
        Assert.Contains(hosts, n => n is Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax);
        Assert.DoesNotContain(hosts, n => n is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax);
    }

    [SkippableFact]
    public async Task RemoveParameter_AllFiles_RemovesUnusedParameterFromConstructorAndMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CtorAndMethodSource);
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            AllFiles = true,
            SourceFile = workspace.SourcePath,
            ParameterName = "y"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public C(int x)", after, StringComparison.Ordinal);
        Assert.Contains("public void M(int x)", after, StringComparison.Ordinal);
        Assert.Contains("new C(1)", after, StringComparison.Ordinal);
        Assert.Contains(".M(3)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int y", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_AllFiles_RemovesUnusedParameterFromLocalFunctionAndMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LocalAndMethodSource);
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            AllFiles = true,
            SourceFile = workspace.SourcePath,
            ParameterName = "y"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Inner(int x)", after, StringComparison.Ordinal);
        Assert.Contains("public void M(int x)", after, StringComparison.Ordinal);
        Assert.Contains("Inner(1)", after, StringComparison.Ordinal);
        Assert.Contains("M(3)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int y", after, StringComparison.Ordinal);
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRemoveParamAllFilesHosts_" + Guid.NewGuid().ToString("N"));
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
