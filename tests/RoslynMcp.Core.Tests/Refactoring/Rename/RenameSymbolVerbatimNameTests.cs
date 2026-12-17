using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3606: FindSymbolAsync compared SymbolName to
/// ISymbol.Name, so SymbolName "@x" missed <c>public int @x</c>
/// (Name is "x") and returned 2003.
/// </summary>
public class RenameSymbolVerbatimNameTests
{
    private const string VerbatimSource = """
        public class C
        {
            public int @x = 1;
        }
        """;

    [SkippableFact]
    public async Task RenameSymbol_SymbolNameAtX_RenamesVerbatimField()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "@x",
            NewName = "y"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int y = 1;", after, StringComparison.Ordinal);
        Assert.DoesNotContain("@x", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_SymbolNameX_StillRenamesVerbatimField()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "x",
            NewName = "y"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int y = 1;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_OrdinaryName_StillRenames()
    {
        const string source = """
            public class C
            {
                public int Age = 1;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Age",
            NewName = "Years"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Years = 1;", after, StringComparison.Ordinal);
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRenameVerbatim_" + Guid.NewGuid().ToString("N"));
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
