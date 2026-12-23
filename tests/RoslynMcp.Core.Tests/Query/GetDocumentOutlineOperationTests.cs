using System.Text.Json;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

/// <summary>
/// Operation-level tests for <see cref="GetDocumentOutlineOperation"/> optional <c>maxResults</c>
/// (peer of <see cref="GetDiagnosticsOperation"/> / <see cref="SearchSymbolsOperation"/>), optional
/// <c>maxDepth</c>, optional <c>kindFilter</c>, optional <c>nameFilter</c>, optional <c>accessibilityFilter</c>, and
/// optional <c>namespaceFilter</c>.
/// </summary>
public class GetDocumentOutlineOperationTests
{
    #region Input Validation

    [Fact]
    public void MaxResults_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.MaxResults);
    }

    [Fact]
    public void MaxDepth_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.MaxDepth);
    }

    [SkippableFact]
    public async Task Validate_MaxDepthZero_ThrowsMissingRequiredParam()
    {
        await using var workspace = await TempWorkspace.CreateAsync("namespace N { class C { } }\n");
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new GetDocumentOutlineParams
            {
                SourceFile = workspace.SourcePath,
                MaxDepth = 0
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Equal("maxDepth must be >= 1.", ex.Message);
    }

    [SkippableFact]
    public async Task Validate_MaxResultsZero_ThrowsMissingRequiredParam()
    {
        await using var workspace = await TempWorkspace.CreateAsync("namespace N { class C { } }\n");
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new GetDocumentOutlineParams
            {
                SourceFile = workspace.SourcePath,
                MaxResults = 0
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Equal("maxResults must be >= 1.", ex.Message);
    }

    #endregion

    #region Execute truncation

    [SkippableFact]
    public async Task GetDocumentOutline_OmittedMaxResults_ReturnsFullTreeNotTruncated()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public class C
                {
                    public int Prop { get; set; }
                    public void M() { }
                }
            }
            """);

        var operation = new GetDocumentOutlineOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.True(result.Data.TotalCount >= 4, $"Expected >= 4 outline nodes, got {result.Data.TotalCount}");
        Assert.Equal(result.Data.TotalCount, CountNodes(result.Data.Entries));
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxResultsTruncates_SetsTruncatedTrue()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public class C
                {
                    public int Prop { get; set; }
                    public void M() { }
                    public void N2() { }
                }
            }
            """);

        var operation = new GetDocumentOutlineOperation(workspace.Context);
        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(full.Data.TotalCount >= 5);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            MaxResults = 3
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(full.Data.TotalCount, capped.Data.TotalCount);
        Assert.Equal(3, CountNodes(capped.Data.Entries));
        Assert.True(capped.Data.Truncated);

        // Deterministic DFS pre-order prefix of today's tree:
        // N (ns) -> C (class) -> Prop (first member)
        Assert.Single(capped.Data.Entries);
        Assert.Equal("N", capped.Data.Entries[0].Name);
        Assert.Equal("Namespace", capped.Data.Entries[0].Kind);
        Assert.NotNull(capped.Data.Entries[0].Children);
        Assert.Single(capped.Data.Entries[0].Children!);
        Assert.Equal("C", capped.Data.Entries[0].Children![0].Name);
        Assert.Equal("Class", capped.Data.Entries[0].Children![0].Kind);
        Assert.NotNull(capped.Data.Entries[0].Children![0].Children);
        Assert.Single(capped.Data.Entries[0].Children![0].Children!);
        Assert.Equal(full.Data.Entries[0].Children![0].Children![0].Name,
            capped.Data.Entries[0].Children![0].Children![0].Name);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxResultsAtOrAboveTotal_NotTruncated()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public class C
                {
                    public void M() { }
                }
            }
            """);

        var operation = new GetDocumentOutlineOperation(workspace.Context);
        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(full.Data.TotalCount >= 3);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            MaxResults = full.Data.TotalCount
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(full.Data.TotalCount, capped.Data.TotalCount);
        Assert.Equal(full.Data.TotalCount, CountNodes(capped.Data.Entries));
        Assert.False(capped.Data.Truncated);
    }

    #endregion

    #region Execute maxDepth

    private const string DepthSource = """
        namespace N
        {
            public class A
            {
                public int P { get; set; }
                public void M() { }

                public class Inner
                {
                    public void InnerM() { }
                }
            }

            public class B
            {
                public void BM() { }
            }

            public enum E
            {
                One,
                Two
            }
        }
        """;

    [SkippableFact]
    public async Task GetDocumentOutline_OmittedMaxDepth_MatchesTodayFullTree()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DepthSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        // N, A, Inner, InnerM, M, P, B, BM, E, One, Two => 11 nodes; deepest path N > A > Inner > InnerM
        Assert.Equal(11, full.Data.TotalCount);
        Assert.Equal(full.Data.TotalCount, CountNodes(full.Data.Entries));
        Assert.Equal(4, MaxTreeDepth(full.Data.Entries));
        Assert.False(full.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxDepthOne_ReturnsRootsOnly()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DepthSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            MaxDepth = 1
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(11, capped.Data.TotalCount);
        var root = Assert.Single(capped.Data.Entries);
        Assert.Equal("N", root.Name);
        Assert.Equal("Namespace", root.Kind);
        Assert.Null(root.Children);
        Assert.True(capped.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxDepthTwo_ReturnsAllTopLevelTypesWithoutMembers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DepthSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            MaxDepth = 2
        });

        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(full.Data.TotalCount, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);

        var root = Assert.Single(capped.Data.Entries);
        Assert.NotNull(root.Children);
        Assert.Equal(
            full.Data.Entries[0].Children!.Select(c => (c.Name, c.Kind, c.Line, c.Column, c.Accessibility, c.ReturnType)),
            root.Children!.Select(c => (c.Name, c.Kind, c.Line, c.Column, c.Accessibility, c.ReturnType)));
        Assert.Equal(new[] { "A", "B", "E" }, root.Children!.Select(c => c.Name));
        Assert.All(root.Children!, c => Assert.Null(c.Children));
        Assert.Equal(4, CountNodes(capped.Data.Entries));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxDepthAtOrAboveTreeDepth_ReturnsFullTreeNotTruncated()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DepthSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        Assert.True(full.Success);
        Assert.NotNull(full.Data);

        foreach (var maxDepth in new[] { 4, 10 })
        {
            var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
            {
                SourceFile = workspace.SourcePath,
                MaxDepth = maxDepth
            });

            Assert.True(capped.Success);
            Assert.NotNull(capped.Data);
            Assert.Equal(full.Data.TotalCount, capped.Data.TotalCount);
            Assert.Equal(full.Data.TotalCount, CountNodes(capped.Data.Entries));
            Assert.Equal(Flatten(full.Data.Entries), Flatten(capped.Data.Entries));
            Assert.False(capped.Data.Truncated);
        }
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxDepthWithMaxResults_AppliesDepthCapFirst()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DepthSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // Depth cap 2 keeps N, A, B, E (4 nodes); maxResults 3 then keeps the DFS pre-order prefix N, A, B.
        // Without the depth cap, maxResults 3 would be N, A, Inner (budget spent inside A).
        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            MaxDepth = 2,
            MaxResults = 3
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(11, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);
        Assert.Equal(new[] { "N", "A", "B" }, Flatten(capped.Data.Entries).Select(e => e.Name));
        var root = Assert.Single(capped.Data.Entries);
        Assert.All(root.Children!, c => Assert.Null(c.Children));

        // maxResults at or above the depth-capped node count: only the depth cap applies.
        var depthOnly = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            MaxDepth = 2,
            MaxResults = 4
        });

        Assert.True(depthOnly.Success);
        Assert.NotNull(depthOnly.Data);
        Assert.Equal(11, depthOnly.Data.TotalCount);
        Assert.True(depthOnly.Data.Truncated);
        Assert.Equal(new[] { "N", "A", "B", "E" }, Flatten(depthOnly.Data.Entries).Select(e => e.Name));
    }

    #endregion

    #region Execute kindFilter

    private const string KindSource = """
        namespace N
        {
            public class A
            {
                public A() { }
                public int P { get; set; }
                public void M() { }

                public class Inner
                {
                    public void InnerM() { }
                }
            }

            public class B
            {
                public int F;
                public const int K = 1;
            }

            public enum E
            {
                One,
                Two
            }

            public interface I
            {
                void IM();
            }
        }
        """;

    // Full DFS pre-order (source order): N, A, A (ctor), P, M, Inner, InnerM, B, F, K, E, One, Two, I, IM => 15 nodes.
    private const int KindSourceTotal = 15;

    [Fact]
    public void KindFilter_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.KindFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task GetDocumentOutline_OmittedOrBlankKindFilter_MatchesTodayOutputExactly(string? kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var baseline = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var filtered = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = kindFilter
        });

        Assert.True(baseline.Success);
        Assert.NotNull(baseline.Data);
        Assert.True(filtered.Success);
        Assert.NotNull(filtered.Data);
        Assert.Equal(KindSourceTotal, filtered.Data.TotalCount);
        Assert.False(filtered.Data.Truncated);
        Assert.Equal(SerializeOutline(baseline.Data), SerializeOutline(filtered.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterMethod_KeepsMethodsAndTheirContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method"
        });

        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);

        var flat = Flatten(result.Data.Entries);
        Assert.Equal(
            new[]
            {
                ("N", "Namespace", 1),
                ("A", "Class", 2),
                ("A", "Constructor", 3),
                ("M", "Method", 3),
                ("Inner", "Class", 3),
                ("InnerM", "Method", 4),
                ("I", "Interface", 2),
                ("IM", "Method", 3)
            },
            flat.Select(e => (e.Name, e.Kind, e.Depth)));

        // Kept entries (containers included) keep their original positions and metadata.
        var original = Flatten(full.Data.Entries);
        Assert.All(flat, e => Assert.Contains(e, original));

        Assert.Equal(8, result.Data.TotalCount);
        Assert.Equal(result.Data.TotalCount, CountNodes(result.Data.Entries));
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterClass_KeepsOnlyTypeNodesAndNamespaceContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Class"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[]
            {
                ("N", "Namespace", 1),
                ("A", "Class", 2),
                ("Inner", "Class", 3),
                ("B", "Class", 2)
            },
            Flatten(result.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));

        var root = Assert.Single(result.Data.Entries);
        var b = root.Children!.Single(c => c.Name == "B");
        Assert.Null(b.Children);
        var inner = Assert.Single(root.Children!.Single(c => c.Name == "A").Children!);
        Assert.Null(inner.Children);

        Assert.Equal(4, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterConstant_IncludesConstFieldsAndEnumMembers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Constant"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[]
            {
                ("N", "Namespace", 1),
                ("B", "Class", 2),
                ("K", "Constant", 3),
                ("E", "Enum", 2),
                ("One", "EnumMember", 3),
                ("Two", "EnumMember", 3)
            },
            Flatten(result.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(6, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterNamespace_KeepsNamespaceWithoutChildren()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Namespace"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var root = Assert.Single(result.Data.Entries);
        Assert.Equal("N", root.Name);
        Assert.Null(root.Children);
        Assert.Equal(1, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterNoMatch_ReturnsEmptyOutline()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Delegate"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Entries);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("method")]
    [InlineData("METHOD")]
    [InlineData("mEtHoD")]
    public async Task GetDocumentOutline_KindFilter_IsCaseInsensitive(string kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var canonical = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method"
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = kindFilter
        });

        Assert.True(canonical.Success);
        Assert.NotNull(canonical.Data);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(SerializeOutline(canonical.Data), SerializeOutline(result.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterWithMaxDepth_AppliesFilterBeforeDepthCap()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // Method-filtered tree: N > [A > [Inner > [InnerM], A (ctor), M], I > [IM]] (8 nodes);
        // depth 2 keeps N, A, I. B and E were removed by the filter, not the depth cap.
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            MaxDepth = 2
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(new[] { "N", "A", "I" }, Flatten(result.Data.Entries).Select(e => e.Name));
        var root = Assert.Single(result.Data.Entries);
        Assert.All(root.Children!, c => Assert.Null(c.Children));
        Assert.Equal(8, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterWithMaxResults_AppliesFilterBeforeNodeBudget()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            MaxResults = 5
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(new[] { "N", "A", "A", "M", "Inner" }, Flatten(capped.Data.Entries).Select(e => e.Name));
        Assert.Equal(8, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);

        // maxResults at or above the filtered node count: nothing beyond the filter is dropped.
        var notCapped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            MaxResults = 8
        });

        Assert.True(notCapped.Success);
        Assert.NotNull(notCapped.Data);
        Assert.Equal(8, CountNodes(notCapped.Data.Entries));
        Assert.Equal(8, notCapped.Data.TotalCount);
        Assert.False(notCapped.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_KindFilterWithMaxDepthAndMaxResults_AppliesFilterThenDepthThenBudget()
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // filter (Method) -> depth 2 => N, A, I -> budget 2 => N, A.
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            MaxDepth = 2,
            MaxResults = 2
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(new[] { "N", "A" }, Flatten(result.Data.Entries).Select(e => e.Name));
        Assert.Equal(8, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("Bogus")]
    [InlineData("Methods")]
    [InlineData("Constructor")]
    [InlineData("6")]
    [InlineData("999")]
    [InlineData("-1")]
    [InlineData("Class, Method")]
    public async Task Validate_InvalidKindFilter_ThrowsInvalidSymbolKind(string kindFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KindSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new GetDocumentOutlineParams
            {
                SourceFile = workspace.SourcePath,
                KindFilter = kindFilter
            }));

        Assert.Equal(ErrorCodes.InvalidSymbolKind, ex.ErrorCode);
        Assert.StartsWith($"Invalid kindFilter '{kindFilter}'. Valid values: ", ex.Message);
        Assert.Contains("Method", ex.Message);
    }

    #endregion

    #region Execute nameFilter

    private const string NameSource = """
        namespace App
        {
            public class ClickHandler
            {
                public ClickHandler() { }
                public void HandleClick() { }
                public void Render() { }
                public int HandledCount { get; set; }

                public class KeyRouter
                {
                    public void HandleKey() { }
                    public void Route() { }
                }
            }

            public class Renderer
            {
                public void Draw() { }
                public const int Handles = 1;
            }

            public enum Mode
            {
                Handled,
                Ignored
            }
        }
        """;

    // Full DFS pre-order (source order): App, ClickHandler, ClickHandler (ctor), HandleClick, Render, HandledCount,
    // KeyRouter, HandleKey, Route, Renderer, Draw, Handles, Mode, Handled, Ignored => 15 nodes.
    private const int NameSourceTotal = 15;

    // nameFilter "handle" tree: App > [ClickHandler > [ClickHandler (ctor), HandleClick, HandledCount,
    // KeyRouter > [HandleKey]], Renderer > [Handles], Mode > [Handled]] => 11 nodes.
    private const int HandleFilteredTotal = 11;

    [Fact]
    public void NameFilter_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.NameFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task GetDocumentOutline_OmittedOrBlankNameFilter_MatchesTodayOutputExactly(string? nameFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var baseline = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var filtered = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = nameFilter
        });

        Assert.True(baseline.Success);
        Assert.NotNull(baseline.Data);
        Assert.True(filtered.Success);
        Assert.NotNull(filtered.Data);
        Assert.Equal(NameSourceTotal, filtered.Data.TotalCount);
        Assert.False(filtered.Data.Truncated);
        Assert.Equal(SerializeOutline(baseline.Data), SerializeOutline(filtered.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterNestedMember_KeepsContainingTypesAsContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "HandleKey"
        });

        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);

        // App, ClickHandler and KeyRouter do not contain "HandleKey" and are kept only as containers;
        // their other members (ctor, HandleClick, Route, ...) and the Renderer / Mode subtrees are dropped.
        var flat = Flatten(result.Data.Entries);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("ClickHandler", "Class", 2),
                ("KeyRouter", "Class", 3),
                ("HandleKey", "Method", 4)
            },
            flat.Select(e => (e.Name, e.Kind, e.Depth)));

        // Kept entries (containers included) keep their original positions and metadata.
        var original = Flatten(full.Data.Entries);
        Assert.All(flat, e => Assert.Contains(e, original));

        Assert.Equal(4, result.Data.TotalCount);
        Assert.Equal(result.Data.TotalCount, CountNodes(result.Data.Entries));
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterSubstring_KeepsEveryMatchAndItsContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "handle"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("ClickHandler", "Class", 2),
                ("ClickHandler", "Constructor", 3),
                ("HandleClick", "Method", 3),
                ("HandledCount", "Property", 3),
                ("KeyRouter", "Class", 3),
                ("HandleKey", "Method", 4),
                ("Renderer", "Class", 2),
                ("Handles", "Constant", 3),
                ("Mode", "Enum", 2),
                ("Handled", "EnumMember", 3)
            },
            Flatten(result.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(HandleFilteredTotal, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterMatchingContainer_DropsItsNonMatchingChildren()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "Router"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("ClickHandler", "Class", 2),
                ("KeyRouter", "Class", 3)
            },
            Flatten(result.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));

        var root = Assert.Single(result.Data.Entries);
        var clickHandler = Assert.Single(root.Children!);
        var keyRouter = Assert.Single(clickHandler.Children!);
        Assert.Null(keyRouter.Children);
        Assert.Equal(3, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterNoMatch_ReturnsEmptyOutline()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "Zzz"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Entries);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("handlekey")]
    [InlineData("HANDLEKEY")]
    [InlineData("hAnDlEkEy")]
    [InlineData("  HandleKey  ")]
    public async Task GetDocumentOutline_NameFilter_IsCaseInsensitiveAndIgnoresSurroundingWhitespace(string nameFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var canonical = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "HandleKey"
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = nameFilter
        });

        Assert.True(canonical.Success);
        Assert.NotNull(canonical.Data);
        Assert.Equal(4, canonical.Data.TotalCount);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(SerializeOutline(canonical.Data), SerializeOutline(result.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterWithKindFilter_RequiresBothToMatch()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // "handle" + Method: the constructor counts as Method; ClickHandler (Class), HandledCount (Property),
        // Handles (Constant) and Handled (EnumMember) match the name but not the kind.
        var methods = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "handle",
            KindFilter = "Method"
        });

        Assert.True(methods.Success);
        Assert.NotNull(methods.Data);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("ClickHandler", "Class", 2),
                ("ClickHandler", "Constructor", 3),
                ("HandleClick", "Method", 3),
                ("KeyRouter", "Class", 3),
                ("HandleKey", "Method", 4)
            },
            Flatten(methods.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(6, methods.Data.TotalCount);
        Assert.False(methods.Data.Truncated);

        // "Render" + Method keeps the Render method only; the Renderer class matches the name but not the kind.
        var render = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "Render",
            KindFilter = "Method"
        });

        Assert.True(render.Success);
        Assert.NotNull(render.Data);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("ClickHandler", "Class", 2),
                ("Render", "Method", 3)
            },
            Flatten(render.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(3, render.Data.TotalCount);

        // A name match of the wrong kind with no matching descendant yields an empty outline.
        var none = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "Handles",
            KindFilter = "Method"
        });

        Assert.True(none.Success);
        Assert.NotNull(none.Data);
        Assert.Empty(none.Data.Entries);
        Assert.Equal(0, none.Data.TotalCount);
        Assert.False(none.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterWithMaxDepth_AppliesFilterBeforeDepthCap()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // "HandleKey" tree: App > ClickHandler > KeyRouter > HandleKey (4 nodes); depth 2 keeps App, ClickHandler.
        // Renderer and Mode were removed by the filter, not the depth cap.
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "HandleKey",
            MaxDepth = 2
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(new[] { "App", "ClickHandler" }, Flatten(result.Data.Entries).Select(e => e.Name));
        var root = Assert.Single(result.Data.Entries);
        Assert.Null(Assert.Single(root.Children!).Children);
        Assert.Equal(4, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterWithMaxResults_AppliesFilterBeforeNodeBudget()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "handle",
            MaxResults = 5
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(
            new[] { "App", "ClickHandler", "ClickHandler", "HandleClick", "HandledCount" },
            Flatten(capped.Data.Entries).Select(e => e.Name));
        Assert.Equal(HandleFilteredTotal, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);

        // maxResults at or above the filtered node count: nothing beyond the filter is dropped.
        var notCapped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "handle",
            MaxResults = HandleFilteredTotal
        });

        Assert.True(notCapped.Success);
        Assert.NotNull(notCapped.Data);
        Assert.Equal(HandleFilteredTotal, CountNodes(notCapped.Data.Entries));
        Assert.Equal(HandleFilteredTotal, notCapped.Data.TotalCount);
        Assert.False(notCapped.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NameFilterWithMaxDepthAndMaxResults_AppliesFilterThenDepthThenBudget()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NameSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // filter ("handle") -> depth 2 => App, ClickHandler, Renderer, Mode -> budget 3 => App, ClickHandler, Renderer.
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "handle",
            MaxDepth = 2,
            MaxResults = 3
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(new[] { "App", "ClickHandler", "Renderer" }, Flatten(result.Data.Entries).Select(e => e.Name));
        Assert.Equal(HandleFilteredTotal, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    #endregion

    #region Execute accessibilityFilter

    private const string AccessSource = """
        namespace App
        {
            class Implicit
            {
                int _count;
                void Helper() { }
                public void Run() { }
                protected internal void Shared() { }
                protected void Hook() { }
                internal int Size { get; set; }
                private protected event System.EventHandler? Changed;
                public Implicit() { }

                public class Nested
                {
                    void Inner() { }
                }
            }

            public interface IService
            {
                void Execute();
            }

            public partial class Split
            {
            }

            partial class Split
            {
                void Tail() { }
            }

            public enum Mode
            {
                On,
                Off
            }

            delegate void Callback();
        }
        """;

    // Full DFS pre-order (source order): App, Implicit, _count, Helper, Run, Shared, Hook, Size, Changed,
    // Implicit (ctor), Nested, Inner, IService, Execute, Split, Split, Tail, Mode, On, Off, Callback => 21 nodes.
    private const int AccessSourceTotal = 21;

    // accessibilityFilter "public" tree: App > [Implicit > [Nested, Implicit (ctor), Run], IService > [Execute],
    // Split, Split, Mode > [On, Off]] => 12 nodes.
    private const int PublicFilteredTotal = 12;

    [Fact]
    public void AccessibilityFilter_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.AccessibilityFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task GetDocumentOutline_OmittedOrBlankAccessibilityFilter_MatchesTodayOutputExactly(string? accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var baseline = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var filtered = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(baseline.Success);
        Assert.NotNull(baseline.Data);
        Assert.True(filtered.Success);
        Assert.NotNull(filtered.Data);
        Assert.Equal(AccessSourceTotal, filtered.Data.TotalCount);
        Assert.False(filtered.Data.Truncated);
        Assert.Equal(SerializeOutline(baseline.Data), SerializeOutline(filtered.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_AccessibilityFilterPublic_CountsImplicitDefaultsAndKeepsContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public"
        });

        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);

        // Implicit (internal) is kept only as a container; the interface member and enum members are implicitly
        // public; the modifier-less second part of the public partial Split is public too (its private Tail is
        // dropped); the namespace never matches and is kept only as a container.
        var flat = Flatten(result.Data.Entries);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("Implicit", "Class", 2),
                ("Run", "Method", 3),
                ("Implicit", "Constructor", 3),
                ("Nested", "Class", 3),
                ("IService", "Interface", 2),
                ("Execute", "Method", 3),
                ("Split", "Class", 2),
                ("Split", "Class", 2),
                ("Mode", "Enum", 2),
                ("On", "EnumMember", 3),
                ("Off", "EnumMember", 3)
            },
            flat.Select(e => (e.Name, e.Kind, e.Depth)));

        // Kept entries keep their original positions and (syntactic) metadata: the implicitly public interface
        // member still reports a null Accessibility.
        var original = Flatten(full.Data.Entries);
        Assert.All(flat, e => Assert.Contains(e, original));
        Assert.Null(flat.Single(e => e.Name == "Execute").Accessibility);
        Assert.Null(flat.Last(e => e.Name == "Split").Accessibility);

        Assert.Equal(PublicFilteredTotal, result.Data.TotalCount);
        Assert.Equal(result.Data.TotalCount, CountNodes(result.Data.Entries));
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_AccessibilityFilterPrivate_MatchesModifierlessClassMembers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "private"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);

        // The first (public, member-less) Split part has no private descendant and is dropped; the second part is
        // kept only as the container of Tail.
        var flat = Flatten(result.Data.Entries);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("Implicit", "Class", 2),
                ("_count", "Field", 3),
                ("Helper", "Method", 3),
                ("Nested", "Class", 3),
                ("Inner", "Method", 4),
                ("Split", "Class", 2),
                ("Tail", "Method", 3)
            },
            flat.Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.All(flat.Where(e => e.Kind is "Method" or "Field"), e => Assert.Null(e.Accessibility));
        Assert.Equal(8, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("internal", new[] { "App", "Implicit", "Size", "Callback" })]
    [InlineData("protected", new[] { "App", "Implicit", "Hook" })]
    [InlineData("protected internal", new[] { "App", "Implicit", "Shared" })]
    [InlineData("private protected", new[] { "App", "Implicit", "Changed" })]
    public async Task GetDocumentOutline_AccessibilityFilter_MatchesExactlyAndNotCompoundParts(
        string accessibilityFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(expected, Flatten(result.Data.Entries).Select(e => e.Name));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("PROTECTED INTERNAL")]
    [InlineData("  protected   internal  ")]
    [InlineData("internal protected")]
    [InlineData("Internal\tProtected")]
    public async Task GetDocumentOutline_AccessibilityFilter_IsCaseAndWhitespaceInsensitiveAndAcceptsReversedOrder(
        string accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var canonical = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "protected internal"
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = accessibilityFilter
        });

        Assert.True(canonical.Success);
        Assert.NotNull(canonical.Data);
        Assert.Equal(3, canonical.Data.TotalCount);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(SerializeOutline(canonical.Data), SerializeOutline(result.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_AccessibilityFilterWithKindAndNameFilter_RequiresAllToMatch()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // public + Method: the public constructor counts as Method; the public Nested class matches the
        // accessibility but not the kind and has no public method, so it is dropped.
        var methods = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public",
            KindFilter = "Method"
        });

        Assert.True(methods.Success);
        Assert.NotNull(methods.Data);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace", 1),
                ("Implicit", "Class", 2),
                ("Run", "Method", 3),
                ("Implicit", "Constructor", 3),
                ("IService", "Interface", 2),
                ("Execute", "Method", 3)
            },
            Flatten(methods.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(6, methods.Data.TotalCount);

        // public + nameFilter "Run" keeps Run; private + "Run" has no match.
        var run = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public",
            NameFilter = "run"
        });

        Assert.True(run.Success);
        Assert.NotNull(run.Data);
        Assert.Equal(new[] { "App", "Implicit", "Run" }, Flatten(run.Data.Entries).Select(e => e.Name));

        var none = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "private",
            NameFilter = "Run"
        });

        Assert.True(none.Success);
        Assert.NotNull(none.Data);
        Assert.Empty(none.Data.Entries);
        Assert.Equal(0, none.Data.TotalCount);
        Assert.False(none.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_AccessibilityFilterWithNamespaceKind_NeverMatchesNamespaces()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public",
            KindFilter = "Namespace"
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Entries);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_AccessibilityFilterWithMaxDepthAndMaxResults_AppliesFilterFirst()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var depth = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public",
            MaxDepth = 2
        });

        Assert.True(depth.Success);
        Assert.NotNull(depth.Data);
        Assert.Equal(
            new[] { "App", "Implicit", "IService", "Split", "Split", "Mode" },
            Flatten(depth.Data.Entries).Select(e => e.Name));
        Assert.Equal(PublicFilteredTotal, depth.Data.TotalCount);
        Assert.True(depth.Data.Truncated);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public",
            MaxResults = 4
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(
            new[] { "App", "Implicit", "Run", "Implicit" },
            Flatten(capped.Data.Entries).Select(e => e.Name));
        Assert.Equal(PublicFilteredTotal, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);

        var notCapped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "public",
            MaxResults = PublicFilteredTotal
        });

        Assert.True(notCapped.Success);
        Assert.NotNull(notCapped.Data);
        Assert.Equal(PublicFilteredTotal, CountNodes(notCapped.Data.Entries));
        Assert.False(notCapped.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("friend")]
    [InlineData("ProtectedOrInternal")]
    [InlineData("public, internal")]
    [InlineData("1")]
    public async Task Validate_InvalidAccessibilityFilter_ThrowsInvalidVisibility(string accessibilityFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(AccessSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new GetDocumentOutlineParams
            {
                SourceFile = workspace.SourcePath,
                AccessibilityFilter = accessibilityFilter
            }));

        Assert.Equal(ErrorCodes.InvalidVisibility, ex.ErrorCode);
        Assert.StartsWith($"Invalid accessibilityFilter '{accessibilityFilter}'. Valid values: ", ex.Message);
        Assert.Contains("private protected", ex.Message);
    }

    #endregion

    #region Execute namespaceFilter

    private const string NamespaceSource = """
        namespace App
        {
            public class Root
            {
                public void A() { }
            }
        }

        namespace App.Services
        {
            public class OrderService
            {
                public void Place() { }
                private int _count;
            }

            internal enum Status { Open, Closed }
        }

        namespace App.Services.Orders
        {
            public interface IOrder
            {
                void Submit();
            }
        }

        namespace App.ServicesExtra
        {
            public class Extra
            {
                public void Run() { }
            }
        }

        namespace Outer
        {
            namespace Inner
            {
                public class Deep { }
            }
        }

        public class Global
        {
            public void G() { }
        }
        """;

    // App > [Root > [A]], App.Services > [OrderService > [Place, _count], Status > [Open, Closed]],
    // App.Services.Orders > [IOrder > [Submit]], App.ServicesExtra > [Extra > [Run]], Outer, Inner > [Deep],
    // Global > [G] => 21 nodes.
    private const int NamespaceSourceTotal = 21;

    // namespaceFilter "App.Services": App.Services subtree (7) + App.Services.Orders subtree (3) => 10 nodes.
    private const int ServicesFilteredTotal = 10;

    [Fact]
    public void NamespaceFilter_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.NamespaceFilter);
    }

    [SkippableTheory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("global::")]
    [InlineData("  global::  ")]
    public async Task GetDocumentOutline_OmittedBlankOrGlobalNamespaceFilter_MatchesTodayOutputExactly(string? namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var baseline = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var filtered = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(baseline.Success);
        Assert.NotNull(baseline.Data);
        Assert.True(filtered.Success);
        Assert.NotNull(filtered.Data);
        Assert.Equal(NamespaceSourceTotal, baseline.Data.TotalCount);
        Assert.Equal(NamespaceSourceTotal, filtered.Data.TotalCount);
        Assert.False(filtered.Data.Truncated);
        Assert.Equal(SerializeOutline(baseline.Data), SerializeOutline(filtered.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilter_KeepsMatchingAndNestedNamespacesWithContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var full = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services"
        });

        Assert.True(full.Success);
        Assert.NotNull(full.Data);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);

        // The App.Services namespace entry matches itself (not its parent App); the nested App.Services.Orders
        // namespace and everything declared in both are kept; App, App.ServicesExtra (not nested at a '.'
        // boundary), Outer / Inner, and the global-namespace Global are dropped.
        var flat = Flatten(result.Data.Entries);
        Assert.Equal(
            new[]
            {
                ("App.Services", "Namespace", 1),
                ("OrderService", "Class", 2),
                ("Place", "Method", 3),
                ("_count", "Field", 3),
                ("Status", "Enum", 2),
                ("Open", "EnumMember", 3),
                ("Closed", "EnumMember", 3),
                ("App.Services.Orders", "Namespace", 1),
                ("IOrder", "Interface", 2),
                ("Submit", "Method", 3)
            },
            flat.Select(e => (e.Name, e.Kind, e.Depth)));

        // Kept entries keep their original positions and metadata.
        var original = Flatten(full.Data.Entries);
        Assert.All(flat, e => Assert.Contains(e, original));

        Assert.Equal(ServicesFilteredTotal, result.Data.TotalCount);
        Assert.Equal(result.Data.TotalCount, CountNodes(result.Data.Entries));
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("App", new[] { "App", "Root", "A", "App.Services", "OrderService", "Place", "_count", "Status", "Open", "Closed", "App.Services.Orders", "IOrder", "Submit", "App.ServicesExtra", "Extra", "Run" })]
    [InlineData("App.Services.Orders", new[] { "App.Services.Orders", "IOrder", "Submit" })]
    [InlineData("App.ServicesExtra", new[] { "App.ServicesExtra", "Extra", "Run" })]
    [InlineData("Outer", new[] { "Outer", "Inner", "Deep" })]
    [InlineData("Outer.Inner", new[] { "Outer", "Inner", "Deep" })]
    public async Task GetDocumentOutline_NamespaceFilter_MatchesNamespaceItselfAndNestedNamespaces(
        string namespaceFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(expected, Flatten(result.Data.Entries).Select(e => e.Name));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    private const string NestedNamespaceSource = """
        namespace Outer
        {
            public class Sibling { }

            namespace Inner
            {
                public class Deep
                {
                    public void Run() { }
                }

                public interface IShape { }
            }
        }

        namespace Outer.Inner.Leaf
        {
            public class L { }
        }
        """;

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilter_KeepsSyntacticallyEnclosingNamespaceAsContainer()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedNamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var baseline = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "Outer.Inner"
        });

        // Unfiltered: Outer and Inner stay sibling roots (unchanged shape).
        Assert.True(baseline.Success);
        Assert.NotNull(baseline.Data);
        Assert.Equal(
            new[]
            {
                ("Outer", "Namespace", 1),
                ("Sibling", "Class", 2),
                ("Inner", "Namespace", 1),
                ("Deep", "Class", 2),
                ("Run", "Method", 3),
                ("IShape", "Interface", 2),
                ("Outer.Inner.Leaf", "Namespace", 1),
                ("L", "Class", 2)
            },
            Flatten(baseline.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));

        // Outer encloses Inner, so it is kept as a container; Sibling (declared in Outer itself) is dropped.
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        var flat = Flatten(result.Data.Entries);
        Assert.Equal(
            new[]
            {
                ("Outer", "Namespace", 1),
                ("Inner", "Namespace", 1),
                ("Deep", "Class", 2),
                ("Run", "Method", 3),
                ("IShape", "Interface", 2),
                ("Outer.Inner.Leaf", "Namespace", 1),
                ("L", "Class", 2)
            },
            flat.Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Null(result.Data.Entries[0].Children);
        var original = Flatten(baseline.Data.Entries);
        Assert.All(flat, e => Assert.Contains(e, original));
        Assert.Equal(7, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilterWithKindFilter_KeepsEnclosingNamespaceOnlyWhenItContainsAMatch()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NestedNamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var interfaces = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "Outer.Inner",
            KindFilter = "Interface"
        });
        var enums = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "Outer.Inner",
            KindFilter = "Enum"
        });

        Assert.True(interfaces.Success);
        Assert.NotNull(interfaces.Data);
        Assert.Equal(
            new[] { ("Outer", "Namespace", 1), ("Inner", "Namespace", 1), ("IShape", "Interface", 2) },
            Flatten(interfaces.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(3, interfaces.Data.TotalCount);

        Assert.True(enums.Success);
        Assert.NotNull(enums.Data);
        Assert.Empty(enums.Data.Entries);
        Assert.Equal(0, enums.Data.TotalCount);
    }

    [SkippableTheory]
    [InlineData("Nope")]
    [InlineData("App.Serv")]
    [InlineData("app.services")]
    [InlineData("Services")]
    [InlineData("Inner")]
    [InlineData("Global")]
    public async Task GetDocumentOutline_NamespaceFilterNoMatch_ReturnsEmptySuccess(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Entries);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData("  App.Services  ")]
    [InlineData("global::App.Services")]
    [InlineData("  global::App.Services\t")]
    public async Task GetDocumentOutline_NamespaceFilter_TrimsWhitespaceAndAcceptsLeadingGlobal(string namespaceFilter)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var canonical = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services"
        });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = namespaceFilter
        });

        Assert.True(canonical.Success);
        Assert.NotNull(canonical.Data);
        Assert.Equal(ServicesFilteredTotal, canonical.Data.TotalCount);
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(SerializeOutline(canonical.Data), SerializeOutline(result.Data));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilterWithFileScopedNamespace_MatchesNamespaceEntryItself()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace App.Services;

            public class OrderService
            {
                public void Place() { }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var exact = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services"
        });
        var parent = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App"
        });
        var child = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services.Orders"
        });

        Assert.True(exact.Success);
        Assert.NotNull(exact.Data);
        Assert.Equal(
            new[] { ("App.Services", "Namespace", 1), ("OrderService", "Class", 2), ("Place", "Method", 3) },
            Flatten(exact.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(3, exact.Data.TotalCount);

        Assert.True(parent.Success);
        Assert.NotNull(parent.Data);
        Assert.Equal(SerializeOutline(exact.Data), SerializeOutline(parent.Data));

        Assert.True(child.Success);
        Assert.NotNull(child.Data);
        Assert.Empty(child.Data.Entries);
        Assert.Equal(0, child.Data.TotalCount);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilterWithKindFilter_RequiresBothToMatch()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var methods = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            KindFilter = "Method"
        });

        Assert.True(methods.Success);
        Assert.NotNull(methods.Data);
        Assert.Equal(
            new[]
            {
                ("App.Services", "Namespace", 1),
                ("OrderService", "Class", 2),
                ("Place", "Method", 3),
                ("App.Services.Orders", "Namespace", 1),
                ("IOrder", "Interface", 2),
                ("Submit", "Method", 3)
            },
            Flatten(methods.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(6, methods.Data.TotalCount);

        // Namespace entries match on the namespace itself, so kindFilter Namespace keeps exactly the matching
        // namespace entries (their non-namespace children are dropped).
        var namespaces = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            KindFilter = "Namespace"
        });

        Assert.True(namespaces.Success);
        Assert.NotNull(namespaces.Data);
        Assert.Equal(
            new[] { ("App.Services", "Namespace", 1), ("App.Services.Orders", "Namespace", 1) },
            Flatten(namespaces.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.All(namespaces.Data.Entries, e => Assert.Null(e.Children));
        Assert.Equal(2, namespaces.Data.TotalCount);
        Assert.False(namespaces.Data.Truncated);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilterWithNameAndAccessibilityFilter_RequiresAllToMatch()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // nameFilter "Place" under App (nested App.Services counts).
        var place = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App",
            NameFilter = "place"
        });

        Assert.True(place.Success);
        Assert.NotNull(place.Data);
        Assert.Equal(new[] { "App.Services", "OrderService", "Place" }, Flatten(place.Data.Entries).Select(e => e.Name));
        Assert.Equal(3, place.Data.TotalCount);

        // Run exists only in App.ServicesExtra, which is not nested in App.Services.
        var run = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            NameFilter = "Run"
        });

        Assert.True(run.Success);
        Assert.NotNull(run.Data);
        Assert.Empty(run.Data.Entries);
        Assert.Equal(0, run.Data.TotalCount);
        Assert.False(run.Data.Truncated);

        // accessibilityFilter "private" + App.Services keeps only the private field.
        var privates = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            AccessibilityFilter = "private"
        });

        Assert.True(privates.Success);
        Assert.NotNull(privates.Data);
        Assert.Equal(new[] { "App.Services", "OrderService", "_count" }, Flatten(privates.Data.Entries).Select(e => e.Name));
        Assert.Equal(3, privates.Data.TotalCount);

        // accessibilityFilter "internal" + App.Services keeps the internal enum (the namespace is only a container).
        var internals = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            AccessibilityFilter = "internal"
        });

        Assert.True(internals.Success);
        Assert.NotNull(internals.Data);
        Assert.Equal(
            new[] { ("App.Services", "Namespace", 1), ("Status", "Enum", 2) },
            Flatten(internals.Data.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
        Assert.Equal(2, internals.Data.TotalCount);

        // All four filters together.
        var all = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App",
            KindFilter = "Method",
            NameFilter = "R",
            AccessibilityFilter = "public"
        });

        Assert.True(all.Success);
        Assert.NotNull(all.Data);
        Assert.Equal(new[] { "App.ServicesExtra", "Extra", "Run" }, Flatten(all.Data.Entries).Select(e => e.Name));
        Assert.Equal(3, all.Data.TotalCount);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_NamespaceFilterWithMaxDepthAndMaxResults_AppliesFilterFirst()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NamespaceSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var depth = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            MaxDepth = 1
        });

        Assert.True(depth.Success);
        Assert.NotNull(depth.Data);
        Assert.Equal(new[] { "App.Services", "App.Services.Orders" }, Flatten(depth.Data.Entries).Select(e => e.Name));
        Assert.Equal(ServicesFilteredTotal, depth.Data.TotalCount);
        Assert.True(depth.Data.Truncated);

        var capped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            MaxResults = 3
        });

        Assert.True(capped.Success);
        Assert.NotNull(capped.Data);
        Assert.Equal(new[] { "App.Services", "OrderService", "Place" }, Flatten(capped.Data.Entries).Select(e => e.Name));
        Assert.Equal(ServicesFilteredTotal, capped.Data.TotalCount);
        Assert.True(capped.Data.Truncated);

        var notCapped = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App.Services",
            MaxResults = ServicesFilteredTotal
        });

        Assert.True(notCapped.Success);
        Assert.NotNull(notCapped.Data);
        Assert.Equal(ServicesFilteredTotal, CountNodes(notCapped.Data.Entries));
        Assert.False(notCapped.Data.Truncated);
    }

    #endregion

    private static string SerializeOutline(GetDocumentOutlineResult data) =>
        JsonSerializer.Serialize(data, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    private static int MaxTreeDepth(IReadOnlyList<OutlineEntry>? entries)
    {
        if (entries is not { Count: > 0 })
            return 0;

        return 1 + entries.Max(e => MaxTreeDepth(e.Children));
    }

    #region Execute staticFilter

    private const string StaticSource = """
        namespace App
        {
            public static class Util
            {
                public static void Help() { }
                public const int Max = 1;
            }

            public class Mixer
            {
                static Mixer() { }
                public Mixer() { }
                public static int Counter;
                public int Instance;
                public static string Name { get; set; } = "";
                public string Label { get; set; } = "";
                public static void Create() { }
                public void Run() { }
                public static event System.EventHandler? Changed;
                public enum Mode { A }
            }

            public delegate void Handler();
        }
        """;

    [Fact]
    public void StaticFilter_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.StaticFilter);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterOmitted_ReturnsFullOutline()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath });

        Assert.True(result.Success);
        Assert.Equal(17, result.Data!.TotalCount);
        Assert.Equal(17, Flatten(result.Data.Entries).Count);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterTrue_KeepsStaticEntriesPlusContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = true
        });

        Assert.True(result.Success);
        // Static class Util matches itself; non-static Mixer and enum Mode are kept only as containers.
        // The static constructor, const field and enum member count as static.
        Assert.Equal(
            new[]
            {
                ("App", "Namespace"), ("Util", "Class"), ("Help", "Method"), ("Max", "Constant"),
                ("Mixer", "Class"), ("Mixer", "Constructor"), ("Counter", "Field"), ("Name", "Property"),
                ("Create", "Method"), ("Changed", "Event"), ("Mode", "Enum"), ("A", "EnumMember")
            },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(12, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterFalse_KeepsNonStaticEntriesPlusContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = false
        });

        Assert.True(result.Success);
        // Static class Util (and its static members) is dropped; the enum type and the delegate are
        // non-static, while the enum member is static and dropped.
        Assert.Equal(
            new[]
            {
                ("App", "Namespace"), ("Mixer", "Class"), ("Mixer", "Constructor"), ("Instance", "Field"),
                ("Label", "Property"), ("Run", "Method"), ("Mode", "Enum"), ("Handler", "Delegate")
            },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(8, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterCombinedWithKindFilter_RequiresBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            StaticFilter = true
        });

        Assert.True(result.Success);
        // Constructors match Method, so the static constructor is kept; the instance one is not.
        Assert.Equal(
            new[]
            {
                ("App", "Namespace"), ("Util", "Class"), ("Help", "Method"),
                ("Mixer", "Class"), ("Mixer", "Constructor"), ("Create", "Method")
            },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(6, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterCombinedWithAccessibilityAndNamespaceFilter_RequiresAll()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        // The static constructor is the only static entry with (implicit) private accessibility.
        var privateStatics = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "App",
            AccessibilityFilter = "private",
            StaticFilter = true
        });

        Assert.True(privateStatics.Success);
        Assert.Equal(
            new[] { ("App", "Namespace"), ("Mixer", "Class"), ("Mixer", "Constructor") },
            Flatten(privateStatics.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(3, privateStatics.Data.TotalCount);
        Assert.False(privateStatics.Data.Truncated);

        // Same accessibility / static filters outside the file's namespace match nothing.
        var otherNamespace = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NamespaceFilter = "Other",
            AccessibilityFilter = "private",
            StaticFilter = true
        });

        Assert.True(otherNamespace.Success);
        Assert.Empty(otherNamespace.Data!.Entries);
        Assert.Equal(0, otherNamespace.Data.TotalCount);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterAppliedBeforeMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(StaticSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = true,
            MaxResults = 3
        });

        Assert.True(result.Success);
        Assert.Equal(new[] { "App", "Util", "Help" }, Flatten(result.Data!.Entries).Select(e => e.Name));
        Assert.Equal(12, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_StaticFilterNoMatch_NamespacesNeverMatch_ReturnsEmptyOutline()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public static class S
                {
                    public static void M() { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = false
        });

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Entries);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true, "Static")]
    [InlineData(false, "Instance")]
    public async Task Execute_StaticFilter_KeepsEnclosingBlockScopedNamespaces(bool staticFilter, string expectedClass)
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace Outer
            {
                namespace Inner
                {
                    public static class Static { }
                    public class Instance { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        // Block-scoped nested namespaces are sibling roots; Outer syntactically encloses the match.
        Assert.Equal(
            new[] { ("Outer", "Namespace"), ("Inner", "Namespace"), (expectedClass, "Class") },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(3, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }


    private const string NeverListedSource = """
        namespace App
        {
            public interface IShape
            {
                void Draw();
                int Area { get; }
            }

            public interface IFactory<T> where T : IFactory<T>
            {
                static abstract T Create();
            }

            public class Vec : IShape, IFactory<Vec>
            {
                public static Vec operator +(Vec a, Vec b) => a;
                public static implicit operator int(Vec v) => 0;
                public int this[int i] => i;
                ~Vec() { }
                void IShape.Draw()
                {
                    int Local() => 1;
                    Local();
                }
                int IShape.Area => 0;
                static Vec IFactory<Vec>.Create() => new Vec();
                public delegate void Callback();
                public int Value { get; set; }
                public static int Count;
            }
        }
        """;

    public static TheoryData<bool?, (string Name, string Kind)[]> NeverListedCases => new()
    {
        {
            null,
            new[]
            {
                ("App", "Namespace"), ("IShape", "Interface"), ("Draw", "Method"), ("Area", "Property"),
                ("IFactory", "Interface"), ("Create", "Method"),
                ("Vec", "Class"), ("Draw", "Method"), ("Area", "Property"), ("Create", "Method"),
                ("Value", "Property"), ("Count", "Field")
            }
        },
        {
            // Only the static abstract interface member, the static explicit interface implementation and the
            // static field match; the non-static interfaces and class are kept only as containers.
            true,
            new[]
            {
                ("App", "Namespace"), ("IFactory", "Interface"), ("Create", "Method"),
                ("Vec", "Class"), ("Create", "Method"), ("Count", "Field")
            }
        },
        {
            // Instance explicit interface implementations are listed; IFactory matches itself but keeps only its
            // matching children (none, since its Create is static abstract).
            false,
            new[]
            {
                ("App", "Namespace"), ("IShape", "Interface"), ("Draw", "Method"), ("Area", "Property"),
                ("IFactory", "Interface"),
                ("Vec", "Class"), ("Draw", "Method"), ("Area", "Property"), ("Value", "Property")
            }
        }
    };

    [SkippableTheory]
    [MemberData(nameof(NeverListedCases))]
    public async Task Execute_StaticFilter_NeverListsOperatorsIndexersFinalizersAccessorsLocalFunctionsOrNestedDelegates_ListsExplicitInterfaceImplementationsByIsStatic(
        bool? staticFilter, (string Name, string Kind)[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync(NeverListedSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = staticFilter
        });

        Assert.True(result.Success);
        var flat = Flatten(result.Data!.Entries);
        Assert.Equal(expected, flat.Select(e => (e.Name, e.Kind)));
        Assert.Equal(expected.Length, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);

        // Operators (including the conversion operator), the indexer, the finalizer, property accessors, the
        // local function and the delegate nested in Vec never appear, whatever the filter value.
        var neverListedNames = new[]
        {
            "op_Addition", "op_Implicit", "operator", "this", "Item", "this[]", "Finalize", "~Vec",
            "get_Area", "get_Value", "set_Value", "get_Item", "Local", "Callback"
        };
        Assert.DoesNotContain(flat, e => neverListedNames.Contains(e.Name));
        Assert.DoesNotContain(flat, e => e.Kind is "Delegate" or "Operator" or "Indexer" or "Destructor" or "Constructor");
    }

    #endregion

    #region Execute abstractFilter

    private const string AbstractSource = """
        namespace App
        {
            public abstract class Shape
            {
                protected Shape() { }
                public abstract double Area();
                public virtual string Describe() => "";
                public abstract string Name { get; }
                public int Id { get; set; }
                protected int _seed;
                public abstract event System.EventHandler? Changed;
                public abstract class Part { }
            }

            public sealed class Circle : Shape
            {
                public override double Area() => 0;
                public override string Name => "c";
                public override event System.EventHandler? Changed;
            }

            public interface IRender
            {
                void Render();
                static abstract IRender Make();
                void Reset() { }
            }

            public enum Mode { A }

            public delegate void Handler();
        }
        """;

    [Fact]
    public void AbstractFilter_DefaultsToNull()
    {
        var @params = new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" };
        Assert.Null(@params.AbstractFilter);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterOmitted_ReturnsFullOutline()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath });

        Assert.True(result.Success);
        Assert.Equal(21, result.Data!.TotalCount);
        Assert.Equal(21, Flatten(result.Data.Entries).Count);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterTrue_KeepsAbstractEntriesPlusContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = true
        });

        Assert.True(result.Success);
        // Abstract class Shape and interface IRender match themselves and keep only their abstract children
        // (the nested abstract class, abstract members, and interface members without a default body, including
        // the static abstract one). Sealed Circle (overrides only), the default interface member, the enum and the
        // delegate are dropped.
        Assert.Equal(
            new[]
            {
                ("App", "Namespace"), ("Shape", "Class"), ("Area", "Method"),
                ("Name", "Property"), ("Changed", "Event"), ("Part", "Class"),
                ("IRender", "Interface"), ("Render", "Method"), ("Make", "Method")
            },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(9, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterFalse_KeepsNonAbstractEntriesPlusContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = false
        });

        Assert.True(result.Success);
        // Shape and IRender are kept only as containers; the constructor, virtual / override members, the
        // auto-property, the field, the default interface member, the enum (and its member) and the delegate
        // are not abstract. The nested abstract class Part is dropped.
        Assert.Equal(
            new[]
            {
                ("App", "Namespace"), ("Shape", "Class"), ("Shape", "Constructor"), ("Describe", "Method"),
                ("Id", "Property"), ("_seed", "Field"),
                ("Circle", "Class"), ("Area", "Method"), ("Name", "Property"), ("Changed", "Event"),
                ("IRender", "Interface"), ("Reset", "Method"),
                ("Mode", "Enum"), ("A", "EnumMember"), ("Handler", "Delegate")
            },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(15, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterCombinedWithKindFilter_RequiresBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            AbstractFilter = true
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[]
            {
                ("App", "Namespace"), ("Shape", "Class"), ("Area", "Method"),
                ("IRender", "Interface"), ("Render", "Method"), ("Make", "Method")
            },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(6, result.Data.TotalCount);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterCombinedWithStaticFilter_RequiresBoth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            StaticFilter = true,
            AbstractFilter = true
        });

        Assert.True(result.Success);
        // Only the static abstract interface member is both static and abstract.
        Assert.Equal(
            new[] { ("App", "Namespace"), ("IRender", "Interface"), ("Make", "Method") },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(3, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterAppliedBeforeMaxResults()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AbstractSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = true,
            MaxResults = 3
        });

        Assert.True(result.Success);
        Assert.Equal(new[] { "App", "Shape", "Area" }, Flatten(result.Data!.Entries).Select(e => e.Name));
        Assert.Equal(9, result.Data.TotalCount);
        Assert.True(result.Data.Truncated);
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterNoMatch_NamespacesNeverMatch_ReturnsEmptyOutline()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public class C
                {
                    public void M() { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = true
        });

        Assert.True(result.Success);
        Assert.Empty(result.Data!.Entries);
        Assert.Equal(0, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }

    [SkippableTheory]
    [InlineData(true, "Abstract")]
    [InlineData(false, "Concrete")]
    public async Task Execute_AbstractFilter_KeepsEnclosingBlockScopedNamespaces(bool abstractFilter, string expectedClass)
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace Outer
            {
                namespace Inner
                {
                    public abstract class Abstract { }
                    public class Concrete { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        // Block-scoped nested namespaces are sibling roots; Outer syntactically encloses the match.
        Assert.Equal(
            new[] { ("Outer", "Namespace"), ("Inner", "Namespace"), (expectedClass, "Class") },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind)));
        Assert.Equal(3, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
    }


    // Named-member edge cases for abstractFilter (#3328): each test asserts the exact entries returned.

    [SkippableTheory]
    [InlineData(true, new[] { "E", "IEvents", "Fired", "AbstractEvents", "Abstracted" })]
    [InlineData(false, new[] { "E", "Plain", "Changed", "Derived", "Abstracted" })]
    public async Task Execute_AbstractFilter_FieldLikeEvents_JudgedOnOwnSymbol(bool abstractFilter, string[] expected)
    {
        // A field-like event in a class is not abstract; an abstract field-like event and an interface
        // field-like event are; an override event is not.
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace E
            {
                public class Plain
                {
                    public event System.EventHandler? Changed;
                }

                public interface IEvents
                {
                    event System.EventHandler? Fired;
                }

                public abstract class AbstractEvents
                {
                    public abstract event System.EventHandler? Abstracted;
                }

                public sealed class Derived : AbstractEvents
                {
                    public override event System.EventHandler? Abstracted;
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, Flatten(result.Data!.Entries).Select(e => e.Name));
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterTrue_AbstractClassWithNoAbstractMembers_MatchesItselfAndDropsConcreteMembers()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public abstract class Base
                {
                    public void Work() { }
                    public int Count;
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = true
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[] { ("N", "Namespace", 1), ("Base", "Class", 2) },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterFalse_AbstractClassWithNoAbstractMembers_KeptOnlyAsContainer()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace N
            {
                public abstract class Base
                {
                    public void Work() { }
                    public int Count;
                }

                public abstract class Empty { }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = false
        });

        Assert.True(result.Success);
        // Base is kept only because its concrete members match; Empty has no matching descendants and is dropped.
        Assert.Equal(
            new[] { ("N", "Namespace", 1), ("Base", "Class", 2), ("Work", "Method", 3), ("Count", "Field", 3) },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
    }

    [SkippableTheory]
    [InlineData(true, new[] { "S", "Root", "Step", "Mid" })]
    [InlineData(false, new[] { "S", "Mid", "Step", "Leaf", "Step" })]
    public async Task Execute_AbstractFilter_SealedOverrideIsNotAbstract(bool abstractFilter, string[] expected)
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace S
            {
                public abstract class Root
                {
                    public abstract void Step();
                }

                public abstract class Mid : Root
                {
                    public override void Step() { }
                }

                public class Leaf : Mid
                {
                    public sealed override void Step() { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        // true: abstract Root with its abstract Step, and abstract Mid itself (its override is dropped). false: Mid
        // is kept only as a container for its override; Leaf and its sealed override match.
        Assert.Equal(expected, Flatten(result.Data!.Entries).Select(e => e.Name));
    }

    [SkippableTheory]
    [InlineData(true, new[] { "X", "IRun", "Run", "IReRun", "Run" })]
    [InlineData(false, new[] { "X", "Runner", "Run" })]
    public async Task Execute_AbstractFilter_ExplicitImplementationAndReAbstraction(bool abstractFilter, string[] expected)
    {
        // An explicit interface implementation is listed and not abstract; an interface re-abstraction
        // (abstract void IRun.Run();) is listed and abstract.
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace X
            {
                public interface IRun
                {
                    void Run();
                }

                public interface IReRun : IRun
                {
                    abstract void IRun.Run();
                }

                public class Runner : IRun
                {
                    void IRun.Run() { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, Flatten(result.Data!.Entries).Select(e => e.Name));
    }

    [SkippableFact]
    public async Task Execute_AbstractFilterTrue_NonMatchingTypeKeptAsContainerForAbstractNestedType()
    {
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace H
            {
                public class Host
                {
                    public void Go() { }
                    public abstract class Inner
                    {
                        public abstract void Do();
                        public void Helper() { }
                    }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = true
        });

        Assert.True(result.Success);
        // Host is not abstract, so it is kept only as the container of Inner; its concrete Go is dropped.
        Assert.Equal(
            new[] { ("H", "Namespace", 1), ("Host", "Class", 2), ("Inner", "Class", 3), ("Do", "Method", 4) },
            Flatten(result.Data!.Entries).Select(e => (e.Name, e.Kind, e.Depth)));
    }

    [SkippableTheory]
    [InlineData(true, new[] { "V", "IShape", "Make", "IAdd", "Node" })]
    [InlineData(false, new[] { "V", "IShape", "Version", "Describe", "Node", "Visit" })]
    public async Task Execute_AbstractFilter_StaticVirtualDefaultMembersIndexersAndOperators(bool abstractFilter, string[] expected)
    {
        // static abstract interface members are abstract; static virtual and default interface members are not;
        // abstract indexers and static abstract operators are never listed.
        await using var workspace = await TempWorkspace.CreateAsync("""
            namespace V
            {
                public interface IShape
                {
                    static abstract IShape Make();
                    static virtual int Version() => 1;
                    string Describe() => "";
                    int this[int i] { get; }
                }

                public interface IAdd<TSelf> where TSelf : IAdd<TSelf>
                {
                    static abstract TSelf operator +(TSelf left, TSelf right);
                }

                public abstract class Node
                {
                    public abstract int this[int i] { get; }
                    public virtual void Visit() { }
                }
            }
            """);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AbstractFilter = abstractFilter
        });

        Assert.True(result.Success);
        Assert.Equal(expected, Flatten(result.Data!.Entries).Select(e => e.Name));
    }

    #endregion

    private static List<(string Name, string Kind, int Line, int Column, string? Accessibility, string? ReturnType, int Depth)> Flatten(
        IReadOnlyList<OutlineEntry> entries, int depth = 1)
    {
        var list = new List<(string, string, int, int, string?, string?, int)>();
        foreach (var e in entries)
        {
            list.Add((e.Name, e.Kind, e.Line, e.Column, e.Accessibility, e.ReturnType, depth));
            if (e.Children is { Count: > 0 })
                list.AddRange(Flatten(e.Children, depth + 1));
        }

        return list;
    }

    // #3050: children used to be grouped by syntax kind (types, ctors, methods, properties, fields,
    // events, enums / types, enums, delegates) instead of source order.
    private const string MixedOrderSource = """
        namespace App;

        public delegate void Notify(string message);

        public enum Level { Low, High }

        public class Order
        {
            public enum Status { New, Shipped }

            public event Notify? Shipped;

            private int _count;

            public Order() { }

            public string Name { get; set; } = "";

            public void Ship() { _count++; Shipped?.Invoke(Name); }
        }
        """;

    [SkippableFact]
    public async Task GetDocumentOutline_ReturnsChildrenInSourceOrder()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedOrderSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath });

        Assert.True(result.Success, result.Error?.Message);
        var ns = Assert.Single(result.Data!.Entries);
        Assert.Equal(new[] { "Notify:3", "Level:5", "Order:7" }, ns.Children!.Select(e => $"{e.Name}:{e.Line}"));
        var order = ns.Children!.Single(e => e.Name == "Order");
        Assert.Equal(
            new[] { "Status:9", "Shipped:11", "_count:13", "Order:15", "Name:17", "Ship:19" },
            order.Children!.Select(e => $"{e.Name}:{e.Line}"));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_MaxResults_KeepsFirstDeclarationsInSourceOrder()
    {
        await using var workspace = await TempWorkspace.CreateAsync(MixedOrderSource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath, MaxResults = 5 });

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Data!.Truncated);
        var lines = new List<string>();
        void Walk(IReadOnlyList<OutlineEntry> entries)
        {
            foreach (var entry in entries)
            {
                lines.Add($"{entry.Kind} {entry.Name}:{entry.Line}");
                if (entry.Children != null)
                    Walk(entry.Children);
            }
        }

        Walk(result.Data.Entries);
        Assert.Equal(new[] { "Namespace App:1", "Delegate Notify:3", "Enum Level:5", "EnumMember Low:5", "EnumMember High:5" }, lines);
    }


    #region summary

    private const string SummarySource = """
        namespace App
        {
            public class Widget
            {
                private int _count;
                public const int Max = 3;
                public Widget() { }
                public int Count => _count;
                public void Add() { _count++; }
                public void Remove() { _count--; }
                public event System.EventHandler? Changed;
                public class Inner { public void Go() { } }
            }

            public enum Level { Low, High }
            public delegate void Notify();
        }
        """;

    [Fact]
    public void Summary_DefaultsToNull()
    {
        Assert.Null(new GetDocumentOutlineParams { SourceFile = "/tmp/x.cs" }.Summary);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_Summary_CountsPerKindWithoutEntries()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SummarySource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var plain = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath });
        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath, Summary = true });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal(workspace.SourcePath, result.Data.File);
        Assert.Empty(result.Data.Entries);
        Assert.False(result.Data.Truncated);
        Assert.Equal(plain.Data!.TotalCount, result.Data.TotalCount);
        Assert.Equal(15, result.Data.TotalCount);
        Assert.NotNull(result.Data.Kinds);
        // Most entries first, ties by kind name. Methods Add 9, Remove 10, Go 12 (3); classes Widget 3, Inner 12 (2);
        // enum members Low, High 15 (2); Constant Max 6; constructor Widget 7; Delegate Notify 16; Enum Level 15;
        // Event Changed 11; Field _count 5; Namespace App 1; Property Count 8.
        Assert.Equal(
            new[]
            {
                ("Method", 3, 9), ("Class", 2, 3), ("EnumMember", 2, 15), ("Constant", 1, 6), ("Constructor", 1, 7),
                ("Delegate", 1, 16), ("Enum", 1, 15), ("Event", 1, 11), ("Field", 1, 5), ("Namespace", 1, 1),
                ("Property", 1, 8)
            },
            result.Data.Kinds.Select(k => (k.Kind, k.Count, k.Line)).ToArray());
        Assert.Equal(11, result.Data.KindCount);
        Assert.Equal(result.Data.TotalCount, result.Data.Kinds.Sum(k => k.Count));
    }

    [SkippableFact]
    public async Task GetDocumentOutline_Summary_IgnoresMaxResultsAndMaxDepth()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SummarySource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            Summary = true,
            MaxResults = 1,
            MaxDepth = 1
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Empty(result.Data.Entries);
        Assert.Equal(15, result.Data.TotalCount);
        Assert.False(result.Data.Truncated);
        Assert.Equal(15, result.Data.Kinds!.Sum(k => k.Count));
        Assert.Equal(11, result.Data.KindCount);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_Summary_StillAppliesFilters_AndCountsContainers()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SummarySource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var methods = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            KindFilter = "Method",
            Summary = true
        });
        var named = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "Inner",
            Summary = true
        });
        var priv = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            AccessibilityFilter = "private",
            Summary = true
        });

        // kindFilter Method also matches the constructor; App, Widget and Inner are kept as containers.
        Assert.NotNull(methods.Data);
        Assert.Equal(
            new[] { ("Method", 3), ("Class", 2), ("Constructor", 1), ("Namespace", 1) },
            methods.Data.Kinds!.Select(k => (k.Kind, k.Count)).ToArray());
        Assert.Equal(7, methods.Data.TotalCount);
        Assert.Equal(methods.Data.TotalCount, methods.Data.Kinds!.Sum(k => k.Count));

        // Only Inner matches; App and Widget are containers.
        Assert.NotNull(named.Data);
        Assert.Equal(
            new[] { ("Class", 2), ("Namespace", 1) },
            named.Data.Kinds!.Select(k => (k.Kind, k.Count)).ToArray());
        Assert.Equal(3, named.Data.TotalCount);

        // Only the private field _count matches; App and Widget are containers.
        Assert.NotNull(priv.Data);
        Assert.Equal(
            new[] { ("Class", 1), ("Field", 1), ("Namespace", 1) },
            priv.Data.Kinds!.Select(k => (k.Kind, k.Count)).ToArray());
        Assert.Equal(3, priv.Data.TotalCount);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_Summary_NoMatchOrEmptyFile_GivesEmptyKinds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SummarySource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var noMatch = await operation.ExecuteAsync(new GetDocumentOutlineParams
        {
            SourceFile = workspace.SourcePath,
            NameFilter = "NoSuchName",
            Summary = true
        });

        Assert.NotNull(noMatch.Data);
        Assert.Empty(noMatch.Data.Entries);
        Assert.Equal(0, noMatch.Data.TotalCount);
        Assert.Empty(noMatch.Data.Kinds!);
        Assert.Equal(0, noMatch.Data.KindCount);

        await using var empty = await TempWorkspace.CreateAsync("// nothing here\n");
        var emptyResult = await new GetDocumentOutlineOperation(empty.Context).ExecuteAsync(
            new GetDocumentOutlineParams { SourceFile = empty.SourcePath, Summary = true });

        Assert.NotNull(emptyResult.Data);
        Assert.Equal(0, emptyResult.Data.TotalCount);
        Assert.Empty(emptyResult.Data.Kinds!);
        Assert.Equal(0, emptyResult.Data.KindCount);
    }

    [SkippableFact]
    public async Task GetDocumentOutline_SummaryOmittedOrFalse_LeavesResultUnchanged()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SummarySource);
        var operation = new GetDocumentOutlineOperation(workspace.Context);

        var omitted = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath });
        var off = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath, Summary = false });

        foreach (var result in new[] { omitted, off })
        {
            Assert.NotNull(result.Data);
            Assert.Equal(15, CountNodes(result.Data.Entries));
            Assert.Null(result.Data.Kinds);
            Assert.Null(result.Data.KindCount);

            var json = System.Text.Json.JsonSerializer.Serialize(result.Data);
            Assert.DoesNotContain("\"Kinds\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"KindCount\"", json, StringComparison.Ordinal);
        }

        var summary = await operation.ExecuteAsync(new GetDocumentOutlineParams { SourceFile = workspace.SourcePath, Summary = true });
        var summaryJson = System.Text.Json.JsonSerializer.Serialize(summary.Data);
        Assert.Contains("\"Kinds\"", summaryJson, StringComparison.Ordinal);
        Assert.Contains("\"KindCount\"", summaryJson, StringComparison.Ordinal);
    }

    #endregion

    private static int CountNodes(IReadOnlyList<OutlineEntry> entries)
    {
        var count = 0;
        foreach (var entry in entries)
        {
            count++;
            if (entry.Children is { Count: > 0 })
                count += CountNodes(entry.Children);
        }

        return count;
    }

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static async Task<TempWorkspace> CreateAsync(string source, string fileName = "Foo.cs")
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpGetDocumentOutline_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);

            var path = Path.Combine(directory, fileName);
            await File.WriteAllTextAsync(path, source);

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(path) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {path}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    SourcePath = path,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }
            });
        }
    }
}
