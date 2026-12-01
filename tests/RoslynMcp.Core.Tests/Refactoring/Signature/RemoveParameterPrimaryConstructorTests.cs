using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3607: remove_parameter did not treat a
/// <c>TypeDeclarationSyntax.ParameterList</c> as a host, so
/// <c>public class C(int x, int y)</c> returned 2006 MethodNotFound.
/// </summary>
public class RemoveParameterPrimaryConstructorTests
{
    private const string UnusedSource = """
        public class C(int x, int unused)
        {
            public int X => x;
            public static C Make() => new C(1, 2);
        }
        """;

    private const string UsedSource = """
        public class C(int x, int y)
        {
            public int Sum => x + y;
        }
        """;

    [Fact]
    public void FindParameterHost_PrimaryConstructor_MatchesTypeName()
    {
        var root = CSharpSyntaxTree.ParseText(UnusedSource).GetRoot();
        var found = RemoveParameterOperation.FindParameterHostDeclaration(root, "C", line: null, column: null);

        var type = Assert.IsAssignableFrom<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>(found);
        Assert.NotNull(type.ParameterList);
        Assert.Equal(2, type.ParameterList.Parameters.Count);
    }

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_RemovesUnusedParameterAndCallSiteArgument()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnusedSource);
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "C",
            ParameterName = "unused"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public class C(int x)", after, StringComparison.Ordinal);
        Assert.Contains("new C(1)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("unused", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_UsedParameter_RefusesWithoutForce()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UsedSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "C",
                ParameterName = "y"
            }));

        Assert.Equal(ErrorCodes.ParameterUsedInBody, ex.ErrorCode);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public class C(int x, int y)", after, StringComparison.Ordinal);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRemoveParamPrimary_" + Guid.NewGuid().ToString("N"));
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
