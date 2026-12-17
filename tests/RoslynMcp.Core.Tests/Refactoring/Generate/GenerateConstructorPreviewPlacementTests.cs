using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3628: generate_constructor preview skipped
/// <c>InsertConstructor</c> / <c>PlaceConstructorOutsideConditionals</c>
/// and emitted an unindented AfterSnippet at column 0.
/// </summary>
public class GenerateConstructorPreviewPlacementTests
{
    private const string LastFieldUnderIf = """
        public class Logger
        {
            private readonly string _name;
        #if DEBUG
            private readonly string _debugTag;
        #endif
        }
        """;

    private const string PlainSource = """
        public class Logger
        {
            private readonly string _name;
        }
        """;

    private static readonly string TabSource =
        "public class Logger\n{\n\tprivate readonly string _name;\n}\n";

    private const string TwoSpaceSource = """
        public class Logger
        {
          private readonly string _name;
        }
        """;

    private const string NestedSource = """
        public class Outer
        {
            public class Logger
            {
                private readonly string _name;
            }
        }
        """;

    [SkippableFact]
    public async Task Preview_LastFieldUnderIf_ShowsConstructorAfterEndifAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(LastFieldUnderIf);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await GeneratePreview(workspace);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));

        var snippet = Normalize(result.PendingChanges!.ElementAt(0).AfterSnippet ?? "");
        Assert.Equal(
            "\n#endif\n" + FourSpaceConstructorSnippet,
            snippet);
        Assert.DoesNotContain("_debugTag = ", snippet, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task Preview_PlainType_EmitsIndentedConstructorAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(PlainSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await GeneratePreview(workspace);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));

        var snippet = Normalize(result.PendingChanges!.ElementAt(0).AfterSnippet ?? "");
        Assert.Equal(FourSpaceConstructorSnippet, snippet);
    }

    [SkippableFact]
    public async Task Preview_TwoSpaceIndent_PreservesBodyIndent()
    {
        await using var workspace = await TempWorkspace.CreateAsync(TwoSpaceSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await GeneratePreview(workspace);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));

        var snippet = Normalize(result.PendingChanges!.ElementAt(0).AfterSnippet ?? "");
        Assert.Equal(
            "  public Logger(string name)\n" +
            "  {\n" +
            "      _name = name;\n" +
            "  }",
            snippet);
    }

    [SkippableFact]
    public async Task Preview_TabIndent_PreservesBodyIndent()
    {
        await using var workspace = await TempWorkspace.CreateAsync(TabSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await GeneratePreview(workspace);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));

        var snippet = Normalize(result.PendingChanges!.ElementAt(0).AfterSnippet ?? "");
        Assert.Equal(
            "\tpublic Logger(string name)\n" +
            "\t{\n" +
            "\t    _name = name;\n" +
            "\t}",
            snippet);
    }

    [SkippableFact]
    public async Task Preview_NestedType_UsesNestedMemberIndent()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await GeneratePreview(workspace);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));

        var snippet = Normalize(result.PendingChanges!.ElementAt(0).AfterSnippet ?? "");
        Assert.Equal(
            "        public Logger(string name)\n" +
            "        {\n" +
            "            _name = name;\n" +
            "        }",
            snippet);
    }

    private const string FourSpaceConstructorSnippet =
        "    public Logger(string name)\n" +
        "    {\n" +
        "        _name = name;\n" +
        "    }";

    private static async Task<RoslynMcp.Contracts.Models.RefactoringResult> GeneratePreview(TempWorkspace workspace)
    {
        return await new GenerateConstructorOperation(workspace.Context).ExecuteAsync(new GenerateConstructorParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Logger",
            Members = new[] { "_name" },
            Preview = true
        });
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpGenCtorPreview_" + Guid.NewGuid().ToString("N"));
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
