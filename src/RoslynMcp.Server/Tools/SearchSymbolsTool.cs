using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for search_symbols query.
/// </summary>
public sealed class SearchSymbolsTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new search symbols tool.
    /// </summary>
    public SearchSymbolsTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "search_symbols";

    /// <inheritdoc />
    public string Description => "Find C# symbols declared in source whose name contains query (metadata symbols are never returned). Operators, constructors, indexers, accessors and explicit interface implementations are not searched. Filters judge each symbol itself, combine with AND and apply before maxResults; setting staticFilter, abstractFilter or sealedFilter drops namespaces. summary returns per-kind counts (kinds, kindCount) instead of rows and ignores maxResults.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "query" },
        properties = new
        {
            solutionPath = SolutionPath,
            query = Str("Name substring to search for"),
            kindFilter = Enum("Only symbols of this kind",
                "Class", "Struct", "Interface", "Enum", "Record", "Delegate", "Method", "Property", "Field", "Event",
                "Constant", "Namespace"),
            maxResults = new { type = "integer", minimum = 1, description = "Cap on returned symbols (default 50)" },
            sourceFile = Str("Absolute .cs path; only symbols declared in it"),
            caseSensitive = BoolFilter("Match query case-sensitively (default false)"),
            exactMatch = BoolFilter("Match the whole name, not a substring (default false)"),
            namespaceFilter = NamespaceFilter,
            projectPath = ProjectPath,
            accessibilityFilter = AccessibilityFilter,
            staticFilter = StaticFilter,
            abstractFilter = AbstractFilter,
            sealedFilter = SealedFilter,
            summary = new
            {
                type = "boolean",
                @default = false,
                description = "Return counts per symbol kind over all matches, no rows; maxResults does not apply"
            }
        },
        additionalProperties = false
    };

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments == null)
                return ToolResult.Error("Arguments required");

            var args = JsonSerializer.Deserialize<SearchSymbolsArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new SearchSymbolsOperation(context);
            var @params = new SearchSymbolsParams
            {
                Query = args.Query,
                KindFilter = args.KindFilter,
                MaxResults = args.MaxResults,
                SourceFile = args.SourceFile,
                CaseSensitive = args.CaseSensitive,
                ExactMatch = args.ExactMatch,
                NamespaceFilter = args.NamespaceFilter,
                ProjectPath = args.ProjectPath,
                AccessibilityFilter = args.AccessibilityFilter,
                StaticFilter = args.StaticFilter,
                AbstractFilter = args.AbstractFilter,
                SealedFilter = args.SealedFilter,
                Summary = args.Summary
            };

            var result = await operation.ExecuteAsync(@params, cancellationToken);
            var json = JsonSerializer.Serialize(result, _jsonOptions);
            return result.Success ? ToolResult.Success(json) : ToolResult.Error(json);
        }
        catch (RefactoringException ex)
        {
            var error = ex.ToError();
            var json = JsonSerializer.Serialize(new { success = false, error }, _jsonOptions);
            return ToolResult.Error(json);
        }
        catch (Exception ex)
        {
            var json = JsonSerializer.Serialize(new
            {
                success = false,
                error = new { code = "INTERNAL_ERROR", message = ex.Message }
            }, _jsonOptions);
            return ToolResult.Error(json);
        }
    }

    private sealed class SearchSymbolsArgs
    {
        public string SolutionPath { get; init; } = "";
        public string Query { get; init; } = "";
        public string? KindFilter { get; init; }
        public int? MaxResults { get; init; }
        public string? SourceFile { get; init; }
        public bool? CaseSensitive { get; init; }
        public bool? ExactMatch { get; init; }
        public string? NamespaceFilter { get; init; }
        public string? ProjectPath { get; init; }
        public string? AccessibilityFilter { get; init; }
        public bool? StaticFilter { get; init; }
        public bool? AbstractFilter { get; init; }
        public bool? SealedFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
