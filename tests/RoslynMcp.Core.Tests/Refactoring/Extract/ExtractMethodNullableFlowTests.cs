using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3348: extract_method typed parameters from the
/// declared nullable type and ignored a null guard's not-null flow state, so
/// extracting statements that dereference a guarded <c>string?</c> emitted
/// <c>Report(string? s)</c> and added CS8602.
/// </summary>
public class ExtractMethodNullableFlowTests
{
    private const string Source = """
        using System;
        public static class P {
            static string? Find(int k) => k > 0 ? "widget" : null;

            public static void Show(string? s) {
                if (s == null) return;
                int n = s.Length;
                Console.WriteLine(s.ToUpperInvariant() + " " + n);
            }

            public static void Lookup(int k) {
                string? hit = Find(k);
                if (hit is null) { Console.WriteLine("none"); return; }
                Console.WriteLine(hit.Trim());
                Console.WriteLine(hit.Length);
            }

            public static void Unguarded(string? s) {
                Console.WriteLine(s ?? "none");
                Console.WriteLine(s ?? "empty");
            }

            public static void Main() { Show("abc"); Lookup(1); Lookup(0); }
        }
        """;

    [SkippableFact]
    public async Task ExtractMethod_GuardedNullableParameter_TypesParameterNonNullable()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Extract(workspace, "int n = s.Length;", "n);", "Report");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Report(string s)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Report(string? s)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetNullableDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractMethod_GuardedNullableLocal_TypesParameterNonNullable()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Extract(workspace, "Console.WriteLine(hit.Trim());", "hit.Length);", "PrintHit");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void PrintHit(string hit)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("PrintHit(string? hit)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetNullableDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractMethod_GuardedNullableParameter_Preview_ShowsNonNullableParameter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Extract(workspace, "int n = s.Length;", "n);", "Report", preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        var snippets = string.Join("\n", result.PendingChanges?.Select(c => c.AfterSnippet) ?? []);
        Assert.Contains("void Report(string s)", snippets, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ExtractMethod_UnguardedNullableParameter_KeepsNullableAnnotation()
    {
        // Control: no guard, so the declared string? must be preserved.
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Extract(workspace, "Console.WriteLine(s ?? \"none\");", "s ?? \"empty\");", "Forgiving");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Forgiving(string? s)", after, StringComparison.Ordinal);
    }

    private static Task<RefactoringResult> Extract(
        TempWorkspace workspace,
        string startSnippet,
        string endSnippet,
        string methodName,
        bool preview = false)
    {
        var (startLine, startColumn) = Position(Source, Source.IndexOf(startSnippet, StringComparison.Ordinal));
        var endIndex = Source.IndexOf(endSnippet, Source.IndexOf(startSnippet, StringComparison.Ordinal), StringComparison.Ordinal) + endSnippet.Length;
        var (endLine, endColumn) = Position(Source, endIndex);
        return new ExtractMethodOperation(workspace.Context).ExecuteAsync(new ExtractMethodParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = startLine,
            StartColumn = startColumn,
            EndLine = endLine,
            EndColumn = endColumn,
            MethodName = methodName,
            Preview = preview
        });
    }

    private static (int Line, int Column) Position(string source, int index)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n') { line++; column = 1; }
            else column++;
        }

        return (line, column);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractMethodFlow_" + Guid.NewGuid().ToString("N"));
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
                    throw new InvalidOperationException("Workspace loaded but did not include " + sourcePath + ".");
                }

                return new TempWorkspace { DirectoryPath = directory, SourcePath = sourcePath, Context = context };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
                Skip.If(true, "Workspace load failed: " + ex.Message);
                throw;
            }
        }

        public async Task<IReadOnlyList<string>> GetNullableDiagnosticsAsync()
        {
            var original = await Context.Solution.Projects.First().GetCompilationAsync();
            Assert.NotNull(original);
            var trees = Directory.GetFiles(DirectoryPath, "*.cs", SearchOption.TopDirectoryOnly)
                .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path))
                .ToList();
            var compilation = CSharpCompilation.Create("FlowCheck", trees, original.References,
                new CSharpCompilationOptions(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "CS8602" or "CS8600" or "CS8603" or "CS8604")
                .Select(d => d.ToString())
                .ToList();
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try { Directory.Delete(DirectoryPath, recursive: true); } catch { }
            });
        }
    }
}
