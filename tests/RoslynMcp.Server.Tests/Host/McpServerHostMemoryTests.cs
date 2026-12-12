using System.Text;
using RoslynMcp.Server.Memory;
using RoslynMcp.Server.Tests.Memory;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Host;

/// <summary>
/// The host feeds every tool call to its idle memory reclaimer, so an idle server unloads its workspaces and
/// a server about to load takes a lease under the machine-wide cap.
/// </summary>
public sealed class McpServerHostMemoryTests
{
    private const string SearchCall =
        """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"search_symbols","arguments":{"solutionPath":"/repo/Acme.sln","query":"X"}}}""";

    [Fact]
    public async Task ToolCallWithSolutionPath_MarksTheServerAsHoldingAndTakesALease()
    {
        using var dir = new TempDir();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(SearchCall + "\n"));
        using var output = new MemoryStream();
        var options = new MemoryReclaimOptions(TimeSpan.FromMinutes(5), 6, dir.Path);

        await using var host = new McpServerHost(new ThrowingWorkspaceProvider(), new StdioTransport(input, output), options);
        await host.RunAsync();

        Assert.True(host.MemoryReclaimer.IsHolding);
        var lease = Assert.Single(host.MemoryReclaimer.Leases!.ReadLiveLeases());
        Assert.Equal(Environment.ProcessId, lease.Pid);
        Assert.Equal("/repo/Acme.sln", lease.Solution);
    }

    [Fact]
    public async Task DefaultHost_HasTheIdleUnloadOn()
    {
        using var input = new MemoryStream(Array.Empty<byte>());
        using var output = new MemoryStream();

        await using var host = new McpServerHost(new ThrowingWorkspaceProvider(), new StdioTransport(input, output), MemoryReclaimOptions.Disabled with { IdleTimeout = MemoryReclaimOptions.DefaultIdleTimeout });

        Assert.Equal(TimeSpan.FromMinutes(5), host.MemoryReclaimer.IdleTimeout);
        Assert.Null(host.MemoryReclaimer.Leases);
    }

    [Fact]
    public async Task IdleReclaim_KeepsTheServerAnswering()
    {
        var lines = string.Join("\n", SearchCall, """{"jsonrpc":"2.0","id":8,"method":"ping"}""") + "\n";
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(lines));
        using var output = new MemoryStream();

        await using var host = new McpServerHost(new ThrowingWorkspaceProvider(), new StdioTransport(input, output), MemoryReclaimOptions.Disabled);
        await host.RunAsync();

        var text = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("\"id\":8", text);
        Assert.False(host.MemoryReclaimer.Tick());
    }
}
