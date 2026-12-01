using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2366: convert_property glued
/// <c>#region</c> / <c>#if</c> / <c>#endregion</c> onto a code line
/// (CS1040 / CS1038) and dropped an end-of-line comment on the
/// auto-property initializer.
/// </summary>
public class ConvertPropertyDirectiveTriviaTests
{
    private const string RegionAutoSource = """
        public class Settings
        {
            #region Options
            public int Retries { get; set; } = 3; // how many attempts
            #endregion
        }
        """;

    private const string IfAutoSource = """
        public class Settings
        {
        #if true
            public int Retries { get; set; } = 3;
        #endif
        }
        """;

    private const string RegionFullSource = """
        public class Settings
        {
            #region Options
            private int _retries;
            public int Retries { get { return _retries; } set { _retries = value; } }
            #endregion
        }
        """;

    private const string ControlSource = """
        public class Settings
        {
            public int Retries { get; set; } = 3;
        }
        """;

    [SkippableFact]
    public async Task ToFullProperty_InsideRegion_KeepsDirectivesOnOwnLinesAndComment()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RegionAutoSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDirectivesAreOnTheirOwnLines(after);
        Assert.Contains("private int _retries = 3; // how many attempts", after, StringComparison.Ordinal);
        Assert.Contains("#region Options", after, StringComparison.Ordinal);
        Assert.Contains("#endregion", after, StringComparison.Ordinal);
        Assert.DoesNotContain("3;#region", after, StringComparison.Ordinal);
        Assert.DoesNotContain("}    #endregion", after, StringComparison.Ordinal);
        Assert.Contains("return _retries;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_InsideIf_KeepsDirectivesOnOwnLines()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IfAutoSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDirectivesAreOnTheirOwnLines(after);
        Assert.Contains("#if true", after, StringComparison.Ordinal);
        Assert.Contains("#endif", after, StringComparison.Ordinal);
        Assert.Contains("private int _retries = 3;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToAutoProperty_InsideRegion_KeepsDirectivesOnOwnLines()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RegionFullSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToAutoProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDirectivesAreOnTheirOwnLines(after);
        Assert.Contains("public int Retries { get; set; }", after, StringComparison.Ordinal);
        Assert.Contains("#region Options", after, StringComparison.Ordinal);
        Assert.Contains("#endregion", after, StringComparison.Ordinal);
        Assert.DoesNotContain("}    #endregion", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_AllFiles_InsideRegion_KeepsDirectivesOnOwnLines()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RegionAutoSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            AllFiles = true,
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDirectivesAreOnTheirOwnLines(after);
        Assert.Contains("private int _retries = 3; // how many attempts", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_NoDirectives_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ControlSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("private int _retries = 3;", after, StringComparison.Ordinal);
        Assert.Contains("return _retries;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static void AssertDirectivesAreOnTheirOwnLines(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.Contains('#', StringComparison.Ordinal) && trimmed.StartsWith('#'))
                continue;
            Assert.False(
                trimmed.Contains('#', StringComparison.Ordinal),
                $"directive is not the first non-whitespace on its line: {line}");
        }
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpConvertPropTrivia_" + Guid.NewGuid().ToString("N"));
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
