using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3576: extract_interface copied member-level
/// [UnscopedRef] (#3192) but dropped the attribute from parameters.
/// </summary>
public class ExtractInterfaceParamUnscopedRefTests
{
    private const string Source = """
        using System.Diagnostics.CodeAnalysis;

        public ref struct Cell
        {
            public void Use([UnscopedRef] ref int x) { x = 1; }
            public void Plain(ref int x) { x = 1; }
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_CopiesParameterUnscopedRef()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpExtractIfaceParamUnscoped_");
        var result = await Extract(workspace);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var iface = InterfaceBody(after, "ICell", "public ref struct Cell");
        Assert.Contains("UnscopedRef", iface, StringComparison.Ordinal);
        Assert.Contains("Use(", iface, StringComparison.Ordinal);
        Assert.Matches(@"void Use\(\s*\[(?:System\.Diagnostics\.CodeAnalysis\.)?UnscopedRef\]\s+ref int x\s*\)", iface);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
        // Plain must not pick up the attribute.
        var plain = iface[iface.IndexOf("Plain", StringComparison.Ordinal)..];
        Assert.DoesNotContain("UnscopedRef", plain, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ExtractInterface_ParameterUnscopedRefWithRefModifier_Compiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpExtractIfaceParamUnscoped_");
        var result = await Extract(workspace);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var iface = InterfaceBody(after, "ICell", "public ref struct Cell");
        Assert.Matches(@"void Use\(\s*\[(?:System\.Diagnostics\.CodeAnalysis\.)?UnscopedRef\]\s+ref int x\s*\)", iface);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_Preview_ShowsParameterUnscopedRefAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpExtractIfaceParamUnscoped_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Extract(workspace, preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        var snippets = string.Join("\n", result.PendingChanges?.Select(c => c.AfterSnippet) ?? []);
        Assert.Contains("UnscopedRef", snippets, StringComparison.Ordinal);
    }

    private static Task<RefactoringResult> Extract(TempWorkspace workspace, bool preview = false) =>
        new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Cell",
            InterfaceName = "ICell",
            AddInterfaceToType = true,
            SeparateFile = false,
            Preview = preview
        });

    private static string InterfaceBody(string after, string interfaceName, string typeMarker)
    {
        var start = after.IndexOf("interface " + interfaceName, StringComparison.Ordinal);
        var end = after.IndexOf(typeMarker, StringComparison.Ordinal);
        if (start < 0 || end < 0 || end <= start)
            throw new InvalidOperationException($"Could not isolate interface from:{Environment.NewLine}{after}");
        return after[start..end];
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string prefix)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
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
