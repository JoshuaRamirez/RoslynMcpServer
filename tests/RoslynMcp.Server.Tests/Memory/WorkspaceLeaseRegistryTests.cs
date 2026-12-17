using RoslynMcp.Server.Memory;
using Xunit;

namespace RoslynMcp.Server.Tests.Memory;

/// <summary>
/// The machine-wide cap: at most N servers hold a loaded workspace; a server about to load past the cap asks the
/// least recently used live holder to unload, and leases of exited processes are ignored.
/// </summary>
public sealed class WorkspaceLeaseRegistryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private static WorkspaceLeaseRegistry Registry(string dir, int pid, int cap = 2, ISet<int>? dead = null) =>
        new(dir, cap, ownPid: pid, ownStart: T0, isAlive: (p, _) => dead is null || !dead.Contains(p));

    [Fact]
    public void BeforeLoad_UnderTheCap_AsksNobody()
    {
        using var dir = new TempDir();
        Registry(dir.Path, 1).BeforeLoad("/a.sln", T0);

        var asked = Registry(dir.Path, 2).BeforeLoad("/b.sln", T0.AddMinutes(1));

        Assert.Empty(asked);
        Assert.Equal(2, Registry(dir.Path, 3).ReadLiveLeases().Count);
    }

    [Fact]
    public void BeforeLoad_AtTheCap_AsksTheLeastRecentlyUsedHolder()
    {
        using var dir = new TempDir();
        var older = Registry(dir.Path, 1);
        var newer = Registry(dir.Path, 2);
        older.BeforeLoad("/a.sln", T0);
        newer.BeforeLoad("/b.sln", T0.AddMinutes(1));
        older.Touch("/a.sln", T0.AddMinutes(2));
        newer.Touch("/b.sln", T0.AddMinutes(3));

        var asked = Registry(dir.Path, 3).BeforeLoad("/c.sln", T0.AddMinutes(4));

        Assert.Equal(new[] { 1 }, asked);
        Assert.True(older.TakeUnloadRequest(T0.AddMinutes(2)));
        Assert.False(newer.TakeUnloadRequest(T0.AddMinutes(3)));
    }

    [Fact]
    public void BeforeLoad_ByAServerThatAlreadyHolds_DoesNotCountItselfTwice()
    {
        using var dir = new TempDir();
        var first = Registry(dir.Path, 1);
        var second = Registry(dir.Path, 2);
        first.BeforeLoad("/a.sln", T0);
        second.BeforeLoad("/b.sln", T0.AddMinutes(1));

        var asked = second.BeforeLoad("/b.sln", T0.AddMinutes(2));

        Assert.Empty(asked);
    }

    [Fact]
    public void ReadLiveLeases_IgnoresAndRemovesLeasesOfExitedProcesses()
    {
        using var dir = new TempDir();
        Registry(dir.Path, 1).BeforeLoad("/a.sln", T0);
        Registry(dir.Path, 2).BeforeLoad("/b.sln", T0);
        var dead = new HashSet<int> { 1 };

        var asked = Registry(dir.Path, 3, dead: dead).BeforeLoad("/c.sln", T0.AddMinutes(1));

        Assert.Empty(asked);
        Assert.False(File.Exists(Path.Combine(dir.Path, "1.lease")));
        Assert.Equal(new[] { 2, 3 }, Registry(dir.Path, 4, dead: dead).ReadLiveLeases().Select(l => l.Pid).OrderBy(p => p));
    }

    [Fact]
    public void TakeUnloadRequest_WrittenBeforeTheLastToolCall_IsDropped()
    {
        using var dir = new TempDir();
        var holder = Registry(dir.Path, 1, cap: 1);
        holder.BeforeLoad("/a.sln", T0);
        Registry(dir.Path, 2, cap: 1).BeforeLoad("/b.sln", T0.AddMinutes(1));

        Assert.False(holder.TakeUnloadRequest(T0.AddMinutes(2)));
        Assert.False(holder.TakeUnloadRequest(T0));
    }

    [Fact]
    public void Release_RemovesTheLeaseAndAnyRequest()
    {
        using var dir = new TempDir();
        var holder = Registry(dir.Path, 1, cap: 1);
        holder.BeforeLoad("/a.sln", T0);
        Registry(dir.Path, 2, cap: 1).BeforeLoad("/b.sln", T0.AddMinutes(1));

        holder.Release();

        Assert.False(File.Exists(Path.Combine(dir.Path, "1.lease")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "1.unload")));
    }

    [Fact]
    public void DefaultLivenessCheck_SeesThisProcessAndNotAMadeUpOne()
    {
        using var dir = new TempDir();
        var me = new WorkspaceLeaseRegistry(dir.Path, 2);
        me.BeforeLoad("/a.sln", DateTimeOffset.UtcNow);
        File.WriteAllText(
            Path.Combine(dir.Path, "999999.lease"),
            System.Text.Json.JsonSerializer.Serialize(new WorkspaceLease(999999, T0, "/z.sln", T0)));

        var other = new WorkspaceLeaseRegistry(dir.Path, 2, ownPid: 1);
        var live = other.ReadLiveLeases();

        Assert.Contains(live, l => l.Pid == Environment.ProcessId);
        Assert.DoesNotContain(live, l => l.Pid == 999999);
    }
}
