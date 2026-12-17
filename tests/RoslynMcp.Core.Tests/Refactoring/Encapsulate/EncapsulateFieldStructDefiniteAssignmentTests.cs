using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Encapsulate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3425: encapsulate_field rewrote field-by-field
/// assignment of an unassigned struct local or out parameter into a
/// property setter (CS0165 / CS0269).
/// </summary>
public class EncapsulateFieldStructDefiniteAssignmentTests
{
    private const string UnassignedLocalSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Main()
            {
                Pt p;
                p.x = 3;
                p.y = 4;
                Console.WriteLine(p.x + p.y);
            }
        }
        """;

    private const string OutParameterSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Make(out Pt p)
            {
                p.x = 1;
                p.y = 2;
            }
        }
        """;

    // Success-path uses are on a different type so they go through the
    // external-reference definite-assignment check (same-type uses are
    // rewritten to the backing field and would not exercise it). The
    // pre-existing #1268 `privateint` spacing bug still appears when a
    // public field is made private; GetErrorDiagnosticsAsync ignores
    // that typo so these cases can still assert no CS0165 / CS0269 / CS0170.
    private const string AssignedLocalSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Main()
            {
                Pt p = default;
                p.x = 3;
                p.y = 4;
                Console.WriteLine(p.x + p.y);
            }
        }
        """;

    private const string AssignedIfBlockSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run(bool c)
            {
                Pt p = default;
                if (c) { p.x = 3; }
            }
        }
        """;

    private const string AssignedForSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p = default;
                for (var i = 0; i < 1; i++) { p.x += i; }
            }
        }
        """;

    private const string AssignedWhileSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run(bool c)
            {
                Pt p = default;
                while (c) { Console.WriteLine(p.x); }
            }
        }
        """;

    private const string AssignedNestedBlockSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p = default;
                { p.x = 1; }
            }
        }
        """;

    private const string AssignedTryCatchSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p = default;
                try { p.x = 1; } catch { }
            }
        }
        """;

    private const string AssignedForeachBlockSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static int Sum(Pt[] arr)
            {
                var sum = 0;
                foreach (var q in arr) { sum += q.x; }
                return sum;
            }
        }
        """;

    private const string AssignedForeachStatementSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static int Sum(Pt[] arr)
            {
                var sum = 0;
                foreach (var q in arr) sum += q.x;
                return sum;
            }
        }
        """;

    private const string AssignedPatternSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run(object o)
            {
                if (o is Pt q) Console.WriteLine(q.x);
            }
        }
        """;

    private const string AssignedLambdaCaptureSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p = default;
                Action a = () => { Console.WriteLine(p.x); };
                a();
            }
        }
        """;

    private const string AssignedLocalFunctionCaptureSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p = default;
                void L() { Console.WriteLine(p.x); }
                L();
            }
        }
        """;

    private const string AssignedOutBeforeTrySource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Make(out Pt p)
            {
                p = default;
                try { p.x = 1; } finally { }
            }
        }
        """;

    private const string LocalFunctionCalledBeforeAssignmentSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p;
                L();
                p = default;
                Console.WriteLine(p.y);
                void L() { p.x = 5; }
            }
        }
        """;

    private const string LocalFunctionExpressionBodiedCalledBeforeAssignmentSource = """
        using System;

        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p;
                L();
                p = default;
                Console.WriteLine(p.y);
                void L() => p.x = 5;
            }
        }
        """;

    private const string LocalFunctionDeclaredBeforeCalledAfterSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                Pt p;
                void L() { p.x = 5; }
                p = default;
                L();
            }
        }
        """;

    private const string ForHeaderSource = """
        using System;

        public struct Pt
        {
            public int x;
        }

        public static class Geo
        {
            public static void Run()
            {
                for (Pt p = default; p.x < 3; p.x++) { }
            }
        }
        """;

    private const string StructCtorThisSource = """
        public struct Pt
        {
            public int x;
            public int y;
        }

        public struct Other
        {
            public Pt p;

            public Other(int a)
            {
                this.p.x = a;
                this.p.y = a;
            }
        }
        """;

    private const string StructCtorImplicitThisSource = """
        public struct Pt
        {
            public int x;
            public int y;
        }

        public struct Other
        {
            public Pt p;

            public Other(int a)
            {
                p.x = a;
                p.y = a;
            }
        }
        """;

    private const string StructCtorImplicitThisWithThisInitializerSource = """
        public struct Pt
        {
            public int x;
            public int y;
        }

        public struct Other
        {
            public Pt p;

            public Other(int a) : this()
            {
                p.x = a;
                p.y = a;
            }
        }
        """;

    private const string ClassTypedHopSource = """
        public struct Pt
        {
            public int x;
        }

        public class Holder
        {
            public Pt pt;
        }

        public struct S
        {
            public Holder h;
            public int z;
        }

        public static class Geo
        {
            public static void Run()
            {
                S s;
                s.h = new Holder();
                s.h.pt.x = 1;
            }
        }
        """;

    private const string AssignedEarlierInExpressionBodySource = """
        public struct Pt
        {
            public int x;
            public int y;
        }

        public static class Geo
        {
            public static int Mk(out Pt p) => (p = default).y + p.x;
        }
        """;

    private const string GenericUnassignedSource = """
        public struct Pg<T>
        {
            public T x;
            public T y;
        }

        public static class Geo
        {
            public static void Main()
            {
                Pg<int> p;
                p.x = 1;
                p.y = 2;
            }
        }
        """;

    private const string NestedFieldReceiverSource = """
        public struct Pt
        {
            public int x;
            public int y;
        }

        public struct Outer
        {
            public Pt p;
            public int z;
        }

        public static class Geo
        {
            public static void Main()
            {
                Outer w;
                w.p.x = 1;
                w.p.y = 2;
                w.z = 3;
            }
        }
        """;

    [SkippableFact]
    public async Task EncapsulateField_UnassignedStructLocal_ThrowsCompilationError()
    {
        await AssertRefused(UnassignedLocalSource, "x", "p.x = 3");
    }

    [SkippableFact]
    public async Task EncapsulateField_OutParameter_ThrowsCompilationError()
    {
        await AssertRefused(OutParameterSource, "x", "p.x = 1");
    }

    [SkippableFact]
    public async Task EncapsulateField_UnassignedStructLocal_Preview_ThrowsAndDoesNotWrite()
    {
        await AssertRefused(UnassignedLocalSource, "x", "p.x = 3", preview: true);
    }

    [SkippableFact]
    public async Task EncapsulateField_GenericStructUnassigned_ThrowsCompilationError()
    {
        await AssertRefused(GenericUnassignedSource, "x", "p.x = 1");
    }

    [SkippableFact]
    public async Task EncapsulateField_NestedFieldReceiver_ThrowsCompilationError()
    {
        await AssertRefused(NestedFieldReceiverSource, "x", "w.p.x = 1");
    }

    [SkippableFact]
    public async Task EncapsulateField_AssignedStructLocal_StillEncapsulates()
    {
        await AssertEncapsulates(AssignedLocalSource, "x", "p.X = 3", "p.x = 3");
    }

    [SkippableTheory]
    [InlineData(nameof(AssignedIfBlockSource), AssignedIfBlockSource, "p.X = 3", "p.x = 3")]
    [InlineData(nameof(AssignedForSource), AssignedForSource, "p.X += i", "p.x += i")]
    [InlineData(nameof(AssignedWhileSource), AssignedWhileSource, "p.X)", "p.x)")]
    [InlineData(nameof(AssignedNestedBlockSource), AssignedNestedBlockSource, "p.X = 1", "p.x = 1")]
    [InlineData(nameof(AssignedTryCatchSource), AssignedTryCatchSource, "p.X = 1", "p.x = 1")]
    [InlineData(nameof(AssignedForeachBlockSource), AssignedForeachBlockSource, "q.X", "q.x")]
    [InlineData(nameof(AssignedForeachStatementSource), AssignedForeachStatementSource, "q.X", "q.x")]
    [InlineData(nameof(AssignedPatternSource), AssignedPatternSource, "q.X)", "q.x)")]
    [InlineData(nameof(AssignedLambdaCaptureSource), AssignedLambdaCaptureSource, "p.X)", "p.x)")]
    [InlineData(nameof(AssignedLocalFunctionCaptureSource), AssignedLocalFunctionCaptureSource, "p.X)", "p.x)")]
    [InlineData(nameof(AssignedOutBeforeTrySource), AssignedOutBeforeTrySource, "p.X = 1", "p.x = 1")]
    public async Task EncapsulateField_AssignedInNestedOrCaptureContext_StillEncapsulates(
        string name, string source, string afterSnippet, string beforeSnippet)
    {
        _ = name;
        await AssertEncapsulates(source, "x", afterSnippet, beforeSnippet);
    }

    [SkippableFact]
    public async Task EncapsulateField_AssignedIfBlock_Preview_DoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AssignedIfBlockSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await Encapsulate(workspace, "x", preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_AssignedIfBlock_AllFiles_StillEncapsulates()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AssignedIfBlockSource);
        var result = await new EncapsulateFieldOperation(workspace.Context).ExecuteAsync(new EncapsulateFieldParams
        {
            AllFiles = true,
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("p.X = 3", after, StringComparison.Ordinal);
        Assert.DoesNotContain("p.x = 3", after, StringComparison.Ordinal);
        Assert.Contains("public int X", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task EncapsulateField_LocalFunctionCalledBeforeAssignment_ThrowsCompilationError()
    {
        await AssertRefused(LocalFunctionCalledBeforeAssignmentSource, "x", "p.x = 5");
    }

    [SkippableFact]
    public async Task EncapsulateField_LocalFunctionExpressionBodiedCalledBeforeAssignment_ThrowsCompilationError()
    {
        await AssertRefused(LocalFunctionExpressionBodiedCalledBeforeAssignmentSource, "x", "p.x = 5");
    }

    [SkippableFact]
    public async Task EncapsulateField_LocalFunctionDeclaredBeforeCalledAfter_StillEncapsulates()
    {
        await AssertEncapsulates(LocalFunctionDeclaredBeforeCalledAfterSource, "x", "p.X = 5", "p.x = 5");
    }

    [SkippableFact]
    public async Task EncapsulateField_ForHeader_StillEncapsulates()
    {
        await AssertEncapsulates(ForHeaderSource, "x", "p.X < 3", "p.x < 3");
    }

    [SkippableFact]
    public async Task EncapsulateField_ThisInStructCtor_CSharp11_StillEncapsulates()
    {
        await AssertEncapsulates(StructCtorThisSource, "x", "this.p.X = a", "this.p.x = a");
    }

    [SkippableFact]
    public async Task EncapsulateField_ThisInStructCtor_CSharp10_ThrowsCompilationError()
    {
        await AssertRefused(StructCtorThisSource, "x", "this.p.x = a", langVersion: "10");
    }

    [SkippableFact]
    public async Task EncapsulateField_ImplicitThisInStructCtor_CSharp11_StillEncapsulates()
    {
        await AssertEncapsulates(StructCtorImplicitThisSource, "x", "p.X = a", "p.x = a");
    }

    [SkippableFact]
    public async Task EncapsulateField_ImplicitThisInStructCtor_CSharp10_ThrowsCompilationError()
    {
        await AssertRefused(StructCtorImplicitThisSource, "x", "p.x = a", langVersion: "10");
    }

    [SkippableFact]
    public async Task EncapsulateField_ImplicitThisInStructCtor_ThisInitializer_CSharp10_StillEncapsulates()
    {
        await AssertEncapsulates(
            StructCtorImplicitThisWithThisInitializerSource, "x", "p.X = a", "p.x = a", langVersion: "10");
    }

    [SkippableFact]
    public async Task EncapsulateField_ClassTypedHop_StillEncapsulates()
    {
        await AssertEncapsulates(ClassTypedHopSource, "x", "s.h.pt.X = 1", "s.h.pt.x = 1");
    }

    [SkippableFact]
    public async Task EncapsulateField_AssignedEarlierInExpressionBody_StillEncapsulates()
    {
        await AssertEncapsulates(AssignedEarlierInExpressionBodySource, "x", "p.X", "p.x");
    }

    private static async Task AssertRefused(
        string source, string field, string useSnippet, bool preview = false, string langVersion = "latest")
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, langVersion);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var expected =
            $"Cannot encapsulate field '{field}': rewriting a use at Program.cs:{FindLine(source, useSnippet)} would turn field-by-field assignment of an unassigned struct local or out parameter into a property setter (CS0165 / CS0269 / CS0170 / CS9015).";

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Encapsulate(workspace, field, preview));

        Assert.Equal(ErrorCodes.CompilationError, ex.ErrorCode);
        Assert.Equal(expected, ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static async Task AssertEncapsulates(
        string source, string field, string afterSnippet, string beforeSnippet, string langVersion = "latest")
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, langVersion);
        var result = await Encapsulate(workspace, field);

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains(afterSnippet, after, StringComparison.Ordinal);
        Assert.DoesNotContain(beforeSnippet, after, StringComparison.Ordinal);
        Assert.Contains("public int X", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Encapsulate(
        TempWorkspace workspace, string field, bool preview = false) =>
        new EncapsulateFieldOperation(workspace.Context).ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = field,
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

    internal sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string langVersion = "latest")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpEncapsulateStructDA_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>{langVersion}</LangVersion>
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
            // #1268 leaves `privateint` when a non-private field is made
            // private; that typo is pre-existing and is not fixed here.
            return compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Where(d => d.Id != "CS0246" ||
                            !d.GetMessage().Contains("privateint", StringComparison.Ordinal))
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
