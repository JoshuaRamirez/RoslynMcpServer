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

    private static Task<RefactoringResult> Rename(
        TempWorkspace workspace,
        string newName,
        bool preview = false,
        bool renameOverloads = false,
        string? declarationMarker = null)
    {
        int? line = null;
        int? column = null;
        if (declarationMarker != null)
        {
            var lines = File.ReadAllLines(workspace.SourcePath);
            var index = Array.FindIndex(lines, l => l.Contains(declarationMarker, StringComparison.Ordinal));
            Assert.True(index >= 0, "marker not found: " + declarationMarker);
            line = index + 1;
            column = lines[index].IndexOf("Describe", StringComparison.Ordinal) + 1;
        }

        return new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            SourceFile = workspace.SourcePath,
            SymbolName = "Describe",
            NewName = newName,
            Preview = preview,
            RenameOverloads = renameOverloads,
            Line = line,
            Column = column
        });
    }

    private static async Task AssertRefusedAndUnchanged(TempWorkspace workspace, Task<RefactoringResult> rename)
    {
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var ex = await Assert.ThrowsAsync<RefactoringException>(() => rename);
        Assert.Equal(ErrorCodes.NameConflictScope, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string DerivedSource = """
        using System;
        class Widget { }
        class Derived : Widget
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
                var d = new Derived();
                Func<string> f = d.Describe;
                Console.WriteLine(f());
            }
        }
        """;

    private const string InterfaceSource = """
        using System;
        interface IShape { }
        class Circle : IShape
        {
            public string Show() => "instance";
        }
        static class ShapeExt
        {
            public static string Describe(this IShape s) => "extension";
        }
        class Program
        {
            static void Main()
            {
                var c = new Circle();
                Func<string> f = c.Describe;
                Console.WriteLine(f());
            }
        }
        """;

    private const string OverloadSource = """
        using System;
        class Widget { }
        class Gadget
        {
            public string Show() => "instance";
        }
        static class Ext
        {
            public static string Describe(this Widget w) => "ext1";
            public static string Describe(this Gadget g) => "ext2";
        }
        class Program
        {
            static void Main()
            {
                var g = new Gadget();
                Func<string> f = g.Describe;
                Console.WriteLine(f());
                Console.WriteLine(new Widget().Describe());
            }
        }
        """;

    private const string OverloadUseSiteSource = """
        using System;
        class Widget { }
        class Gadget { }
        class SubGadget : Gadget
        {
            public string Show() => "instance";
        }
        static class Ext
        {
            public static string Describe(this Widget w) => "ext1";
            public static string Describe(this Gadget g) => "ext2";
        }
        class Program
        {
            static void Main()
            {
                var g = new SubGadget();
                Func<string> f = g.Describe;
                Console.WriteLine(f());
                Console.WriteLine(new Widget().Describe());
            }
        }
        """;

    private const string ConstraintSource = """
        using System;
        interface IFoo { }
        class Foo : IFoo
        {
            public string Show() => "instance";
        }
        static class FooExt
        {
            public static string Describe<T>(this T t) where T : IFoo => "extension";
        }
        class Program
        {
            static void Main()
            {
                var foo = new Foo();
                Func<string> f = foo.Describe;
                Console.WriteLine(f());
            }
        }
        """;

    private const string ConstraintDeclaredSource = """
        using System;
        interface IFoo
        {
            string Show();
        }
        static class FooExt
        {
            public static string Describe<T>(this T t) where T : IFoo => "extension";
        }
        """;

    private const string StructSource = """
        using System;
        struct Point
        {
            public string Show() => "instance";
        }
        static class PointExt
        {
            public static string Describe(this Point p) => "extension";
        }
        class Program
        {
            static void Main()
            {
                Point? q = new Point();
                Console.WriteLine(q?.Describe());
            }
        }
        """;

    [SkippableFact]
    public async Task RenameSymbol_UseSiteOnDerivedTypeDeclaringNewName_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "Show"));
    }

    [SkippableFact]
    public async Task RenameSymbol_UseSiteOnDerivedTypeDeclaringNewName_Preview_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "Show", preview: true));
    }

    [SkippableFact]
    public async Task RenameSymbol_UseSiteOnDerivedType_NonCollidingName_RenamesExactly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedSource);
        var result = await Rename(workspace, "Render");

        Assert.True(result.Success, result.Error?.Message);
        var expected = DerivedSource
            .Replace("Describe(this Widget", "Render(this Widget", StringComparison.Ordinal)
            .Replace("d.Describe", "d.Render", StringComparison.Ordinal);
        Assert.Equal(expected, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_UseSiteOnDerivedType_AllFiles_Skips()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedSource);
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
    public async Task RenameSymbol_InterfaceReceiverUseSiteOnImplementingClass_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InterfaceSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "Show"));
    }

    [SkippableFact]
    public async Task RenameSymbol_InterfaceReceiverOntoObjectMember_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InterfaceSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "ToString"));
    }

    [SkippableFact]
    public async Task RenameSymbol_RenameOverloads_CollidingSecondOverloadWithMethodGroupUse_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OverloadSource);
        await AssertRefusedAndUnchanged(
            workspace,
            Rename(workspace, "Show", renameOverloads: true, declarationMarker: "Describe(this Widget"));
    }

    [SkippableFact]
    public async Task RenameSymbol_RenameOverloads_SecondOverloadUseSiteOnDerivedType_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OverloadUseSiteSource);
        await AssertRefusedAndUnchanged(
            workspace,
            Rename(workspace, "Show", renameOverloads: true, declarationMarker: "Describe(this Widget"));
    }

    [SkippableFact]
    public async Task RenameSymbol_RenameOverloadsFalse_OnlySelectedOverloadIsChecked()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OverloadSource);
        var result = await Rename(workspace, "Show", renameOverloads: false, declarationMarker: "Describe(this Widget");

        Assert.True(result.Success, result.Error?.Message);
        var expected = OverloadSource
            .Replace("Describe(this Widget", "Show(this Widget", StringComparison.Ordinal)
            .Replace("new Widget().Describe()", "new Widget().Show()", StringComparison.Ordinal);
        Assert.Equal(expected, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_RenameOverloads_AllFiles_SkipsWhenAnyOverloadCollides()
    {
        await using var workspace = await TempWorkspace.CreateAsync(OverloadSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await new RenameSymbolOperation(workspace.Context).ExecuteAsync(new RenameSymbolParams
        {
            AllFiles = true,
            SymbolName = "Describe",
            NewName = "Show",
            RenameOverloads = true
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_TypeParameterReceiverUseSiteOnConstrainedImplementer_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstraintSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "Show"));
    }

    [SkippableFact]
    public async Task RenameSymbol_TypeParameterReceiverConstraintDeclaringNewName_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstraintDeclaredSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "Show"));
    }

    [SkippableFact]
    public async Task RenameSymbol_TypeParameterReceiver_NonCollidingName_RenamesExactly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ConstraintSource);
        var result = await Rename(workspace, "Render");

        Assert.True(result.Success, result.Error?.Message);
        var expected = ConstraintSource
            .Replace("Describe<T>", "Render<T>", StringComparison.Ordinal)
            .Replace("foo.Describe", "foo.Render", StringComparison.Ordinal);
        Assert.Equal(expected, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task RenameSymbol_StructReceiverInstanceMember_Refuses()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StructSource);
        await AssertRefusedAndUnchanged(workspace, Rename(workspace, "Show"));
    }

    [SkippableFact]
    public async Task RenameSymbol_StructReceiver_NonCollidingName_RenamesExactly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StructSource);
        var result = await Rename(workspace, "Render");

        Assert.True(result.Success, result.Error?.Message);
        var expected = StructSource
            .Replace("Describe(this Point", "Render(this Point", StringComparison.Ordinal)
            .Replace("q?.Describe()", "q?.Render()", StringComparison.Ordinal);
        Assert.Equal(expected, await File.ReadAllTextAsync(workspace.SourcePath));
    }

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
