using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2358: rename_symbol with a line and no column
/// used column 1, so a field such as <c>private int count</c> was 2003
/// and <c>Color Color = Color.Green;</c> silently renamed the enum.
/// </summary>
public class RenameSymbolLineWithoutColumnTests
{
    private const string FieldSource = """
        public class Counter
        {
            private int count = 3;
            public int Read() => count;
        }
        """;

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
    public async Task RenameSymbol_LineWithoutColumn_RenamesFieldOnThatLine()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FieldSource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "count",
            NewName = "total",
            Line = LineOf(FieldSource, "private int count")
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("private int total = 3;", after, StringComparison.Ordinal);
        Assert.Contains("public int Read() => total;", after, StringComparison.Ordinal);
        Assert.DoesNotContain("count", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_ColorLocalLineWithoutColumn_IsAmbiguousAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ColorSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Color",
                NewName = "shade",
                Line = LineOf(ColorSource, "Color Color = Color.Green;")
            }));

        Assert.Equal(ErrorCodes.SymbolAmbiguous, ex.ErrorCode);
        Assert.Contains("column", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_ColorLocalWithColumn_RenamesLocalOnly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ColorSource);
        var lineText = ColorSource.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .First(l => l.Contains("Color Color = Color.Green;", StringComparison.Ordinal));
        // The local is the second "Color" on the line.
        var localColumn = lineText.IndexOf("Color =", StringComparison.Ordinal) + 1;

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Color",
            NewName = "shade",
            Line = LineOf(ColorSource, "Color Color = Color.Green;"),
            Column = localColumn
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("Color shade = Color.Green;", after, StringComparison.Ordinal);
        Assert.Contains("return shade.ToString();", after, StringComparison.Ordinal);
        Assert.Contains("public enum Color", after, StringComparison.Ordinal);
        Assert.DoesNotContain("enum shade", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_UniqueNameWithoutLine_StillRenames()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FieldSource);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "count",
            NewName = "total"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("private int total = 3;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_LineWithoutColumn_DoesNotTreatContainingTypeAsMatch()
    {
        const string source = """
            public class count
            {
                private int count = 3;
                public int Read() => count;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "count",
            NewName = "total",
            Line = LineOf(source, "private int count")
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public class count", after, StringComparison.Ordinal);
        Assert.Contains("private int total = 3;", after, StringComparison.Ordinal);
        Assert.Contains("public int Read() => total;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_LineWithoutColumn_DoesNotTreatContainingMethodAsMatch()
    {
        const string source = """
            public class C
            {
                public int count()
                {
                    int count = 3;
                    return count;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "count",
            NewName = "total",
            Line = LineOf(source, "int count = 3;")
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public int count()", after, StringComparison.Ordinal);
        Assert.Contains("int total = 3;", after, StringComparison.Ordinal);
        Assert.Contains("return total;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task RenameSymbol_LineWithoutColumn_NoMatch_IsNotFoundAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FieldSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "count",
                NewName = "total",
                Line = LineOf(FieldSource, "public class Counter")
            }));

        Assert.Equal(ErrorCodes.SymbolNotFound, ex.ErrorCode);
        Assert.Contains("count", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static int LineOf(string source, string needle)
    {
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains(needle, StringComparison.Ordinal))
                return i + 1;
        }

        throw new InvalidOperationException($"Needle '{needle}' not found.");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRenameLineCol_" + Guid.NewGuid().ToString("N"));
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
