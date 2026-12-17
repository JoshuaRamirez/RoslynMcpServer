using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3650: inlining a method whose body passes a
/// parameter as a named argument (<c>Other(x: x)</c>) threw 4003.
/// NameColon labels are not parameter uses, so a side-effecting
/// argument used only as a label is refused, and <c>Other(x: x)</c>
/// at <c>Use(Get())</c> inlines to <c>Other(x: Get())</c>.
/// </summary>
public class InlineMethodNamedArgumentLabelTests
{
    [SkippableFact]
    public async Task InlineMethod_NamedArgumentLabel_IsPreserved()
    {
        const string source = """
            public class Worker
            {
                public int Use(int x) => Other(x: x);
                public int Other(int x) => x + 1;
                public int Run() => Use(3);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNamedArg_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Use"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => Other(x: 3);", UseLine(after));
        Assert.DoesNotContain("Other(3: 3)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_PositionalArgument_StillSubstitutesValue()
    {
        const string source = """
            public class Worker
            {
                public int Use(int x) => Other(x);
                public int Other(int x) => x + 1;
                public int Run() => Use(3);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlinePositionalArg_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Use"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => Other(3);", UseLine(after));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_NamedArgumentLabelOnly_SideEffectingArgument_Throws()
    {
        const string source = """
            public class Worker
            {
                public static int Get() => 1;
                public int Use(int x) => Other(x: 1);
                public int Other(int x) => x + 1;
                public int Run() => Use(Get());
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNamedArgUnused_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Use"
            }));

        Assert.Equal(ErrorCodes.CannotInlineSideEffects, ex.ErrorCode);
        Assert.Equal(
            "Cannot inline method 'Use': argument for 'x' has side effects and is not used exactly once.",
            ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_NamedArgumentLabelAndValue_SubstitutesSideEffectingArgument()
    {
        const string source = """
            public class Worker
            {
                public static int Get() => 1;
                public int Use(int x) => Other(x: x);
                public int Other(int x) => x + 1;
                public int Run() => Use(Get());
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNamedArgOnce_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Use"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => Other(x: Get());", UseLine(after));
        Assert.DoesNotContain("Other(Get(): Get())", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string UseLine(string after) =>
        after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Contains(" Use(", StringComparison.Ordinal)
                || line.Contains(" Run(", StringComparison.Ordinal))!;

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
