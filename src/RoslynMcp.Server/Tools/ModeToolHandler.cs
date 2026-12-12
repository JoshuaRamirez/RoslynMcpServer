using System.Text.Json;
using System.Text.Json.Nodes;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// One route of a <see cref="ModeToolHandler"/>: the backend tool that serves a mode, and how the shared arguments
/// map onto that backend's own argument names.
/// </summary>
/// <param name="Backend">Tool that executes the mode.</param>
/// <param name="Renames">Shared argument name to backend argument name.</param>
/// <param name="NotAllowed">Shared arguments that do not apply to this mode; passing one is an error.</param>
public sealed record ModeRoute(
    IToolHandler Backend,
    IReadOnlyDictionary<string, string>? Renames = null,
    IReadOnlyCollection<string>? NotAllowed = null);

/// <summary>
/// A tool that picks one of several backend tools by a mode argument (for example <c>find_references</c> with
/// <c>mode: callers</c>). The mode argument is removed and the remaining arguments are renamed per route before the
/// backend runs.
/// </summary>
public sealed class ModeToolHandler : IToolHandler
{
    private readonly string _modeProperty;
    private readonly string? _defaultMode;
    private readonly IReadOnlyDictionary<string, ModeRoute> _routes;

    /// <summary>
    /// Creates a mode-dispatching tool.
    /// </summary>
    /// <param name="name">Tool name.</param>
    /// <param name="description">Tool description.</param>
    /// <param name="inputSchema">Input schema, including the mode property.</param>
    /// <param name="modeProperty">Name of the mode argument.</param>
    /// <param name="defaultMode">Mode used when the argument is omitted; null makes it required.</param>
    /// <param name="routes">Mode value (case-insensitive; booleans as <c>true</c> / <c>false</c>) to route.</param>
    public ModeToolHandler(
        string name,
        string description,
        object inputSchema,
        string modeProperty,
        string? defaultMode,
        IReadOnlyDictionary<string, ModeRoute> routes)
    {
        Name = name;
        Description = description;
        InputSchema = inputSchema;
        _modeProperty = modeProperty;
        _defaultMode = defaultMode;
        _routes = new Dictionary<string, ModeRoute>(routes, StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public string Description { get; }

    /// <inheritdoc />
    public object InputSchema { get; }

    /// <summary>
    /// Mode values this tool accepts.
    /// </summary>
    public IReadOnlyCollection<string> Modes => _routes.Keys.ToList();

    /// <summary>
    /// The backend tool serving a mode, or null for an unknown mode.
    /// </summary>
    public IToolHandler? GetBackend(string mode) => _routes.TryGetValue(mode, out var route) ? route.Backend : null;

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } args)
        {
            return Task.FromResult(Error("Arguments required"));
        }

        var obj = JsonNode.Parse(args.GetRawText())!.AsObject();
        string? mode = _defaultMode;
        if (obj.TryGetPropertyValue(_modeProperty, out var modeNode) && modeNode is not null)
        {
            mode = modeNode.GetValueKind() switch
            {
                JsonValueKind.String => modeNode.GetValue<string>(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }

        obj.Remove(_modeProperty);
        if (mode is null || !_routes.TryGetValue(mode, out var route))
        {
            return Task.FromResult(Error(
                $"{_modeProperty} must be one of: {string.Join(", ", _routes.Keys)}."));
        }

        foreach (var name in route.NotAllowed ?? [])
        {
            if (obj.ContainsKey(name))
            {
                return Task.FromResult(Error($"{name} does not apply when {_modeProperty} is {mode}."));
            }
        }

        foreach (var (from, to) in route.Renames ?? new Dictionary<string, string>())
        {
            if (obj.TryGetPropertyValue(from, out var value))
            {
                obj.Remove(from);
                obj[to] = value;
            }
        }

        return ExecuteBackendAsync(route, obj, cancellationToken);
    }

    /// <summary>
    /// Runs the backend; in a failed result, names the backend's renamed arguments by their served names.
    /// </summary>
    private static async Task<ToolResult> ExecuteBackendAsync(ModeRoute route, JsonObject args, CancellationToken cancellationToken)
    {
        var result = await route.Backend.ExecuteAsync(JsonSerializer.SerializeToElement(args), cancellationToken);
        if (route.Renames is not { Count: > 0 } renames)
        {
            return result;
        }

        var failed = result.IsError || result.Content.Any(c => c.Text?.Contains("\"success\":false", StringComparison.Ordinal) == true);
        if (!failed)
        {
            return result;
        }

        return new ToolResult
        {
            IsError = result.IsError,
            Content = result.Content.Select(c => c.Text is null ? c : new ToolContent
            {
                Type = c.Type,
                Text = renames.Aggregate(c.Text, (text, rename) =>
                    System.Text.RegularExpressions.Regex.Replace(text, $@"\b{rename.Value}\b", rename.Key))
            }).ToList()
        };
    }

    private static ToolResult Error(string message) => ToolResult.Error(JsonSerializer.Serialize(new
    {
        success = false,
        error = new { code = "INVALID_PARAMETER", message }
    }));
}
