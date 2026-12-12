using System.Text.Json;
using System.Text.Json.Nodes;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tests.TestHelpers;

/// <summary>
/// Runs a consolidated tool with its mode argument fixed, so a test written against one mode reads like a test of a
/// single tool while going through the served tool and its argument mapping.
/// </summary>
public sealed class ModeArgs : IToolHandler
{
    private readonly IToolHandler _tool;
    private readonly string _modeProperty;
    private readonly JsonNode _modeValue;

    /// <summary>
    /// Fixes <paramref name="modeProperty"/> to <paramref name="modeValue"/> on every call to <paramref name="tool"/>.
    /// </summary>
    public ModeArgs(IToolHandler tool, string modeProperty, object modeValue)
    {
        _tool = tool;
        _modeProperty = modeProperty;
        _modeValue = JsonSerializer.SerializeToNode(modeValue)!;
    }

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
        obj[_modeProperty] = _modeValue.DeepClone();
        return _tool.ExecuteAsync(JsonSerializer.SerializeToElement(obj), cancellationToken);
    }
}
