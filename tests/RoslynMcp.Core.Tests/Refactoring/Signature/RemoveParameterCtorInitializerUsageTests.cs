using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3652: a constructor parameter used only in
/// <c>: base(...)</c> / <c>: this(...)</c> was not counted as used.
/// </summary>
public class RemoveParameterCtorInitializerUsageTests
{
    private const string BaseSource = """
        public class Base
        {
            public Base(int x) { }
        }

        public class Derived : Base
        {
            public Derived(int x, int y) : base(x)
            {
                _ = y;
            }
        }
        """;

    private const string ThisSource = """
        public class Worker
        {
            public Worker(int x) { }

            public Worker(int x, int y) : this(x)
            {
                _ = y;
            }
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_CtorParamUsedOnlyInBaseInitializer_RefusesAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(BaseSource, "RoslynMcpRemoveParamBaseInit_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Derived",
                ParameterName = "x",
                Force = false
            }));

        Assert.Equal(ErrorCodes.ParameterUsedInBody, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_CtorParamUsedOnlyInThisInitializer_RefusesAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ThisSource, "RoslynMcpRemoveParamThisInit_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Worker",
                ParameterName = "x",
                Line = LineOf(ThisSource, "public Worker(int x, int y)"),
                Force = false
            }));

        Assert.Equal(ErrorCodes.ParameterUsedInBody, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_UnusedCtorParameter_StillRemoves()
    {
        const string source = """
            public class Base
            {
                public Base() { }
            }

            public class Derived : Base
            {
                public Derived(int unused, int y) : base()
                {
                    _ = y;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpRemoveParamUnusedCtor_");
        var result = await new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Derived",
            ParameterName = "unused",
            Force = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public Derived(int y) : base()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("int unused", after, StringComparison.Ordinal);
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
