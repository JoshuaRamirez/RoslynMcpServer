using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1125: ToFullProperty always emitted
/// <c>_</c> + camelCase(property) with no uniqueness check, so an
/// existing <c>_age</c> became a second field (CS0102 / CS0229).
/// </summary>
public class ConvertPropertyCollidingBackingFieldTests
{
    private const string CollidingSource = """
        public class Person
        {
            private int _age = 99;
            public int Age { get; set; }
            public void Use() { System.Console.WriteLine(_age); }
        }
        """;

    private const string ControlSource = """
        public class Person
        {
            public int Age { get; set; }
        }
        """;

    private const string VerbatimCollisionSource = """
        public class C
        {
            private int _class;
            public int @class { get; set; }
        }
        """;

    private const string AllFilesSource = """
        public class Person
        {
            private int _age = 99;
            public int Age { get; set; }
        }

        public class Widget
        {
            public int Name { get; set; }
        }
        """;

    private const string SameFilePartialSource = """
        public partial class Person
        {
            private int _age = 99;
        }

        public partial class Person
        {
            public int Age { get; set; }
        }
        """;

    private const string TwoFilePartialPropertyPart = """
        public partial class Person
        {
            public int Age { get; set; }
        }

        public class Widget
        {
            public int Name { get; set; }
        }
        """;

    private const string TwoFilePartialFieldPart = """
        public partial class Person
        {
            private int _age = 99;
        }
        """;

    [SkippableFact]
    public async Task ToFullProperty_ExistingBackingField_IsRefusedAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CollidingSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Age",
                Direction = "ToFullProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_age", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("already a full property", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToFullProperty_NoExistingField_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ControlSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Age",
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("private int _age;", after, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(after, "private int _age"));
        Assert.Contains("return _age;", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_VerbatimProperty_Colliding_ClassField_IsRefused()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VerbatimCollisionSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "class",
                Direction = "ToFullProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_class", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("already a full property", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToFullProperty_AllFiles_SkipsCollidingAndConvertsSibling()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AllFilesSource);
        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            AllFiles = true,
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("private int _age = 99;", after, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(after, "private int _age"));
        Assert.Contains("public int Age { get; set; }", after, StringComparison.Ordinal);
        Assert.Contains("private int _name", after, StringComparison.Ordinal);
        Assert.DoesNotContain("public int Name { get; set; }", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_SameFilePartial_IsRefusedAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameFilePartialSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Age",
                Direction = "ToFullProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Equal(
            "Cannot convert to a full property: a member named '_age' already exists.",
            ex.Message);
        Assert.DoesNotContain("already a full property", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToFullProperty_TwoFilePartial_IsRefusedAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            TwoFilePartialPropertyPart, TwoFilePartialFieldPart);
        var beforeSource = await File.ReadAllTextAsync(workspace.SourcePath);
        var beforeOther = await File.ReadAllTextAsync(workspace.OtherPartPath!);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Age",
                Direction = "ToFullProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Equal(
            "Cannot convert to a full property: a member named '_age' already exists.",
            ex.Message);
        Assert.DoesNotContain("already a full property", ex.Message, StringComparison.Ordinal);
        Assert.Equal(beforeSource, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(beforeOther, await File.ReadAllTextAsync(workspace.OtherPartPath!));
    }

    [SkippableFact]
    public async Task ToFullProperty_AllFiles_TwoFilePartial_SkipsCollidingAndConvertsSibling()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            TwoFilePartialPropertyPart, TwoFilePartialFieldPart);
        var beforeOther = await File.ReadAllTextAsync(workspace.OtherPartPath!);

        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            AllFiles = true,
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public int Age { get; set; }", after, StringComparison.Ordinal);
        Assert.DoesNotContain("private int _age;", after, StringComparison.Ordinal);
        Assert.Contains("private int _name", after, StringComparison.Ordinal);
        Assert.DoesNotContain("public int Name { get; set; }", after, StringComparison.Ordinal);
        Assert.Equal(beforeOther, await File.ReadAllTextAsync(workspace.OtherPartPath!));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task ToFullProperty_AllFiles_SameFilePartial_SkipsCollidingPart()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameFilePartialSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            AllFiles = true,
            Direction = "ToFullProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Equal(before, after);
        Assert.Equal(1, CountOccurrences(Normalize(after), "private int _age"));
        Assert.Empty(await workspace.GetProjectErrorDiagnosticsAsync());
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var start = 0;
        while (true)
        {
            var i = text.IndexOf(needle, start, StringComparison.Ordinal);
            if (i < 0)
                return count;
            count++;
            start = i + needle.Length;
        }
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public string? OtherPartPath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string? otherPart = null)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpConvertPropCollision_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, "Program.cs");
            string? otherPartPath = null;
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
            if (otherPart != null)
            {
                otherPartPath = Path.Combine(directory, "OtherPart.cs");
                await File.WriteAllTextAsync(otherPartPath, otherPart);
            }

            try
            {
                var context = await new MSBuildWorkspaceProvider().CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    SourcePath = sourcePath,
                    OtherPartPath = otherPartPath,
                    Context = context
                };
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
