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

    private const string LabeledUsingDeclarationThenAwait = """
        using System.Threading;
        using System.Threading.Tasks;
        class Store {
            private readonly Lock _gate = new();
            public void Save() {
                L: using var scope = _gate.EnterScope();
                Log();
            }
            private static Task Log() => Task.CompletedTask;
        }
        """;

    private const string NestedLabeledUsingDeclarationThenAwait = """
        using System.Threading;
        using System.Threading.Tasks;
        class Store {
            private readonly Lock _gate = new();
            public void Save() {
                L: M: using var scope = _gate.EnterScope();
                Log();
            }
            private static Task Log() => Task.CompletedTask;
        }
        """;

    private const string LabeledUsingDeclarationThenAwaitInNestedIf = """
        using System.Threading;
        using System.Threading.Tasks;
        class Store {
            private readonly Lock _gate = new();
            public void Save(bool b) {
                L: using var scope = _gate.EnterScope();
                if (b) {
                    Log();
                }
            }
            private static Task Log() => Task.CompletedTask;
        }
        """;

    private const string UsingStatementScope = "a using statement whose resource is a ref-like type";
    private const string UsingDeclarationScope = "a using declaration whose resource is a ref-like type";
    private const string ForEachScope = "a foreach over a ref-like collection or ref-struct enumerator";

    private const string ForEachOverReadOnlySpan = """
        using System;
        using System.Threading.Tasks;
        class Store {
            private readonly int[] _data = { 1, 2, 3 };
            private int _sum;
            public void Flush() {
                ReadOnlySpan<int> span = _data;
                foreach (var x in span) {
                    _sum += x;
                    Log(x);
                }
            }
            private static Task Log(int x) { Console.WriteLine(x); return Task.CompletedTask; }
            public int Sum => _sum;
        }
        """;

    [SkippableFact]
    public async Task ConvertToAsync_UsingLockEnterScopeExpression_Refuses()
    {
        await AssertRefusedAsync(ShapeA, "Save", preview: false, UsingStatementScope);
    }

    [SkippableFact]
    public async Task ConvertToAsync_UsingLockEnterScopeExpression_Preview_Refuses()
    {
        await AssertRefusedAsync(ShapeA, "Save", preview: true, UsingStatementScope);
    }

    [SkippableFact]
    public async Task ConvertToAsync_ForEachOverSpanExpression_Refuses()
    {
        await AssertRefusedAsync(ShapeB, "Flush", preview: false, ForEachScope);
    }

    [SkippableFact]
    public async Task ConvertToAsync_UsingDeclarationThenAwaitInSameBlock_Refuses()
    {
        await AssertRefusedAsync(UsingDeclarationThenAwait, "Save", preview: false, UsingDeclarationScope);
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
        var expected = NormalizeNewlines(AwaitAfterUsingBlock)
            .Replace("public void Save()", "public async Task SaveAsync()")
            .Replace("        Log();", "        await Log();");
        Assert.Equal(expected, updated);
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
        var expected = NormalizeNewlines(ForEachOverList)
            .Replace("public void Flush()", "public async Task FlushAsync()")
            .Replace("            Log(x);", "            await Log(x);");
        Assert.Equal(expected, updated);
        await AssertCompilesAsync(workspace);
    }

    [SkippableFact]
    public async Task ConvertToAsync_LabeledUsingDeclarationThenAwait_Refuses()
    {
        await AssertRefusedAsync(LabeledUsingDeclarationThenAwait, "Save", preview: false, UsingDeclarationScope);
    }

    [SkippableFact]
    public async Task ConvertToAsync_NestedLabeledUsingDeclarationThenAwait_Refuses()
    {
        await AssertRefusedAsync(NestedLabeledUsingDeclarationThenAwait, "Save", preview: false, UsingDeclarationScope);
    }

    [SkippableFact]
    public async Task ConvertToAsync_LabeledUsingDeclarationThenAwaitInNestedIf_Refuses()
    {
        await AssertRefusedAsync(LabeledUsingDeclarationThenAwaitInNestedIf, "Save", preview: false, UsingDeclarationScope);
    }

    [SkippableFact]
    public async Task ConvertToAsync_ForEachOverReadOnlySpan_Refuses()
    {
        await AssertRefusedAsync(ForEachOverReadOnlySpan, "Flush", preview: false, ForEachScope);
    }

    private static async Task AssertRefusedAsync(
        string source,
        string methodName,
        bool preview,
        string expectedScope)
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
        Assert.Equal(
            $"Cannot convert '{methodName}' to async: an inserted await would be inside {expectedScope} (CS4007).",
            ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }
}
