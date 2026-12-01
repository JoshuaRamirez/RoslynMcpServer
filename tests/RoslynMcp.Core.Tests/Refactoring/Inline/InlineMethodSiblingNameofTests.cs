using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3579: inline_method refused <c>Ping(int)</c> with
/// 3030 because a sibling <c>Ping()</c> contained the <c>nameof</c> operator
/// on <c>Ping</c>, which binds to the name, not to a method-group use of
/// that overload. A user-defined <c>nameof</c> method and an inaccessible
/// remaining sibling must still be refused.
/// </summary>
public class InlineMethodSiblingNameofTests
{
    private const string SiblingNameofSource = """
        using System;
        public static class Program
        {
            static void Ping() { Console.WriteLine(nameof(Ping)); }
            static void Ping(int x) { Console.WriteLine(x); }
            static void Main() { Ping(1); }
        }
        """;

    private const string SiblingWithoutNameofSource = """
        using System;
        public static class Program
        {
            static void Ping() { Console.WriteLine("hi"); }
            static void Ping(int x) { Console.WriteLine(x); }
            static void Main() { Ping(1); }
        }
        """;

    private const string SoleMethodNameofSource = """
        using System;
        public static class Program
        {
            static void Ping(int x) { Console.WriteLine(x); }
            static void Other() { Console.WriteLine(nameof(Ping)); }
            static void Main() { Ping(1); }
        }
        """;

    [SkippableFact]
    public async Task InlineMethod_SiblingNameof_InlinesPingInt()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SiblingNameofSource);
        var result = await Inline(workspace, "Ping", line: 5);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("nameof(Ping)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("static void Ping(int x)", after, StringComparison.Ordinal);
        Assert.Contains("static void Ping()", after, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(1)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Ping(1)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_SiblingWithoutNameof_StillInlines()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SiblingWithoutNameofSource);
        var result = await Inline(workspace, "Ping", line: 5);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Console.WriteLine(1)", after, StringComparison.Ordinal);
        Assert.Contains("static void Ping()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("static void Ping(int x)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_SoleMethodNameof_StillRefuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SoleMethodNameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Inline(workspace, "Ping"));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("method group", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string UserDefinedNameofSource = """
        using System;
        public static class Program
        {
            static void nameof(Action<int> f) { }
            static void Ping() { Console.WriteLine("hi"); }
            static void Ping(int x) { Console.WriteLine(x); }
            static void Main() { Ping(1); nameof(Ping); }
        }
        """;

    private const string InaccessibleSiblingNameofSource = """
        using System;
        public class C
        {
            public void Ping(int x) { Console.WriteLine(x); }
            private void Ping() { }
            public void Use() { Ping(1); }
        }

        public class Other
        {
            public void Run()
            {
                Console.WriteLine(nameof(C.Ping));
            }
        }
        """;

    [SkippableFact]
    public async Task InlineMethod_UserDefinedNameof_StillRefuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UserDefinedNameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Inline(workspace, "Ping", line: FindLine(UserDefinedNameofSource, "static void Ping(int x)")));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("method group", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string ProtectedSiblingTypeQualifiedNameofSource = """
        using System;
        public class C
        {
            public void Ping(int x) { Console.WriteLine(x); }
            protected void Ping() { }
            public void Use() { Ping(1); }
        }

        public class Derived : C
        {
            public void Run()
            {
                Console.WriteLine(nameof(C.Ping));
            }
        }
        """;

    private const string ProtectedSiblingInstanceQualifiedNameofSource = """
        using System;
        public class C
        {
            public void Ping(int x) { Console.WriteLine(x); }
            protected void Ping() { }
            public void Use() { Ping(1); }
        }

        public class Derived : C
        {
            public void Run(C b)
            {
                Console.WriteLine(nameof(b.Ping));
            }
        }
        """;

    [SkippableFact]
    public async Task InlineMethod_InaccessibleSiblingNameof_StillRefuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InaccessibleSiblingNameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Inline(workspace, "Ping", line: FindLine(InaccessibleSiblingNameofSource, "public void Ping(int x)")));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("method group", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_ProtectedSibling_NameofTypeQualified_StillRefuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ProtectedSiblingTypeQualifiedNameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Inline(workspace, "Ping", line: FindLine(ProtectedSiblingTypeQualifiedNameofSource, "public void Ping(int x)")));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("method group", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_ProtectedSibling_NameofInstanceQualified_StillRefuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ProtectedSiblingInstanceQualifiedNameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Inline(workspace, "Ping", line: FindLine(ProtectedSiblingInstanceQualifiedNameofSource, "public void Ping(int x)")));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("method group", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_SiblingNameof_Preview_DoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SiblingNameofSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Inline(workspace, "Ping", line: 5, preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static Task<RefactoringResult> Inline(
        TempWorkspace workspace, string method, int? line = null, bool preview = false) =>
        new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = method,
            Line = line,
            Preview = preview
        });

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

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineNameof_" + Guid.NewGuid().ToString("N"));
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
}
