namespace RoslynMcp.Server.Transport;

/// <summary>
/// Keeps any one tool result small enough for an MCP client to accept. Claude Code drops a stdio
/// server that writes more than 16 MB without a message boundary, so one oversized response ends
/// the whole session's connection. Every tool result passes through here before it is written.
/// </summary>
public static class ToolResultLimiter
{
    /// <summary>
    /// Default limit on the text of one tool result, in characters (512 Ki). Serialized, that stays
    /// well under the transport's own hard limit even when every character is escaped.
    /// </summary>
    public const int DefaultMaxTextChars = 512 * 1024;

    /// <summary>
    /// Returns <paramref name="result"/> unchanged when its text fits in <paramref name="maxTextChars"/>;
    /// otherwise returns a copy whose text is cut to fit and ends with a note saying how much was left
    /// out and how to ask for less. <see cref="ToolResult.IsError"/> is kept.
    /// </summary>
    /// <param name="result">The tool result.</param>
    /// <param name="toolName">Tool name, used in the note.</param>
    /// <param name="maxTextChars">Largest total text length allowed.</param>
    public static ToolResult Limit(ToolResult result, string toolName, int maxTextChars = DefaultMaxTextChars)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTextChars, 1);

        long total = 0;
        foreach (var item in result.Content)
            total += item.Text?.Length ?? 0;

        if (total <= maxTextChars)
            return result;

        var budget = maxTextChars;
        var kept = new List<ToolContent>(result.Content.Count + 1);
        foreach (var item in result.Content)
        {
            if (budget <= 0) break;
            var text = item.Text ?? "";
            if (text.Length <= budget)
            {
                kept.Add(item);
                budget -= text.Length;
                continue;
            }

            var cut = budget;
            // Do not split a surrogate pair.
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            kept.Add(new ToolContent { Type = item.Type, Text = text[..cut] });
            budget = 0;
        }

        long shown = maxTextChars - budget;
        var more = total - shown;
        kept.Add(new ToolContent
        {
            Type = "text",
            Text = $"[roslyn-mcp: {toolName} result truncated: {total} characters, the first {shown} shown, {more} more left out. " +
                   "The text above is cut mid-way and is not valid JSON. Pass a filter (sourceFile, projectPath, a name or kind filter), " +
                   "a smaller maxResults, or page with offset where the tool has one.]"
        });

        return new ToolResult { Content = kept, IsError = result.IsError };
    }
}
