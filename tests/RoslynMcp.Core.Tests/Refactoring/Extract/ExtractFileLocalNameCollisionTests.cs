using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3323: extract_interface and extract_base_class accepted a new type
/// name equal to a file-local type (file interface IWidget / file class AnimalBase) in the
/// same file, because the collision lookup used Compilation.GetTypeByMetadataName, which
/// misses the mangled metadata name of a file-local type. The result was SUCCESS with CS9071
/// (and CS9053 for a base class). Such collisions are now refused with 3070 / 3003, and
/// allFiles skips them.
/// </summary>
public class ExtractFileLocalNameCollisionTests
{
    private const string InterfaceSource = """
        namespace App;
        file interface IWidget { string Kind(); }
        file class Probe : IWidget { public string Kind() => "probe"; }
        public class Widget
        {
            public string Kind() => "widget";
            public string Name() => "w";
        }
        """;

    private const string OrdinaryInterfaceSource = """
        namespace App;
        public interface IWidget { string Kind(); }
        public class Widget
        {
            public string Kind() => "widget";
            public string Name() => "w";
        }
        """;

    private const string BaseClassSource = """
        namespace App;
        file class AnimalBase { public virtual string Who() => "file-base"; }
        file class DogBase { }
        public class Dog
        {
            public string Sound() => "woof";
        }
        """;

    private const string OtherAritySource = """
        namespace App;
        file interface IWidget<T> { }
        public class Widget
        {
            public string Kind() => "widget";
        }
        """;

    private const string NestedSource = """
        namespace App;
        file interface IFoo { }
        public class Outer
        {
            public class W
            {
                public string Kind() => "w";
            }
        }
        """;

