using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Encapsulate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3425: encapsulate_field rewrote field-by-field
/// assignment of an unassigned struct local or out parameter into a
/// property setter (CS0165 / CS0269).
/// </summary>
public class EncapsulateFieldStructDefiniteAssignmentTests
{
    private const string UnassignedLocalSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Main()
            {
                Pt p;
                p.x = 3;
                p.y = 4;
                Console.WriteLine(p.x + p.y);
            }
        }
        """;

    private const string OutParameterSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Make(out Pt p)
            {
                p.x = 1;
                p.y = 2;
            }
        }
        """;

    private const string AssignedLocalSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Main()
            {
                Pt p = default;
                p.x = 3;
                p.y = 4;
                Console.WriteLine(p.x + p.y);
            }
        }
        """;

    [SkippableFact]
    public async Task EncapsulateField_UnassignedStructLocal_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnassignedLocalSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Encapsulate(workspace, "x"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("unassigned", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_OutParameter_ThrowsCompilationError()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OutParameterSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Encapsulate(workspace, "x"));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Contains("unassigned", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_UnassignedStructLocal_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnassignedLocalSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Encapsulate(workspace, "x", preview: true));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_AssignedStructLocal_StillEncapsulates()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AssignedLocalSource);
        var result = await Encapsulate(workspace, "x");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int X", after, StringComparison.Ordinal);
        Assert.Contains("p.X = 3", after, StringComparison.Ordinal);
        Assert.DoesNotContain("p.x = 3", after, StringComparison.Ordinal);
        // Do not require a clean compile of the rewritten file here: encapsulate_field
        // still emits `privateint` for a `public int` field (#1268). The assigned-local
        // case is the success path for #3425 (we rewrite p.x, we do not refuse).
    }

    private static Task<RefactoringResult> Encapsulate(
        TempWorkspace workspace, string field, bool preview = false) =>
        new EncapsulateFieldOperation(workspace.Context).ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = field,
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpEncapsulateStructDA_" + Guid.NewGuid().ToString("N"));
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
