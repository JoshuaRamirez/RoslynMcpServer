using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1200: CreateInterfaceMethod omitted
/// ConstraintClauses, so extract_interface dropped
/// <c>where T : class, new()</c> and the implementing type failed
/// with CS0425.
/// </summary>
public class ExtractInterfaceMethodConstraintTests
{
    private const string Source = """
        public class Worker
        {
            public void M<T>() where T : class, new() { }

            public void Ordinary<T>(T item) { }
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_CopiesMethodLevelWhereConstraints()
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
        var after = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        var start = after.IndexOf("interface IWorker", StringComparison.Ordinal);
        Assert.True(start >= 0, after);
        var ifaceEnd = after.IndexOf("public class Worker", StringComparison.Ordinal);
        var iface = ifaceEnd > start ? after[start..ifaceEnd] : after[start..];
        Assert.Equal("void M<T>() where T : class, new();", MethodSignature(iface, "M<T>"));
        Assert.Equal("void Ordinary<T>(T item);", MethodSignature(iface, "Ordinary<T>"));
        Assert.DoesNotContain("void M<T>();", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string MethodSignature(string text, string methodNeedle)
    {
        var needle = "void " + methodNeedle;
        var start = text.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        var end = text.IndexOf(';', start);
        Assert.True(end > start, text);
        var flat = text[start..(end + 1)].Replace("\n", " ");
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractIfaceMethodWhere_" + Guid.NewGuid().ToString("N"));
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
