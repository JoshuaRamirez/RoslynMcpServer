using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Rename;

/// <summary>
/// Regression tests for #3314: rename_symbol renamed an extension method onto
/// an instance member name of its receiver type, so method-group and ?. uses
/// silently rebound to the instance member while the tool reported success.
/// </summary>
public class RenameSymbolExtensionReceiverConflictTests
{
    private const string Source = """
        using System;
        class Widget
        {
            public string Show() => "instance";
        }
        static class WidgetExt
        {
            public static string Describe(this Widget w) => "extension";
        }
        class Program
        {
            static void Main()
            {
                var w = new Widget();
                Func<string> f = w.Describe;
                Console.WriteLine("group=" + f());
                Console.WriteLine("cond=" + w?.Describe());
                Console.WriteLine("call=" + w.Describe());
            }
        }
        """;

    [SkippableTheory]
    [InlineData("Show")]
    [InlineData("ToString")]
    public async Task RenameSymbol_ExtensionOntoReceiverInstanceMember_Refuses(string newName)
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Rename(workspace, newName));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_ExtensionOntoReceiverInstanceMember_Preview_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            Rename(workspace, "Show", preview: true));

        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_ExtensionOntoReceiverInstanceMember_AllFiles_Skips()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "Describe",
            NewName = "Show"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_ExtensionToNonCollidingName_Succeeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var result = await Rename(workspace, "Render");

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("w.Render", after, StringComparison.Ordinal);
        Assert.DoesNotContain("Describe", after, StringComparison.Ordinal);
    }

    private static Task<RefactoringResult> Rename(TempWorkspace workspace, string newName, bool preview = false) =>
        new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Describe",
            NewName = newName,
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

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpRenameExtReceiver_" + Guid.NewGuid().ToString("N"));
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
                    throw new InvalidOperationException("Workspace loaded but did not include " + sourcePath + ".");
                }

                return new TempWorkspace { DirectoryPath = directory, SourcePath = sourcePath, Context = context };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
                Skip.If(true, "Workspace load failed: " + ex.Message);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try { Directory.Delete(DirectoryPath, recursive: true); } catch { }
            });
        }
    }
}
