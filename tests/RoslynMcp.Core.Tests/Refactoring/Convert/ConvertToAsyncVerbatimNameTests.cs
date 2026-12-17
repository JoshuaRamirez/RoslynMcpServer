using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3626: ConvertToAsyncOperation compared
/// Identifier.Text to methodName and Validate rejected reserved keywords,
/// so methodName "class" missed <c>Task @class()</c> (2006 / 1003).
/// </summary>
public class ConvertToAsyncVerbatimNameTests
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
        }
        """;

    [Theory]
    [InlineData("class")]
    [InlineData("@class")]
    [InlineData("int")]
    [InlineData("@int")]
    [InlineData("Process")]
    public void IsValidMethodNameLookup_AcceptsReservedVerbatimAndOrdinaryNames(string methodName)
    {
        Assert.True(ConvertToAsyncOperation.IsValidMethodNameLookup(methodName));
    }

    [Theory]
    [InlineData("123x")]
    [InlineData("@@class")]
    public void IsValidMethodNameLookup_RejectsInvalidSpellings(string methodName)
    {
        Assert.False(ConvertToAsyncOperation.IsValidMethodNameLookup(methodName));
    }

    [Theory]
    [InlineData("class")]
    [InlineData("@class")]
    public async Task ConvertToAsync_MethodNameClass_FindsVerbatimMethod(string methodName)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = methodName,
            RenameToAsync = true,
            UpdateCallers = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.DoesNotContain("void @class()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("void class()", after, StringComparison.Ordinal);
        Assert.Equal(
            "public async Task classAsync()",
            Signature(after, "async Task classAsync"));
        var runLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public void Run(", StringComparison.Ordinal));
        Assert.Equal("public void Run() => classAsync();", runLine);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [Theory]
    [InlineData("int")]
    [InlineData("@int")]
    public async Task ConvertToAsync_MethodNameInt_FindsVerbatimMethod(string methodName)
    {
        const string source = """
            using System.Threading.Tasks;

            public class Worker
            {
                public void Run() => @int();

                public void @int()
                {
                    Task.Delay(1);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = methodName,
            RenameToAsync = true,
            UpdateCallers = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(
            "public async Task intAsync()",
            Signature(after, "async Task intAsync"));
        var runLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public void Run(", StringComparison.Ordinal));
        Assert.Equal("public void Run() => intAsync();", runLine);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [Theory]
    [InlineData("class", "class")]
    [InlineData("@class", "class")]
    [InlineData("event", "event")]
    [InlineData("@event", "event")]
    public async Task ConvertToAsync_RenameToAsyncFalse_EscapesReservedMethodName(
        string methodName,
        string bareName)
    {
        var source = $$"""
            using System.Threading.Tasks;

            public class Worker
            {
                public void Run() => @{{bareName}}();

                public void @{{bareName}}()
                {
                    Task.Delay(1);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = methodName,
            RenameToAsync = false,
            UpdateCallers = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(
            $"public async Task @{bareName}()",
            Signature(after, $"async Task @{bareName}"));
        Assert.DoesNotContain($"async Task {bareName}()", after, StringComparison.Ordinal);
        var runLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public void Run(", StringComparison.Ordinal));
        Assert.Equal($"public void Run() => @{bareName}();", runLine);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [Fact]
    public async Task ConvertToAsync_AllFiles_RenameToAsyncFalse_EscapesReservedMethodNames()
    {
        const string source = """
            using System.Threading.Tasks;

            public class Worker
            {
                public void @class()
                {
                    Task.Delay(1);
                }

                public void @event()
                {
                    Task.Delay(2);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new ConvertToAsyncOperation(workspace.Context).ExecuteAsync(new ConvertToAsyncParams
        {
            AllFiles = true,
            RenameToAsync = false,
            UpdateCallers = false
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = Normalize(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(
            "public async Task @class()",
            Signature(after, "async Task @class"));
        Assert.Equal(
            "public async Task @event()",
            Signature(after, "async Task @event"));
        Assert.DoesNotContain("async Task class()", after, StringComparison.Ordinal);
        Assert.DoesNotContain("async Task event()", after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    private static string Signature(string text, string declarationPrefix)
    {
        var needle = declarationPrefix + "(";
        var start = text.IndexOf(needle, StringComparison.Ordinal);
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpConvertToAsyncVerbatim_" + Guid.NewGuid().ToString("N"));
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
