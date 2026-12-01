using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3581: rename_symbol over-refused a later sibling
/// local function <c>Fn</c> → <c>x</c> when <c>x</c> existed only inside
/// a nested local function or lambda. for / foreach / using / catch /
/// switch / query locals still occupy the enclosing method (CS0136 /
/// CS1931) and stay refused. A nested function that references the
/// symbol being renamed still conflicts (#2962 / CS0149 / capture rebind).
/// </summary>
public class RenameSymbolNarrowScopeOverrefusalTests
{
    private const string ForSource = """
        public class C
        {
            public void M()
            {
                for (int x = 0; x < 1; x++) { }
                void Fn() { }
                Fn();
            }
        }
        """;

    private const string ForEachSource = """
        public class C
        {
            public void M()
            {
                foreach (var x in new[] { 1 }) { }
                void Fn() { }
                Fn();
            }
        }
        """;

    private const string UsingSource = """
        public class C
        {
            public void M()
            {
                using (var x = (System.IDisposable?)null) { }
                void Fn() { }
                Fn();
            }
        }
        """;

    private const string CatchSource = """
        public class C
        {
            public void M()
            {
                try { }
                catch (System.Exception x) { System.Console.WriteLine(x); }
                void Fn() { }
                Fn();
            }
        }
        """;

    private const string SwitchSource = """
        public class C
        {
            public void M()
            {
                switch (0)
                {
                    case 0:
                        int x = 1;
                        System.Console.WriteLine(x);
                        break;
                }
                void Fn() { }
                Fn();
            }
        }
        """;

    private const string NestedLocalSource = """
        public class C
        {
            public void M()
            {
                void Inner()
                {
                    int x = 1;
                    System.Console.WriteLine(x);
                }
                void Fn() { }
                Inner();
                Fn();
            }
        }
        """;

    private const string LambdaSource = """
        public class C
        {
            public void M()
            {
                System.Action a = () => { int x = 1; System.Console.WriteLine(x); };
                void Fn() { }
                a();
                Fn();
            }
        }
        """;

    private const string QuerySource = """
        using System.Linq;
        public class C
        {
            public void M()
            {
                var q = from x in new[] { 1 } select x;
                void Fn() { }
                System.Console.WriteLine(q.Count());
                Fn();
            }
        }
        """;

    private const string SameBlockSource = """
        public class C
        {
            public void M()
            {
                int x = 1;
                void Fn() { }
                System.Console.WriteLine(x);
                Fn();
            }
        }
        """;

    [SkippableTheory]
    [InlineData(nameof(NestedLocalSource), NestedLocalSource)]
    [InlineData(nameof(LambdaSource), LambdaSource)]
    public async Task RenameSymbol_LocalFunctionToNameInsideNestedFunctionOrLambda_Succeeds(string name, string source)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpRenameNarrow_" + name + "_");
        var result = await Rename(workspace, source, "Fn", "x");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void x()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("void Fn()", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableTheory]
    [InlineData(nameof(ForSource), ForSource)]
    [InlineData(nameof(ForEachSource), ForEachSource)]
    [InlineData(nameof(UsingSource), UsingSource)]
    [InlineData(nameof(CatchSource), CatchSource)]
    [InlineData(nameof(SwitchSource), SwitchSource)]
    [InlineData(nameof(QuerySource), QuerySource)]
    [InlineData(nameof(SameBlockSource), SameBlockSource)]
    public async Task RenameSymbol_LocalFunctionToNameInSameMethodDeclarationSpace_StillThrowsNameConflictScope(string name, string source)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpRenameNarrowRefuse_" + name + "_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Rename(workspace, source, "Fn", "x"));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_Preview_NestedLocal_SucceedsWithoutWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedLocalSource, "RoslynMcpRenameNarrowPrev_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Rename(workspace, NestedLocalSource, "Fn", "x", preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string NestedLocalFunctionOntoEnclosingSource = """
        using System;

        public static class Report
        {
            public static string Trace(string tag)
            {
                string Log(string m) => "[log] " + m;

                string Work()
                {
                    string Note(string m) => "[note] " + m;
                    return Log(tag) + " " + Note(tag);
                }

                return Work();
            }
        }
        """;

    private const string LocalFunctionOntoLambdaParameterSource = """
        using System;

        public class Report
        {
            public int Run()
            {
                int F() => 1;
                Func<int, int> a = x => F() + x;
                return a(1);
            }
        }
        """;

    private const string LocalCaptureByNestedParameterSource = """
        using System;

        public class C
        {
            public void M()
            {
                int y = 1;
                void Inner(int x) { Console.WriteLine(y); }
                Inner(2);
            }
        }
        """;

    [SkippableFact]
    public async Task RenameSymbol_NestedLocalFunctionOntoEnclosing_ThrowsNameConflictScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            NestedLocalFunctionOntoEnclosingSource, "RoslynMcpRenameNarrowNoteLog_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "Note",
                NewName = "Log",
                Line = FindLine(NestedLocalFunctionOntoEnclosingSource, "string Note"),
                RenameFile = false
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_LocalFunctionOntoLambdaParameterThatReferencesIt_ThrowsNameConflictScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            LocalFunctionOntoLambdaParameterSource, "RoslynMcpRenameNarrowFx_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
            {
                SourceFile = workspace.SourcePath,
                SymbolName = "F",
                NewName = "x",
                Line = FindLine(LocalFunctionOntoLambdaParameterSource, "int F()"),
                RenameFile = false
            }));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_AllFiles_LocalCapturedByNestedParameter_Skips()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            LocalCaptureByNestedParameterSource, "RoslynMcpRenameNarrowCapture_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "y",
            NewName = "x",
            RenameFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static Task<RefactoringResult> Rename(
        TempWorkspace workspace, string source, string symbol, string newName, bool preview = false) =>
        new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbol,
            NewName = newName,
            Line = FindLine(source, "void Fn()"),
            Preview = preview
        });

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

    private static int FindLine(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");
        var line = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
                line++;
        }
        return line;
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
}
