using RoslynMcp.Server.Memory;
using Xunit;

namespace RoslynMcp.Server.Tests.Memory;

/// <summary>
/// Idle servers give their workspace memory back: after the idle timeout with no tool call the loaded workspaces
/// are unloaded and the heap compacted, without the process exiting.
/// </summary>
public sealed class IdleMemoryReclaimerTests
{
    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    }

    private static (IdleMemoryReclaimer Reclaimer, FakeClock Clock, Counter Unloads, Counter Compacts) Create(
        TimeSpan idle, WorkspaceLeaseRegistry? leases = null)
    {
        var clock = new FakeClock();
        var unloads = new Counter();
        var compacts = new Counter();
        var reclaimer = new IdleMemoryReclaimer(idle, unloads.Hit, compacts.Hit, leases, () => clock.Now);
        return (reclaimer, clock, unloads, compacts);
    }

    private sealed class Counter
    {
        public int Count { get; private set; }

        public void Hit() => Count++;
    }

    [Fact]
    public void Tick_AfterIdleTimeout_UnloadsAndCompactsOnce()
    {
        var (reclaimer, clock, unloads, compacts) = Create(TimeSpan.FromMinutes(5));
        reclaimer.BeginCall("/repo/A.sln");
        reclaimer.EndCall("/repo/A.sln");

        clock.Now += TimeSpan.FromMinutes(4);
        Assert.False(reclaimer.Tick());

        clock.Now += TimeSpan.FromMinutes(1);
        Assert.True(reclaimer.Tick());
        Assert.Equal(1, unloads.Count);
        Assert.Equal(1, compacts.Count);
        Assert.False(reclaimer.IsHolding);

        clock.Now += TimeSpan.FromMinutes(30);
        Assert.False(reclaimer.Tick());
        Assert.Equal(1, unloads.Count);
    }

    [Fact]
    public void Tick_WithNoToolCallYet_DoesNothing()
    {
        var (reclaimer, clock, unloads, _) = Create(TimeSpan.FromMinutes(5));

        clock.Now += TimeSpan.FromHours(1);

        Assert.False(reclaimer.Tick());
        Assert.Equal(0, unloads.Count);
    }

    [Fact]
    public void Tick_DuringAToolCall_NeverUnloads()
    {
        var (reclaimer, clock, unloads, _) = Create(TimeSpan.FromMinutes(5));
        reclaimer.BeginCall("/repo/A.sln");
        reclaimer.EndCall("/repo/A.sln");
        reclaimer.BeginCall("/repo/A.sln");

        clock.Now += TimeSpan.FromHours(1);

        Assert.False(reclaimer.Tick());
        Assert.Equal(0, unloads.Count);
    }

    [Fact]
    public void Tick_AfterReload_UnloadsAgainOnTheNextIdleSpell()
    {
        var (reclaimer, clock, unloads, _) = Create(TimeSpan.FromMinutes(5));
        reclaimer.BeginCall("/repo/A.sln");
        reclaimer.EndCall("/repo/A.sln");
        clock.Now += TimeSpan.FromMinutes(6);
        Assert.True(reclaimer.Tick());

        reclaimer.BeginCall("/repo/A.sln");
        reclaimer.EndCall("/repo/A.sln");
        clock.Now += TimeSpan.FromMinutes(6);

        Assert.True(reclaimer.Tick());
        Assert.Equal(2, unloads.Count);
        Assert.Equal(2, reclaimer.ReclaimCount);
    }

    [Fact]
    public void Tick_WithIdleUnloadOff_KeepsTheWorkspace()
    {
        var (reclaimer, clock, unloads, _) = Create(TimeSpan.Zero);
        reclaimer.BeginCall("/repo/A.sln");
        reclaimer.EndCall("/repo/A.sln");

        clock.Now += TimeSpan.FromDays(1);

        Assert.False(reclaimer.Tick());
        Assert.Equal(0, unloads.Count);
    }

    [Fact]
    public void Tick_CallWithoutSolution_DoesNotCountAsHolding()
    {
        var (reclaimer, clock, unloads, _) = Create(TimeSpan.FromMinutes(5));
        reclaimer.BeginCall(null);
        reclaimer.EndCall(null);

        clock.Now += TimeSpan.FromMinutes(10);

        Assert.False(reclaimer.Tick());
        Assert.Equal(0, unloads.Count);
    }

    [Fact]
    public void Tick_WhenAnotherServerAsks_UnloadsBeforeTheIdleTimeout()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var unloads = new Counter();
        var mine = new WorkspaceLeaseRegistry(dir.Path, 1, ownPid: 100, ownStart: clock.Now, isAlive: (_, _) => true);
        var theirs = new WorkspaceLeaseRegistry(dir.Path, 1, ownPid: 200, ownStart: clock.Now, isAlive: (_, _) => true);
        using var reclaimer = new IdleMemoryReclaimer(TimeSpan.FromMinutes(5), unloads.Hit, () => { }, mine, () => clock.Now);

        reclaimer.BeginCall("/repo/A.sln");
        reclaimer.EndCall("/repo/A.sln");
        clock.Now += TimeSpan.FromSeconds(30);
        var asked = theirs.BeforeLoad("/repo/B.sln", clock.Now);
        clock.Now += TimeSpan.FromSeconds(1);

        Assert.Equal(new[] { 100 }, asked);
        Assert.True(reclaimer.Tick());
        Assert.Equal(1, unloads.Count);
        Assert.DoesNotContain(theirs.ReadLiveLeases(), l => l.Pid == 100);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4 * 60, 30)]
    [InlineData(20, 5)]
    [InlineData(0, 30)]
    public void CheckPeriodFor_IsAQuarterOfTheTimeoutBetweenOneAndThirtySeconds(int idleSeconds, int expectedSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), IdleMemoryReclaimer.CheckPeriodFor(TimeSpan.FromSeconds(idleSeconds)));
    }

    [Fact]
    public void CompactMemory_ReturnsLargeObjectHeapMemory()
    {
        var before = GC.GetGCMemoryInfo(GCKind.Any).Index;
        var garbage = new byte[64 * 1024 * 1024];
        garbage[^1] = 1;
        garbage = null;
        GC.KeepAlive(garbage);

        IdleMemoryReclaimer.CompactMemory();

        var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        Assert.True(info.Index > before);
        Assert.True(info.Compacted);
    }
}
