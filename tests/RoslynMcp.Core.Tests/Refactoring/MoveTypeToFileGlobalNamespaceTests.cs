using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1577: move_type_to_file used
/// <c>ContainingNamespace.ToDisplayString()</c>, which is
/// <c>"&lt;global namespace&gt;"</c> for a namespace-less type, and
/// wrote an unparseable <c>namespace &lt; global namespace &gt;;</c>.
/// </summary>
public class MoveTypeToFileGlobalNamespaceTests
{
    private const string GlobalSource = """
        public class Dog
        {
            public void Bark() { }
        }

        public class Cat
        {
            public void Meow() { }
        }
        """;

    private const string NamespacedSource = """
        namespace Pets;

        public class Dog
        {
            public void Bark() { }
        }

        public class Cat
        {
            public void Meow() { }
        }
        """;

    [SkippableFact]
    public async Task MoveTypeToFile_GlobalNamespace_OmitsIllegalNamespaceDeclaration()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSource);
        var target = Path.Combine(workspace.DirectoryPath, "Dog.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Dog",
            TargetFile = target
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(File.Exists(target), "expected Dog.cs");
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.DoesNotContain("global", moved, StringComparison.Ordinal);
        Assert.DoesNotContain("namespace", moved, StringComparison.Ordinal);
        var firstTypeLine = moved.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public class ", StringComparison.Ordinal));
        Assert.Equal("public class Dog", firstTypeLine);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToFile_NamedNamespace_StillEmitsNamespace()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespacedSource);
        var target = Path.Combine(workspace.DirectoryPath, "Dog.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Dog",
            TargetFile = target
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.DoesNotContain("global", moved, StringComparison.Ordinal);
        var nsLine = moved.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("namespace ", StringComparison.Ordinal));
        Assert.Equal("namespace Pets;", nsLine);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpMoveTypeGlobal_" + Guid.NewGuid().ToString("N"));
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
