using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3654: 2004 candidate lists showed
/// <c>Color | Color</c> with no kind or line:column.
/// </summary>
public class RenameSymbolAmbiguousCandidateDetailsTests
{
    private const string ColorSource = """
        public enum Color { Red, Green }

        public class Painter
        {
            public string Paint()
            {
                Color Color = Color.Green;
                return Color.ToString();
            }
        }
        """;

    private const string ClassSource = """
        public class @class { }

        public class Painter
        {
            public string Paint()
            {
                @class @class = new @class();
                return @class.ToString();
            }
        }
        """;

    [SkippableFact]
    public async Task RenameSymbol_LineWithoutColumn_CandidatesIncludeKindAndPosition()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ColorSource, "RoslynMcpRenameAmbiguousLine_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var line = LineOf(ColorSource, "Color Color = Color.Green;");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Color",
                NewName = "shade",
                Line = line
            }));

        Assert.Equal(ErrorCodes.SymbolAmbiguous, ex.ErrorCode);
        Assert.NotNull(ex.Details);
        var candidates = ((IEnumerable<object>)ex.Details!["candidates"]!).Select(c => c.ToString()!).ToList();
        Assert.Equal(["Enum Color @ 7:9", "Local Color @ 7:15"], candidates);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_NoLine_CandidatesIncludeKindAndPosition()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ColorSource, "RoslynMcpRenameAmbiguousFile_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Color",
                NewName = "shade"
            }));

        Assert.Equal(ErrorCodes.SymbolAmbiguous, ex.ErrorCode);
        Assert.NotNull(ex.Details);
        var candidates = ((IEnumerable<object>)ex.Details!["candidates"]!).Select(c => c.ToString()!).ToList();
        Assert.Equal(["Enum Color @ 1:13", "Local Color @ 7:15"], candidates);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_LineWithoutColumn_ReservedNameCandidatesUseAtEscape()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ClassSource, "RoslynMcpRenameAmbiguousClass_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var line = LineOf(ClassSource, "@class @class = new @class();");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "@class",
                NewName = "Widget",
                Line = line
            }));

        Assert.Equal(ErrorCodes.SymbolAmbiguous, ex.ErrorCode);
        Assert.NotNull(ex.Details);
        var candidates = ((IEnumerable<object>)ex.Details!["candidates"]!).Select(c => c.ToString()!).ToList();
        Assert.Equal(["Class @class @ 7:9", "Local @class @ 7:16"], candidates);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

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
