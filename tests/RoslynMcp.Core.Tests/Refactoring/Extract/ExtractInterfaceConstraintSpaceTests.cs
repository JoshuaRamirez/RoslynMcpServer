using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #2601: extract_interface / extract_base_class
/// glued a newly added base type onto a following <c>where</c> clause
/// (<c>:IBoxwhere</c> / <c>:BoxBasewhere</c>).
/// </summary>
public class ExtractInterfaceConstraintSpaceTests
{
    private const string ConstrainedSource = """
        public class Base { }

        public class Box<T> where T : new()
        {
            public int Count() => 7;
        }

        public class Pool<T> : Base where T : class
        {
            public int Count() => 8;
        }

        public class Gadget
        {
            public int Size() => 3;
        }

        public struct Packet<T> where T : struct
        {
            public int Count() => 4;
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_GenericTypeWithWhere_SeparatesBaseTypeFromConstraint()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstrainedSource, "RoslynMcpExtractIfaceWhere_");
        var result = await ExtractInterface(workspace, "Box", "IBox");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("IBoxwhere", after, StringComparison.Ordinal);
        Assert.Contains(": IBox<T> where", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_ExistingBaseListWithWhere_SeparatesInterfaceFromConstraint()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstrainedSource, "RoslynMcpExtractIfaceWhereBase_");
        var result = await ExtractInterface(workspace, "Pool", "IPool");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("IPoolwhere", after, StringComparison.Ordinal);
        Assert.Contains("IPool<T> where", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_StructWithWhere_SeparatesBaseTypeFromConstraint()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstrainedSource, "RoslynMcpExtractIfaceWhereStruct_");
        var result = await ExtractInterface(workspace, "Packet", "IPacket");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("IPacketwhere", after, StringComparison.Ordinal);
        Assert.Contains(": IPacket<T> where", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_TypeWithoutConstraints_StillAddsInterface()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstrainedSource, "RoslynMcpExtractIfaceNoWhere_");
        var result = await ExtractInterface(workspace, "Gadget", "IGadget");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("IGadget", after, StringComparison.Ordinal);
        Assert.DoesNotContain("IGadgetwhere", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractBaseClass_GenericTypeWithWhere_SeparatesBaseTypeFromConstraint()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstrainedSource, "RoslynMcpExtractBaseWhere_");
        var result = await ExtractBase(workspace, "Box", "BoxBase", "Count");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.DoesNotContain("BoxBasewhere", after, StringComparison.Ordinal);
        Assert.Contains(": BoxBase<T> where", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_Preview_DoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstrainedSource, "RoslynMcpExtractIfaceWherePrev_");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var result = await ExtractInterface(workspace, "Box", "IBox", preview: true);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Preview);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        var snippets = string.Join("\n", result.PendingChanges?.Select(c => c.AfterSnippet) ?? []);
        Assert.DoesNotContain("IBoxwhere", snippets, StringComparison.Ordinal);
    }

    private static Task<RefactoringResult> ExtractInterface(
        TempWorkspace workspace, string typeName, string interfaceName, bool preview = false) =>
        new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            InterfaceName = interfaceName,
            AddInterfaceToType = true,
            SeparateFile = false,
            Preview = preview
        });

    private static Task<RefactoringResult> ExtractBase(
        TempWorkspace workspace, string typeName, string baseClassName, string member) =>
        new ExtractBaseClassOperation(workspace.Context).ExecuteAsync(new ExtractBaseClassParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = typeName,
            BaseClassName = baseClassName,
            Members = new[] { member }
        });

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
