using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Organize;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Organize;

/// <summary>
/// Regression tests for #3280: remove_unused_usings removed a using whose only use is an extension
/// method the compiler binds implicitly: GetPinnableReference in a fixed statement
/// (fixed (int* p = block)) or GetEnumerator in a collection-expression spread ([.. block]).
/// The rewrite then broke the build with CS8385 / CS9212.
/// </summary>
public class RemoveUnusedUsingsImplicitExtensionTests
{
    private const string Lib = """
        using System.Collections;
        using System.Collections.Generic;

        namespace Lib
        {
            public class Block
            {
                public int[] Data = { 7, 8, 9 };
            }
        }

        namespace Lib.Pinning
        {
            public static class BlockPinning
            {
                public static ref readonly int GetPinnableReference(this Lib.Block b) => ref b.Data[0];
            }
        }

        namespace Lib.Enumeration
        {
            public static class BlockEnumeration
            {
                public static IEnumerator<int> GetEnumerator(this Lib.Block b) => ((IEnumerable<int>)b.Data).GetEnumerator();
            }
        }

        namespace Unused.Ns
        {
            public class Z
            {
            }
        }
        """;

    private const string FixedOnly = """
        using Lib;
        using Lib.Pinning;
        using Unused.Ns;

        class Program
        {
            static unsafe int First(Block b)
            {
                fixed (int* p = b)
                {
                    return *p;
                }
            }
        }
        """;

    private const string SpreadOnly = """
        using Lib;
        using Lib.Enumeration;
        using Unused.Ns;

        class Program
        {
            static int[] Copy(Block b) => [.. b, 10];
        }
        """;

    private const string Both = """
        using Lib;
        using Lib.Pinning;
        using Lib.Enumeration;
        using Unused.Ns;

        class Program
        {
            static unsafe int First(Block b)
            {
                fixed (int* p = b)
                {
                    return *p;
                }
            }

            static int[] Copy(Block b) => [.. b, 10];
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixedStatementExtensionPinnable_UsingIsKept(bool allFiles)
    {
        await using var workspace = await TempWorkspace.CreateAsync(FixedOnly, "latest", ("Lib.cs", Lib));
        Assert.Empty(await workspace.GetErrorsAsync());

        var result = await RunAsync(workspace, allFiles, preview: false);

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Lib.Pinning;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("using Unused.Ns;", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SpreadExtensionEnumerator_UsingIsKept(bool allFiles)
    {
        await using var workspace = await TempWorkspace.CreateAsync(SpreadOnly, "latest", ("Lib.cs", Lib));
        Assert.Empty(await workspace.GetErrorsAsync());

        var result = await RunAsync(workspace, allFiles, preview: false);

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Lib.Enumeration;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("using Unused.Ns;", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task FixedAndSpreadExtensions_Preview_ListsOnlyTheUnusedUsings()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Both, "latest", ("Lib.cs", Lib));

        var result = await RunAsync(workspace, allFiles: false, preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(1, result.UsingDirectivesRemoved);
        var listed = string.Join(" ", (result.PendingChanges ?? []).Select(c => c.Description));
        Assert.Contains("Unused.Ns", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("Pinning", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("Enumeration", listed, StringComparison.Ordinal);
        Assert.Equal(Both, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task FixedAndSpreadExtensions_SingleFile_RemovesOnlyTheUnusedUsings()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Both, "latest", ("Lib.cs", Lib));

        var result = await RunAsync(workspace, allFiles: false, preview: false);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(1, result.UsingDirectivesRemoved);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("using Lib.Pinning;", text, StringComparison.Ordinal);
        Assert.Contains("using Lib.Enumeration;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("using Unused.Ns;", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetDiskErrorsAsync());
    }

    [SkippableFact]
    public async Task ExtensionNamespacesNotUsedByFixedOrSpread_AreStillRemoved()
    {
        // Control: Lib.Pinning / Lib.Enumeration are imported but nothing binds them.
        const string source = """
            using Lib;
            using Lib.Pinning;
            using Lib.Enumeration;

            class Program
            {
                static Block Make() => new Block();
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source, "latest", ("Lib.cs", Lib));

        var result = await RunAsync(workspace, allFiles: false, preview: false);

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("using Lib.Pinning;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("using Lib.Enumeration;", text, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task FixedStatementOnPlainArray_DoesNotKeepUnrelatedExtensionUsing()
    {
        // Arrays are pinnable intrinsically, so an extension GetPinnableReference(this int[]) in an
        // unrelated namespace is not used by 'fixed (int* p = arr)' and its using is still removed.
        const string lib = """
            namespace Ext.ArrayPin
            {
                public static class ArrayPin
                {
                    public static ref int GetPinnableReference(this int[] a) => ref a[0];
                }
            }
            """;
        const string source = """
            using Ext.ArrayPin;

            class Program
            {
                static unsafe int First(int[] arr)
                {
                    fixed (int* p = arr)
                    {
                        return *p;
                    }
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source, "latest", ("Lib.cs", lib));
        Assert.Empty(await workspace.GetErrorsAsync());

        var result = await RunAsync(workspace, allFiles: false, preview: false);

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("using Ext.ArrayPin;", text, StringComparison.Ordinal);
    }

    private static Task<RefactoringResult> RunAsync(TempWorkspace workspace, bool allFiles, bool preview) =>
        new RemoveUnusedUsingsOperation(workspace.Context).ExecuteAsync(new RemoveUnusedUsingsParams
        {
            SourceFile = allFiles ? null : workspace.SourcePath,
            AllFiles = allFiles,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string langVersion, params (string Name, string Text)[] extraFiles)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpLangVersion_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "Case.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Library</OutputType>
                    <TargetFramework>net9.0</TargetFramework>
                    <ImplicitUsings>disable</ImplicitUsings>
                    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
                    <LangVersion>{langVersion}</LangVersion>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(sourcePath, source);
            foreach (var (name, text) in extraFiles)
                await File.WriteAllTextAsync(Path.Combine(directory, name), text);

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
                try { Directory.Delete(directory, recursive: true); } catch { /* ignore cleanup failures */ }
                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async Task<List<string>> GetErrorsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var compilation = await document.Project.GetCompilationAsync();
            Assert.NotNull(compilation);
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.ToString())
                .ToList();
        }

        /// <summary>Compile errors of the project with every .cs file re-read from disk.</summary>
        public async Task<List<string>> GetDiskErrorsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath);
            Assert.NotNull(document);
            var project = document.Project;
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var existing = project.Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.Ordinal));
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                project = existing != null
                    ? existing.WithText(text).Project
                    : project.AddDocument(Path.GetFileName(path), text, filePath: path).Project;
            }

            var compilation = await project.GetCompilationAsync();
            Assert.NotNull(compilation);
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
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
