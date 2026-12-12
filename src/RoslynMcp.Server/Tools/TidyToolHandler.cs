using System.Text.Json;
using System.Text.Json.Nodes;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// Wraps an edit tool with the <c>tidy</c> option: after the edit commits, in the same call, the usings the edit needs
/// are added, the usings it made unused removed (sorted when the block was sorted before) and the lines it changed
/// formatted; lines it did not touch are left as they were (see <see cref="CommitTidy"/>). <c>tidy</c> defaults to true.
/// </summary>
public sealed class TidyToolHandler : IToolHandler
{
    /// <summary>
    /// Name of the added input property.
    /// </summary>
    public const string TidyProperty = "tidy";

    private static readonly JsonSerializerOptions SchemaJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly IToolHandler _inner;
    private readonly Lazy<object> _schema;

    /// <summary>
    /// Creates a tidy wrapper around an edit tool.
    /// </summary>
    /// <param name="inner">The edit tool.</param>
    public TidyToolHandler(IToolHandler inner)
    {
        _inner = inner;
        _schema = new Lazy<object>(() => AddTidyProperty(inner.InputSchema));
    }

    /// <summary>
    /// The wrapped edit tool.
    /// </summary>
    public IToolHandler Inner => _inner;

    /// <inheritdoc />
    public string Name => _inner.Name;

    /// <inheritdoc />
    public string Description => _inner.Description;

    /// <inheritdoc />
    public object InputSchema => _schema.Value;

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } args)
        {
            return await _inner.ExecuteAsync(arguments, cancellationToken);
        }

        var obj = JsonNode.Parse(args.GetRawText())!.AsObject();
        var tidy = true;
        if (obj.TryGetPropertyValue(TidyProperty, out var tidyNode))
        {
            if (tidyNode is null || tidyNode.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            {
                return ToolResult.Error(JsonSerializer.Serialize(new
                {
                    success = false,
                    error = new { code = "INVALID_PARAMETER", message = "tidy must be a boolean." }
                }));
            }

            tidy = tidyNode.GetValue<bool>();
            obj.Remove(TidyProperty);
        }

        var innerArgs = JsonSerializer.SerializeToElement(obj);
        if (!tidy)
        {
            return await _inner.ExecuteAsync(innerArgs, cancellationToken);
        }

        using var scope = CommitTidy.Begin(out var pass);
        var result = await _inner.ExecuteAsync(innerArgs, cancellationToken);
        if (pass.FilesTidied.Count == 0 && pass.Warnings.Count == 0)
        {
            return result;
        }

        return AppendSummary(result, pass);
    }

    private static ToolResult AppendSummary(ToolResult result, CommitTidy pass)
    {
        var text = result.Content.FirstOrDefault()?.Text;
        if (text is null)
        {
            return result;
        }

        JsonObject body;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject parsed)
            {
                return result;
            }

            body = parsed;
        }
        catch (JsonException)
        {
            return result;
        }

        var summary = new JsonObject
        {
            ["filesTidied"] = new JsonArray(pass.FilesTidied.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
            ["usingsAdded"] = pass.UsingsAdded,
            ["usingsRemoved"] = pass.UsingsRemoved
        };
        if (pass.Warnings.Count > 0)
        {
            summary["warnings"] = new JsonArray(pass.Warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());
        }

        body[TidyProperty] = summary;
        var json = body.ToJsonString();
        return result.IsError ? ToolResult.Error(json) : ToolResult.Success(json);
    }

    private static object AddTidyProperty(object schema)
    {
        var node = JsonSerializer.SerializeToNode(schema, SchemaJson)!.AsObject();
        if (node["properties"] is JsonObject properties)
        {
            properties[TidyProperty] = new JsonObject
            {
                ["type"] = "boolean",
                ["default"] = true,
                ["description"] = "Then fix usings and format the lines the edit changed"
            };
        }

        return node;
    }
}
