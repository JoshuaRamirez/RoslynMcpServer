using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3653: move_type_to_file symbolName "class"
/// did not find a type declared as <c>@class</c>.
/// </summary>
public class MoveTypeToFileKeywordTypeNameTests
{
    private const string Source = """
        public class @class
        {
            public int Value { get; set; }
        }

        public class Widget
        {
            public int Size { get; set; }
        }
        """;

    [SkippableFact]
    public async Task MoveTypeToFile_SymbolNameClass_FindsAtClass()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpMoveTypeClass_");
        var target = Path.Combine(workspace.DirectoryPath, "MovedClass.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "class",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(File.Exists(target), target);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("class @class", moved, StringComparison.Ordinal);
        Assert.Contains("public int Value", moved, StringComparison.Ordinal);
        var remaining = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.DoesNotContain("class @class", remaining, StringComparison.Ordinal);
        Assert.Contains("class Widget", remaining, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToFile_SymbolNameAtClass_AlsoFindsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpMoveTypeAtClass_");
        var target = Path.Combine(workspace.DirectoryPath, "MovedClass.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "@class",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("class @class", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToFile_OrdinaryName_Unchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpMoveTypeWidget_");
        var target = Path.Combine(workspace.DirectoryPath, "Widget.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Widget",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("class Widget", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static int LineOf(string source, string fragment)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(fragment, StringComparison.Ordinal))
                return i + 1;
        }
        throw new InvalidOperationException($"Fragment '{fragment}' not found.");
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

        public async Task<IReadOnlyList<string>> GetProjectErrorDiagnosticsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var project = document.Project;
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                var existing = project.Documents.FirstOrDefault(d =>
                    string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
                project = existing != null
                    ? existing.WithText(text).Project
                    : project.AddDocument(Path.GetFileName(path), text, filePath: path).Project;
            }

            var compilation = await project.GetCompilationAsync();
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
