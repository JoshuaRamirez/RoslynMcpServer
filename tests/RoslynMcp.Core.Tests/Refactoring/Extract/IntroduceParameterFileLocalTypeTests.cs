using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3574: introduce_parameter accepted a local whose type
/// is file-local (<c>file class</c>) and added that type to a non-file-local
/// method signature, which is illegal (CS9051 / CS0051) while the tool
/// reported success. A file-local containing type, and a non-file parameter
/// type, remain eligible. Peer of introduce_field #2974.
/// </summary>
public class IntroduceParameterFileLocalTypeTests
{
    private const string FileLocalSource = """
        using System;

        file class Secret
        {
            public int V;
        }

        public class C
        {
            public void Run()
            {
                Secret s = new Secret { V = 3 };
                Console.WriteLine(s.V);
            }
        }
        """;

    private const string NestedFileLocalSource = """
        using System.Collections.Generic;

        file class Secret
        {
            public int V;
        }

        public class C
        {
            public int Run()
            {
                List<Secret> items = new List<Secret> { new Secret { V = 3 } };
                return items[0].V;
            }
        }
        """;

    private const string OrdinaryTypeSource = """
        using System;

        public class Secret
        {
            public int V;
        }

        public class C
        {
            public void Run()
            {
                Secret s = new Secret { V = 3 };
                Console.WriteLine(s.V);
            }
        }
        """;

    private const string FileLocalContainerSource = """
        using System;

        file class Secret
        {
            public int V;
        }

        file class C
        {
            public void Run()
            {
                Secret s = new Secret { V = 3 };
                Console.WriteLine(s.V);
            }
        }
        """;

    private const string NestedInsideFileLocalSource = """
        using System;

        file class Secret
        {
            public int V;
        }

        file class C
        {
            public class Inner
            {
                public void Run()
                {
                    Secret s = new Secret { V = 3 };
                    Console.WriteLine(s.V);
                }
            }
        }
        """;

    private const string NestedInsideNonFileLocalSource = """
        using System;

        file class Secret
        {
            public int V;
        }

        public class C
        {
            public class Inner
            {
                public void Run()
                {
                    Secret s = new Secret { V = 3 };
                    Console.WriteLine(s.V);
                }
            }
        }
        """;

    private const string NestedTypeInsideFileTypeSource = """
        using System;

        file class Secret
        {
            public class Inner
            {
                public int V;
            }
        }

        public class C
        {
            public void Run()
            {
                Secret.Inner s = new Secret.Inner();
                Console.WriteLine(s.V);
            }
        }
        """;

    private const string NestedTypeInsideFileTypeInFileContainerSource = """
        using System;

        file class Secret
        {
            public class Inner
            {
                public int V;
            }
        }

        file class C
        {
            public void Run()
            {
                Secret.Inner s = new Secret.Inner();
                Console.WriteLine(s.V);
            }
        }
        """;

    private const string FunctionPointerParamSource = """
        file class Secret
        {
        }

        public class C
        {
            public unsafe void Run()
            {
                delegate*<Secret, void> d = null;
                _ = d;
            }
        }
        """;

    private const string FunctionPointerReturnSource = """
        file class Secret
        {
        }

        public class C
        {
            public unsafe void Run()
            {
                delegate*<Secret> d = null;
                _ = d;
            }
        }
        """;

    private const string AllFilesSiblingSource = """
        using System;

        file class Secret
        {
            public int V;
        }

        public class C
        {
            public int Run()
            {
                Secret s = new Secret { V = 3 };
                int n = 4;
                return n + s.V;
            }
        }
        """;

    [SkippableFact]
    public async Task SingleSite_FileLocalLocal_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "s", FileLocalSource, "Secret s ="));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Contains("C", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_FileLocalLocal_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "s", FileLocalSource, "Secret s =", preview: true));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(FileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_NestedFileLocalTypeArgument_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedFileLocalSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "items", NestedFileLocalSource, "List<Secret> items ="));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Equal(NestedFileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_OrdinaryNonFileType_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinaryTypeSource);
        var result = await Promote(workspace, "s", OrdinaryTypeSource, "Secret s =");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"void Run\(\s*Secret s\s*\)", text);
        Assert.DoesNotContain("Secret s = new Secret", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_FileLocalContainingType_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalContainerSource);
        var result = await Promote(workspace, "s", FileLocalContainerSource, "Secret s =");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"void Run\(\s*Secret s\s*\)", text);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_NestedTypeInsideFileLocalContainer_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedInsideFileLocalSource);
        var result = await Promote(workspace, "s", NestedInsideFileLocalSource, "Secret s =");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"void Run\(\s*Secret s\s*\)", text);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_NestedTypeInsideNonFileLocalContainer_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedInsideNonFileLocalSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "s", NestedInsideNonFileLocalSource, "Secret s ="));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(NestedInsideNonFileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task AllFiles_SkipsFileLocalAndStillPromotesOrdinarySibling()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AllFilesSiblingSource);
        var result = await new IntroduceParameterOperation(workspace.Context).ExecuteAsync(new IntroduceParameterParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret s = new Secret { V = 3 };", text, StringComparison.Ordinal);
        Assert.Contains("int n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("int n = 4;", text, StringComparison.Ordinal);
        Assert.Contains("Run(", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }


    [SkippableFact]
    public async Task SingleSite_NestedTypeInsideFileType_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedTypeInsideFileTypeSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "s", NestedTypeInsideFileTypeSource, "Secret.Inner s ="));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            ex.Message.Contains("Secret", StringComparison.Ordinal) || ex.Message.Contains("Inner", StringComparison.Ordinal),
            ex.Message);
        Assert.Equal(NestedTypeInsideFileTypeSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_NestedTypeInsideFileType_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedTypeInsideFileTypeSource);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "s", NestedTypeInsideFileTypeSource, "Secret.Inner s =", preview: true));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(NestedTypeInsideFileTypeSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_NestedTypeInsideFileTypeInFileContainer_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedTypeInsideFileTypeInFileContainerSource);
        var result = await Promote(workspace, "s", NestedTypeInsideFileTypeInFileContainerSource, "Secret.Inner s =");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"void Run\(\s*Secret\.Inner s\s*\)", text);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_FunctionPointerParameterType_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FunctionPointerParamSource, allowUnsafe: true);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "d", FunctionPointerParamSource, "delegate*<Secret, void> d ="));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FunctionPointerParamSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_FunctionPointerReturnType_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FunctionPointerReturnSource, allowUnsafe: true);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Promote(workspace, "d", FunctionPointerReturnSource, "delegate*<Secret> d ="));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FunctionPointerReturnSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static Task<RefactoringResult> Promote(
    TempWorkspace workspace, string variableName, string source, string snippet, bool preview = false)
    {
        var line = source.Split('\n').Select((l, i) => (l, i))
            .First(p => p.l.Contains(snippet, StringComparison.Ordinal)).i + 1;
        return new IntroduceParameterOperation(workspace.Context).ExecuteAsync(new IntroduceParameterParams
        {
            SourceFile = workspace.SourcePath,
            VariableName = variableName,
            Line = line,
            Preview = preview
        });
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, bool allowUnsafe = false)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpIntroParamFileLocal_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            var unsafeProperty = allowUnsafe
                ? "                    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>\n"
                : "";
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
                    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
                """ + unsafeProperty + """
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
