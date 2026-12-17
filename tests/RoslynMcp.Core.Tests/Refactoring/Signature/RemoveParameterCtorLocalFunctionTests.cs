using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3578: remove_parameter looked up only
/// <c>MethodDeclarationSyntax</c>, so constructors and local functions
/// returned 2006 MethodNotFound.
/// </summary>
public class RemoveParameterCtorLocalFunctionTests
{
    private const string ConstructorSource = """
        public class C
        {
            public C(int unused, int used)
            {
                System.Console.WriteLine(used);
            }

            public static C Make() => new C(1, 2);
        }
        """;

    private const string LocalFunctionSource = """
        public class C
        {
            public void Outer()
            {
                void Inner(int unused, int used)
                {
                    System.Console.WriteLine(used);
                }

                Inner(1, 2);
            }
        }
        """;

    private const string ConstructorInitializerSource = """
        public class C
        {
            public C(int unused, int used)
            {
                System.Console.WriteLine(used);
            }

            public C(string label) : this(0, label.Length)
            {
            }
        }
        """;

    private const string OrdinaryMethodSource = """
        public class C
        {
            public void M(int unused, int used)
            {
                System.Console.WriteLine(used);
            }

            public void Run() => M(1, 2);
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_Constructor_RemovesUnusedParameterAndCallSiteArgument()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstructorSource);
        var result = await Remove(workspace, "C", "unused");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public C(int used)", after, StringComparison.Ordinal);
        Assert.Contains("new C(2)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int unused", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_LocalFunction_RemovesUnusedParameterAndCallSiteArgument()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LocalFunctionSource);
        var result = await Remove(workspace, "Inner", "unused");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Inner(int used)", after, StringComparison.Ordinal);
        Assert.Contains("Inner(2)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int unused", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_ConstructorInitializer_UpdatesThisCall()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstructorInitializerSource);
        var result = await Remove(workspace, "C", "unused", line: 3);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public C(int used)", after, StringComparison.Ordinal);
        Assert.Contains(": this(label.Length)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_Constructor_Preview_DoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstructorSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Remove(workspace, "C", "unused", preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_OrdinaryMethod_StillRemoves()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinaryMethodSource);
        var result = await Remove(workspace, "M", "unused");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void M(int used)", after, StringComparison.Ordinal);
        Assert.Contains("M(2)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RemoveParameter_MissingName_StillReturnsMethodNotFound()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinaryMethodSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "Missing", "unused"));

        Assert.Equal(ErrorCodes.MethodNotFound, ex.ErrorCode);
    }

    private static Task<RefactoringResult> Remove(
        TempWorkspace workspace, string method, string parameter, bool preview = false, int? line = null) =>
        new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = method,
            ParameterName = parameter,
            Force = true,
            Preview = preview,
            Line = line
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRemoveParamHost_" + Guid.NewGuid().ToString("N"));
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

        public async Task<IReadOnlyList<string>> GetErrorDiagnosticsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(SourcePath));
            var compilation = await document.WithText(text).Project.GetCompilationAsync();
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
