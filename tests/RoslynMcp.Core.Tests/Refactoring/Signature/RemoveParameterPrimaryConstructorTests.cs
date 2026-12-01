using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3607: remove_parameter did not treat a
/// <c>TypeDeclarationSyntax.ParameterList</c> as a host, so
/// <c>public class C(int x, int y)</c> returned 2006 MethodNotFound.
/// </summary>
public class RemoveParameterPrimaryConstructorTests
{
    private const string UnusedSource = """
        public class C(int x, int unused)
        {
            public int X => x;
            public static C Make() => new C(1, 2);
        }
        """;

    private const string UsedSource = """
        public class C(int x, int y)
        {
            public int Sum => x + y;
        }
        """;

    [Fact]
    public void FindParameterHost_PrimaryConstructor_MatchesTypeName()
    {
        var root = CSharpSyntaxTree.ParseText(UnusedSource).GetRoot();
        var found = RemoveParameterOperation.FindParameterHostDeclaration(root, "C", line: null, column: null);

        var type = Assert.IsAssignableFrom<Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax>(found);
        Assert.NotNull(type.ParameterList);
        Assert.Equal(2, type.ParameterList.Parameters.Count);
    }

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_RemovesUnusedParameterAndCallSiteArgument()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnusedSource);
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "C",
            ParameterName = "unused"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public class C(int x)", after, StringComparison.Ordinal);
        Assert.Contains("new C(1)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("unused", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_UsedParameter_RefusesWithoutForce()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UsedSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "C",
                ParameterName = "y"
            }));

        Assert.Equal(ErrorCodes.ParameterUsedInBody, ex.ErrorCode);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public class C(int x, int y)", after, StringComparison.Ordinal);
    }

    private const string DerivedBaseSource = """
        public class B(int x, int unused)
        {
            public int X => x;
        }

        public class D(int a, int b) : B(a, b)
        {
        }

        public static class Make
        {
            public static B Create() => new B(1, 2);
            public static D Derived() => new D(3, 4);
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_DerivedBaseCall_RewritesArguments()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedBaseSource);
        var result = await Remove(workspace, "B", "unused");

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class B(int x)", after, StringComparison.Ordinal);
        Assert.Contains("public class D(int a, int b) : B(a)", after, StringComparison.Ordinal);
        Assert.Contains("new B(1)", after, StringComparison.Ordinal);
        Assert.Contains("new D(3, 4)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int unused", after, StringComparison.Ordinal);
        Assert.DoesNotContain(": B(a, b)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string NamedArgumentSource = """
        public class C(int x, int unused)
        {
            public int X => x;
            public static C Pos() => new C(x: 1, unused: 2);
            public C(string label) : this(x: label.Length, unused: 0) { }
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_NamedArgumentsAreCallSitesNotCaptures()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamedArgumentSource);
        var result = await Remove(workspace, "C", "unused", line: 1);

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class C(int x)", after, StringComparison.Ordinal);
        Assert.Contains("new C(x: 1)", after, StringComparison.Ordinal);
        Assert.Contains(": this(x: label.Length)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("unused", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string PartialPartA = """
        public partial class C(int x, int unused)
        {
        }
        """;

    private const string PartialPartB = """
        public partial class C
        {
            public int U => unused;
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_CaptureInOtherPartial_RefusesWithoutForce()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("C.PartA.cs", PartialPartA),
            ("C.PartB.cs", PartialPartB));
        var beforeA = await File.ReadAllTextAsync(workspace.PathFor("C.PartA.cs"));
        var beforeB = await File.ReadAllTextAsync(workspace.PathFor("C.PartB.cs"));
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "C", "unused", sourceFile: workspace.PathFor("C.PartA.cs")));

        Assert.Equal(ErrorCodes.ParameterUsedInBody, ex.ErrorCode);
        Assert.Equal(beforeA, await File.ReadAllTextAsync(workspace.PathFor("C.PartA.cs")));
        Assert.Equal(beforeB, await File.ReadAllTextAsync(workspace.PathFor("C.PartB.cs")));
    }

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_CaptureInOtherPartial_ForceReplacesUse()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("C.PartA.cs", PartialPartA),
            ("C.PartB.cs", PartialPartB));
        var result = await Remove(workspace, "C", "unused", force: true, sourceFile: workspace.PathFor("C.PartA.cs"));

        Assert.True(result.Success, result.Error?.Message);
        var afterA = Normalize(await File.ReadAllTextAsync(workspace.PathFor("C.PartA.cs")));
        var afterB = Normalize(await File.ReadAllTextAsync(workspace.PathFor("C.PartB.cs")));
        Assert.Contains("public partial class C(int x)", afterA, StringComparison.Ordinal);
        Assert.DoesNotContain("unused", afterA, StringComparison.Ordinal);
        Assert.Contains("public int U => default(int)", afterB, StringComparison.Ordinal);
        Assert.DoesNotContain("=> unused", afterB, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private const string RecordSource = """
        public record C(int x, int unused);

        public static class Make
        {
            public static C Create() => new C(1, 2);
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_PrimaryConstructor_Record_RemovesUnusedParameter()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RecordSource);
        var result = await Remove(workspace, "C", "unused");

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public record C(int x);", after, StringComparison.Ordinal);
        Assert.Contains("new C(1)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("unused", after, StringComparison.Ordinal);
        Assert.DoesNotContain("new C(1, 2)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static Task<RefactoringResult> Remove(
        TempWorkspace workspace,
        string methodName,
        string parameterName,
        int? line = null,
        bool force = false,
        string? sourceFile = null) =>
        new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = sourceFile ?? workspace.SourcePath,
            MethodName = methodName,
            ParameterName = parameterName,
            Line = line,
            Force = force
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static Task<TempWorkspace> CreateAsync(string source) =>
            CreateAsync(("Program.cs", source));

        public string PathFor(string fileName) => Path.Combine(DirectoryPath, fileName);

        public static async Task<TempWorkspace> CreateAsync(params (string FileName, string Source)[] files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRemoveParamPrimary_" + Guid.NewGuid().ToString("N"));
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
            foreach (var (fileName, source) in files)
                await File.WriteAllTextAsync(Path.Combine(directory, fileName), source);

            var sourcePath = Path.Combine(directory, files[0].FileName);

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

        public Task<IReadOnlyList<string>> GetErrorDiagnosticsAsync() =>
            GetProjectErrorDiagnosticsAsync();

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
