using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2983: inline_method with removeMethod default deleted a
/// method whose body referred to itself via a method group or nameof, leaving CS0103.
/// </summary>
public class InlineMethodSelfReferenceTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;

        namespace App;

        static class Scheduler
        {
            private static readonly Queue<Action> _queue = new();
            public static void Later(Action a) => _queue.Enqueue(a);
            public static void RunPending(int max)
            {
                for (int i = 0; i < max && _queue.Count > 0; i++) _queue.Dequeue()();
            }
        }

        class Program
        {
            static int _pings;
            static int _pongs;

            static void Ping()
            {
                _pings++;
                Console.WriteLine("ping " + _pings);
                Scheduler.Later(Ping);
            }

            static void Pong()
            {
                _pongs++;
                Console.WriteLine("pong " + _pongs);
                Scheduler.Later(() => Pong());
            }

            static string Describe(int x) => nameof(Describe) + "(" + x + ")";

            static string Plain(int x) => "plain(" + x + ")";

            static void Main()
            {
                Ping();
                Scheduler.RunPending(2);
                Pong();
                Scheduler.RunPending(1);
                Console.WriteLine(Describe(7));
                Console.WriteLine(Plain(8));
            }
        }
        """;

    [SkippableFact]
    public async Task InlineMethod_MethodGroupSelfReference_ThrowsMethodIsRecursive()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Ping"
            }));

        Assert.Equal(ErrorCodes.MethodIsRecursive, ex.ErrorCode);
        Assert.Equal("Method 'Ping' refers to itself (method group or nameof) and cannot be removed after inlining.", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_NameofSelfReference_ThrowsMethodIsRecursive()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Describe"
            }));

        Assert.Equal(ErrorCodes.MethodIsRecursive, ex.ErrorCode);
        Assert.Equal("Method 'Describe' refers to itself (method group or nameof) and cannot be removed after inlining.", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_LambdaSelfCall_StillThrowsMethodIsRecursive()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Pong"
            }));

        Assert.Equal(ErrorCodes.MethodIsRecursive, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_NoSelfReference_StillInlinesAndRemoves()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Plain"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("static string Plain", after, StringComparison.Ordinal);
        Assert.Contains("\"plain(\" + 8 + \")\"", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task InlineMethod_MethodGroup_RemoveMethodFalse_InlinesAndKeepsMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Ping",
            RemoveMethod = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("static void Ping()", after, StringComparison.Ordinal);
        Assert.Contains("Scheduler.Later(Ping)", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task InlineMethod_AllFiles_SkipsSelfReferencesAndStillInlinesOrdinary()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("static void Ping()", after, StringComparison.Ordinal);
        Assert.Contains("static string Describe", after, StringComparison.Ordinal);
        Assert.Contains("static void Pong()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("static string Plain", after, StringComparison.Ordinal);
        Assert.Contains("\"plain(\" + 8 + \")\"", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task InlineMethod_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Ping",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.MethodIsRecursive, ex.ErrorCode);
        Assert.Equal("Method 'Ping' refers to itself (method group or nameof) and cannot be removed after inlining.", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task InlineMethod_AttributeNameof_StillInlinesAndRemoves()
    {
        const string source = """
            using System;

            class Program
            {
                [Obsolete(nameof(Ping))]
                static void Ping()
                {
                    Console.WriteLine("ping");
                }

                static void Main()
                {
                    Ping();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Ping"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("static void Ping()", after, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine(\"ping\")", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task InlineMethod_QualifiedNameofOtherType_StillInlinesAndRemoves()
    {
        const string source = """
            using System;

            class Other
            {
                public static string Describe { get; } = "other";
            }

            class Program
            {
                static string Describe(int x) => nameof(Other.Describe) + "(" + x + ")";

                static void Main()
                {
                    Console.WriteLine(Describe(7));
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Describe"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("static string Describe(int x)", after, StringComparison.Ordinal);
        Assert.Contains("nameof(Other.Describe)", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task InlineMethod_ShadowedLocalNameof_StillInlinesAndRemoves()
    {
        const string source = """
            using System;

            class Program
            {
                static void Ping()
                {
                    int Ping = 1;
                    Console.WriteLine(nameof(Ping));
                }

                static void Main()
                {
                    Ping();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Ping"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("static void Ping()", after, StringComparison.Ordinal);
        Assert.Contains("int Ping = 1;", after, StringComparison.Ordinal);
        Assert.Contains("nameof(Ping)", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task InlineMethod_DefaultParameterNameof_ThrowsMethodIsRecursive()
    {
        const string source = """
            using System;

            class Program
            {
                static string Ping(string s = nameof(Ping)) => s;

                static void Main()
                {
                    Console.WriteLine(Ping());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Ping"
            }));

        Assert.Equal(ErrorCodes.MethodIsRecursive, ex.ErrorCode);
        Assert.Equal("Method 'Ping' refers to itself (method group or nameof) and cannot be removed after inlining.", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string fileName = "Program.cs")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpBatch7_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, fileName);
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
            var errors = new List<string>();
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var document = Context.GetDocumentByPath(path);
                if (document == null)
                    continue;
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                var compilation = await document.WithText(text).Project.GetCompilationAsync();
                Assert.NotNull(compilation);
                errors.AddRange(compilation.GetDiagnostics()
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => d.ToString()));
                break;
            }

            return errors;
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
