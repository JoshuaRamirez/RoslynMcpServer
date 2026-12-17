using Microsoft.CodeAnalysis;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3199: convert_property ToAutoProperty turned an
/// instance property over a static (or volatile) backing field into per-instance
/// (or non-volatile) auto storage while reporting success.
/// </summary>
public class ConvertPropertyStaticVolatileBackingFieldTests
{
    private const string Source = """
        public class Counter
        {
            private static int _total;
            private int _count;
            private volatile bool _stop;
            private static volatile int _ticks;

            public int Total { get { return _total; } set { _total = value; } }

            public int Count { get { return _count; } set { _count = value; } }

            public bool Stop { get { return _stop; } set { _stop = value; } }

            public static int Ticks { get { return _ticks; } set { _ticks = value; } }

            public static int Shared { get { return _total; } set { _total = value; } }

            public int ThisTotal { get { return this._total; } set { this._total = value; } }

            public int ThisTotalExpr { get => this._total; set => this._total = value; }

            public int SetOnlyStatic { set { _total = value; } }

            public bool SetOnlyVolatile { set { _stop = value; } }

            [System.ThreadStatic]
            private static int _t;

            public static int T { get { return _t; } set { _t = value; } }
        }
        """;

    [SkippableFact]
    public async Task ToAutoProperty_InstancePropertyOverStaticField_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Total",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_total", ex.Message, StringComparison.Ordinal);
        Assert.Contains("static", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_VolatileBackingField_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Stop",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_stop", ex.Message, StringComparison.Ordinal);
        Assert.Contains("volatile", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_StaticVolatileBackingField_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Ticks",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_ticks", ex.Message, StringComparison.Ordinal);
        Assert.Contains("volatile", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_InstancePropertyOverInstanceField_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Count",
            Direction = "ToAutoProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Contains("public int Count { get; set; }", await File.ReadAllTextAsync(workspace.SourcePath), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ToAutoProperty_StaticPropertyOverStaticField_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            SourceFile = workspace.SourcePath,
            PropertyName = "Shared",
            Direction = "ToAutoProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        Assert.Contains("public static int Shared { get; set; }", await File.ReadAllTextAsync(workspace.SourcePath), StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ToAutoProperty_Preview_ThrowsAndDoesNotWrite()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "Total",
                Direction = "ToAutoProperty",
                Preview = true
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_AllFiles_SkipsStaticAndVolatileAndStillConvertsOrdinary()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);

        var result = await new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
        {
            AllFiles = true,
            Direction = "ToAutoProperty"
        });

        Assert.True(result.Success, result.Error?.Message);
        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("get { return _total; }", after, StringComparison.Ordinal);
        Assert.Contains("get { return _stop; }", after, StringComparison.Ordinal);
        Assert.Contains("get { return _ticks; }", after, StringComparison.Ordinal);
        Assert.Contains("get { return this._total; }", after, StringComparison.Ordinal);
        Assert.Contains("get => this._total;", after, StringComparison.Ordinal);
        Assert.Contains("public int SetOnlyStatic { set { _total = value; } }", after, StringComparison.Ordinal);
        Assert.Contains("public bool SetOnlyVolatile { set { _stop = value; } }", after, StringComparison.Ordinal);
        Assert.Contains("get { return _t; }", after, StringComparison.Ordinal);
        Assert.Contains("public int Count { get; set; }", after, StringComparison.Ordinal);
        Assert.Contains("public static int Shared { get; set; }", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ToAutoProperty_ThisQualifiedStaticField_Block_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "ThisTotal",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_total", ex.Message, StringComparison.Ordinal);
        Assert.Contains("static", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_ThisQualifiedStaticField_ExpressionBodied_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "ThisTotalExpr",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_total", ex.Message, StringComparison.Ordinal);
        Assert.Contains("static", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_SetOnlyStaticBackingField_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "SetOnlyStatic",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_total", ex.Message, StringComparison.Ordinal);
        Assert.Contains("static", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_SetOnlyVolatileBackingField_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "SetOnlyVolatile",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_stop", ex.Message, StringComparison.Ordinal);
        Assert.Contains("volatile", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ToAutoProperty_ThreadStaticBackingField_ThrowsCannotConvert()
    {
        await using var workspace = await TempWorkspace.CreateAsync(Source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            new ConvertPropertyOperation(workspace.Context).ExecuteAsync(new ConvertPropertyParams
            {
                SourceFile = workspace.SourcePath,
                PropertyName = "T",
                Direction = "ToAutoProperty"
            }));

        Assert.Equal(ErrorCodes.CannotConvert, ex.ErrorCode);
        Assert.Contains("_t", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ThreadStatic", ex.Message, StringComparison.Ordinal);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string fileName = "Program.cs")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpBatch7_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            var sourcePath = Path.Combine(directory, fileName);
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