    private const string TargetFileSource = """
        namespace App;
        file interface IGadget { }
        file class BGadget { }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractInterface_FileLocalInterfaceSameName_RefusesInterfaceAlreadyExists(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", InterfaceSource));

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractInterface(workspace, "Widget", "IWidget", preview: preview));

        Assert.Equal(ErrorCodes.InterfaceAlreadyExists, ex.ErrorCode);
        Assert.Equal(InterfaceSource, await File.ReadAllTextAsync(workspace.PathOf("Foo.cs")));
    }

    [SkippableFact]
    public async Task ExtractInterface_FileLocalInterfaceSameName_SeparateFile_RefusesInterfaceAlreadyExists()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", InterfaceSource));

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractInterface(workspace, "Widget", "IWidget", separateFile: true));

        Assert.Equal(ErrorCodes.InterfaceAlreadyExists, ex.ErrorCode);
        Assert.Equal(InterfaceSource, await File.ReadAllTextAsync(workspace.PathOf("Foo.cs")));
    }

    [SkippableFact]
    public async Task ExtractInterface_ExplicitTargetFileWithFileLocalType_RefusesInterfaceAlreadyExists()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("Foo.cs", "namespace App;\npublic class Widget\n{\n    public string Kind() => \"widget\";\n}\n"),
            ("Target.cs", TargetFileSource));
        var target = workspace.PathOf("Target.cs");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractInterface(workspace, "Widget", "IGadget", targetFile: target));

        Assert.Equal(ErrorCodes.InterfaceAlreadyExists, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task ExtractInterface_NoCollision_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", InterfaceSource));

        var result = await ExtractInterface(workspace, "Widget", "IGadget");

        Assert.True(result.Success, result.Error?.Message);
        Assert.Contains("public interface IGadget", await File.ReadAllTextAsync(workspace.PathOf("Foo.cs")), StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_FileLocalTypeDifferentArity_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", OtherAritySource));

        var result = await ExtractInterface(workspace, "Widget", "IWidget");

        Assert.True(result.Success, result.Error?.Message);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_NestedSourceType_FileLocalTopLevelSameName_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", NestedSource));

        var result = await ExtractInterface(workspace, "W", "IFoo");

        Assert.True(result.Success, result.Error?.Message);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_OrdinaryInterfaceSameName_StillRefuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", OrdinaryInterfaceSource));

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractInterface(workspace, "Widget", "IWidget"));

        Assert.Equal(ErrorCodes.InterfaceAlreadyExists, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task ExtractInterface_AllFiles_FileLocalDerivedName_SkipsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", InterfaceSource));

        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        // The bulk name for Widget is IWidget, which collides with the file-local IWidget.
        var text = await File.ReadAllTextAsync(workspace.PathOf("Foo.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"\binterface IWidget\b"));
        Assert.False(File.Exists(workspace.PathOf("IWidget.cs")));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractBaseClass_FileLocalClassSameName_RefusesNameCollision(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", BaseClassSource));

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractBaseClass(workspace, "Dog", "AnimalBase", preview: preview));

        Assert.Equal(ErrorCodes.NameCollision, ex.ErrorCode);
        Assert.Equal(BaseClassSource, await File.ReadAllTextAsync(workspace.PathOf("Foo.cs")));
    }

    [SkippableFact]
    public async Task ExtractBaseClass_FileLocalClassSameName_SeparateFile_RefusesNameCollision()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", BaseClassSource));

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractBaseClass(workspace, "Dog", "AnimalBase", separateFile: true));

        Assert.Equal(ErrorCodes.NameCollision, ex.ErrorCode);
        Assert.Equal(BaseClassSource, await File.ReadAllTextAsync(workspace.PathOf("Foo.cs")));
    }

    [SkippableFact]
    public async Task ExtractBaseClass_ExplicitTargetFileWithFileLocalType_RefusesNameCollision()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("Foo.cs", "namespace App;\npublic class Dog\n{\n    public string Sound() => \"woof\";\n}\n"),
            ("Target.cs", TargetFileSource));
        var target = workspace.PathOf("Target.cs");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            ExtractBaseClass(workspace, "Dog", "BGadget", targetFile: target));

        Assert.Equal(ErrorCodes.NameCollision, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task ExtractBaseClass_NoCollision_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", BaseClassSource));

        var result = await ExtractBaseClass(workspace, "Dog", "PetBase");

        Assert.True(result.Success, result.Error?.Message);
        Assert.Contains("class PetBase", await File.ReadAllTextAsync(workspace.PathOf("Foo.cs")), StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_AllFiles_FileLocalDerivedName_SkipsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(("Foo.cs", BaseClassSource));

        var result = await new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        // The bulk name for Dog is DogBase, which collides with the file-local DogBase.
        var text = await File.ReadAllTextAsync(workspace.PathOf("Foo.cs"));
        Assert.DoesNotContain(": DogBase", text, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"\bclass DogBase\b"));
        Assert.False(File.Exists(workspace.PathOf("DogBase.cs")));
    }

    private static Task<RefactoringResult> ExtractInterface(
        TempWorkspace workspace,
        string typeName,
        string interfaceName,
        bool preview = false,
        bool separateFile = false,
        string? targetFile = null) =>
        new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            TypeName = typeName,
            InterfaceName = interfaceName,
            Preview = preview,
            SeparateFile = separateFile,
            TargetFile = targetFile
        });

    private static Task<RefactoringResult> ExtractBaseClass(
        TempWorkspace workspace,
        string typeName,
        string baseClassName,
        bool preview = false,
        bool separateFile = false,
        string? targetFile = null) =>
        new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.PathOf("Foo.cs"),
            TypeName = typeName,
            BaseClassName = baseClassName,
            Members = new[] { "Sound" },
            Preview = preview,
            SeparateFile = separateFile,
            TargetFile = targetFile
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        private readonly Dictionary<string, string> _paths;

        private TempWorkspace(string directory, Dictionary<string, string> paths, WorkspaceContext context)
        {
            DirectoryPath = directory;
            _paths = paths;
            Context = context;
        }

        public string DirectoryPath { get; }
        public WorkspaceContext Context { get; }

        public string PathOf(string fileName) => _paths.TryGetValue(fileName, out var path) ? path : Path.Combine(DirectoryPath, fileName);

        public static async Task<TempWorkspace> CreateAsync(params (string FileName, string Source)[] files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractFileLocalName_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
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

            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (fileName, source) in files)
            {
                var path = Path.Combine(directory, fileName);
                await File.WriteAllTextAsync(path, source);
                paths[fileName] = path;
            }

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                foreach (var path in paths.Values)
                {
                    if (context.GetDocumentByPath(path) == null)
                    {
                        context.Dispose();
                        throw new InvalidOperationException($"Workspace loaded but did not include {path}.");
                    }
                }

                return new TempWorkspace(directory, paths, context);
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
            var compilation = await Context.Solution.Projects.First().GetCompilationAsync();
            Assert.NotNull(compilation);
            var updated = compilation;
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                var tree = updated.SyntaxTrees.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
                updated = tree != null
                    ? updated.ReplaceSyntaxTree(tree, Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text, path: path))
                    : updated.AddSyntaxTrees(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text, path: path));
            }

            return updated.GetDiagnostics()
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
