using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1182: ImplementAbstractOperation.CreateParameter
/// used Identifier(parameter.Name) and dropped params / defaults, so
/// overriding <c>void M(int @class, params string[] items)</c> emitted
/// <c>int class</c> (CS1001) and dropped <c>params</c> / defaults.
/// </summary>
public class ImplementAbstractParameterTests
{
    private const string Source = """
        using System;

        public abstract class Base
        {
            public abstract void M(int @class, params string[] items);

            public abstract void Greet(string name = "world");
        }

        public class Derived : Base
        {
        }
        """;

    [SkippableFact]
    public async Task ImplementAbstract_EscapesKeywordParamsAndCopiesDefaults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ImplementAbstractOperation(workspace.Context).ExecuteAsync(new ImplementAbstractParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Derived",
            ThrowNotImplemented = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        var derived = after[after.IndexOf("class Derived", StringComparison.Ordinal)..];
        Assert.Equal(
            "public override void M(int @class, params string[] items)",
            MethodSignature(derived, "M("));
        Assert.Equal(
            "public override void Greet(string name = \"world\")",
            MethodSignature(derived, "Greet("));
        Assert.DoesNotContain("int class", derived, StringComparison.Ordinal);
        Assert.DoesNotContain("void M(int @class, string[] items)", derived, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ImplementAbstract_PrivateBaseConstDefault_EmitsLiteral()
    {
        const string source = """
            using System;

            public abstract class Base
            {
                private const int K = 3;

                public abstract void M(int n = K);
            }

            public class Derived : Base
            {
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new ImplementAbstractOperation(workspace.Context).ExecuteAsync(new ImplementAbstractParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Derived",
            ThrowNotImplemented = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        var derived = after[after.IndexOf("class Derived", StringComparison.Ordinal)..];
        Assert.Equal(
            "public override void M(int n = 3)",
            MethodSignature(derived, "M("));
        Assert.DoesNotContain("n = K", derived, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ImplementAbstract_RefReadonlyParameter_KeepsModifier()
    {
        const string source = """
            public abstract class Base
            {
                public abstract void M(ref readonly int value);
            }

            public class Derived : Base
            {
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new ImplementAbstractOperation(workspace.Context).ExecuteAsync(new ImplementAbstractParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Derived",
            ThrowNotImplemented = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        var derived = after[after.IndexOf("class Derived", StringComparison.Ordinal)..];
        Assert.Equal(
            "public override void M(ref readonly int value)",
            MethodSignature(derived, "M("));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string MethodSignature(string text, string methodNeedle)
    {
        var start = text.IndexOf("void " + methodNeedle, StringComparison.Ordinal);
        Assert.True(start >= 0, text);
        var lineStart = text.LastIndexOf('\n', start);
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var end = text.IndexOf(')', start);
        Assert.True(end > start, text);
        var flat = text[lineStart..(end + 1)].Replace("\n", " ");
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpImplementAbstractParams_" + Guid.NewGuid().ToString("N"));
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
