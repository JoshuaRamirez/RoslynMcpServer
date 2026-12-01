using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3192: extract_interface dropped [UnscopedRef] from
/// struct members, so the existing implementations failed CS9102.
/// </summary>
public class ExtractInterfaceUnscopedRefTests
{
    private const string Source = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        using System.Runtime.InteropServices;

        namespace App;

        public struct Cell
        {
            private int _value;
            [UnscopedRef] public Span<int> AsSpan() => MemoryMarshal.CreateSpan(ref _value, 1);
            [UnscopedRef] public Span<int> Items => MemoryMarshal.CreateSpan(ref _value, 1);
            public int Get() => _value;
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_CopiesUnscopedRefOntoInterfaceMembers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "Foo.cs");

        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Cell",
            InterfaceName = "ICell",
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("interface ICell", after, StringComparison.Ordinal);
        Assert.True(after.Contains(": ICell", StringComparison.Ordinal) || after.Contains(":ICell", StringComparison.Ordinal), after);
        Assert.Contains("UnscopedRef", after, StringComparison.Ordinal);
        Assert.Contains("AsSpan()", after, StringComparison.Ordinal);
        Assert.Contains("Items", after, StringComparison.Ordinal);

        // The interface members (not only the struct) must carry the attribute.
        var interfaceStart = after.IndexOf("interface ICell", StringComparison.Ordinal);
        var interfaceEnd = after.IndexOf("public struct Cell", StringComparison.Ordinal);
        Assert.True(interfaceStart >= 0 && interfaceEnd > interfaceStart);
        var iface = after[interfaceStart..interfaceEnd];
        Assert.Contains("UnscopedRef", iface, StringComparison.Ordinal);
        Assert.Contains("AsSpan()", iface, StringComparison.Ordinal);
        Assert.Contains("Items", iface, StringComparison.Ordinal);

        var errors = await workspace.GetErrorDiagnosticsAsync();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [SkippableFact]
    public async Task ExtractInterface_OrdinaryMemberWithoutUnscopedRef_Unchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "Foo.cs");

        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Cell",
            InterfaceName = "ICell",
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var interfaceStart = after.IndexOf("interface ICell", StringComparison.Ordinal);
        var interfaceEnd = after.IndexOf("public struct Cell", StringComparison.Ordinal);
        var iface = after[interfaceStart..interfaceEnd];
        Assert.Contains("int Get();", iface, StringComparison.Ordinal);
        // Get() itself must not pick up the attribute.
        Assert.DoesNotContain("UnscopedRef] public int Get", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("UnscopedRef] int Get", iface, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ExtractInterface_Preview_CopiesUnscopedRefAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "Foo.cs");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Cell",
            InterfaceName = "ICell",
            AddInterfaceToType = true,
            SeparateFile = false,
            Preview = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        var snippets = string.Join("\n", result.PendingChanges?.Select(c => c.AfterSnippet) ?? []);
        Assert.Contains("UnscopedRef", snippets, StringComparison.Ordinal);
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
