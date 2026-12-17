using RoslynMcp.Server.Memory;
using Xunit;

namespace RoslynMcp.Server.Tests.Memory;

/// <summary>
/// The idle unload and the loaded-server cap are on by default (5 minutes, 6 servers) and set by environment variables.
/// </summary>
public sealed class MemoryReclaimOptionsTests
{
    [Fact]
    public void FromEnvironment_WithNothingSet_UsesFiveMinutesAndSixServers()
    {
        var options = MemoryReclaimOptions.FromEnvironment(_ => null);

        Assert.Equal(TimeSpan.FromMinutes(5), options.IdleTimeout);
        Assert.Equal(6, options.MaxLoadedServers);
        Assert.False(string.IsNullOrWhiteSpace(options.LeaseDirectory));
    }

    [Fact]
    public void FromEnvironment_ReadsTheVariables()
    {
        var values = new Dictionary<string, string>
        {
            [MemoryReclaimOptions.IdleMinutesVariable] = "0.5",
            [MemoryReclaimOptions.MaxLoadedServersVariable] = "3",
            [MemoryReclaimOptions.LeaseDirectoryVariable] = "/tmp/leases",
        };

        var options = MemoryReclaimOptions.FromEnvironment(name => values.GetValueOrDefault(name));

        Assert.Equal(TimeSpan.FromSeconds(30), options.IdleTimeout);
        Assert.Equal(3, options.MaxLoadedServers);
        Assert.Equal("/tmp/leases", options.LeaseDirectory);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("-2", 0)]
    [InlineData("abc", 5)]
    [InlineData("", 5)]
    [InlineData("10", 10)]
    public void ParseIdleTimeout_ZeroTurnsItOffAndJunkGivesTheDefault(string value, int expectedMinutes)
    {
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), MemoryReclaimOptions.ParseIdleTimeout(value));
    }

    [Fact]
    public void FromEnvironment_WithCapZero_TurnsTheCapOff()
    {
        var options = MemoryReclaimOptions.FromEnvironment(
            name => name == MemoryReclaimOptions.MaxLoadedServersVariable ? "0" : null);

        Assert.Equal(0, options.MaxLoadedServers);
        Assert.Null(options.LeaseDirectory);
    }
}
