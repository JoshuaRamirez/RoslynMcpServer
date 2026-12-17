using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Generate;

/// <summary>
/// Regression tests for #2686: generate_method_stub inferred a method type parameter list
/// (<c>T</c>, <c>T2</c>, ...) and parameter names from the call-site arguments independently, so
/// <c>Go&lt;string&gt;(T)</c> produced <c>private int Go&lt;T&gt;(int T)</c>, which fails with CS0412.
/// </summary>
public class GenerateMethodStubTypeParameterNameCollisionTests
{
    private static string Source(string call, string locals) => $$"""
        namespace App;

        public class Widget
        {
            public int Report()
            {
        {{locals}}
                int n = {{call}};
                return n;
            }
        }
        """;

    [SkippableTheory]
    [InlineData("Go<string>(T)", "        int T = 5;", "private int Go<T>(int T2)", false)]
    [InlineData("Go<string>(T: 5)", "", "private int Go<T>(int T2)", false)]
    [InlineData("Go<string>(T)", "        int T = 5;", "private int Go<T>(int T2)", true)]
    [InlineData("Go<string, int>(1, T2)", "        int T2 = 5;", "private int Go<T, T2>(int arg1, int T22)", false)]
    public async Task InferredParameterNamedLikeTypeParameter_IsRenamed(string call, string locals, string expectedSignature, bool preview)
    {
        var source = Source(call, locals);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var (line, column) = Position(source, "Go<");

        var result = await new GenerateMethodStubOperation(workspace.Context).ExecuteAsync(new GenerateMethodStubParams
        {
            SourceFile = workspace.SourcePath,
            Line = line,
            Column = column,
            ThrowNotImplemented = false,
            Preview = preview
        });

        Assert.True(result.Success, result.Error?.Message);
        if (preview)
        {
            var snippet = string.Join("\n", (result.PendingChanges ?? []).Select(c => c.AfterSnippet));
            Assert.Contains(expectedSignature, snippet, StringComparison.Ordinal);
            Assert.Equal(source, await File.ReadAllTextAsync(workspace.SourcePath));
            return;
        }

        var updated = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains(expectedSignature, updated, StringComparison.Ordinal);
        Assert.DoesNotContain("CS0412", string.Join("\n", await ErrorsAsync(workspace)), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task NonCollidingArgumentName_IsKept()
    {
        var source = Source("Go<string>(amount)", "        int amount = 5;");
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var (line, column) = Position(source, "Go<");

        var result = await new GenerateMethodStubOperation(workspace.Context).ExecuteAsync(new GenerateMethodStubParams
        {
            SourceFile = workspace.SourcePath,
            Line = line,
            Column = column,
            ThrowNotImplemented = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var updated = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("private int Go<T>(int amount)", updated, StringComparison.Ordinal);
    }

    private static (int Line, int Column) Position(string source, string token)
    {
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var c = lines[i].IndexOf(token, StringComparison.Ordinal);
            if (c >= 0 && lines[i].Contains("int n =", StringComparison.Ordinal))
                return (i + 1, c + 1);
        }

        throw new InvalidOperationException("token not found");
    }

    private static async Task<List<string>> ErrorsAsync(TempWorkspace workspace)
    {
        var project = workspace.Context.Solution.Projects.Single();
        var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(workspace.SourcePath));
        var doc = project.Documents.Single(d => d.FilePath == workspace.SourcePath);
        var compilation = await doc.Project.Solution.WithDocumentText(doc.Id, text).Projects.Single().GetCompilationAsync();
        return compilation!.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToList();
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string ProjectPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public string PathFor(string fileName) => Path.Combine(DirectoryPath, fileName);

        public static Task<TempWorkspace> CreateAsync(string source, string fileName = "Types.cs") =>
            CreateAsync((fileName, source));

        public static async Task<TempWorkspace> CreateAsync(params (string FileName, string Source)[] files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpGenerateMethodStub_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <DefineConstants>$(DefineConstants);DEBUG</DefineConstants>
                  </PropertyGroup>
                </Project>
                """);

            string? sourcePath = null;
            foreach (var (fileName, source) in files)
            {
                var path = Path.Combine(directory, fileName);
                await File.WriteAllTextAsync(path, source);
                sourcePath ??= path;
            }

            sourcePath ??= Path.Combine(directory, "Types.cs");

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = projectPath,
                    SourcePath = sourcePath,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore locked temp files
                }
            });
        }
    }

}
