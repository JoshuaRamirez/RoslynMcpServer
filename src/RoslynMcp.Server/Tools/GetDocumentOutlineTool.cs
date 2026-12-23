using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for get_document_outline query.
/// </summary>
public sealed class GetDocumentOutlineTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new get document outline tool.
    /// </summary>
    public GetDocumentOutlineTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "get_document_outline";

    /// <inheritdoc />
    public string Description => "Outline of the declarations in one C# file (namespaces, types, members) with lines and accessibility. Operators, indexers, finalizers, accessors and local functions are not listed. Filters judge each entry's own symbol (namespaces never match the accessibility, static and abstract filters), combine with AND, keep matches plus their containing types and namespaces, and apply before maxDepth and maxResults. summary returns per-kind counts (kinds, kindCount) instead of the tree and ignores maxDepth and maxResults.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "sourceFile" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = SourceFile,
            maxResults = new { type = "integer", minimum = 1, description = "Cap on returned nodes, in DFS pre-order" },
            maxDepth = new { type = "integer", minimum = 1, description = "Tree depth cap; 1 = top-level entries only" },
            kindFilter = Str("Only entries of this symbol kind; constructors are Method, enum members Constant"),
            nameFilter = NameFilter,
            accessibilityFilter = AccessibilityFilter,
            namespaceFilter = NamespaceFilter,
            staticFilter = StaticFilter,
            abstractFilter = AbstractFilter,
            summary = Bool(false, "Counts of outline entries per kind over the whole filtered tree, no entries; maxDepth and maxResults do not apply")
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

            var args = JsonSerializer.Deserialize<GetDocumentOutlineArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new GetDocumentOutlineOperation(context);
            var @params = new GetDocumentOutlineParams
            {
                SourceFile = args.SourceFile,
                MaxResults = args.MaxResults,
                MaxDepth = args.MaxDepth,
                KindFilter = args.KindFilter,
                NameFilter = args.NameFilter,
                AccessibilityFilter = args.AccessibilityFilter,
                NamespaceFilter = args.NamespaceFilter,
                StaticFilter = args.StaticFilter,
                AbstractFilter = args.AbstractFilter,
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

    private sealed class GetDocumentOutlineArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public int? MaxResults { get; init; }
        public int? MaxDepth { get; init; }
        public string? KindFilter { get; init; }
        public string? NameFilter { get; init; }
        public string? AccessibilityFilter { get; init; }
        public string? NamespaceFilter { get; init; }
        public bool? StaticFilter { get; init; }
        public bool? AbstractFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
