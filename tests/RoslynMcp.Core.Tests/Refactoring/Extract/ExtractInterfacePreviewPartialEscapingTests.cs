using RoslynMcp.Contracts.Enums;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3648: extract_interface preview omitted type
/// arity, constraints were taken only from the selected partial, and
/// <c>@Item</c> / <c>@IWidget</c> were not escaped / found by ValueText.
/// <c>interfaceName</c> is compared and reported by ValueText, so
/// <c>@IWidget</c> collides with an existing <c>IWidget</c>, writes
/// <c>IWidget.cs</c>, and appears as <c>IWidget</c> in SymbolInfo.
/// </summary>
public class ExtractInterfacePreviewPartialEscapingTests
{
    private const string GenericSource = """
        namespace Demo;

        public class Box<T>
        {
            public T Value { get; set; }
        }
        """;

    private const string UnconstrainedPart = """
        namespace Demo;

        public partial class Box<T>
        {
            public T Value { get; set; }
        }
        """;

    private const string ConstrainedPart = """
        namespace Demo;

        public partial class Box<T> where T : class, new()
        {
        }
        """;

    private const string VerbatimSource = """
        public class @Item
        {
            public int Size { get; set; }
        }
        """;

    private const string WidgetSource = """
        public class Widget
        {
            public int Size { get; set; }
        }
        """;

    private const string ExistingIWidgetSource = """
        public interface IWidget
        {
        }

        public class Widget
        {
            public int Size { get; set; }
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_Preview_IncludesTypeArity()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GenericSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Box",
            InterfaceName = "IBox",
            Members = ["Value"],
            AddInterfaceToType = true,
            Preview = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(result.PendingChanges);
        var snippets = result.PendingChanges!.Select(c => c.AfterSnippet).Where(s => s != null).ToList();
        Assert.Contains("class Box<T> : IBox<T>", snippets);
        Assert.Contains(snippets, s => s!.Contains("interface IBox<T>", StringComparison.Ordinal));
        Assert.DoesNotContain("class Box : IBox", snippets);
        Assert.Equal(
            GenericSource.Replace("\r\n", "\n"),
            (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n"));
    }

    [SkippableFact]
    public async Task ExtractInterface_ConstraintsOnOtherPartial_AreCopied()
    {
        await using var workspace = await TempWorkspace.CreateAsync(UnconstrainedPart, extraFiles: new Dictionary<string, string>
        {
            ["Box.Constraints.cs"] = ConstrainedPart
        });
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Box",
            InterfaceName = "IBox",
            Members = ["Value"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public interface IBox<T>", after, StringComparison.Ordinal);
        Assert.Contains("where T : class, new()", after, StringComparison.Ordinal);
        Assert.Contains(": IBox<T>", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_TypeNameItem_FindsAtItem()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Item",
            InterfaceName = "ISize",
            Members = ["Size"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public interface ISize", TitleLine(after, "interface ISize"));
        Assert.Equal("public class @Item : ISize", TypeSignature(after, "public class @Item"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_TypeNameAtItem_AlsoFindsType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "@Item",
            InterfaceName = "ISize",
            Members = ["Size"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public interface ISize", TitleLine(after, "interface ISize"));
        Assert.Equal("public class @Item : ISize", TypeSignature(after, "public class @Item"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_AtIWidget_EmitsUnescapedInterfaceName()
    {
        await using var workspace = await TempWorkspace.CreateAsync(WidgetSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Widget",
            InterfaceName = "@IWidget",
            Members = ["Size"],
            AddInterfaceToType = true,
            SeparateFile = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public interface IWidget", TitleLine(after, "interface IWidget"));
        Assert.DoesNotContain("interface @IWidget", after, StringComparison.Ordinal);
        Assert.DoesNotContain("interface @@IWidget", after, StringComparison.Ordinal);
        Assert.Equal("public class Widget : IWidget", TypeSignature(after, "public class Widget"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ExtractInterface_AtIWidget_WhenIWidgetExists_IsRefused()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ExistingIWidgetSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
            {
                SourceFile = workspace.SourcePath,
                TypeName = "Widget",
                InterfaceName = "@IWidget",
                Members = ["Size"],
                AddInterfaceToType = true,
                SeparateFile = false
            }));

        Assert.Equal(ErrorCodes.InterfaceAlreadyExists, ex.ErrorCode);
        Assert.Equal("3070", ex.ErrorCode);
        Assert.Equal("Interface 'IWidget' already exists.", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "IWidget.cs")));
        Assert.False(File.Exists(Path.Combine(workspace.DirectoryPath, "@IWidget.cs")));
    }

    [SkippableFact]
    public async Task ExtractInterface_AtIWidget_SeparateFile_UsesNormalizedFileNameAndSymbolInfo()
    {
        await using var workspace = await TempWorkspace.CreateAsync(WidgetSource);
        var sibling = Path.GetFullPath(Path.Combine(workspace.DirectoryPath, "IWidget.cs"));
        var verbatimSibling = Path.GetFullPath(Path.Combine(workspace.DirectoryPath, "@IWidget.cs"));
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Widget",
            InterfaceName = "@IWidget",
            Members = ["Size"],
            AddInterfaceToType = true,
            SeparateFile = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(File.Exists(sibling));
        Assert.False(File.Exists(verbatimSibling));
        Assert.Equal([sibling], result.Changes!.FilesCreated);
        Assert.NotNull(result.Symbol);
        Assert.Equal("IWidget", result.Symbol.Name);
        Assert.Equal("IWidget", result.Symbol.FullyQualifiedName);
        Assert.Equal(SymbolKind.Interface, result.Symbol.Kind);
        var interfaceFile = Normalize(await File.ReadAllTextAsync(sibling));
        Assert.Equal("public interface IWidget", TitleLine(interfaceFile, "interface IWidget"));
        Assert.DoesNotContain("interface @IWidget", interfaceFile, StringComparison.Ordinal);
        var source = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal("public class Widget : IWidget", TypeSignature(source, "public class Widget"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string TitleLine(string text, string needle)
    {
        var line = Normalize(text).Split('\n')
            .Select(part => part.Trim())
            .FirstOrDefault(part => part.Contains(needle, StringComparison.Ordinal));
        Assert.False(string.IsNullOrEmpty(line), $"No line containing '{needle}' in:\n{text}");
        return line!;
    }

    private static string TypeSignature(string text, string title)
    {
        var normalized = Normalize(text);
        var start = normalized.IndexOf(title, StringComparison.Ordinal);
        Assert.True(start >= 0, $"No '{title}' in:\n{text}");
        var brace = normalized.IndexOf('{', start);
        Assert.True(brace > start, $"No '{{' after '{title}' in:\n{text}");
        var signature = string.Join(
            " ",
            normalized[start..brace].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return signature;
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(
            string source,
            IReadOnlyDictionary<string, string>? extraFiles = null)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractIfacePreview_" + Guid.NewGuid().ToString("N"));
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
            if (extraFiles != null)
            {
                foreach (var (name, text) in extraFiles)
                    await File.WriteAllTextAsync(Path.Combine(directory, name), text);
            }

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
            var document = Context.GetDocumentByPath(SourcePath);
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
