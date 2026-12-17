using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3649: inlining a generic method that uses
/// <c>nameof(T)</c> left <c>nameof(T)</c> at the call site (CS0103).
/// </summary>
public class InlineMethodNameofTypeParameterTests
{
    [SkippableFact]
    public async Task InlineMethod_NameofMethodTypeParameter_BecomesStringLiteral()
    {
        const string source = """
            public class Worker
            {
                public string Tag<T>(T value) => nameof(T);

                public string Run() => Tag(42);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNameofTypeParam_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Tag"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public string Run() => \"T\";", UseLine(after));
        Assert.DoesNotContain("nameof(T)", after[after.IndexOf("Run(", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_NameofValueParameter_StillBecomesParameterName()
    {
        const string source = """
            public class Worker
            {
                public string Tag<T>(T value) => nameof(value);

                public string Run() => Tag(42);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNameofValueParam_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Tag"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public string Run() => \"value\";", UseLine(after));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_NameofClassTypeParameter_IsUnchanged()
    {
        const string source = """
            public class Box<T>
            {
                public string Tag(T value) => nameof(T);

                public string Run(T item) => Tag(item);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpInlineNameofClassTypeParam_");
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Tag"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public string Run(T item) => nameof(T);", UseLine(after));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string UseLine(string after) =>
        after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Contains(" Use(", StringComparison.Ordinal)
                || line.Contains(" Run(", StringComparison.Ordinal))!;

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
