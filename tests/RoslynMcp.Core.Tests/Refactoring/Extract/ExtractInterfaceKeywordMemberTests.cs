using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1297: extract_interface emitted bare reserved
/// keyword member names (<c>int class();</c>), which failed CS1519 / CS1001.
/// </summary>
public class ExtractInterfaceKeywordMemberTests
{
    private const string Source = """
        using System;

        public class Cell
        {
            public int @class() => 1;
            public int @event { get; set; }
            public event Action? @operator;
            public int Ordinary() => 2;
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_EscapesReservedKeywordMemberNames()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpExtractIfaceKeyword_");
        var result = await Extract(workspace);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var iface = InterfaceBody(after, "ICell", "public class Cell");
        Assert.Contains("@class", iface, StringComparison.Ordinal);
        Assert.Contains("@event", iface, StringComparison.Ordinal);
        Assert.Contains("@operator", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("int class(", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("int event", iface, StringComparison.Ordinal);
        Assert.Contains("int Ordinary()", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_Preview_ShowsEscapedNamesAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpExtractIfaceKeyword_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Extract(workspace, preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        var snippets = string.Join("\n", result.PendingChanges?.Select(c => c.AfterSnippet) ?? []);
        Assert.Contains("@class", snippets, StringComparison.Ordinal);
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
