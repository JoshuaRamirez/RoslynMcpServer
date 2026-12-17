using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Organize;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Organize;

/// <summary>
/// Regression tests for #2902: <c>sort_usings</c> with <c>systemFirst</c> treated <c>global::System</c> /
/// <c>global::System.*</c> usings as non-System and sorted them after every other using.
/// </summary>
public partial class SortUsingsOperationTests
{
    private const string GlobalSystemSource = """
        using MyApp.Models;
        using global::System.Collections.Generic;
        using Alpha;
        using global::System;
        using Zebra;

        namespace Alpha
        {
            public class Thing { }
        }
        namespace MyApp.Models
        {
            public class Widget { }
        }
        namespace Zebra
        {
            public class Stripe { }
        }
        """;

    private const string GlobalSystemStaticSource = """
        using static Zebra.Helpers;
        using static global::System.Math;
        using static Alpha.Util;
        using System;

        namespace Alpha
        {
            public static class Util { }
        }
        namespace Zebra
        {
            public static class Helpers { }
        }
        """;

    private const string GlobalSystemMixedSource = """
        using Zebra;
        using System.Linq;
        using global::System.Collections.Generic;
        using Alpha;
        using global::System;
        using MyApp.Models;

        namespace Alpha
        {
            public class Thing { }
        }
        namespace MyApp.Models
        {
            public class Widget { }
        }
        namespace Zebra
        {
            public class Stripe { }
        }
        """;

    [SkippableFact]
    public async Task SortUsings_GlobalQualifiedSystem_PlacesSystemNamespacesFirst()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSystemSource);
        var operation = new SortUsingsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SortUsingsParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[]
            {
                "global::System",
                "global::System.Collections.Generic",
                "Alpha",
                "MyApp.Models",
                "Zebra"
            },
            GetUsingKeys(await File.ReadAllTextAsync(workspace.SourcePath)));
    }

    [SkippableFact]
    public async Task SortUsings_GlobalQualifiedSystemStatic_PlacesSystemFirstInStaticGroup()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSystemStaticSource);
        var operation = new SortUsingsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SortUsingsParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[]
            {
                "System",
                "static global::System.Math",
                "static Alpha.Util",
                "static Zebra.Helpers"
            },
            GetUsingKeys(await File.ReadAllTextAsync(workspace.SourcePath)));
    }

    [SkippableFact]
    public async Task SortUsings_MixedPlainAndGlobalQualifiedSystem_KeepsSystemGroupTogether()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSystemMixedSource);
        var operation = new SortUsingsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SortUsingsParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[]
            {
                "global::System",
                "global::System.Collections.Generic",
                "System.Linq",
                "Alpha",
                "MyApp.Models",
                "Zebra"
            },
            GetUsingKeys(await File.ReadAllTextAsync(workspace.SourcePath)));
    }

    [SkippableFact]
    public async Task SortUsings_GlobalQualifiedSystem_SystemFirstFalse_StaysAlphabetical()
    {
        await using var workspace = await TempWorkspace.CreateAsync(GlobalSystemSource);
        var operation = new SortUsingsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SortUsingsParams
        {
            SourceFile = workspace.SourcePath,
            SystemFirst = false
        });

        Assert.True(result.Success);
        Assert.Equal(
            // Culture-insensitive alphabetical order ("global" sorts between "Alpha" and "MyApp").
            new[]
            {
                "Alpha",
                "global::System",
                "global::System.Collections.Generic",
                "MyApp.Models",
                "Zebra"
            },
            GetUsingKeys(await File.ReadAllTextAsync(workspace.SourcePath)));
    }

    private const string NonSystemGlobalSource = """
        using global::Beta;
        using Alpha;
        using Gamma;

        namespace Alpha { public class A { } }
        namespace Beta { public class B { } }
        namespace Gamma { public class G { } }
        """;

    [SkippableFact]
    public async Task SortUsings_NonSystemGlobalQualified_KeepsMasterOrder()
    {
        await using var workspace = await TempWorkspace.CreateAsync(NonSystemGlobalSource);
        var operation = new SortUsingsOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new SortUsingsParams
        {
            SourceFile = workspace.SourcePath
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[]
            {
                "Alpha",
                "Gamma",
                "global::Beta"
            },
            GetUsingKeys(await File.ReadAllTextAsync(workspace.SourcePath)));
    }
}
