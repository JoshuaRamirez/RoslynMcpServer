using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3651: inlining a params method substituted
/// only the first argument, dropping the rest. Normal-form arguments
/// (<c>null</c>, collection expressions, a <c>string[]</c> passed to
/// <c>params object[]</c>) are passed through; expanded generic calls
/// emit the constructed element type; expanded params collections are
/// refused with <see cref="ErrorCodes.InvalidSelection"/>.
/// </summary>
public class InlineMethodParamsArgumentsTests
{
    [SkippableFact]
    public async Task InlineMethod_ParamsExpandedArguments_UsesAllArguments()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params int[] values) => values.Length;
                public int Run() => Sum(1, 2, 3);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsExpanded_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => new int[] { 1, 2, 3 }.Length;", UseLine(after));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsArrayArgument_SubstitutesTheArrayExpression()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params int[] values) => values.Length;
                public int Run() => Sum(new[] { 1, 2, 3 });
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsArray_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        var use = UseLine(after);
        Assert.True(
            use is "public int Run() => new[] { 1, 2, 3 }.Length;"
                or "public int Run() => (new[] { 1, 2, 3 }).Length;",
            use);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsExistingArrayVariable_SubstitutesTheVariable()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params int[] values) => values.Length;
                public int Run()
                {
                    int[] nums = new[] { 1, 2, 3 };
                    return Sum(nums);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsVar_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("return nums.Length;", after, StringComparison.Ordinal);
        Assert.DoesNotContain("new int[] { nums }", after, StringComparison.Ordinal);
        Assert.DoesNotContain("new int[] {nums}", after, StringComparison.Ordinal);
        Assert.Equal("return nums.Length;", ReturnLine(after));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_NonParams_Unchanged()
    {
        const string source = """
            public class Worker
            {
                public int Add(int x, int y) => x + y;
                public int Run() => Add(1, 2);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNonParams_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Add"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => 1 + 2;", UseLine(after));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsNullArgument_IntArray_PassesNullThrough()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params int[] values) => Identity(values);
                public int Identity(int[] values) => values?.Length ?? 0;
                public int Run() => Sum(null);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsNullInt_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => Identity(null);", UseLine(after));
        Assert.DoesNotContain("new int[] { null }", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsNullArgument_StringArray_PassesNullThrough()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params string[] values) => Identity(values);
                public int Identity(string[] values) => values?.Length ?? 0;
                public int Run() => Sum(null);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsNullStr_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => Identity(null);", UseLine(after));
        Assert.DoesNotContain("new string[] { null }", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsCollectionExpression_PassesTheCollectionThrough()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params int[] values) => Identity(values);
                public int Identity(int[] values) => values.Length;
                public int Run() => Sum([1, 2, 3]);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsCollExpr_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => Identity([1, 2, 3]);", UseLine(after));
        Assert.DoesNotContain("new int[] { [1, 2, 3] }", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsStringArrayPassedToObjectArray_PassesTheArrayThrough()
    {
        const string source = """
            public class Worker
            {
                public int Sum(params object[] values) => Identity(values);
                public int Identity(object[] values) => values.Length;
                public int Run()
                {
                    string[] arr = new[] { "a" };
                    return Sum(arr);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsStrToObj_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Sum"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("return Identity(arr);", ReturnLine(after));
        Assert.DoesNotContain("new object[] { arr }", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsGenericCount_EmitsConstructedElementType()
    {
        const string source = """
            public class Worker
            {
                public int Count<T>(params T[] values) => values.Length;
                public int Run() => Count(1, 2);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsGeneric_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Count"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => new int[] { 1, 2 }.Length;", UseLine(after));
        Assert.DoesNotContain("new T[]", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsConstructedGenericType_EmitsConstructedElementType()
    {
        const string source = """
            public class Box<T>
            {
                public static int Count(params T[] values) => values.Length;
            }

            public class Worker
            {
                public int Run() => Box<int>.Count(1, 2);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineParamsBox_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Count"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public int Run() => new int[] { 1, 2 }.Length;", UseLine(after));
        Assert.DoesNotContain("new T[]", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsListExpanded_ThrowsInvalidSelection()
    {
        await AssertExpandedParamsCollectionRefusedAsync(
            """
            using System.Collections.Generic;

            public class Worker
            {
                public int Count(params List<int> values) => values.Count;
                public int Run() => Count(1, 2, 3);
            }
            """,
            "RoslynMcpInlineParamsList_",
            "List<int>");
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsSpanExpanded_ThrowsInvalidSelection()
    {
        await AssertExpandedParamsCollectionRefusedAsync(
            """
            using System;

            public class Worker
            {
                public int Count(params Span<int> values) => values.Length;
                public int Run() => Count(1, 2, 3);
            }
            """,
            "RoslynMcpInlineParamsSpan_",
            "Span<int>");
    }

    [SkippableFact]
    public async Task InlineMethod_ParamsReadOnlySpanExpanded_ThrowsInvalidSelection()
    {
        await AssertExpandedParamsCollectionRefusedAsync(
            """
            using System;

            public class Worker
            {
                public int Count(params ReadOnlySpan<int> values) => values.Length;
                public int Run() => Count(1, 2, 3);
            }
            """,
            "RoslynMcpInlineParamsRos_",
            "ReadOnlySpan<int>");
    }

    private static async Task AssertExpandedParamsCollectionRefusedAsync(
        string source, string prefix, string typeDisplay)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source, prefix);
        var operation = new InlineMethodOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Count"
            }));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(
            $"Cannot inline method 'Count': expanded params parameter 'values' has a non-array type '{typeDisplay}' and cannot be inlined.",
            ex.Message);
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string UseLine(string after) =>
        after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Contains(" Use(", StringComparison.Ordinal)
                || line.Contains(" Run(", StringComparison.Ordinal))!;

    private static string ReturnLine(string after) =>
        after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("return ", StringComparison.Ordinal))!;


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
                    <LangVersion>latest</LangVersion>
                    <Nullable>enable</Nullable>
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
