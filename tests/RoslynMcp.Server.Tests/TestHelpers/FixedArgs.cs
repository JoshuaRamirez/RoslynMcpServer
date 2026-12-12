using System.Text.Json;
using System.Text.Json.Nodes;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tests.TestHelpers;

/// <summary>
/// Runs a tool with some arguments fixed on every object-args call (for example organize_usings with only its add step
/// on), so a test written against one step reads like a test of a single tool while going through the served tool.
/// Null or non-object arguments pass through unchanged.
/// </summary>
public sealed class FixedArgs : IToolHandler
{
    private readonly IToolHandler _tool;
    private readonly IReadOnlyDictionary<string, JsonNode> _fixed;

    /// <summary>
    /// Sets each of <paramref name="fixedArgs"/> on every call to <paramref name="tool"/>, overriding the caller's value.
    /// </summary>
    public FixedArgs(IToolHandler tool, IReadOnlyDictionary<string, object> fixedArgs)
    {
        _tool = tool;
        _fixed = fixedArgs.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToNode(kv.Value)!);
    }

    /// <summary>
    /// organize_usings with only the given steps on.
    /// </summary>
    public static FixedArgs OrganizeUsingsStep(IWorkspaceProvider provider, bool add, bool removeUnused, bool sort) =>
        new(new OrganizeUsingsTool(provider), new Dictionary<string, object>
        {
            ["add"] = add,
            ["removeUnused"] = removeUnused,
            ["sort"] = sort
        });

    /// <inheritdoc />
    public string Name => _tool.Name;

    /// <inheritdoc />
    public string Description => _tool.Description;

    /// <inheritdoc />
    public object InputSchema => _tool.InputSchema;

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } args)
        {
            return _tool.ExecuteAsync(arguments, cancellationToken);
        }

        var obj = JsonNode.Parse(args.GetRawText())!.AsObject();
        foreach (var (name, value) in _fixed)
        {
            obj[name] = value.DeepClone();
        }

        return _tool.ExecuteAsync(JsonSerializer.SerializeToElement(obj), cancellationToken);
    }
}
