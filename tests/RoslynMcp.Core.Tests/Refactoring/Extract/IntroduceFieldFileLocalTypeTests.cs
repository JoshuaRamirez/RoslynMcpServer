using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #2974: introduce_field accepted a local or expression whose
/// type is file-local (<c>file class</c>) and emitted a field of that type on a
/// non-file-local containing type, which is illegal (CS9051) while the tool
/// reported success. A file-local containing type, and a non-file field type,
/// remain eligible.
/// </summary>
public class IntroduceFieldFileLocalTypeTests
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

        class Secret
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

    private const string DeepNestedInsideFileLocalSource = """
        using System;

        file class Secret
        {
            public int V;
        }

        file class C
        {
            class Mid
            {
                class Inner
                {
                    public void Run()
                    {
                        Secret s = new Secret { V = 3 };
                        Console.WriteLine(s.V);
                    }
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
            class Inner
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
    public async Task IntroduceField_FileLocalLocal_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalSource);
        var span = FindLocalDeclarator(FileLocalSource, "Secret s =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_s"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Contains("C", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_FileLocalLocal_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalSource);
        var span = FindLocalDeclarator(FileLocalSource, "Secret s =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_s", preview: true));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(FileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_FileLocalExpression_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalSource);
        var span = FindSpan(FileLocalSource, "new Secret { V = 3 }");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_s"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(FileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_NestedFileLocalTypeArgument_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedFileLocalSource);
        var span = FindLocalDeclarator(NestedFileLocalSource, "List<Secret> items =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_items"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Equal(NestedFileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_OrdinaryNonFileType_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinaryTypeSource);
        var span = FindLocalDeclarator(OrdinaryTypeSource, "Secret s =");

        var result = await Introduce(workspace, span, "_s");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret _s", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret s =", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_FileLocalContainingType_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FileLocalContainerSource);
        var span = FindLocalDeclarator(FileLocalContainerSource, "Secret s =");

        var result = await Introduce(workspace, span, "_s");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret _s", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_NestedTypeInsideFileLocalContainer_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedInsideFileLocalSource);
        var span = FindLocalDeclarator(NestedInsideFileLocalSource, "Secret s =");

        var result = await Introduce(workspace, span, "_s");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret _s", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret s =", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_DeepNestedTypeInsideFileLocalContainer_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DeepNestedInsideFileLocalSource);
        var span = FindLocalDeclarator(DeepNestedInsideFileLocalSource, "Secret s =");

        var result = await Introduce(workspace, span, "_s");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret _s", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret s =", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_NestedTypeInsideNonFileLocalContainer_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedInsideNonFileLocalSource);
        var span = FindLocalDeclarator(NestedInsideNonFileLocalSource, "Secret s =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_s"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Inner", ex.Message, StringComparison.Ordinal);
        Assert.Equal(NestedInsideNonFileLocalSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_AllFiles_SkipsFileLocalAndPromotesEligibleSibling()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AllFilesSiblingSource);

        var result = await new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret s = new Secret { V = 3 };", text, StringComparison.Ordinal);
        Assert.DoesNotContain("private Secret s", text, StringComparison.Ordinal);
        Assert.Contains("private int n = 4;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("                int n = 4;", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }


    [SkippableFact]
    public async Task IntroduceField_NestedTypeInsideFileType_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedTypeInsideFileTypeSource);
        var span = FindLocalDeclarator(NestedTypeInsideFileTypeSource, "Secret.Inner s =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_s"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            ex.Message.Contains("Secret", StringComparison.Ordinal) || ex.Message.Contains("Inner", StringComparison.Ordinal),
            ex.Message);
        Assert.Equal(NestedTypeInsideFileTypeSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_NestedTypeInsideFileTypeInFileContainer_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedTypeInsideFileTypeInFileContainerSource);
        var span = FindLocalDeclarator(NestedTypeInsideFileTypeInFileContainerSource, "Secret.Inner s =");

        var result = await Introduce(workspace, span, "_s");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Secret.Inner _s", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_FunctionPointerParameterType_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FunctionPointerParamSource, allowUnsafe: true);
        var span = FindLocalDeclarator(FunctionPointerParamSource, "delegate*<Secret, void> d =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_d"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FunctionPointerParamSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_FunctionPointerReturnType_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FunctionPointerReturnSource, allowUnsafe: true);
        var span = FindLocalDeclarator(FunctionPointerReturnSource, "delegate*<Secret> d =");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Introduce(workspace, span, "_d"));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("file-local type", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Secret", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FunctionPointerReturnSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static Task<RefactoringResult> Introduce(
    TempWorkspace workspace,
    (int StartLine, int StartColumn, int EndLine, int EndColumn) span,
    string fieldName,
    bool preview = false) =>
    new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
    {
        SourceFile = workspace.SourcePath,
        StartLine = span.StartLine,
        StartColumn = span.StartColumn,
        EndLine = span.EndLine,
        EndColumn = span.EndColumn,
        FieldName = fieldName,
        Preview = preview
    });

    /// <summary>
    /// Span covering the declarator identifier in a local declaration whose text
    /// starts with <paramref name="declarationPrefix"/> (e.g. <c>Secret s =</c>).
    /// </summary>
    private static (int StartLine, int StartColumn, int EndLine, int EndColumn) FindLocalDeclarator(
        string source, string declarationPrefix)
    {
        var index = source.IndexOf(declarationPrefix, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {declarationPrefix}");

        // The declarator identifier is the last identifier in the prefix, before '='.
        var identEndInPrefix = declarationPrefix.IndexOf('=');
        if (identEndInPrefix < 0)
            identEndInPrefix = declarationPrefix.Length;
        while (identEndInPrefix > 0 && declarationPrefix[identEndInPrefix - 1] == ' ')
            identEndInPrefix--;
        var identStartInPrefix = identEndInPrefix;
        while (identStartInPrefix > 0)
        {
            var ch = declarationPrefix[identStartInPrefix - 1];
            if (!char.IsLetterOrDigit(ch) && ch != '_')
                break;
            identStartInPrefix--;
        }

        var identStart = index + identStartInPrefix;
        var identEnd = index + identEndInPrefix;
        if (identEnd <= identStart)
            throw new InvalidOperationException($"No declarator identifier in: {declarationPrefix}");

        return (GetLineColumn(source, identStart).Line, GetLineColumn(source, identStart).Column,
            GetLineColumn(source, identEnd).Line, GetLineColumn(source, identEnd).Column);
    }

    private static (int StartLine, int StartColumn, int EndLine, int EndColumn) FindSpan(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");

        return (GetLineColumn(source, index).Line, GetLineColumn(source, index).Column,
            GetLineColumn(source, index + snippet.Length).Line, GetLineColumn(source, index + snippet.Length).Column);
    }

    private static (int Line, int Column) GetLineColumn(string source, int index)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }

        return (line, column);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string ProjectPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, bool allowUnsafe = false)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpFileLocalField_" + Guid.NewGuid().ToString("N"));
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
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = projectPath,
                    SourcePath = sourcePath,
                    Context = context
                };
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
            var project = document.WithText(text).Project;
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
