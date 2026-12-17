using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1194: CreateParameter omitted IsParams, so
/// extract_interface dropped <c>params</c> from methods and indexers and
/// the existing implementation failed with CS1501.
/// </summary>
public class ExtractInterfaceParamsModifierTests
{
    private const string Source = """
        public class Worker
        {
            public void Log(params string[] items) { }
            public int this[params int[] xs] => xs.Length;
            public void Ordinary(string[] items) { }
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_PreservesParamsOnMethodsAndIndexers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Worker",
            InterfaceName = "IWorker",
            SeparateFile = false,
            AddInterfaceToType = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var start = after.IndexOf("interface IWorker", StringComparison.Ordinal);
        Assert.True(start >= 0, after);
        var ifaceEnd = after.IndexOf("public class Worker", StringComparison.Ordinal);
        var iface = ifaceEnd > start ? after[start..ifaceEnd] : after[start..];
        Assert.Contains("void Log(params string[] items)", iface, StringComparison.Ordinal);
        Assert.Contains("int this[params int[] xs]", iface, StringComparison.Ordinal);
        Assert.Contains("void Ordinary(string[] items)", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("void Ordinary(params", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string ParamsSpanSource = """
        using System;

        public class Worker
        {
            public void SpanLog(params ReadOnlySpan<int> xs) { }
            public int this[params ReadOnlySpan<int> xs] => xs.Length;
        }

        public static class Caller
        {
            public static void Use(IWorker w) => w.SpanLog(1, 2, 3);
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_ParamsReadOnlySpan_EmitsParamsAloneAndExpandedCallSiteCompiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ParamsSpanSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Worker",
            InterfaceName = "IWorker",
            SeparateFile = false,
            AddInterfaceToType = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        var start = after.IndexOf("interface IWorker", StringComparison.Ordinal);
        Assert.True(start >= 0, after);
        var ifaceEnd = after.IndexOf("public class Worker", StringComparison.Ordinal);
        var iface = ifaceEnd > start ? after[start..ifaceEnd] : after[start..];
        Assert.Contains("void SpanLog(params", iface, StringComparison.Ordinal);
        Assert.Contains("ReadOnlySpan<int> xs", iface, StringComparison.Ordinal);
        Assert.Contains("this[params", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("scoped params", after, StringComparison.Ordinal);
        Assert.Contains("w.SpanLog(1, 2, 3)", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractIfaceParams_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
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
