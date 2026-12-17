using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #2972: introduce_parameter single-site climbed past a
/// local function to the outer method and promoted onto that method (static
/// local function → CS8421; non-static → silent wrong API). allFiles already
/// skips this shape.
/// </summary>
public class IntroduceParameterLocalFunctionTests
{
    private const string StaticInnerSource = """
        using System;

        public static class Program
        {
            static void Outer()
            {
                static void Inner()
                {
                    int factor = 2;
                    Console.WriteLine(10 * factor);
                }

                Inner();
            }

            public static void Main() => Outer();
        }
        """;

    private const string InstanceInnerSource = """
        using System;

        public static class Program
        {
            static void Outer()
            {
                void Inner()
                {
                    int factor = 2;
                    Console.WriteLine(10 * factor);
                }

                Inner();
            }

            public static void Main() => Outer();
        }
        """;

    private const string OrdinarySource = """
        using System;

        public static class Program
        {
            static void Outer()
            {
                int factor = 2;
                Console.WriteLine(10 * factor);
            }

            public static void Main() => Outer();
        }
        """;

    [SkippableFact]
    public async Task SingleSite_LocalInStaticLocalFunction_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticInnerSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "factor", StaticInnerSource));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("local function", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LocalInStaticLocalFunction_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticInnerSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "factor", StaticInnerSource, preview: true));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LocalInNonStaticLocalFunction_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InstanceInnerSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "factor", InstanceInnerSource));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task AllFiles_SkipsLocalFunctionLocalsAndLeavesFileUnchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticInnerSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new IntroduceParameterOperation(workspace.Context).ExecuteAsync(new IntroduceParameterParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LocalInOrdinaryMethod_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinarySource);
        var result = await Promote(workspace, "factor", OrdinarySource);

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("static void Outer(", text, StringComparison.Ordinal);
        Assert.Contains("int factor", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int factor = 2;", text, StringComparison.Ordinal);
        Assert.Contains("Outer(2)", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Promote(
        TempWorkspace workspace, string variableName, string source, bool preview = false)
    {
        var line = source.Split('\n').Select((l, i) => (l, i))
            .First(p => p.l.Contains($"int {variableName} =", StringComparison.Ordinal)).i + 1;
        return new IntroduceParameterOperation(workspace.Context).ExecuteAsync(new IntroduceParameterParams
        {
            SourceFile = workspace.SourcePath,
            VariableName = variableName,
            Line = line,
            Preview = preview
        });
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpIntroParamLocalFn_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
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
