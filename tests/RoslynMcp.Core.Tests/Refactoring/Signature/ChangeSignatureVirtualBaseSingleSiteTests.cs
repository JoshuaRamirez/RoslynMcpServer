using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Signature;

/// <summary>
/// Regression tests for #3573: change_signature single-site Add on a virtual
/// base rewrote only the base declaration and left overrides with the old
/// arity (CS0115) while reporting success. allFiles already skipped bases
/// that have overrides via <c>FindOverridesAsync</c> in <c>TryChangeOneAsync</c>.
/// </summary>
public class ChangeSignatureVirtualBaseSingleSiteTests
{
    private const string Source = """
        using System;

        public class Base
        {
            public virtual void M(int x) { Console.WriteLine("base " + x); }
        }

        public class Derived : Base
        {
            public override void M(int x) { Console.WriteLine("derived " + x); }
        }

        public class Ordinary
        {
            public void M(int x) { Console.WriteLine("ordinary " + x); }
        }

        public class OpenBase
        {
            public virtual void M(int x) { Console.WriteLine("open " + x); }
        }
        """;

    [SkippableFact]
    public async Task SingleSite_AddOnVirtualBaseWithOverrides_ThrowsInvalidSymbolKind()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Change(workspace, "M", "public virtual void M(int x) { Console.WriteLine(\"base \""));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.Contains("override", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_AddOnVirtualBaseWithOverrides_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Change(workspace, "M", "public virtual void M(int x) { Console.WriteLine(\"base \"", preview: true));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task AllFiles_Add_SkipsVirtualBaseWithOverrides()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new ChangeSignatureOperation(workspace.Context).ExecuteAsync(new ChangeSignatureParams
        {
            AllFiles = true,
            Parameters = AddY()
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        // Base with overrides stays at the old arity; OpenBase (no overrides)
        // and Ordinary still get the new parameter.
        Assert.Contains(@"public virtual void M(int x) { Console.WriteLine(""base """, text, StringComparison.Ordinal);
        Assert.Contains("public override void M(int x)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("override void M(int x,", text, StringComparison.Ordinal);
        Assert.Matches(@"public void M\(int x,\s*int y\s*=\s*0\)", text);
        Assert.Matches(@"public virtual void M\(int x,\s*int y\s*=\s*0\).*open", text);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_AddOnVirtualBaseWithoutOverrides_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Change(workspace, "M", "public virtual void M(int x) { Console.WriteLine(\"open \"");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"public virtual void M\(int x,\s*int y\s*=\s*0\)", text);
        Assert.Contains("open", text, StringComparison.Ordinal);
        Assert.Contains("public virtual void M(int x) { Console.WriteLine(\"base \"", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_AddOnOrdinaryMethod_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Change(workspace, "M", "public void M(int x)");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"public void M\(int x,\s*int y\s*=\s*0\)", text);
        Assert.Contains("ordinary", text, StringComparison.Ordinal);
        Assert.Contains("public virtual void M(int x) { Console.WriteLine(\"base \"", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Change(
        TempWorkspace workspace,
        string methodName,
        string declarationSnippet,
        bool preview = false)
    {
        var line = FindLine(Source, declarationSnippet);
        var nameIndex = declarationSnippet.IndexOf(methodName + "(", StringComparison.Ordinal);
        var column = ColumnOf(Source, declarationSnippet) + nameIndex;
        return new ChangeSignatureOperation(workspace.Context).ExecuteAsync(new ChangeSignatureParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = methodName,
            Line = line,
            Column = column,
            Preview = preview,
            Parameters = AddY()
        });
    }

    private static ParameterChange[] AddY() =>
    [
        new() { OriginalName = "x", Name = "x", NewPosition = 0 },
        new() { Name = "y", Type = "int", DefaultValue = "0", NewPosition = 1 }
    ];

    private static int FindLine(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");
        return source[..index].Count(c => c == '\n') + 1;
    }

    private static int ColumnOf(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");
        var lineStart = source.LastIndexOf('\n', index) + 1;
        return index - lineStart + 1;
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeSigVirtualBase_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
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
