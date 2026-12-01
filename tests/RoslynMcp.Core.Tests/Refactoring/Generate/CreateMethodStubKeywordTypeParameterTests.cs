using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1307 / #1309: CreateMethodStub used
/// TypeParameter(tp.Name), so implement_interface and generate_overrides
/// emitted a bare keyword for a verbatim type parameter such as
/// <c>void M&lt;@class&gt;(...)</c> (CS1001).
/// </summary>
public class CreateMethodStubKeywordTypeParameterTests
{
    private const string ImplementSource = """
        using System;

        public interface IWorker
        {
            void M<@class>(@class x);
            void Ordinary<T>(T item);
        }

        public class Worker : IWorker
        {
        }
        """;

    private const string OverrideSource = """
        public class Base
        {
            public virtual void M<@class>(@class x) { }
            public virtual void Ordinary<T>(T item) { }
        }

        public class Derived : Base
        {
        }
        """;

    [SkippableFact]
    public async Task ImplementInterface_EscapesKeywordTypeParameters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ImplementSource);
        var result = await new ImplementInterfaceOperation(workspace.Context).ExecuteAsync(new ImplementInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Worker",
            InterfaceName = "IWorker",
            ThrowNotImplemented = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var worker = TypeText(after, "class Worker");
        Assert.Equal("public void M<@class>(@class x)", MethodSignature(worker, "M"));
        Assert.Equal("public void Ordinary<T>(T item)", MethodSignature(worker, "Ordinary"));
        Assert.DoesNotContain("M<class>", worker, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task GenerateOverrides_EscapesKeywordTypeParameters()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OverrideSource);
        var result = await new GenerateOverridesOperation(workspace.Context).ExecuteAsync(new GenerateOverridesParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Derived",
            Members = ["M", "Ordinary"]
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var derived = TypeText(after, "class Derived");
        Assert.Equal("public override void M<@class>(@class x)", MethodSignature(derived, "M"));
        Assert.Equal("public override void Ordinary<T>(T item)", MethodSignature(derived, "Ordinary"));
        Assert.DoesNotContain("M<class>", derived, StringComparison.Ordinal);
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
        // Include modifiers on the same line / flattened span.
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpMethodStubKwTypeParam_" + Guid.NewGuid().ToString("N"));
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
