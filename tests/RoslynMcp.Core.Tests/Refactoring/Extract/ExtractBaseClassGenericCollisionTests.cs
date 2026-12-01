using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for the #1396 / #3655 review findings: collision
/// checks must use the metadata name with arity, so an existing
/// <c>BoxBase&lt;T&gt;</c> is detected (CS0101) and a non-generic
/// <c>BoxBase</c> does not block <c>BoxBase&lt;T&gt;</c>. Computed
/// sibling files for generic sources use an arity suffix so they do
/// not overwrite <c>BoxBase.cs</c>.
/// </summary>
public class ExtractBaseClassGenericCollisionTests
{
    private const string BoxGeneric = """
        namespace Demo;

        public class Box<T>
        {
            public T Value { get; set; }
        }
        """;

    private const string ExistingGenericBase = """
        namespace Demo;

        public class BoxBase<T>
        {
            public int Dummy { get; set; }
        }
        """;

    private const string ExistingNonGenericBase = """
        namespace Demo;

        public class BoxBase
        {
            public int Dummy { get; set; }
        }
        """;

    private const string MixedAritySource = """
        namespace Demo;

        public class Box
        {
            public int Size { get; set; }
        }

        public class Box<T>
        {
            public T Value { get; set; }
        }
        """;

    [SkippableFact]
    public async Task ExtractBaseClass_ExistingGenericBase_RefusesNameCollisionAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoxGeneric, extraFiles: new Dictionary<string, string>
        {
            ["ExistingBase.cs"] = ExistingGenericBase
        });
        var beforeSource = await File.ReadAllTextAsync(workspace.SourcePath);
        var existingPath = Path.Combine(workspace.DirectoryPath, "ExistingBase.cs");
        var beforeExisting = await File.ReadAllTextAsync(existingPath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Extract(workspace, "Box", "BoxBase", ["Value"]));

        Assert.Equal(ErrorCodes.NameCollision, ex.ErrorCode);
        Assert.Equal("3003", ex.ErrorCode);
        Assert.Contains("BoxBase", ex.Message, StringComparison.Ordinal);
        Assert.Equal(beforeSource, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(beforeExisting, await File.ReadAllTextAsync(existingPath));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "BoxBase.cs")));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "BoxBase`1.cs")));
    }

    [SkippableFact]
    public async Task ExtractBaseClass_AllFiles_ExistingGenericBase_SkipsAndDoesNotDuplicate()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoxGeneric, extraFiles: new Dictionary<string, string>
        {
            ["ExistingBase.cs"] = ExistingGenericBase
        });
        var beforeSource = await File.ReadAllTextAsync(workspace.SourcePath);
        var existingPath = Path.Combine(workspace.DirectoryPath, "ExistingBase.cs");
        var beforeExisting = await File.ReadAllTextAsync(existingPath);

        var result = await new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.SourcePath,
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(beforeSource, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(beforeExisting, await File.ReadAllTextAsync(existingPath));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "BoxBase.cs")));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "BoxBase`1.cs")));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_ExistingNonGenericBase_AllowsGenericBoxBase()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoxGeneric, extraFiles: new Dictionary<string, string>
        {
            ["ExistingBase.cs"] = ExistingNonGenericBase
        });

        var result = await Extract(workspace, "Box", "BoxBase", ["Value"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        var existing = Normalize(await File.ReadAllTextAsync(Path.Combine(workspace.DirectoryPath, "ExistingBase.cs")));
        Assert.Contains("public class BoxBase<T>", after, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T>", after, StringComparison.Ordinal);
        Assert.Contains("public class BoxBase", existing, StringComparison.Ordinal);
        Assert.DoesNotContain("BoxBase<", existing, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_SeparateFile_ExistingBoxBaseCs_PicksAritySuffixedFile()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoxGeneric);
        var boxBasePath = Path.Combine(workspace.DirectoryPath, "BoxBase.cs");
        await File.WriteAllTextAsync(boxBasePath, ExistingNonGenericBase);
        // Reload so the workspace sees BoxBase.cs if needed; the sibling
        // existence gate is a disk check, and type collision is arity-aware.
        var boxBaseBefore = await File.ReadAllTextAsync(boxBasePath);
        var sourceBefore = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await Extract(workspace, "Box", "BoxBase", ["Value"], separateFile: true);

        Assert.True(result.Success, result.Error?.Message);
        var arityPath = Path.Combine(workspace.DirectoryPath, "BoxBase`1.cs");
        Assert.True(File.Exists(arityPath), "BoxBase`1.cs was not created");
        Assert.Equal(boxBaseBefore, await File.ReadAllTextAsync(boxBasePath));
        var created = Normalize(await File.ReadAllTextAsync(arityPath));
        var sourceAfter = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class BoxBase<T>", created, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T>", sourceAfter, StringComparison.Ordinal);
        Assert.NotEqual(sourceBefore, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_SeparateFile_ExistingAritySibling_ThrowsTargetFileExists()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoxGeneric);
        var arityPath = Path.Combine(workspace.DirectoryPath, "BoxBase`1.cs");
        const string existingArityFile = """
            namespace Demo;

            public class Existing
            {
            }
            """;
        await File.WriteAllTextAsync(arityPath, existingArityFile);
        var sourceBefore = await File.ReadAllTextAsync(workspace.SourcePath);
        var siblingBefore = await File.ReadAllTextAsync(arityPath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Extract(workspace, "Box", "BoxBase", ["Value"], separateFile: true));

        Assert.Equal(ErrorCodes.TargetFileExists, ex.ErrorCode);
        Assert.Equal("3019", ex.ErrorCode);
        Assert.Contains("BoxBase`1.cs", ex.Message, StringComparison.Ordinal);
        Assert.Equal(sourceBefore, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(siblingBefore, await File.ReadAllTextAsync(arityPath));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "BoxBase.cs")));
    }

    [SkippableFact]
    public async Task ExtractBaseClass_AllFiles_BoxAndBoxT_ExtractsBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedAritySource);
        var result = await new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.SourcePath,
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var boxBasePath = Path.Combine(workspace.DirectoryPath, "BoxBase.cs");
        var arityPath = Path.Combine(workspace.DirectoryPath, "BoxBase`1.cs");
        Assert.True(File.Exists(boxBasePath), "BoxBase.cs was not created");
        Assert.True(File.Exists(arityPath), "BoxBase`1.cs was not created");
        var nonGeneric = Normalize(await File.ReadAllTextAsync(boxBasePath));
        var generic = Normalize(await File.ReadAllTextAsync(arityPath));
        var source = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class BoxBase", nonGeneric, StringComparison.Ordinal);
        Assert.DoesNotContain("BoxBase<", nonGeneric, StringComparison.Ordinal);
        Assert.Contains("public class BoxBase<T>", generic, StringComparison.Ordinal);
        Assert.Contains(": BoxBase", source, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T>", source, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Extract(
        TempWorkspace workspace,
        string typeName,
        string baseClassName,
        string[] members,
        bool separateFile = false,
        string? targetFile = null) =>
        new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            BaseClassName = baseClassName,
            Members = members,
            SeparateFile = separateFile,
            TargetFile = targetFile,
            Preview = false
        });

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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractBaseGenericCollision_" + Guid.NewGuid().ToString("N"));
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
