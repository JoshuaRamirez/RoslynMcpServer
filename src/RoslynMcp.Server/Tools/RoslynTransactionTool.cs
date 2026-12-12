using System.Text.Json;
using System.Text.Json.Serialization;
using RoslynMcp.Contracts.Transactions;
using RoslynMcp.Core.Transactions;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for <c>roslyn_transaction</c> — executes an atomic multi-step <see cref="SolutionTransactionRequest"/>
/// pipeline over a warm in-memory <see cref="WarmSolutionSession"/> with unified diff preview and automatic compilation-error rollback.
/// </summary>
public sealed class RoslynTransactionTool : IToolHandler
{
    private readonly SolutionSessionManager _sessionManager;
    private readonly bool _persistToDisk;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Initializes a new <see cref="RoslynTransactionTool"/> backed by a <see cref="SolutionSessionManager"/>.
    /// </summary>
    /// <param name="sessionManager">Warm solution session manager.</param>
    /// <param name="persistToDisk">Whether committed transactions write modified files to disk.</param>
    public RoslynTransactionTool(SolutionSessionManager sessionManager, bool persistToDisk = true)
    {
        ArgumentNullException.ThrowIfNull(sessionManager);
        _sessionManager = sessionManager;
        _persistToDisk = persistToDisk;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };
    }

    /// <summary>
    /// Initializes a new <see cref="RoslynTransactionTool"/> backed by an <see cref="IWorkspaceProvider"/>.
    /// </summary>
    /// <param name="workspaceProvider">Workspace provider wrapped by a <see cref="SolutionSessionManager"/>.</param>
    public RoslynTransactionTool(IWorkspaceProvider workspaceProvider)
        : this(new SolutionSessionManager(workspaceProvider), persistToDisk: true)
    {
    }

    /// <inheritdoc />
    public string Name => "roslyn_transaction";

    /// <inheritdoc />
    public string Description =>
        "Apply ordered refactoring, code-generation and rewrite operations to the solution as one atomic transaction. " +
        "Each step sees the previous steps' result; a new compiler error rolls back the whole transaction unless rollbackOnCompilationErrors is false.";

    /// <inheritdoc />
    public object InputSchema => new Dictionary<string, object>
    {
        ["type"] = "object",
        ["required"] = new[] { "solutionPath", "operations" },
        ["properties"] = new Dictionary<string, object>
        {
            ["solutionPath"] = SolutionPath,
            ["operations"] = new
            {
                type = "array",
                description = "Steps, applied in order",
                items = new Dictionary<string, object> { ["$ref"] = "#/$defs/SolutionOperation" }
            },
            ["previewDiffOnly"] = Bool(false, "Return unified diffs without writing"),
            ["rollbackOnCompilationErrors"] = Bool(true, "Undo everything if the result adds compiler errors")
        },
        ["$defs"] = CompactSchemaDefs.BuildDefsFor("SolutionOperation"),
        ["additionalProperties"] = false
    };

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments is null)
            {
                return ToolResult.Error("Arguments required");
            }

            var normalizedJson = NormalizeRequestJson(arguments.Value);
            var request = JsonSerializer.Deserialize<SolutionTransactionRequest>(
                normalizedJson,
                _jsonOptions);

            if (request is null || string.IsNullOrWhiteSpace(request.SolutionPath))
            {
                return ToolResult.Error("solutionPath and operations are required");
            }

            var session = await _sessionManager
                .GetOrLoadSessionAsync(request.SolutionPath, cancellationToken)
                .ConfigureAwait(false);

            var result = await SolutionTransactionEngine
                .ExecuteAsync(session, request, _persistToDisk, cancellationToken)
                .ConfigureAwait(false);

            var json = JsonSerializer.Serialize(result, _jsonOptions);
            return result.Success ? ToolResult.Success(json) : ToolResult.Error(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = new SolutionTransactionResult
            {
                Success = false,
                RolledBack = true,
                Preview = false,
                OperationsExecuted = 0,
                FileDiffs = [],
                CompilationErrors = [],
                ExecutionTimeMs = 0,
                Error = ex.Message
            };
            return ToolResult.Error(JsonSerializer.Serialize(failure, _jsonOptions));
        }
    }

    private static string NormalizeRequestJson(JsonElement element)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(element.GetRawText());
        if (node is System.Text.Json.Nodes.JsonObject rootObj &&
            rootObj["operations"] is System.Text.Json.Nodes.JsonArray opsArray)
        {
            foreach (var item in opsArray)
            {
                if (item is System.Text.Json.Nodes.JsonObject opObj &&
                    !opObj.ContainsKey("kind") &&
                    opObj.TryGetPropertyValue("op", out var opValue) &&
                    opValue is not null)
                {
                    var kindStr = opValue.GetValue<string>();
                    opObj.Remove("op");
                    var rewritten = new System.Text.Json.Nodes.JsonObject
                    {
                        ["kind"] = kindStr
                    };
                    foreach (var kv in opObj.ToList())
                    {
                        opObj.Remove(kv.Key);
                        rewritten[kv.Key] = kv.Value;
                    }
                    foreach (var kv in rewritten.ToList())
                    {
                        rewritten.Remove(kv.Key);
                        opObj[kv.Key] = kv.Value;
                    }
                }
            }
        }

        return node?.ToJsonString() ?? element.GetRawText();
    }
}
