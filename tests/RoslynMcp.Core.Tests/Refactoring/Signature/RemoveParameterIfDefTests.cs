using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3577: remove_parameter of the first parameter
/// when a <c>#if</c> sits between parameters left the directive mid-line
/// after <c>(</c> (CS1040 / CS1028).
/// </summary>
public class RemoveParameterIfDefTests
{
    private const string IfBetweenParameters = """
        public class C
        {
            public void M(int first,
        #if EXTRA
                int mid,
        #endif
                int last)
            {
                System.Console.WriteLine(last);
            }

            public void Plain(int first, int last)
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    [SkippableFact]
    public async Task RemoveParameter_IfBetweenParameters_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfBetweenParameters);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "M", "first"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("preprocessor", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_IfBetweenParameters_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfBetweenParameters);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "M", "first", preview: true));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_OrdinaryParameterList_StillRemoves()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfBetweenParameters);
        var result = await Remove(workspace, "Plain", "first", force: true);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Plain(int last)", after, StringComparison.Ordinal);
        Assert.Contains("void M(int first,", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Remove(
        TempWorkspace workspace, string method, string parameter, bool preview = false, bool force = true) =>
        new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = method,
            ParameterName = parameter,
            Force = force,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRemoveParamIfDef_" + Guid.NewGuid().ToString("N"));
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
