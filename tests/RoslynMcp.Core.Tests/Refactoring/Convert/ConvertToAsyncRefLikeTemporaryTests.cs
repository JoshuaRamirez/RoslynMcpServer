using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Convert;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3358: <c>convert_to_async</c> inserted an <c>await</c>
/// inside a <c>using</c> statement/declaration holding a ref-like resource, or a
/// <c>foreach</c> over a ref-like collection / ref-struct enumerator, and reported
/// success although the result fails with CS4007.
/// </summary>
public partial class ConvertToAsyncOperationTests
{
    private const string ShapeA = """
        using System;
        using System.IO;
        using System.Threading;
        using System.Threading.Tasks;
        class Store {
            private readonly Lock _gate = new();
            private int _n;
            public void Save(string path) {
                using (_gate.EnterScope()) {
                    _n++;
                    WriteAsync(path, _n.ToString());
                }
            }
            private static Task WriteAsync(string p, string s) => File.WriteAllTextAsync(p, s);
        }
        """;

    private const string ShapeB = """
        using System;
        using System.Threading.Tasks;
        class Store {
            private readonly int[] _data = { 1, 2, 3 };
            private int _sum;
            public void Flush() {
                foreach (var x in _data.AsSpan()) {
                    _sum += x;
                    Log(x);
                }
            }
            private static Task Log(int x) { Console.WriteLine(x); return Task.CompletedTask; }
            public int Sum => _sum;
        }
        """;

    private const string UsingDeclarationThenAwait = """
        using System.Threading;
        using System.Threading.Tasks;
        class Store {
            private readonly Lock _gate = new();
            public void Save() {
                using var scope = _gate.EnterScope();
                Log();
            }
            private static Task Log() => Task.CompletedTask;
        }
        """;

    private const string AwaitAfterUsingBlock = """
        using System;
        using System.Threading;
        using System.Threading.Tasks;
        class Store {
            private readonly Lock _gate = new();
            public void Save() {
                using (_gate.EnterScope()) {
                    Console.WriteLine(1);
                }
                Log();
            }
            private static Task Log() => Task.CompletedTask;
        }
        """;

    private const string ForEachOverList = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        class Store {
            private readonly List<int> _data = new() { 1, 2, 3 };
            public void Flush() {
                foreach (var x in _data) {
                    Log(x);
                }
            }
            private static Task Log(int x) => Task.CompletedTask;
        }
        """;

    [SkippableFact]
    public async Task ConvertToAsync_UsingLockEnterScopeExpression_Refuses()
    {
        await AssertRefusedAsync(ShapeA, "Save", preview: false);
    }

    [SkippableFact]
    public async Task ConvertToAsync_UsingLockEnterScopeExpression_Preview_Refuses()
    {
        await AssertRefusedAsync(ShapeA, "Save", preview: true);
    }

    [SkippableFact]
    public async Task ConvertToAsync_ForEachOverSpanExpression_Refuses()
    {
        await AssertRefusedAsync(ShapeB, "Flush", preview: false);
    }

    [SkippableFact]
    public async Task ConvertToAsync_UsingDeclarationThenAwaitInSameBlock_Refuses()
    {
        await AssertRefusedAsync(UsingDeclarationThenAwait, "Save", preview: false);
    }

    [SkippableFact]
    public async Task ConvertToAsync_AwaitAfterRefLikeUsingBlock_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AwaitAfterUsingBlock);
        var operation = new ConvertToAsyncOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Save"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("async Task SaveAsync()", updated);
        Assert.Contains("await Log()", updated);
        await AssertCompilesAsync(workspace);
    }

    [SkippableFact]
    public async Task ConvertToAsync_ForEachOverList_StillConverts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(ForEachOverList);
        var operation = new ConvertToAsyncOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ConvertToAsyncParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Flush"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("async Task FlushAsync()", updated);
        Assert.Contains("await Log(x)", updated);
        await AssertCompilesAsync(workspace);
    }

    private static async Task AssertRefusedAsync(string source, string methodName, bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ConvertToAsyncOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RoslynMcp.Core.Refactoring.RefactoringException>(() =>
            operation.ExecuteAsync(new ConvertToAsyncParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = methodName,
                Preview = preview
            }));

        Assert.Equal(ErrorCodes.AwaitInsideRefLikeScope, ex.ErrorCode);
        Assert.Contains("ref-like", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }
}
