using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1311: ImplementAbstractOperation.CreateMethodStub
/// used TypeParameter(tp.Name), so an abstract <c>void M&lt;@class&gt;(@class x)</c>
/// was overridden as <c>M&lt;class&gt;</c> (CS1001).
/// </summary>
public class ImplementAbstractKeywordTypeParameterTests
{
    private const string Source = """
        using System;

        public abstract class Base
        {
            public abstract void M<@class>(@class x);
            public abstract void Ordinary<T>(T item);
        }

        public class Worker : Base
        {
        }
        """;

    [SkippableFact]
    public async Task ImplementAbstract_EscapesKeywordTypeParameters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ImplementAbstractOperation(workspace.Context).ExecuteAsync(new ImplementAbstractParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Worker",
            ThrowNotImplemented = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var worker = TypeText(after, "class Worker");
        Assert.Equal("public override void M<@class>(@class x)", MethodSignature(worker, "M"));
        Assert.Equal("public override void Ordinary<T>(T item)", MethodSignature(worker, "Ordinary"));
        Assert.DoesNotContain("M<class>", worker, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string TypeText(string after, string typeHeader)
    {
        var start = after.IndexOf(typeHeader, StringComparison.Ordinal);
        Assert.True(start >= 0, after);
        return after[start..];
    }

    private static string MethodSignature(string text, string methodName)
    {
        var needle = "void " + methodName + "<";
        var start = text.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        var lineStart = text.LastIndexOf('\n', start);
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var end = text.IndexOf(')', start);
        Assert.True(end > start, text);
        var flat = text[lineStart..(end + 1)].Replace("\r", string.Empty).Replace("\n", " ");
        return System.Text.RegularExpressions.Regex.Replace(flat, @"\s+", " ").Trim();
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpImplAbsKwTypeParam_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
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
