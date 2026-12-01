using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3648: extract_interface preview omitted type
/// arity, constraints were taken only from the selected partial, and
/// <c>@Item</c> / <c>@IWidget</c> were not escaped / found by ValueText.
/// </summary>
public class ExtractInterfacePreviewPartialEscapingTests
{
    private const string GenericSource = """
        namespace Demo;

        public class Box<T>
        {
            public T Value { get; set; }
        }
        """;

    private const string UnconstrainedPart = """
        namespace Demo;

        public partial class Box<T>
        {
            public T Value { get; set; }
        }
        """;

    private const string ConstrainedPart = """
        namespace Demo;

        public partial class Box<T> where T : class, new()
        {
        }
        """;

    private const string VerbatimSource = """
        public class @Item
        {
            public int Size { get; set; }
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_Preview_IncludesTypeArity()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Box",
            InterfaceName = "IBox",
            Members = ["Value"],
            AddInterfaceToType = true,
            Preview = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.PendingChanges);
        var snippets = result.PendingChanges!.Select(c => c.AfterSnippet).Where(s => s != null).ToList();
        Assert.Contains("class Box<T> : IBox<T>", snippets);
        Assert.Contains(snippets, s => s!.Contains("interface IBox<T>", StringComparison.Ordinal));
        Assert.DoesNotContain("class Box : IBox", snippets);
        Assert.Equal(
            GenericSource.Replace("\r\n", "\n"),
            (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n"));
    }

    [SkippableFact]
    public async Task ExtractInterface_ConstraintsOnOtherPartial_AreCopied()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnconstrainedPart, extraFiles: new Dictionary<string, string>
        {
            ["Box.Constraints.cs"] = ConstrainedPart
        });
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Box",
            InterfaceName = "IBox",
            Members = ["Value"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public interface IBox<T>", after, StringComparison.Ordinal);
        Assert.Contains("where T : class, new()", after, StringComparison.Ordinal);
        Assert.Contains(": IBox<T>", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_TypeNameItem_FindsAtItem_AndEscapesIWidget()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Item",
            InterfaceName = "@IWidget",
            Members = ["Size"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("interface IWidget", after, StringComparison.Ordinal);
        Assert.DoesNotContain("interface @IWidget", after, StringComparison.Ordinal);
        Assert.DoesNotContain("interface @@IWidget", after, StringComparison.Ordinal);
        Assert.Contains(": IWidget", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_TypeNameAtItem_AlsoFindsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "@Item",
            InterfaceName = "IWidget",
            Members = ["Size"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("interface IWidget", after, StringComparison.Ordinal);
        Assert.Contains(": IWidget", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(
            string source,
            IReadOnlyDictionary<string, string>? extraFiles = null)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractIfacePreview_" + Guid.NewGuid().ToString("N"));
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
            if (extraFiles != null)
            {
                foreach (var (name, text) in extraFiles)
                    await File.WriteAllTextAsync(Path.Combine(directory, name), text);
            }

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
