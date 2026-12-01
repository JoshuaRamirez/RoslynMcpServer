using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3642: WithMethodName used Identifier(newName),
/// so converting <c>void @class()</c> with renameToAsync false rewrote
/// callers as <c>class();</c> (CS1001).
/// </summary>
public class ConvertToAsyncEscapedCallSiteNameTests
{
    private const string Source = """
        using System.Threading.Tasks;

        public class Worker
        {
            public void Run() => @class();

            public void @class()
            {
                Task.Delay(1);
            }

            public void Ordinary()
            {
                Task.Delay(1);
            }

            public void CallOrdinary() => Ordinary();
        }
        """;

    [SkippableFact]
    public async Task ConvertToAsync_RenameToAsyncFalse_EscapesKeywordCallSite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "class",
            RenameToAsync = false,
            UpdateCallers = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public async Task @class()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("public async Task class()", after, StringComparison.Ordinal);
        var runLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public void Run(", StringComparison.Ordinal));
        Assert.Equal("public void Run() => @class();", runLine);
        Assert.DoesNotContain("=> class();", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ConvertToAsync_OrdinaryName_StillRewritesCaller()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Ordinary",
            RenameToAsync = false,
            UpdateCallers = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public async Task Ordinary()", after, StringComparison.Ordinal);
        var callLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public void CallOrdinary(", StringComparison.Ordinal));
        Assert.Equal("public void CallOrdinary() => Ordinary();", callLine);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ConvertToAsync_RenameToAsyncTrue_StillEmitsClassAsync()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "class",
            RenameToAsync = true,
            UpdateCallers = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public async Task classAsync()", after, StringComparison.Ordinal);
        var runLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public void Run(", StringComparison.Ordinal));
        Assert.Equal("public void Run() => classAsync();", runLine);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpConvertAsyncCallSite_" + Guid.NewGuid().ToString("N"));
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
