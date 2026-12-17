using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Inline;

/// <summary>
/// Regression tests for #2982: inline_variable refused locals that were not under
/// a <c>BaseMethodDeclarationSyntax</c> (property / indexer / event accessors,
/// top-level statements, field-initializer lambdas) with 4003
/// "Variable must be inside a method.", and allFiles skipped them silently.
/// </summary>
public class InlineVariableNonMethodScopeTests
{
    private const string AccessorSource = """
        using System;

        public class C
        {
            private int _w = 3;
            private int _v;

            public int Area
            {
                get
                {
                    int doubled = _w * 2;
                    return doubled + 1;
                }
            }

            public int V
            {
                get => _v;
                set
                {
                    int clamped = value * 2;
                    _v = clamped + 1;
                }
            }

            public event EventHandler? Changed
            {
                add
                {
                    int bump = _v + 1;
                    _v = bump * 10;
                }
                remove { }
            }

            public int this[int i]
            {
                get
                {
                    int shifted = i + _w;
                    return shifted * 2;
                }
            }

            public int Plain()
            {
                int tripled = _w * 3;
                return tripled + 1;
            }
        }
        """;

    private const string FieldLambdaSource = """
        using System;

        public class Holder
        {
            private static readonly int Seed = 5;

            public static Func<int> Make = () =>
            {
                int half = Seed / 2;
                return half + 10;
            };
        }
        """;

    private const string TopLevelSource = """
        using System;

        int w = 4;
        int doubled = w * 2;
        Console.WriteLine(doubled + 1);
        """;

    [SkippableFact]
    public async Task SingleSite_PropertyGetterLocal_IsInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await Inline(workspace, "doubled");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("return (_w * 2) + 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int doubled", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_PropertySetterLocal_IsInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await Inline(workspace, "clamped");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("_v = (value * 2) + 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int clamped", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_EventAccessorLocal_IsInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await Inline(workspace, "bump");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("_v = (_v + 1) * 10;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int bump", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_IndexerGetterLocal_IsInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await Inline(workspace, "shifted");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("return (i + _w) * 2;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int shifted", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_PropertyGetter_Preview_DoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            SourceFile = workspace.SourcePath,
            VariableName = "doubled",
            Preview = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(AccessorSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_MethodLocal_StillInlines()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await Inline(workspace, "tripled");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("return (_w * 3) + 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int tripled", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_FieldInitializerLambdaLocal_IsInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FieldLambdaSource);
        var result = await Inline(workspace, "half");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("return (Seed / 2) + 10;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int half", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_TopLevelLocal_IsInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(TopLevelSource, outputType: "Exe");
        var result = await Inline(workspace, "doubled");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Console.WriteLine((w * 2) + 1);", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int doubled", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task AllFiles_AccessorsAndFieldLambda_AreInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessorSource);
        var result = await new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("return (_w * 2) + 1;", text, StringComparison.Ordinal);
        Assert.Contains("_v = (value * 2) + 1;", text, StringComparison.Ordinal);
        Assert.Contains("_v = (_v + 1) * 10;", text, StringComparison.Ordinal);
        Assert.Contains("return (i + _w) * 2;", text, StringComparison.Ordinal);
        Assert.Contains("return (_w * 3) + 1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int doubled", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int clamped", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int bump", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int shifted", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int tripled", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    private static Task<RefactoringResult> Inline(TempWorkspace workspace, string variableName) =>
        new InlineVariableOperation(workspace.Context).ExecuteAsync(new InlineVariableParams
        {
            SourceFile = workspace.SourcePath,
            VariableName = variableName
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string outputType = "Library")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineNonMethod_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "Case.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>{outputType}</OutputType>
                    <TargetFramework>net9.0</TargetFramework>
                    <ImplicitUsings>disable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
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

        public async Task<List<string>> GetDiskErrorsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var project = document.Project;
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var existing = project.Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.Ordinal));
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                project = existing != null
                    ? existing.WithText(text).Project
                    : project.AddDocument(Path.GetFileName(path), text, filePath: path).Project;
            }

            var compilation = await project.GetCompilationAsync();
            Assert.NotNull(compilation);
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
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
