using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Signature;

/// <summary>
/// Regression tests for #2968: change_signature single-site Add on an implicit
/// interface implementation rewrote only the implementation and left the
/// interface with the old arity (CS0535) while reporting success. allFiles
/// already skipped implementations via <c>IsEligible</c> /
/// <c>ImplementsAnyInterfaceMember</c>.
/// </summary>
public class ChangeSignatureInterfaceImplSingleSiteTests
{
    private const string Source = """
        using System;

        public interface IGreeter
        {
            void Greet(int n);
        }

        public class Greeter : IGreeter
        {
            public void Greet(int n) { Console.WriteLine("hi " + n); }
        }

        public class Ordinary
        {
            public void Greet(int n) { Console.WriteLine("ordinary " + n); }
        }
        """;

    [SkippableFact]
    public async Task SingleSite_AddOnInterfaceImplementation_ThrowsInvalidSymbolKind()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Change(workspace, "Greet", "public void Greet(int n) { Console.WriteLine(\"hi \""));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.Contains("interface", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_AddOnInterfaceImplementation_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Change(workspace, "Greet", "public void Greet(int n) { Console.WriteLine(\"hi \"", preview: true));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task AllFiles_Add_SkipsInterfaceImplementationAndRewritesOrdinary()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new ChangeSignatureOperation(workspace.Context).ExecuteAsync(new ChangeSignatureParams
        {
            AllFiles = true,
            Parameters = AddY()
        });

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("void Greet(int n);", text, StringComparison.Ordinal);
        Assert.Contains("public void Greet(int n) { Console.WriteLine(\"hi \"", text, StringComparison.Ordinal);
        Assert.Matches(@"public void Greet\(int n,\s*int y\s*=\s*0\)", text);
        Assert.Contains("ordinary", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_AddOnOrdinaryMethod_StillSucceeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Change(workspace, "Greet", "public void Greet(int n) { Console.WriteLine(\"ordinary \"");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Matches(@"public void Greet\(int n,\s*int y\s*=\s*0\)", text);
        Assert.Contains("ordinary", text, StringComparison.Ordinal);
        Assert.Contains("void Greet(int n);", text, StringComparison.Ordinal);
        Assert.Contains("public void Greet(int n) { Console.WriteLine(\"hi \"", text, StringComparison.Ordinal);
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
        new() { OriginalName = "n", Name = "n", NewPosition = 0 },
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeSigIfaceImpl_" + Guid.NewGuid().ToString("N"));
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
