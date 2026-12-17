using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1403: SeparateFile / allFiles used
/// <c>ContainingNamespace.ToDisplayString()</c>, which is
/// <c>"&lt;global namespace&gt;"</c> for a namespace-less type, and
/// wrote an unparseable <c>namespace &lt; global namespace &gt;;</c>.
/// </summary>
public class ExtractInterfaceGlobalNamespaceTests
{
    private const string GlobalSource = """
        public class Dog
        {
            public void Bark() { }
            public int Age { get; set; }
        }
        """;

    private const string NamespacedSource = """
        namespace Pets;

        public class Dog
        {
            public void Bark() { }
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_SeparateFile_GlobalNamespace_OmitsIllegalNamespaceDeclaration()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSource, "RoslynMcpExtractIfaceGlobal_");
        var target = Path.Combine(Path.GetDirectoryName(workspace.SourcePath)!, "IDog.cs");
        var result = await Extract(workspace, "Dog", "IDog", separateFile: true, targetFile: target);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(File.Exists(target), "expected IDog.cs next to the source");
        var interfaceText = await File.ReadAllTextAsync(target);
        var sourceText = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public interface IDog", interfaceText, StringComparison.Ordinal);
        Assert.DoesNotContain("global", interfaceText, StringComparison.Ordinal);
        Assert.Contains(": IDog", sourceText, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_SeparateFile_NamedNamespace_StillEmitsNamespace()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespacedSource, "RoslynMcpExtractIfaceNs_");
        var target = Path.Combine(Path.GetDirectoryName(workspace.SourcePath)!, "IDog.cs");
        var result = await Extract(workspace, "Dog", "IDog", separateFile: true, targetFile: target);

        Assert.True(result.Success, result.Error?.Message);
        var interfaceText = await File.ReadAllTextAsync(target);
        Assert.Contains("namespace Pets", interfaceText, StringComparison.Ordinal);
        Assert.Contains("public interface IDog", interfaceText, StringComparison.Ordinal);
        Assert.DoesNotContain("global", interfaceText, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_SameFile_GlobalNamespace_StillCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSource, "RoslynMcpExtractIfaceGlobalSame_");
        var result = await Extract(workspace, "Dog", "IDog", separateFile: false);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public interface IDog", after, StringComparison.Ordinal);
        Assert.DoesNotContain("global", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Extract(
        TempWorkspace workspace,
        string typeName,
        string interfaceName,
        bool separateFile,
        string? targetFile = null) =>
        new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            InterfaceName = interfaceName,
            Members = new[] { "Bark" },
            AddInterfaceToType = true,
            SeparateFile = separateFile,
            TargetFile = targetFile,
            Preview = false
        });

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
