using Microsoft.CodeAnalysis;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Workspace;

/// <summary>
/// The idle memory reclaimer drops every warm session at once so their solutions can be collected.
/// </summary>
public sealed class SolutionSessionManagerEvictAllTests
{
    private static Solution EmptySolution()
    {
        var workspace = new AdhocWorkspace();
        return workspace.CurrentSolution.AddProject("P", "P", LanguageNames.CSharp).Solution;
    }

    [Fact]
    public void EvictAll_DropsEverySessionAndReportsHowMany()
    {
        using var manager = new SolutionSessionManager();
        var first = manager.RegisterInMemorySession("/repo/A.sln", EmptySolution());
        manager.RegisterInMemorySession("/repo/B.sln", EmptySolution());

        var evicted = manager.EvictAll();

        Assert.Equal(2, evicted);
        Assert.Equal(0, manager.ActiveSessionCount);
        Assert.Throws<ObjectDisposedException>(() => first.InvalidateOrUpdateDocument("x.cs", "class X {}"));
    }

    [Fact]
    public void EvictAll_WithNoSessions_ReturnsZero()
    {
        using var manager = new SolutionSessionManager();

        Assert.Equal(0, manager.EvictAll());
    }
}
