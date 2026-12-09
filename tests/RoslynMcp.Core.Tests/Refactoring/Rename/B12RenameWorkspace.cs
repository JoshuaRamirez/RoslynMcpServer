using Microsoft.CodeAnalysis;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>Shared temp-workspace helper for the #3317 regression tests (copied from RenameSymbolVerbatimNameTests.cs).</summary>
internal sealed class TempWorkspace : IAsyncDisposable
{
    public required string DirectoryPath { get; init; }
    public required string SourcePath { get; init; }
    public required WorkspaceContext Context { get; init; }

    public static Task<TempWorkspace> CreateAsync(string source) =>
        CreateAsync(("Program.cs", source));

    public string PathOf(string fileName) => Path.Combine(DirectoryPath, fileName);

    public static async Task<TempWorkspace> CreateAsync(params (string FileName, string Source)[] files)
    {
        Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

        var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRenameVerbatim_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var projectPath = Path.Combine(directory, "TestApp.csproj");
        string? sourcePath = null;
        foreach (var (fileName, source) in files)
        {
            var path = Path.Combine(directory, fileName);
            await File.WriteAllTextAsync(path, source);
            sourcePath ??= path;
        }

        sourcePath ??= Path.Combine(directory, "Program.cs");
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

internal static class B12Helpers
{

}
