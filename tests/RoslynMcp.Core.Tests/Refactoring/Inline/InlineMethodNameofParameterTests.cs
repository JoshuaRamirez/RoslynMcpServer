using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3629: ParameterSubstituter replaced a nameof
/// argument with the call-site value, so inlining Name(3) where Name
/// returns nameof(x) emitted nameof(3) (CS0182). Member-access nameof
/// arguments such as nameof(s.Length) become the final identifier
/// literal; a user-defined nameof / @nameof call is still a call;
/// nameof(Widget.x) is left unchanged when x is only a coincidental
/// parameter name. A parameter used only inside nameof does not count
/// as a use, so a side-effecting argument such as Name(Get()) is refused.
/// </summary>
public class InlineMethodNameofParameterTests
{
    private const string Source = """
        public class C
        {
            public string Name(int x) => nameof(x);

            public string Use() => Name(3);
        }
        """;

    [SkippableFact]
    public async Task InlineMethod_NameofParameter_BecomesStringLiteral()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Name"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        var useLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith("public string Use(", StringComparison.Ordinal));
        Assert.Equal("public string Use() => \"x\";", useLine);
        Assert.DoesNotContain("nameof(3)", after, StringComparison.Ordinal);
        Assert.DoesNotContain("nameof(x)", after[after.IndexOf("Use(", StringComparison.Ordinal)..], StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task InlineMethod_VerbatimNameofCall_SubstitutesArgument()
    {
        const string source = """
            public class C
            {
                public static int @nameof(int y) => y;

                public int Name(int x) => @nameof(x);

                public int Use() => Name(3);
            }
            """;

        await AssertInlinedUseAsync(source, "public int Use() => @nameof(3);");
    }

    [SkippableFact]
    public async Task InlineMethod_UserDefinedNameofMethod_SubstitutesArgument()
    {
        const string source = """
            public class C
            {
                public static int nameof(int y) => y;

                public int Name(int x) => nameof(x);

                public int Use() => Name(3);
            }
            """;

        await AssertInlinedUseAsync(source, "public int Use() => nameof(3);");
    }

    [SkippableFact]
    public async Task InlineMethod_NameofParameterMemberAccess_BecomesFinalIdentifierLiteral()
    {
        const string source = """
            public class C
            {
                public string Name(string s) => nameof(s.Length);

                public string Use() => Name("hi");
            }
            """;

        await AssertInlinedUseAsync(source, "public string Use() => \"Length\";", "nameof(\"hi\".Length)");
    }

    [SkippableFact]
    public async Task InlineMethod_NameofParameterToString_BecomesFinalIdentifierLiteral()
    {
        const string source = """
            public class C
            {
                public string Name(int x) => nameof(x.ToString);

                public string Use() => Name(3);
            }
            """;

        await AssertInlinedUseAsync(source, "public string Use() => \"ToString\";", "nameof(3.ToString)");
    }

    [SkippableFact]
    public async Task InlineMethod_NameofUnrelatedMemberWithParameterName_IsUnchanged()
    {
        const string source = """
            public class Widget
            {
                public int x;
            }

            public class C
            {
                public string Name(int x) => nameof(Widget.x);

                public string Use() => Name(3);
            }
            """;

        await AssertInlinedUseAsync(source, "public string Use() => nameof(Widget.x);");
    }

    [SkippableFact]
    public async Task InlineMethod_NameofParameter_SideEffectingArgument_Throws()
    {
        const string source = """
            public class C
            {
                public static int Get() => 1;

                public string Name(int x) => nameof(x);

                public string Use() => Name(Get());
            }
            """;

        await AssertSideEffectingNameofArgumentRefusedAsync(source, "x");
    }

    [SkippableFact]
    public async Task InlineMethod_NameofParameterMemberAccess_SideEffectingArgument_Throws()
    {
        const string source = """
            public class C
            {
                public static string Get() => "hi";

                public string Name(string s) => nameof(s.Length);

                public string Use() => Name(Get());
            }
            """;

        await AssertSideEffectingNameofArgumentRefusedAsync(source, "s");
    }

    private static async Task AssertSideEffectingNameofArgumentRefusedAsync(
        string source,
        string parameterName)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Name"
            }));

        Assert.Equal(ErrorCodes.CannotInlineSideEffects, ex.ErrorCode);
        Assert.Equal(
            $"Cannot inline method 'Name': argument for '{parameterName}' has side effects and is not used exactly once.",
            ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private static async Task AssertInlinedUseAsync(
        string source,
        string expectedUseLine,
        string? forbiddenFragment = null)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Name"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        var useLine = after.Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.Contains(" Use(", StringComparison.Ordinal));
        Assert.Equal(expectedUseLine, useLine);
        if (forbiddenFragment != null)
            Assert.DoesNotContain(forbiddenFragment, after, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineNameofParam_" + Guid.NewGuid().ToString("N"));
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
