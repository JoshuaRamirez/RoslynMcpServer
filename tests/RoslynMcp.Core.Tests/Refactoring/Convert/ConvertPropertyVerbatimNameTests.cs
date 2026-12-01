using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3575: FindProperty compared Identifier.Text to
/// PropertyName, so PropertyName "class" missed <c>public int @class</c>
/// (Text is "@class", ValueText is "class") and returned 2003.
/// </summary>
public class ConvertPropertyVerbatimNameTests
{
    private const string VerbatimSource = """
        public class C
        {
            private int _class;
            public int @class { get => _class; set => _class = value; }
        }
        """;

    [Fact]
    public void FindProperty_LogicalName_MatchesVerbatimIdentifier()
    {
        var root = CSharpSyntaxTree.ParseText(VerbatimSource).GetRoot();
        var found = ConvertPropertyOperation.FindProperty(root, "class", line: null, column: null);

        Assert.NotNull(found);
        Assert.Equal("@class", found.Identifier.Text);
        Assert.Equal("class", found.Identifier.ValueText);
    }

    [Fact]
    public void FindProperty_VerbatimPropertyName_MatchesVerbatimIdentifier()
    {
        var root = CSharpSyntaxTree.ParseText(VerbatimSource).GetRoot();
        var found = ConvertPropertyOperation.FindProperty(root, "@class", line: null, column: null);

        Assert.NotNull(found);
        Assert.Equal("@class", found.Identifier.Text);
    }

    [Fact]
    public void FindProperty_OrdinaryName_StillMatches()
    {
        const string source = """
            public class C
            {
                public int Age { get; set; }
            }
            """;
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var found = ConvertPropertyOperation.FindProperty(root, "Age", line: null, column: null);

        Assert.NotNull(found);
        Assert.Equal("Age", found.Identifier.Text);
    }

    [SkippableFact]
    public async Task ToAutoProperty_PropertyNameClass_ConvertsVerbatimProperty()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "class",
            Direction = "ToAutoProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("{ get; set; }", text, StringComparison.Ordinal);
        Assert.DoesNotContain("get =>", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToAutoProperty_PropertyNameAtClass_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "@class",
            Direction = "ToAutoProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("{ get; set; }", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string VerbatimAutoPropertySource = """
        public class Widget
        {
            public int @class { get; set; }
        }
        """;

    [SkippableFact]
    public async Task ToFullProperty_VerbatimAutoProperty_EmitsLegalBackingField()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimAutoPropertySource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "class",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("private int _class;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("_@class", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_PropertyNameAtClass_EmitsLegalBackingField()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimAutoPropertySource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "@class",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("private int _class;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("_@class", text, StringComparison.Ordinal);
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpConvertPropVerbatim_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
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
