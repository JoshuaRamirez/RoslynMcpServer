using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1395: extract_interface omitted the source
/// type's type parameters, so <c>interface IBox { T Value; }</c> and
/// <c>class Box&lt;T&gt; : IBox</c> failed with CS0246 / CS0738.
/// </summary>
public class ExtractInterfaceGenericTypeParametersTests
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
    public async Task ExtractInterface_GenericType_CopiesTypeParametersAndBaseListArguments()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource, "RoslynMcpExtractIfaceGeneric_");
        var result = await Extract(workspace, "Box", "IBox", members: ["Value"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public interface IBox<T>", after, StringComparison.Ordinal);
        Assert.Contains("T Value", after, StringComparison.Ordinal);
        Assert.Contains(": IBox<T>", after, StringComparison.Ordinal);
        Assert.DoesNotContain("interface IBox\n", after, StringComparison.Ordinal);
        Assert.DoesNotContain(": IBox\n", after, StringComparison.Ordinal);
        Assert.DoesNotContain(":IBox{", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_GenericTypeWithConstraints_CopiesWhereClauses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource, "RoslynMcpExtractIfaceGenericWhere_");
        var result = await Extract(workspace, "Pair", "IPair", members: ["Left", "Right"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public interface IPair<T, U>", after, StringComparison.Ordinal);
        Assert.Contains("where T : new()", after, StringComparison.Ordinal);
        Assert.Contains(": IPair<T, U>", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_GenericType_SeparateFile_CopiesTypeParameters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource, "RoslynMcpExtractIfaceGenericSep_");
        var target = Path.Combine(Path.GetDirectoryName(workspace.SourcePath)!, "IBox.cs");
        var result = await Extract(workspace, "Box", "IBox", members: ["Value"], separateFile: true, targetFile: target);

        Assert.True(result.Success, result.Error?.Message);
        var interfaceText = await File.ReadAllTextAsync(target);
        var sourceText = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public interface IBox<T>", interfaceText, StringComparison.Ordinal);
        Assert.Contains("T Value", interfaceText, StringComparison.Ordinal);
        Assert.Contains(": IBox<T>", sourceText, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync(target));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_NonGenericType_Unchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource, "RoslynMcpExtractIfaceNonGeneric_");
        var result = await Extract(workspace, "Gadget", "IGadget", members: ["Size"]);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public interface IGadget", after, StringComparison.Ordinal);
        Assert.DoesNotContain("IGadget<", after, StringComparison.Ordinal);
        Assert.Contains(": IGadget", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Extract(
        TempWorkspace workspace,
        string typeName,
        string interfaceName,
        string[] members,
        bool separateFile = false,
        string? targetFile = null) =>
        new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            InterfaceName = interfaceName,
            Members = members,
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

        public async Task<IReadOnlyList<string>> GetErrorDiagnosticsAsync(string? path = null)
        {
            var documentPath = path ?? SourcePath;
            var document = Context.GetDocumentByPath(documentPath);
            if (document == null && path != null)
            {
                // The workspace may not yet include a file created on disk
                // after the last apply; compile from the updated source project.
                var project = Context.GetDocumentByPath(SourcePath)!.Project;
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(documentPath));
                var compilation = await project.GetCompilationAsync();
                Assert.NotNull(compilation);
                return compilation.GetDiagnostics()
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => d.ToString())
                    .ToList();
            }

            Assert.NotNull(document);
            var sourceText = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(documentPath));
            var compiled = await document.WithText(sourceText).Project.GetCompilationAsync();
            Assert.NotNull(compiled);
            return compiled.GetDiagnostics()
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
