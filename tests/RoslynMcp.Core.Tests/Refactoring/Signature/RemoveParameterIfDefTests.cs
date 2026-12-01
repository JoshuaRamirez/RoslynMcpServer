using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3577: remove_parameter left preprocessor
/// directives mid-line (CS1040 / CS1028) when rewriting a parameter
/// list or call-site argument list. The gate covers any directive
/// trivia, plus related override / implementation declarations.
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

    private const string RegionBetweenParameters = """
        public class C
        {
            public void M(int first,
        #region unused
                int last)
        #endregion
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    private const string PragmaBetweenParameters = """
        public class C
        {
            public void M(int first,
        #pragma warning disable IDE0060
                int last)
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    private const string NullableBetweenParameters = """
        public class C
        {
            public void M(int first,
        #nullable disable
                int last)
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    private const string OverrideWithIf = """
        public class Base
        {
            public virtual void M(int first, int last)
            {
                System.Console.WriteLine(last);
            }
        }

        public class Derived : Base
        {
            public override void M(int first,
        #if true
                int last
        #endif
                )
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    private const string CallSiteWithIf = """
        public class C
        {
            public void M(int first, int last)
            {
                System.Console.WriteLine(last);
            }

            public void Run()
            {
                M(1,
        #if true
                    2
        #endif
                    );
            }
        }
        """;

    [SkippableTheory]
    [InlineData(nameof(RegionBetweenParameters), RegionBetweenParameters)]
    [InlineData(nameof(PragmaBetweenParameters), PragmaBetweenParameters)]
    [InlineData(nameof(NullableBetweenParameters), NullableBetweenParameters)]
    public async Task RemoveParameter_NonIfDirectiveInTargetList_ThrowsCompilationError(string name, string source)
    {
        _ = name;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "M", "first"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("preprocessor", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_OverrideParameterListHasIf_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OverrideWithIf);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "M", "first", line: FindLine(OverrideWithIf, "public virtual void M")));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("preprocessor", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_CallSiteArgumentListHasIf_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CallSiteWithIf);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "M", "first"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("preprocessor", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string CtorIfBetweenParameters = """
        public class C
        {
            public C(int first,
        #if EXTRA
                int mid,
        #endif
                int last)
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    private const string CtorRegionBetweenParameters = """
        public class C
        {
            public C(int first,
        #region unused
                int last)
        #endregion
            {
                System.Console.WriteLine(last);
            }
        }
        """;

    private const string LocalFunctionIfBetweenParameters = """
        public class C
        {
            public void Host()
            {
                void Inner(int first,
        #if EXTRA
                    int mid,
        #endif
                    int last)
                {
                    System.Console.WriteLine(last);
                }

                Inner(1, 2);
            }
        }
        """;

    private const string LocalFunctionRegionBetweenParameters = """
        public class C
        {
            public void Host()
            {
                void Inner(int first,
        #region unused
                    int last)
        #endregion
                {
                    System.Console.WriteLine(last);
                }

                Inner(1, 2);
            }
        }
        """;

    private const string CtorInitializerAndCreationIf = """
        public class C
        {
            public C(int first, int last)
            {
                System.Console.WriteLine(last);
            }

            public C(bool marker) : this(1,
        #if true
                2
        #endif
                )
            {
            }

            public static C Make() => new C(1,
        #if true
                2
        #endif
                );
        }
        """;

    [SkippableTheory]
    [InlineData(nameof(CtorIfBetweenParameters), CtorIfBetweenParameters, "C")]
    [InlineData(nameof(CtorRegionBetweenParameters), CtorRegionBetweenParameters, "C")]
    [InlineData(nameof(LocalFunctionIfBetweenParameters), LocalFunctionIfBetweenParameters, "Inner")]
    [InlineData(nameof(LocalFunctionRegionBetweenParameters), LocalFunctionRegionBetweenParameters, "Inner")]
    public async Task RemoveParameter_DirectiveInCtorOrLocalFunctionParameterList_ThrowsCompilationError(
        string name, string source, string method)
    {
        _ = name;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, method, "first"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("preprocessor", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RemoveParameter_CtorInitializerAndObjectCreationIf_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CtorInitializerAndCreationIf);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Remove(workspace, "C", "first", line: FindLine(CtorInitializerAndCreationIf, "public C(int first, int last)")));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("preprocessor", ex.Message, StringComparison.OrdinalIgnoreCase);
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
        TempWorkspace workspace, string method, string parameter, bool preview = false, bool force = true, int? line = null) =>
        new RemoveParameterOperation(workspace.Context).ExecuteAsync(new RemoveParameterParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = method,
            ParameterName = parameter,
            Force = force,
            Preview = preview,
            Line = line
        });

    private static int FindLine(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");
        var line = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
                line++;
        }
        return line;
    }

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
