using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3653: move_type_to_file symbolName "class"
/// did not find a type declared as <c>@class</c>.
/// </summary>
public class MoveTypeToFileKeywordTypeNameTests
{
    private const string Source = """
        public class @class
        {
            public int Value { get; set; }
        }

        public class Widget
        {
            public int Size { get; set; }
        }
        """;

    private const string NamespacedSource = """
        namespace Ns
        {
            public class @class
            {
                public int Value { get; set; }
            }

            public class Widget
            {
                public int Size { get; set; }
            }
        }
        """;

    private const string NestedBillingSource = """
        namespace Company.Billing
        {
            public class @class
            {
                public int Value { get; set; }
            }
        }
        """;

    [Theory]
    [InlineData("Ns.@class", "Ns.class")]
    [InlineData("global::Ns.@class", "global::Ns.class")]
    [InlineData("Billing.@class", "Billing.class")]
    [InlineData("Company.Billing.@class", "Company.Billing.class")]
    [InlineData("Ns.class", "Ns.class")]
    [InlineData("@class", "class")]
    [InlineData("Box`1", "Box`1")]
    public void NormalizeQualifiedTypeName_StripsAtPerSegment(string input, string expected)
    {
        Assert.Equal(expected, SyntaxIdentifierValidation.NormalizeQualifiedTypeName(input));
    }

    [SkippableFact]
    public async Task MoveTypeToFile_SymbolNameClass_FindsAtClass()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpMoveTypeClass_");
        var target = Path.Combine(workspace.DirectoryPath, "MovedClass.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "class",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(File.Exists(target), target);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("class @class", moved, StringComparison.Ordinal);
        Assert.Contains("public int Value", moved, StringComparison.Ordinal);
        var remaining = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.DoesNotContain("class @class", remaining, StringComparison.Ordinal);
        Assert.Contains("class Widget", remaining, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToFile_SymbolNameAtClass_AlsoFindsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpMoveTypeAtClass_");
        var target = Path.Combine(workspace.DirectoryPath, "MovedClass.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "@class",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("class @class", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToFile_OrdinaryName_Unchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source, "RoslynMcpMoveTypeWidget_");
        var target = Path.Combine(workspace.DirectoryPath, "Widget.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Widget",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Contains("class Widget", moved, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableTheory]
    [InlineData("Ns.@class")]
    [InlineData("global::Ns.@class")]
    public async Task MoveTypeToFile_QualifiedAtClass_FindsType(string symbolName)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespacedSource, "RoslynMcpMoveTypeQualAtClass_");
        var target = Path.Combine(workspace.DirectoryPath, "MovedClass.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbolName,
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal("namespace Ns;", FirstLine(moved, "namespace "));
        Assert.Equal("public class @class", FirstLine(moved, "public class @class"));
        var remaining = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.DoesNotContain("class @class", remaining, StringComparison.Ordinal);
        Assert.Contains("class Widget", remaining, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToFile_NestedNamespaceBillingAtClass_FindsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedBillingSource, "RoslynMcpMoveTypeBillingAtClass_");
        var target = Path.Combine(workspace.DirectoryPath, "MovedClass.cs");
        var result = await new MoveTypeToFileOperation(workspace.Context).ExecuteAsync(new MoveTypeToFileParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Billing.@class",
            TargetFile = target,
            CreateTargetFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var moved = Normalize(await File.ReadAllTextAsync(target));
        Assert.Equal("namespace Company.Billing;", FirstLine(moved, "namespace "));
        Assert.Equal("public class @class", FirstLine(moved, "public class @class"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableTheory]
    [InlineData("Ns.@class")]
    [InlineData("global::Ns.@class")]
    public async Task MoveTypeToNamespace_QualifiedAtClass_FindsType(string symbolName)
    {
        const string source = """
            namespace Ns
            {
                public class @class
                {
                    public int Value { get; set; }
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source, "RoslynMcpMoveNsQualAtClass_");
        var result = await new MoveTypeToNamespaceOperation(workspace.Context).ExecuteAsync(new MoveTypeToNamespaceParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = symbolName,
            TargetNamespace = "New.Ns"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await FindFileContainingAsync(workspace.DirectoryPath, "class @class"));
        Assert.Equal("namespace New.Ns", NamespaceName(after));
        Assert.Equal("public class @class", FirstLine(after, "public class @class"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task MoveTypeToNamespace_NestedNamespaceBillingAtClass_FindsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedBillingSource, "RoslynMcpMoveNsBillingAtClass_");
        var result = await new MoveTypeToNamespaceOperation(workspace.Context).ExecuteAsync(new MoveTypeToNamespaceParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Billing.@class",
            TargetNamespace = "New.Ns"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await FindFileContainingAsync(workspace.DirectoryPath, "class @class"));
        Assert.Equal("namespace New.Ns", NamespaceName(after));
        Assert.Equal("public class @class", FirstLine(after, "public class @class"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string FirstLine(string text, string prefix)
    {
        var line = text.Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        Assert.False(string.IsNullOrEmpty(line), text);
        return line!;
    }

    private static string NamespaceName(string text)
    {
        var line = FirstLine(text, "namespace ");
        return line.TrimEnd('{', ';').TrimEnd();
    }

    private static async Task<string> FindFileContainingAsync(string directory, string fragment)
    {
        foreach (var path in Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var text = await File.ReadAllTextAsync(path);
            if (text.Contains(fragment, StringComparison.Ordinal))
                return text;
        }

        throw new InvalidOperationException($"No .cs file in {directory} contains '{fragment}'.");
    }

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

        public async Task<IReadOnlyList<string>> GetProjectErrorDiagnosticsAsync()
        {
            var document = Context.GetDocumentByPath(SourcePath)
                ?? Context.Solution.Projects.SelectMany(p => p.Documents).FirstOrDefault();
            Assert.NotNull(document);
            var project = document.Project;
            foreach (var path in Directory.GetFiles(DirectoryPath, "*.cs"))
            {
                var text = Microsoft.CodeAnalysis.Text.SourceText.From(await File.ReadAllTextAsync(path));
                var existing = project.Documents.FirstOrDefault(d =>
                    string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
                project = existing != null
                    ? existing.WithText(text).Project
                    : project.AddDocument(Path.GetFileName(path), text, filePath: path).Project;
            }

            var compilation = await project.GetCompilationAsync();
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
