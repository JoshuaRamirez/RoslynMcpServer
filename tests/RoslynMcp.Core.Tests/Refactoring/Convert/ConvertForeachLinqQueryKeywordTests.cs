using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2997: convert_foreach_linq preferQuerySyntax pasted
/// query contextual keywords (foreach (var group in groups), and explicit
/// element types such as foreach (group item in items)) unescaped, which
/// failed to parse (CS1001 / CS0745 / CS1031).
/// </summary>
public class ConvertForeachLinqQueryKeywordTests
{
    private const string GroupSource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        public static class Program
        {
            public static void Main()
            {
                var groups = new List<string> { "a", "bb", "ccc" };
                var result = new List<int>();
                foreach (var group in groups)
                {
                    if (group.Length > 1)
                        result.Add(group.Length);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    private const string OrdinarySource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        public static class Program
        {
            public static void Main()
            {
                var items = new List<string> { "a", "bb", "ccc" };
                var result = new List<int>();
                foreach (var item in items)
                {
                    if (item.Length > 1)
                        result.Add(item.Length);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    [SkippableFact]
    public async Task PreferQuerySyntax_GroupIdentifier_EscapesAndCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GroupSource);

        var result = await new ConvertForeachLinqOperation(workspace.Context).ExecuteAsync(new ConvertForeachLinqParams
        {
            SourceFile = workspace.SourcePath,
            Line = FindLine(GroupSource, "foreach (var group in groups)"),
            PreferQuerySyntax = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("foreach", after, StringComparison.Ordinal);
        Assert.Contains("from @group in groups", after, StringComparison.Ordinal);
        Assert.Contains("where @group.Length > 1", after, StringComparison.Ordinal);
        Assert.Contains("select @group.Length", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task PreferQuerySyntax_OrdinaryIdentifier_UnchangedQueryForm()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OrdinarySource);

        var result = await new ConvertForeachLinqOperation(workspace.Context).ExecuteAsync(new ConvertForeachLinqParams
        {
            SourceFile = workspace.SourcePath,
            Line = FindLine(OrdinarySource, "foreach (var item in items)"),
            PreferQuerySyntax = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("from item in items", after, StringComparison.Ordinal);
        Assert.DoesNotContain("@item", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task PreferQuerySyntaxFalse_GroupIdentifier_UsesMethodSyntax()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GroupSource);

        var result = await new ConvertForeachLinqOperation(workspace.Context).ExecuteAsync(new ConvertForeachLinqParams
        {
            SourceFile = workspace.SourcePath,
            Line = FindLine(GroupSource, "foreach (var group in groups)"),
            PreferQuerySyntax = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains(".Where(", after, StringComparison.Ordinal);
        Assert.Contains(".Select(", after, StringComparison.Ordinal);
        Assert.DoesNotContain("from ", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    private const string SimpleTypeSource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        public class group
        {
            public int Length => 2;
        }

        public static class Program
        {
            public static void Main()
            {
                var items = new List<group> { new group() };
                var result = new List<int>();
                foreach (group item in items)
                {
                    result.Add(item.Length);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    private const string GenericTypeSource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        public class group
        {
            public int Length => 2;
        }

        public static class Program
        {
            public static void Main()
            {
                var items = new List<List<group>> { new List<group> { new group() } };
                var result = new List<int>();
                foreach (List<group> item in items)
                {
                    result.Add(item.Count);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    private const string ArrayTypeSource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        public class group
        {
            public int Length => 2;
        }

        public static class Program
        {
            public static void Main()
            {
                var items = new List<group[]> { new[] { new group() } };
                var result = new List<int>();
                foreach (group[] item in items)
                {
                    result.Add(item.Length);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    private const string QualifiedTypeSource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        namespace Ns
        {
            public class group
            {
                public int Length => 2;
            }
        }

        public static class Program
        {
            public static void Main()
            {
                var items = new List<Ns.group> { new Ns.group() };
                var result = new List<int>();
                foreach (Ns.group item in items)
                {
                    result.Add(item.Length);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    private const string AlreadyEscapedTypeSource = """
        using System;
        using System.Collections.Generic;
        using System.Linq;

        public class group
        {
            public int Length => 2;
        }

        public static class Program
        {
            public static void Main()
            {
                var items = new List<group> { new group() };
                var result = new List<int>();
                foreach (@group item in items)
                {
                    result.Add(item.Length);
                }
                Console.WriteLine(string.Join(",", result));
            }
        }
        """;

    [SkippableFact]
    public async Task PreferQuerySyntax_SimpleElementType_EscapesAndCompiles()
    {
        await AssertQueryTypeEscapesAndCompiles(
            SimpleTypeSource,
            "foreach (group item in items)",
            "from @group item in items");
    }

    [SkippableFact]
    public async Task PreferQuerySyntax_GenericElementType_EscapesAndCompiles()
    {
        await AssertQueryTypeEscapesAndCompiles(
            GenericTypeSource,
            "foreach (List<group> item in items)",
            "from List<@group> item in items");
    }

    [SkippableFact]
    public async Task PreferQuerySyntax_ArrayElementType_EscapesAndCompiles()
    {
        await AssertQueryTypeEscapesAndCompiles(
            ArrayTypeSource,
            "foreach (group[] item in items)",
            "from @group[] item in items");
    }

    [SkippableFact]
    public async Task PreferQuerySyntax_QualifiedElementType_EscapesAndCompiles()
    {
        await AssertQueryTypeEscapesAndCompiles(
            QualifiedTypeSource,
            "foreach (Ns.group item in items)",
            "from Ns.@group item in items");
    }

    [SkippableFact]
    public async Task PreferQuerySyntax_AlreadyEscapedElementType_DoesNotDoubleEscape()
    {
        await AssertQueryTypeEscapesAndCompiles(
            AlreadyEscapedTypeSource,
            "foreach (@group item in items)",
            "from @group item in items");
    }

    private static async Task AssertQueryTypeEscapesAndCompiles(string source, string foreachSnippet, string expectedAssignment)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);

        var result = await new ConvertForeachLinqOperation(workspace.Context).ExecuteAsync(new ConvertForeachLinqParams
        {
            SourceFile = workspace.SourcePath,
            Line = FindLine(source, foreachSnippet),
            PreferQuerySyntax = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("foreach", after, StringComparison.Ordinal);
        Assert.Contains(expectedAssignment, after, StringComparison.Ordinal);
        Assert.DoesNotContain("@@", after, StringComparison.Ordinal);
        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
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
}
