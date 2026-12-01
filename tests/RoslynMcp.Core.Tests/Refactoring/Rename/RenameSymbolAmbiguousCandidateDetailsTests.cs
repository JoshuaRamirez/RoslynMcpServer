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

    [SkippableFact]
    public async Task RenameSymbol_LineWithoutColumn_CandidatesIncludeKindAndPosition()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ColorSource, "RoslynMcpRenameAmbiguousLine_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var line = LineOf(ColorSource, "Color Color = Color.Green;");
        var lineText = ColorSource.Replace("\r\n", "\n").Split('\n')
            .First(l => l.Contains("Color Color = Color.Green;", StringComparison.Ordinal));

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
        Assert.True(candidates.Count >= 2, string.Join(" | ", candidates));
        foreach (var candidate in candidates)
        {
            Assert.Matches(@"^(Enum|Local|NamedType|Class) Color @ \d+:\d+$", candidate);
            Assert.Contains($"@ {line}:", candidate, StringComparison.Ordinal);
        }

        Assert.Contains(candidates, c => c.StartsWith("Enum Color @", StringComparison.Ordinal)
            || c.StartsWith("NamedType Color @", StringComparison.Ordinal));
        Assert.Contains(candidates, c => c.StartsWith("Local Color @", StringComparison.Ordinal));
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        _ = lineText;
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
        Assert.True(candidates.Count >= 2, string.Join(" | ", candidates));
        foreach (var candidate in candidates)
            Assert.Matches(@"^(Enum|Local|NamedType|Class) Color @ \d+:\d+$", candidate);
        Assert.Contains(candidates, c => c.StartsWith("Enum Color @", StringComparison.Ordinal)
            || c.StartsWith("NamedType Color @", StringComparison.Ordinal));
        Assert.Contains(candidates, c => c.StartsWith("Local Color @", StringComparison.Ordinal));
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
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
