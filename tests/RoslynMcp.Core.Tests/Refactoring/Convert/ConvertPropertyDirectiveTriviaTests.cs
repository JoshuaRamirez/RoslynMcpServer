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

    private const string RegionAutoWithDocsSource = """
        public class Settings
        {
            #region Options
            /// <summary>How many attempts.</summary>
            // retries setting
            public int Retries { get; set; } = 3; // how many attempts
            #endregion
        }
        """;

    private const string CommentBetweenDirectivesSource = """
        public class Settings
        {
            #region Options
            // inside region
            #if true
            public int Retries { get; set; } = 3;
            #endif
            #endregion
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

    [SkippableFact]
    public async Task ToFullProperty_TrailingComment_IsNotDuplicated()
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
        Assert.Equal(
            "private int _retries = 3; // how many attempts",
            FieldLine(after));
        Assert.Equal(1, CountOccurrences(after, "// how many attempts"));
        Assert.DoesNotContain("// how many attempts", TextAfterFieldComment(after), StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_DocAndLineComments_StayOnTheProperty()
    {
        await using var workspace = await TempWorkspace.CreateAsync(RegionAutoWithDocsSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDirectivesAreOnTheirOwnLines(after);
        Assert.Equal(
            "private int _retries = 3; // how many attempts",
            FieldLine(after));
        Assert.Equal(1, CountOccurrences(after, "// how many attempts"));

        var lines = after.Split('\n').Select(l => l.Trim()).ToList();
        var region = lines.IndexOf("#region Options");
        var field = lines.IndexOf("private int _retries = 3; // how many attempts");
        var doc = lines.IndexOf("/// <summary>How many attempts.</summary>");
        var comment = lines.IndexOf("// retries setting");
        var property = lines.IndexOf("public int Retries");
        var endregion = lines.IndexOf("#endregion");
        Assert.True(region >= 0 && field == region + 1, after);
        Assert.True(doc == field + 1, after);
        Assert.True(comment == doc + 1, after);
        Assert.True(property == comment + 1, after);
        Assert.True(endregion > property, after);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_Preview_MatchesApplyTriviaAndWritesNothing()
    {
        await using var previewWorkspace = await TempWorkspace.CreateAsync(RegionAutoWithDocsSource);
        var before = await File.ReadAllTextAsync(previewWorkspace.SourcePath);
        var preview = await new ConvertPropertyOperation(previewWorkspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = previewWorkspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty",
            Preview = true
        });

        Assert.True(preview.Success, preview.Error?.Message);
        Assert.True(preview.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(previewWorkspace.SourcePath));
        Assert.NotNull(preview.PendingChanges);
        Assert.NotEmpty(preview.PendingChanges);
        var snippet = Normalize(preview.PendingChanges[0].AfterSnippet ?? "");

        await using var applyWorkspace = await TempWorkspace.CreateAsync(RegionAutoWithDocsSource);
        var apply = await new ConvertPropertyOperation(applyWorkspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = applyWorkspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty"
        });

        Assert.True(apply.Success, apply.Error?.Message);
        var applied = Normalize(await File.ReadAllTextAsync(applyWorkspace.SourcePath));
        Assert.Contains(snippet.Trim(), applied, StringComparison.Ordinal);
        Assert.Equal(
            "private int _retries = 3; // how many attempts",
            FieldLine(snippet));
        Assert.Equal(1, CountOccurrences(snippet, "// how many attempts"));
        AssertAppearsInOrder(
            snippet,
            "#region Options",
            "private int _retries",
            "/// <summary>How many attempts.</summary>",
            "public int Retries");
    }

    [SkippableFact]
    public async Task ToFullProperty_CommentBetweenDirectives_KeepsNewlineAndCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CommentBetweenDirectivesSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Retries",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDirectivesAreOnTheirOwnLines(after);
        Assert.DoesNotContain("// inside region    public int Retries", after, StringComparison.Ordinal);
        Assert.DoesNotContain("// inside region public int Retries", after, StringComparison.Ordinal);

        var lines = after.Split('\n').Select(l => l.Trim()).ToList();
        var region = lines.IndexOf("#region Options");
        var inside = lines.IndexOf("// inside region");
        var ifTrue = lines.IndexOf("#if true");
        var field = lines.IndexOf("private int _retries = 3;");
        var property = lines.IndexOf("public int Retries");
        var endif = lines.IndexOf("#endif");
        var endregion = lines.IndexOf("#endregion");
        Assert.True(region >= 0, after);
        Assert.True(inside >= 0, after);
        Assert.True(ifTrue >= 0, after);
        Assert.True(field >= 0, after);
        Assert.True(property >= 0, after);
        Assert.True(endif >= 0, after);
        Assert.True(endregion >= 0, after);
        Assert.Equal(region + 1, inside);
        Assert.Equal(inside + 1, ifTrue);
        Assert.Equal(ifTrue + 1, field);
        Assert.Equal(field + 1, property);
        Assert.True(endif > property, after);
        Assert.True(endregion == endif + 1, after);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static string FieldLine(string text) =>
        text.Split('\n')
            .Select(l => l.Trim())
            .First(l => l.StartsWith("private int _retries", StringComparison.Ordinal));

    private static string TextAfterFieldComment(string text)
    {
        const string needle = "private int _retries = 3; // how many attempts";
        var i = text.IndexOf(needle, StringComparison.Ordinal);
        return i < 0 ? text : text[(i + needle.Length)..];
    }

    private static void AssertAppearsInOrder(string text, params string[] needles)
    {
        var position = -1;
        foreach (var needle in needles)
        {
            var next = text.IndexOf(needle, StringComparison.Ordinal);
            Assert.True(next >= 0, $"missing '{needle}' in:\n{text}");
            Assert.True(next > position, $"'{needle}' is out of order in:\n{text}");
            position = next;
        }
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var start = 0;
        while (true)
        {
            var i = text.IndexOf(needle, start, StringComparison.Ordinal);
            if (i < 0)
                return count;
            count++;
            start = i + needle.Length;
        }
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
