using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3349: move_type_to_file built the new file from the
/// type plus the source's using directives, so a file-level
/// <c>#pragma warning disable</c> that was not the leading trivia of a using
/// stayed behind and the moved type's suppressed warnings returned (an error
/// under TreatWarningsAsErrors).
/// </summary>
public class MoveTypeToFilePragmaStateTests
{
    private const string Legacy = """
        [System.Obsolete("Use NewApi")]
        public static class Legacy
        {
            public static int Old(int v) => v + 1;
        }
        """;

    private const string WidgetType = """
        public class Widget
        {
            public int Compute(int v) => Legacy.Old(v) * 2;
        }
        """;

    private static string NoUsings(string pragma) => $$"""
        {{pragma}}
        namespace Shop;

        {{Legacy}}

        {{WidgetType}}
        """;

    [SkippableFact]
    public async Task MoveTypeToFile_PragmaOnNamespaceToken_NoUsings_CopiesPragmaToNewFile()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NoUsings("#pragma warning disable CS0618"));
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.StartsWith("#pragma warning disable CS0618\n", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_PragmaAfterExplicitUsings_CopiesPragmaToNewFile()
    {
        var source = $$"""
            using System;

            #pragma warning disable CS0618
            namespace Shop
            {
                {{Legacy.Replace("\n", "\n    ")}}

                {{WidgetType.Replace("\n", "\n    ")}}
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("#pragma warning disable CS0618", moved, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(moved, "#pragma warning disable"));
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_PragmaAboveFirstUsing_IsNotDuplicated()
    {
        var source = $$"""
            #pragma warning disable CS0618
            using System;

            namespace Shop;

            {{Legacy}}

            {{WidgetType}}
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(1, CountOccurrences(moved, "#pragma warning disable CS0618"));
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_PragmaRestoredBeforeType_AddsNoSuppression()
    {
        var source = $$"""
            #pragma warning disable CS0618
            namespace Shop;

            {{Legacy}}

            #pragma warning restore CS0618

            public class Widget
            {
                public int Compute(int v) => 1;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.DoesNotContain("#pragma warning disable", moved, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task MoveTypeToFile_NumericPragmaId_IsWrittenAsCsId()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NoUsings("#pragma warning disable 618"));
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.StartsWith("#pragma warning disable CS0618\n", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_DisableWithNoIds_CopiesBareDisable()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NoUsings("#pragma warning disable"));
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.StartsWith("#pragma warning disable\n", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_AllFiles_CopiesPragmaToMovedType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NoUsings("#pragma warning disable CS0618"));
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(Path.Combine(workspace.DirectoryPath, "Widget.cs")));
        Assert.StartsWith("#pragma warning disable CS0618\n", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    // Reviewer FINDINGS at 79098af5 on #3670. Finding 1: the "already carried"
    // check was a substring search over the using text and the whole moved type.
    // Finding 2: the reconstructed prefix was put before the copied usings.

    [SkippableFact]
    public async Task MoveTypeToFile_CommentMentioningPragmaInTypeLeadingTrivia_StillCopiesPragma()
    {
        var source = $$"""
            #pragma warning disable CS0618
            namespace Shop;

            {{Legacy}}

            // TODO: drop #pragma warning disable CS0618 once migrated
            {{WidgetType}}
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(
            """
            #pragma warning disable CS0618

            namespace Shop;


            // TODO: drop #pragma warning disable CS0618 once migrated
            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;
            }
            """,
            moved, ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_LaterPragmaInTypeBody_StillCopiesFileLevelPragma()
    {
        var source = $$"""
            #pragma warning disable CS0618
            namespace Shop;

            {{Legacy}}

            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;

            #pragma warning disable CS0618
                public int Other() => 1;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(
            """
            #pragma warning disable CS0618

            namespace Shop;


            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;

            #pragma warning disable CS0618
                public int Other() => 1;
            }
            """,
            moved, ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_BareDisableOnNamespace_OtherIdAboveUsing_CopiesBareDisableAfterUsings()
    {
        var source = $$"""
            #pragma warning disable CS0168
            using System;

            #pragma warning disable
            namespace Shop;

            {{Legacy}}

            {{WidgetType}}
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(
            """
            #pragma warning disable CS0168
            using System;

            #pragma warning disable

            namespace Shop;


            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;
            }
            """,
            moved, ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_LongerIdAboveUsing_ShorterIdOnNamespace_CopiesShorterIdAfterUsings()
    {
        var source = $$"""
            #pragma warning disable CS06180
            using System;

            #pragma warning disable CS0618
            namespace Shop;

            {{Legacy}}

            {{WidgetType}}
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(
            """
            #pragma warning disable CS06180
            using System;

            #pragma warning disable CS0618, CS06180

            namespace Shop;


            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;
            }
            """,
            moved, ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_RestoreAboveUsing_DisableOnNamespace_PutsDisableAfterUsings()
    {
        var source = $$"""
            #pragma warning restore CS0618
            using System;

            #pragma warning disable CS0618
            namespace Shop;

            {{Legacy}}

            {{WidgetType}}
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(
            """
            #pragma warning restore CS0618
            using System;

            #pragma warning disable CS0618

            namespace Shop;


            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;
            }
            """,
            moved, ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_NoNamespace_RestoreAboveUsing_DisableInTypeLeadingTrivia_PutsDisableBeforeType()
    {
        var source = """
            #pragma warning restore CS0618
            using System;

            [System.Obsolete("Use NewApi")]
            public static class Legacy
            {
                public static int Old(int v) => v + 1;
            }

            #pragma warning disable CS0618
            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var target = await MoveAsync(workspace, "Widget");

        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal(
            """
            #pragma warning restore CS0618
            using System;


            #pragma warning disable CS0618
            public class Widget
            {
                public int Compute(int v) => Legacy.Old(v) * 2;
            }
            """,
            moved, ignoreLineEndingDifferences: true);
        Assert.Empty(await workspace.GetWarningsAsync("CS0618"));
    }

    private static async Task<string> MoveAsync(TempWorkspace workspace, string symbol)
    {
        var target = Path.Combine(workspace.DirectoryPath, symbol + ".cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbol,
            TargetFile = target
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(File.Exists(target), "expected " + target);
        return target;
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpMoveTypePragma_" + Guid.NewGuid().ToString("N"));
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
                    throw new InvalidOperationException("Workspace loaded but did not include " + sourcePath + ".");
                }

                return new TempWorkspace { DirectoryPath = directory, SourcePath = sourcePath, Context = context };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
                Skip.If(true, "Workspace load failed: " + ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Recompiles every .cs file on disk (after the move) against the
        /// project's references and returns diagnostics with the given id.
        /// </summary>
        public async Task<IReadOnlyList<string>> GetWarningsAsync(string id)
        {
            var original = await Context.Solution.Projects.First().GetCompilationAsync();
            Assert.NotNull(original);
            var trees = Directory.GetFiles(DirectoryPath, "*.cs", SearchOption.TopDirectoryOnly)
                .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path))
                .ToList();
            var compilation = CSharpCompilation.Create("PragmaCheck", trees, original.References, (CSharpCompilationOptions)original.Options);
            return compilation.GetDiagnostics()
                .Where(d => d.Id == id)
                .Select(d => d.ToString())
                .ToList();
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try { Directory.Delete(DirectoryPath, recursive: true); } catch { }
            });
        }
    }
}
