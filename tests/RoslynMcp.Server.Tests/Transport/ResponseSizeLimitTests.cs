using System.Text;
using System.Text.Json;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Transport;

/// <summary>
/// Regression tests for the 2026-12-07 disconnect: an uncapped whole-solution get_diagnostics wrote a
/// single response over 16 MB and Claude Code dropped the server ("wrote >16MB to stdout without a
/// JSON-RPC message boundary"). No tool result or response frame may grow without bound.
/// </summary>
public class ResponseSizeLimitTests
{
    [Fact]
    public void Limit_SmallResult_IsReturnedUnchanged()
    {
        var result = ToolResult.Success("{\"ok\":true}");

        var limited = ToolResultLimiter.Limit(result, "get_diagnostics", maxTextChars: 100);

        Assert.Same(result, limited);
    }

    [Fact]
    public void Limit_LargeResult_IsCutAndEndsWithANoteSayingHowMuchMore()
    {
        var text = new string('x', 1_000);
        var result = ToolResult.Error(text);

        var limited = ToolResultLimiter.Limit(result, "get_diagnostics", maxTextChars: 100);

        Assert.True(limited.IsError);
        Assert.Equal(100, limited.Content[0].Text!.Length);
        var note = limited.Content[^1].Text!;
        Assert.Contains("get_diagnostics result truncated", note);
        Assert.Contains("1000 characters", note);
        Assert.Contains("900 more", note);
        Assert.Contains("offset", note);
        Assert.True(limited.Content.Sum(c => c.Text!.Length) < 1_000);
    }

    [Fact]
    public void Limit_DoesNotSplitASurrogatePair()
    {
        var text = new string('a', 9) + "\U0001F600" + new string('b', 50);
        var limited = ToolResultLimiter.Limit(ToolResult.Success(text), "t", maxTextChars: 10);

        Assert.Equal(new string('a', 9), limited.Content[0].Text);
    }

    [Fact]
    public async Task WriteMessage_OversizedResponse_IsReplacedByAnErrorForTheSameId()
    {
        using var output = new MemoryStream();
        using var transport = new StdioTransport(new MemoryStream(), output) { MaxMessageChars = 1_000 };

        await transport.WriteMessageAsync(McpResponse.Success(7, ToolResult.Success(new string('x', 5_000))));

        var frame = Encoding.UTF8.GetString(output.ToArray());
        Assert.EndsWith("\n", frame);
        Assert.True(frame.Length < 1_000, $"frame was {frame.Length} chars");
        using var doc = JsonDocument.Parse(frame);
        Assert.Equal(7, doc.RootElement.GetProperty("id").GetInt32());
        Assert.Contains("Response too large", doc.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task WriteMessage_NormalResponse_IsWrittenAsIs()
    {
        using var output = new MemoryStream();
        using var transport = new StdioTransport(new MemoryStream(), output) { MaxMessageChars = 1_000 };

        await transport.WriteMessageAsync(McpResponse.Success(8, ToolResult.Success("small")));

        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal("small", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public void GetDiagnostics_OmittedMaxResults_DefaultsToACap()
    {
        Assert.Equal(500, GetDiagnosticsTool.DefaultMaxResults);
        var schema = JsonSerializer.Serialize(new GetDiagnosticsTool(null!).InputSchema);
        Assert.Contains("\"offset\"", schema);
        Assert.Contains("omit = 500", schema);
    }
}
