using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Generate;

/// <summary>
/// Regression tests for #3354: generate_property with fieldName ignored the
/// backing field's nullable flow attributes ([MaybeNull] / [DisallowNull]) and
/// emitted a plain wrapper, which added CS8603 / CS8601.
/// </summary>
public class GeneratePropertyNullableFlowAttributeTests
{
    private const string CursorSource = """
        using System.Diagnostics.CodeAnalysis;

        public class Cursor<T>
        {
            [MaybeNull] private T current;

            public bool Move(T[] items, int i)
            {
                if (i < items.Length) { current = items[i]; return true; }
                current = default!;
                return false;
            }
        }
        """;

    private const string SettingsSource = """
        using System.Diagnostics.CodeAnalysis;

        public class Settings
        {
            [DisallowNull] private string? theme = "dark";
            [AllowNull] private string title = "";
            private string? note;

            public void Touch()
            {
                title = null;
                System.Console.WriteLine(theme + title + note);
            }
        }
        """;

    [SkippableFact]
    public async Task GenerateProperty_MaybeNullField_CopiesMaybeNullOntoProperty()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CursorSource);
        var result = await Generate(workspace, "Cursor", "current", "Current");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("[global::System.Diagnostics.CodeAnalysis.MaybeNull]", after, StringComparison.Ordinal);
        Assert.Contains("public T Current", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetNullableWarningsAsync());
    }

    [SkippableFact]
    public async Task GenerateProperty_DisallowNullField_CopiesDisallowNullOntoProperty()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SettingsSource);
        var result = await Generate(workspace, "Settings", "theme", "Theme");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("[global::System.Diagnostics.CodeAnalysis.DisallowNull]", after, StringComparison.Ordinal);
        Assert.Contains("public string? Theme", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetNullableWarningsAsync());
    }

    [SkippableFact]
    public async Task GenerateProperty_DisallowNullField_AllFiles_CopiesDisallowNullOntoProperty()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SettingsSource);
        var operation = new GeneratePropertyOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new GeneratePropertyParams
        {
            AllFiles = true,
            FieldName = "theme",
            PropertyName = "Theme"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("DisallowNull]", after, StringComparison.Ordinal);
        Assert.Contains("public string? Theme", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetNullableWarningsAsync());
    }

    [SkippableFact]
    public async Task GenerateProperty_MaybeNullField_Preview_ShowsAttributeAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CursorSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Generate(workspace, "Cursor", "current", "Current", preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        var snippets = string.Join("\n", result.PendingChanges?.Select(c => c.AfterSnippet) ?? []);
        Assert.Contains("MaybeNull]", snippets, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task GenerateProperty_AllowNullField_CopiesAllowNullOntoProperty_AndStaysClean()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SettingsSource);
        var result = await Generate(workspace, "Settings", "title", "Title");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public string Title", after, StringComparison.Ordinal);
        Assert.Contains("[global::System.Diagnostics.CodeAnalysis.AllowNull]", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetNullableWarningsAsync());
    }

    private static Task<RefactoringResult> Generate(
        TempWorkspace workspace,
        string typeName,
        string fieldName,
        string propertyName,
        bool preview = false) =>
        new GeneratePropertyOperation(workspace.Context).ExecuteAsync(new GeneratePropertyParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            FieldName = fieldName,
            PropertyName = propertyName,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpGenPropNullable_" + Guid.NewGuid().ToString("N"));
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

        public async Task<IReadOnlyList<string>> GetNullableWarningsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(SourcePath));
            var compilation = await document.WithText(text).Project.GetCompilationAsync();
            Assert.NotNull(compilation);
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "CS8600" or "CS8601" or "CS8602" or "CS8603" or "CS8618" or "CS8625")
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
