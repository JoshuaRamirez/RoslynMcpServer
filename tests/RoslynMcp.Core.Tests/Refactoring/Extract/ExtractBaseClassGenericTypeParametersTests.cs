using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1396: extract_base_class omitted the source
/// type's type parameters, so <c>class BoxBase { public T Value; }</c>
/// and <c>class Box&lt;T&gt; : BoxBase</c> failed with CS0246.
/// </summary>
public class ExtractBaseClassGenericTypeParametersTests
{
    private const string GenericSource = """
        namespace Demo;

        public class Box<T>
        {
            public T Value { get; set; }
            public void Reset() { }
        }

        public class Pair<T, U> where T : new()
        {
            public T Left { get; set; }
            public U Right { get; set; }
        }

        public class Gadget
        {
            public int Size { get; set; }
        }
        """;

    [SkippableFact]
    public async Task ExtractBaseClass_GenericType_CopiesTypeParametersAndBaseListArguments()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await Extract(workspace, "Box", "BoxBase", members: ["Value"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class BoxBase<T>", after, StringComparison.Ordinal);
        Assert.Contains("public T Value", after, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T>", after, StringComparison.Ordinal);
        Assert.DoesNotContain("public class BoxBase\n", after, StringComparison.Ordinal);
        Assert.DoesNotContain(": BoxBase\n", after, StringComparison.Ordinal);
        Assert.DoesNotContain(":BoxBase{", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_GenericTypeWithConstraints_CopiesWhereClauses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await Extract(workspace, "Pair", "PairBase", members: ["Left", "Right"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class PairBase<T, U>", after, StringComparison.Ordinal);
        Assert.Contains("where T : new()", after, StringComparison.Ordinal);
        Assert.Contains(": PairBase<T, U>", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_GenericType_SeparateFile_CopiesTypeParameters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var target = Path.Combine(Path.GetDirectoryName(workspace.SourcePath)!, "BoxBase.cs");
        var result = await Extract(workspace, "Box", "BoxBase", members: ["Value"], separateFile: true, targetFile: target);

        Assert.True(result.Success, result.Error?.Message);
        var baseText = Normalize(await File.ReadAllTextAsync(target));
        var sourceText = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class BoxBase<T>", baseText, StringComparison.Ordinal);
        Assert.Contains("public T Value", baseText, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T>", sourceText, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_GenericType_PreviewIncludesArity()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Box",
            BaseClassName = "BoxBase",
            Members = ["Value"],
            SeparateFile = false,
            Preview = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.PendingChanges);
        var snippets = result.PendingChanges!.Select(c => c.AfterSnippet).Where(s => s != null).ToList();
        Assert.Contains("class Box<T> : BoxBase<T>", snippets);
        Assert.Contains(snippets, s => s!.Contains("class BoxBase<T>", StringComparison.Ordinal));
        Assert.DoesNotContain("class Box : BoxBase", snippets);
        Assert.Equal(GenericSource.Replace("\r\n", "\n"), Normalize(await File.ReadAllTextAsync(workspace.SourcePath)));
    }

    [SkippableFact]
    public async Task ExtractBaseClass_NonGenericType_Unchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await Extract(workspace, "Gadget", "GadgetBase", members: ["Size"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class GadgetBase", after, StringComparison.Ordinal);
        Assert.DoesNotContain("GadgetBase<", after, StringComparison.Ordinal);
        Assert.Contains(": GadgetBase", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_AllFiles_IncludesGenericTypes()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.SourcePath,
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var boxBasePath = Path.Combine(Path.GetDirectoryName(workspace.SourcePath)!, "BoxBase`1.cs");
        Assert.True(File.Exists(boxBasePath), "BoxBase`1.cs was not created");
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(workspace.SourcePath)!, "BoxBase.cs")));
        var baseText = Normalize(await File.ReadAllTextAsync(boxBasePath));
        var sourceText = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class BoxBase<T>", baseText, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T>", sourceText, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static Task<RoslynMcp.Contracts.Models.RefactoringResult> Extract(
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

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractBaseGeneric_" + Guid.NewGuid().ToString("N"));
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
