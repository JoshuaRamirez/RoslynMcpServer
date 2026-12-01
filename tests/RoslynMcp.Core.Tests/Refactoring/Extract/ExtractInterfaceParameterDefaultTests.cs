using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #1195: CreateParameter omitted
/// HasExplicitDefaultValue, so extract_interface dropped
/// <c>name = "world"</c> and an interface-typed caller failed with CS7036.
/// </summary>
public class ExtractInterfaceParameterDefaultTests
{
    private const string Source = """
        public class Worker
        {
            public void Greet(string name = "world", int times = 1) { }
            public void Required(string name) { }
        }

        public class Caller
        {
            public void Use(IWorker worker) => worker.Greet();
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_PreservesParameterDefaults()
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
        Assert.Contains("name = \"world\"", iface, StringComparison.Ordinal);
        Assert.Contains("times = 1", iface, StringComparison.Ordinal);
        Assert.Contains("void Required(string name)", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("Required(string name =", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string ConstDefaultSource = """
        public class Worker
        {
            public const int K = 3;
            public const string Label = "lab";

            public void Enums(int n = K, string lab = Label) { }
        }

        public class Caller
        {
            public void Use(IWorker worker) => worker.Enums();
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_ConstParameterDefaults_EmitsConstantValues()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstDefaultSource);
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
        var iface = InterfaceText(after);
        Assert.Equal("void Enums(int n = 3, string lab = \"lab\")", MethodSignature(iface, "Enums"));
        Assert.DoesNotContain("n = K", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("lab = Label", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string IndexerDefaultSource = """
        public class Worker
        {
            public const int K = 3;

            public int this[int i = 0, string s = "x"] => i;
            public int this[bool flag, int n = K] => n;
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_IndexerParameterDefault_IsCopied()
    {
        await using var workspace = await TempWorkspace.CreateAsync(IndexerDefaultSource);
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
        var iface = InterfaceText(after);
        Assert.Contains("int this[int i = 0, string s = \"x\"]", iface, StringComparison.Ordinal);
        Assert.Contains("int this[bool flag, int n = 3]", iface, StringComparison.Ordinal);
        Assert.DoesNotContain("n = K", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string MixedDefaultSource = """
        using System;

        public enum Color { Red = 1 }

        public class Worker
        {
            public void Mix(
                string name = "world",
                int times = 1,
                int neg = -1,
                byte cast = (byte)2,
                Color color = Color.Red,
                DateTime when = default,
                object? missing = null) { }
        }

        public class Caller
        {
            public void Use(IWorker worker) => worker.Mix();
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_LiteralEnumDefaultCastAndNegative_StillCompile()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedDefaultSource);
        var result = await new ExtractInterfaceOperation(workspace.Context).ExecuteAsync(new ExtractInterfaceParams
        {
            SourceFile = workspace.SourcePath,
            TypeName = "Worker",
            InterfaceName = "IWorker",
            SeparateFile = false,
            AddInterfaceToType = true
        });

        Assert.True(result.Success, result.Error?.Message);
        var iface = InterfaceText(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("name = \"world\"", iface, StringComparison.Ordinal);
        Assert.Contains("times = 1", iface, StringComparison.Ordinal);
        Assert.Contains("neg = -1", iface, StringComparison.Ordinal);
        Assert.Contains("cast = (byte)2", iface, StringComparison.Ordinal);
        Assert.Contains("color = global::Color.Red", iface, StringComparison.Ordinal);
        Assert.Contains("when = default", iface, StringComparison.Ordinal);
        Assert.Contains("missing = null", iface, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string KeywordEnumMemberDefaultSource = """
        public enum Kind { @class = 1 }

        public class Worker
        {
            public void Paint(Kind k = Kind.@class) { }
        }

        public class Caller
        {
            public void Use(IWorker worker) => worker.Paint();
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_KeywordEnumMemberDefault_EmitsEscapedMemberName()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KeywordEnumMemberDefaultSource);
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
        var iface = InterfaceText(after);
        Assert.Equal("void Paint(Kind k = global::Kind.@class)", MethodSignature(iface, "Paint"));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private const string FloatingSpecialDefaultSource = """
        public class Worker
        {
            public void Specials(
                double nan = double.NaN,
                double pos = double.PositiveInfinity,
                double neg = double.NegativeInfinity,
                float fnan = float.NaN,
                float fpos = float.PositiveInfinity,
                float fneg = float.NegativeInfinity) { }
        }

        public class Caller
        {
            public void Use(IWorker worker) => worker.Specials();
        }
        """;

    [SkippableFact]
    public async Task ExtractInterface_DoubleAndFloatNaNAndInfinityDefaults_EmitQualifiedMembers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(FloatingSpecialDefaultSource);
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
        var iface = InterfaceText(after);
        Assert.Equal(
            "void Specials(double nan = double.NaN, double pos = double.PositiveInfinity, double neg = double.NegativeInfinity, float fnan = float.NaN, float fpos = float.PositiveInfinity, float fneg = float.NegativeInfinity)",
            MethodSignature(iface, "Specials"));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static string InterfaceText(string after)
    {
        var start = after.IndexOf("interface IWorker", StringComparison.Ordinal);
        Assert.True(start >= 0, after);
        var ifaceEnd = after.IndexOf("public class Worker", StringComparison.Ordinal);
        return ifaceEnd > start ? after[start..ifaceEnd] : after[start..];
    }

    private static string MethodSignature(string iface, string methodName)
    {
        var needle = "void " + methodName + "(";
        var start = iface.IndexOf(needle, StringComparison.Ordinal);
        Assert.True(start >= 0, iface);
        var end = iface.IndexOf(')', start);
        Assert.True(end > start, iface);
        return iface[start..(end + 1)].Replace("\r", string.Empty).Replace("\n", " ").Trim();
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractIfaceDefaults_" + Guid.NewGuid().ToString("N"));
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
