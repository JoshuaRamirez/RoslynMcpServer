using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3603: FindMethod compared Identifier.Text to
/// MethodName, so MethodName "class" missed <c>public int @class()</c>
/// (Text is "@class", ValueText is "class") and returned 2006.
/// </summary>
public class InlineMethodVerbatimNameTests
{
    private const string VerbatimSource = """
        public class C
        {
            public int @class() => 1;
            public int Use() => @class();
        }
        """;

    [Fact]
    public void FindMethod_LogicalName_MatchesVerbatimIdentifier()
    {
        var root = CSharpSyntaxTree.ParseText(VerbatimSource).GetRoot();
        var found = InlineMethodOperation.FindMethod(root, "class", line: null, column: null);

        Assert.NotNull(found);
        Assert.Equal("@class", found.Identifier.Text);
        Assert.Equal("class", found.Identifier.ValueText);
    }

    [Fact]
    public void FindMethod_VerbatimMethodName_MatchesVerbatimIdentifier()
    {
        var root = CSharpSyntaxTree.ParseText(VerbatimSource).GetRoot();
        var found = InlineMethodOperation.FindMethod(root, "@class", line: null, column: null);

        Assert.NotNull(found);
        Assert.Equal("@class", found.Identifier.Text);
    }

    [Fact]
    public void FindMethod_OrdinaryName_StillMatches()
    {
        const string source = """
            public class C
            {
                public int Process() => 1;
                public int Use() => Process();
            }
            """;
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var found = InlineMethodOperation.FindMethod(root, "Process", line: null, column: null);

        Assert.NotNull(found);
        Assert.Equal("Process", found.Identifier.Text);
    }

    [SkippableFact]
    public async Task InlineMethod_MethodNameClass_InlinesVerbatimMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "class"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Use() => 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("public int @class()", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_MethodNameAtClass_InlinesVerbatimMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "@class"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Use() => 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("public int @class()", text, StringComparison.Ordinal);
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineMethodVerbatim_" + Guid.NewGuid().ToString("N"));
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
