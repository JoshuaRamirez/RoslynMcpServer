using System.Text.Json;
using System.Text.Json.Serialization;
using RoslynMcp.Contracts.Predicates;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for <c>roslyn_query_symbols</c> — evaluates a composable Layer 2 <see cref="SymbolPredicate"/> AST
/// in a single compilation pass over a warm in-memory <see cref="WarmSolutionSession"/>.
/// </summary>
public sealed class RoslynQuerySymbolsTool : IToolHandler
{
    private readonly SolutionSessionManager _sessionManager;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Initializes a new <see cref="RoslynQuerySymbolsTool"/> backed by a <see cref="SolutionSessionManager"/>.
    /// </summary>
    /// <param name="sessionManager">Warm solution session manager.</param>
    public RoslynQuerySymbolsTool(SolutionSessionManager sessionManager)
    {
        ArgumentNullException.ThrowIfNull(sessionManager);
        _sessionManager = sessionManager;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false,
            Converters = { new JsonStringEnumConverter() }
        };
    }

    /// <summary>
    /// Initializes a new <see cref="RoslynQuerySymbolsTool"/> backed by an <see cref="IWorkspaceProvider"/>.
    /// </summary>
    /// <param name="workspaceProvider">Workspace provider wrapped by a <see cref="SolutionSessionManager"/>.</param>
    public RoslynQuerySymbolsTool(IWorkspaceProvider workspaceProvider)
        : this(new SolutionSessionManager(workspaceProvider))
    {
    }

    /// <inheritdoc />
    public string Name => "roslyn_query_symbols";

    /// <inheritdoc />
    public string Description =>
        "Return the solution's symbols that match a SymbolPredicate, evaluated in one pass. Fields set on one predicate object combine with AND; nameMatches takes a glob, /regex/ or substring. summary returns per-kind symbol counts (kinds, kindCount) instead of rows and ignores maxResults.";

    /// <inheritdoc />
    public object InputSchema => new Dictionary<string, object>
    {
        ["type"] = "object",
        ["required"] = new[] { "solutionPath", "predicate" },
        ["properties"] = new Dictionary<string, object>
        {
            ["solutionPath"] = SolutionPath,
            ["predicate"] = new Dictionary<string, object>
            {
                ["$ref"] = "#/$defs/SymbolPredicate",
                ["description"] = "Predicate to match"
            },
            ["maxResults"] = new
            {
                type = "integer",
                description = "Cap on returned symbols (default 200)",
                minimum = 1,
                @default = 200
            },
            ["summary"] = Bool(false, "Counts of symbols per kind over every symbol matching the predicate, no symbol rows; maxResults does not apply")
        },
        ["$defs"] = CompactSchemaDefs.BuildDefsFor("SymbolPredicate"),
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

            QuerySymbolsRequest? request;
            try
            {
                request = JsonSerializer.Deserialize<QuerySymbolsRequest>(
                    arguments.Value.GetRawText(),
                    _jsonOptions);
            }
            catch (JsonException ex) when (HasInvalidSummary(arguments.Value))
            {
                var invalid = JsonSerializer.Serialize(new
                {
                    success = false,
                    error = new { code = "INTERNAL_ERROR", message = ex.Message }
                }, _jsonOptions);
                return ToolResult.Error(invalid);
            }

            if (request is null || string.IsNullOrWhiteSpace(request.SolutionPath) || request.Predicate is null)
            {
                return ToolResult.Error("solutionPath and predicate are required");
            }

            var session = await _sessionManager
                .GetOrLoadSessionAsync(request.SolutionPath, cancellationToken)
                .ConfigureAwait(false);

            var evaluation = request.Summary == true
                ? SymbolPredicateEvaluator.EvaluateAsync(session.CurrentSolution, request.Predicate, request.MaxResults, summary: true, cancellationToken)
                : SymbolPredicateEvaluator.EvaluateAsync(session.CurrentSolution, request.Predicate, request.MaxResults, cancellationToken);
            var result = await evaluation.ConfigureAwait(false);

            var json = JsonSerializer.Serialize(result, _jsonOptions);
            return result.Success ? ToolResult.Success(json) : ToolResult.Error(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failure = new SymbolQueryResult
            {
                Success = false,
                Symbols = [],
                TotalCount = 0,
                Truncated = false,
                ExecutionTimeMs = 0,
                Error = ex.Message
            };
            return ToolResult.Error(JsonSerializer.Serialize(failure, _jsonOptions));
        }
    }

    private static bool HasInvalidSummary(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var property in arguments.EnumerateObject())
        {
            if (string.Equals(property.Name, "summary", StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null))
            {
                return true;
            }
        }

        return false;
    }
}
