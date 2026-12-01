using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3481: generate_constructor assigned members
/// declared under #if from a constructor that sits outside the directive
/// (CS0117 / CS1061 in other configurations).
/// </summary>
public class GenerateConstructorConditionalMemberTests
{
    private const string IfFieldSource = """
        public class C
        {
        #if NET9_0
            public int extra;
        #endif
            public int x;
        }
        """;

    private const string IfEventStructSource = """
        using System;

        public struct Cell
        {
            public int x;
        #if NET9_0
            public event Action D;
        #endif
        }
        """;

    private const string OrdinarySource = """
        public class C
        {
            public int x;
            public int y;
        }
        """;

    private const string IfWrappedClassSource = """
        #if FOO
        public class C
        {
            public int x;
            public int y;
        }
        #endif
        """;

    private const string IfLeftoverWithInitializerSource = """
        using System;

        public struct Cell
        {
            public int x;
            public int y = 1;
        #if NET9_0
            public event Action D;
        #endif
        }
        """;

    private const string IfLeftoverWithParameterlessCtorSource = """
        using System;

        public struct Cell
        {
            public Cell() { }
            public int x;
        #if NET9_0
            public event Action D;
        #endif
        }
        """;

    private const string ExpectedIfFieldMessage =
        "Cannot generate a constructor that assigns 'extra' because it is declared under a preprocessor directive; the assignment would sit outside the directive (CS0117 / CS1061).";

    private const string ExpectedIfLeftoverMessage =
        "Cannot generate a constructor that assigns 'D' because it is declared under a preprocessor directive; the assignment would sit outside the directive (CS0117 / CS1061).";

    [SkippableFact]
    public async Task GenerateConstructor_IfField_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfFieldSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Generate(workspace, "C"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(ExpectedIfFieldMessage, ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task GenerateConstructor_IfEventOnStruct_UsesThisInitializer()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfEventStructSource, langVersion: "10");
        var result = await Generate(workspace, "Cell");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public Cell(int x)", after, StringComparison.Ordinal);
        Assert.Contains(": this()", after, StringComparison.Ordinal);
        Assert.Contains("this.x = x", after, StringComparison.Ordinal);
        Assert.DoesNotContain("this.D", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateConstructor_IfLeftoverOnStructWithInitializer_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            IfLeftoverWithInitializerSource, langVersion: "10");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Generate(workspace, "Cell"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(ExpectedIfLeftoverMessage, ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task GenerateConstructor_IfLeftoverOnStructWithParameterlessCtor_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            IfLeftoverWithParameterlessCtorSource, langVersion: "10");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Generate(workspace, "Cell"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(ExpectedIfLeftoverMessage, ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task GenerateConstructor_IfField_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfFieldSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Generate(workspace, "C", preview: true));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(ExpectedIfFieldMessage, ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task GenerateConstructor_OrdinaryFields_StillGenerates()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinarySource);
        var result = await Generate(workspace, "C");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public C(int x, int y)", after, StringComparison.Ordinal);
        Assert.Contains("this.x = x", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateConstructor_ClassWrappedInIfDef_StillGenerates()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfWrappedClassSource);
        var result = await Generate(workspace, "C");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public C(int x, int y)", after, StringComparison.Ordinal);
        Assert.Contains("this.x = x", after, StringComparison.Ordinal);
        Assert.Contains("this.y = y", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateConstructor_ClassWrappedInIfDef_AllFiles_StillGenerates()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfWrappedClassSource);
        var result = await new GenerateConstructorOperation(workspace.Context).ExecuteAsync(
            new GenerateConstructorParams
            {
                AllFiles = true,
                SourceFile = workspace.SourcePath
            });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public C(int x, int y)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateConstructor_IfField_AllFiles_SkipsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfFieldSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await new GenerateConstructorOperation(workspace.Context).ExecuteAsync(
            new GenerateConstructorParams
            {
                AllFiles = true,
                SourceFile = workspace.SourcePath
            });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static Task<RefactoringResult> Generate(
        TempWorkspace workspace, string type, bool preview = false) =>
        new GenerateConstructorOperation(workspace.Context).ExecuteAsync(new GenerateConstructorParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = type,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string langVersion = "latest")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpGenCtorIfDef_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>{langVersion}</LangVersion>
                    <DefineConstants>$(DefineConstants);FOO</DefineConstants>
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
