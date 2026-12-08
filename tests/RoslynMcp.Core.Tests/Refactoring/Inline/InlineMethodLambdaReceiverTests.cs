using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Inline;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Inline;

/// <summary>
/// Regression tests for #3336: inline_method pasted a lambda / anonymous-method return
/// expression where the call's result was invoked, member-accessed, or used as a ?.
/// receiver (Make()() became () => 7(), Make().Invoke() became (() => 7).Invoke()),
/// reporting SUCCESS with CS0149 / CS1660 / CS0023. Such call sites now refuse with
/// 3030 InvalidSelection (allFiles skips the method); other call shapes still inline.
/// </summary>
public class InlineMethodLambdaReceiverTests
{
    private const string InvokedSource = """
        using System;

        public static class C
        {
            static Func<int> Make() => () => 7;

            public static void Main()
            {
                Console.WriteLine(Make()());
            }
        }
        """;

    private const string MemberAccessSource = """
        using System;

        public static class C
        {
            static Func<int> Make() => () => 7;

            public static void Main()
            {
                Console.WriteLine(Make().Invoke());
            }
        }
        """;

    private const string SimpleLambdaSource = """
        using System;

        public static class C
        {
            static Func<int, int> Square() => x => x * x;

            public static void Main()
            {
                Console.WriteLine(Square()(5));
            }
        }
        """;

    private const string AnonymousMethodSource = """
        using System;

        public static class C
        {
            static Func<int> Seven() => delegate { return 7; };

            public static void Main()
            {
                Console.WriteLine(Seven().Invoke());
            }
        }
        """;

    private const string ConditionalAccessSource = """
        using System;

        public static class C
        {
            static Func<int> Make() => () => 7;

            public static void Main()
            {
                Console.WriteLine(Make()?.Invoke());
            }
        }
        """;

    private const string ParenthesizedCallSource = """
        using System;

        public static class C
        {
            static Func<int> Make() => (() => 7);

            public static void Main()
            {
                Console.WriteLine((Make())());
            }
        }
        """;

    private const string TypedLocalSource = """
        using System;

        public static class C
        {
            static Func<int> Make() => () => 7;

            public static void Main()
            {
                Func<int> f = Make();
                Console.WriteLine(f());
            }
        }
        """;

    private const string CoalesceInvokedSource = """
        using System;

        public static class C
        {
            static Func<int> A = () => 1;
            static Func<int>? B = null;

            static Func<int> Pick() => B ?? A;

            public static void Main()
            {
                Console.WriteLine(Pick()());
                Console.WriteLine(Pick()?.Invoke());
            }
        }
        """;

    [SkippableTheory]
    [InlineData("invoked")]
    [InlineData("member")]
    [InlineData("simple")]
    [InlineData("anonymous")]
    [InlineData("conditional")]
    [InlineData("parenthesized")]
    public async Task SingleSite_LambdaResultUsedAsReceiver_RefusesInvalidSelection(string shape)
    {
        var (source, method) = shape switch
        {
            "invoked" => (InvokedSource, "Make"),
            "member" => (MemberAccessSource, "Make"),
            "simple" => (SimpleLambdaSource, "Square"),
            "anonymous" => (AnonymousMethodSource, "Seven"),
            "conditional" => (ConditionalAccessSource, "Make"),
            _ => (ParenthesizedCallSource, "Make")
        };
        await using var workspace = await TempWorkspace.CreateAsync(source);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, method));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("lambda or anonymous method", ex.Message, StringComparison.Ordinal);
        Assert.Equal(source, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task SingleSite_LambdaResultInvoked_Preview_RefusesInvalidSelection()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InvokedSource);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => Inline(workspace, "Make", preview: true));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Equal(InvokedSource, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task AllFiles_LambdaResultInvoked_SkipsMethod()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InvokedSource);

        var result = await new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            AllFiles = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(InvokedSource, await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_LambdaResultAssignedToTypedLocal_StillInlined()
    {
        await using var workspace = await TempWorkspace.CreateAsync(TypedLocalSource);

        var result = await Inline(workspace, "Make");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Func<int> f = () => 7;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Make", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    [SkippableFact]
    public async Task SingleSite_CoalesceResultInvoked_IsParenthesized()
    {
        await using var workspace = await TempWorkspace.CreateAsync(CoalesceInvokedSource);

        var result = await Inline(workspace, "Pick");

        Assert.True(result.Success, result.Error?.Message);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Console.WriteLine((B ?? A)());", text, StringComparison.Ordinal);
        Assert.Contains("Console.WriteLine((B ?? A)?.Invoke());", text, StringComparison.Ordinal);
        Assert.Empty(await workspace.GetErrorDiagnosticsAsync());
    }

    private static Task<RefactoringResult> Inline(TempWorkspace workspace, string methodName, bool preview = false) =>
        new InlineMethodOperation(workspace.Context).ExecuteAsync(new InlineMethodParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = methodName,
            Preview = preview
        });

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpInlineMethodLambdaReceiver_" + Guid.NewGuid().ToString("N"));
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
                .Where(d => d.Severity == DiagnosticSeverity.Error)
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
