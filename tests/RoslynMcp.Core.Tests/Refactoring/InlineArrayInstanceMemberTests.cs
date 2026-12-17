using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3204: generate_property / introduce_field added a
/// second instance field to an <c>[InlineArray]</c> struct (CS9169) while
/// reporting success. Static members and wrapping the existing element field
/// remain allowed.
/// </summary>
public class InlineArrayInstanceMemberTests
{
    private const string Source = """
        using System;
        using System.Runtime.CompilerServices;

        [InlineArray(4)]
        public struct Buffer4
        {
            private int _element;

            public int Sum()
            {
                int factor = 3;
                int total = 0;
                foreach (var x in this)
                    total += x * factor;
                return total;
            }
        }

        public class Holder
        {
            public int Run()
            {
                int n = 1;
                return n + 1;
            }
        }
        """;

    [SkippableFact]
    public async Task GenerateProperty_InstanceAutoPropertyOnInlineArray_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new GeneratePropertyOperation(workspace.Context).ExecuteAsync(new GeneratePropertyParams
            {
                SourceFile = workspace.SourcePath,
                TypeName = "Buffer4",
                PropertyName = "Count",
                PropertyType = "int"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("InlineArray", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task GenerateProperty_InstanceAutoPropertyOnInlineArray_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new GeneratePropertyOperation(workspace.Context).ExecuteAsync(new GeneratePropertyParams
            {
                SourceFile = workspace.SourcePath,
                TypeName = "Buffer4",
                PropertyName = "Count",
                PropertyType = "int",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task GenerateProperty_WrapExistingElementField_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new GeneratePropertyOperation(workspace.Context).ExecuteAsync(new GeneratePropertyParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Buffer4",
            FieldName = "_element"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("_element", text, StringComparison.Ordinal);
        Assert.Contains("Element", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateProperty_AllFiles_SkipsInlineArrayAndStillGeneratesOnOrdinaryType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new GeneratePropertyOperation(workspace.Context).ExecuteAsync(new GeneratePropertyParams
        {
            AllFiles = true,
            PropertyName = "Count",
            PropertyType = "int"
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        var bufferStart = text.IndexOf("struct Buffer4", StringComparison.Ordinal);
        var holderStart = text.IndexOf("class Holder", StringComparison.Ordinal);
        Assert.InRange(bufferStart, 0, holderStart - 1);
        var bufferSlice = text[bufferStart..holderStart];
        Assert.DoesNotContain("int Count", bufferSlice, StringComparison.Ordinal);
        Assert.Contains("public int Count { get; set; }", text[holderStart..], StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_InstanceFieldOnInlineArray_ThrowsInvalidTargetType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var span = FindLocal(Source, "factor");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                FieldName = "_factor"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("InlineArray", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_StaticFieldOnInlineArray_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var span = FindLocal(Source, "factor");

        var result = await new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            FieldName = "_factor",
            IsStatic = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("static", text, StringComparison.Ordinal);
        Assert.Contains("_factor", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task IntroduceField_AllFiles_SkipsInlineArrayInstanceLocalsAndPromotesOrdinaryType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new IntroduceFieldOperation(workspace.Context).ExecuteAsync(new IntroduceFieldParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("int factor = 3;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("private int factor", text, StringComparison.Ordinal);
        Assert.Contains("private int n = 1;", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static (int StartLine, int StartColumn, int EndLine, int EndColumn) FindLocal(string source, string name)
    {
        var needle = "int " + name + " =";
        var index = source.IndexOf(needle, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException(needle);
        var start = index + 4;
        var end = start + name.Length;
        return (LineCol(source, start).L, LineCol(source, start).C, LineCol(source, end).L, LineCol(source, end).C);
    }

    private static (int L, int C) LineCol(string source, int index)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n') { line++; column = 1; }
            else column++;
        }
        return (line, column);
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineArray_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <LangVersion>latest</LangVersion>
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
