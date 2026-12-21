using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for get_type_hierarchy query.
/// </summary>
public sealed class GetTypeHierarchyTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new get type hierarchy tool.
    /// </summary>
    public GetTypeHierarchyTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "get_type_hierarchy";

    /// <inheritdoc />
    public string Description => "Get a C# type's base types, interfaces and derived types (derived types include metadata types). Every filter and maxResults applies only to DerivedTypes, combined with AND and before maxResults; BaseTypes and Interfaces are never filtered or capped. Interface, struct, enum, delegate, static and sealed roots have no DerivedTypes; use find_implementations for implementers. summary returns per-file derived-type counts (files, fileCount, metadataCount) instead of rows and ignores maxResults.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "sourceFile" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = Str("Absolute .cs path containing the type"),
            symbolName = Str("Type name; or give line/column"),
            line = LineOf("the type"),
            column = ColumnOf("the type"),
            direction = Str("Ancestors, Descendants or Both (default Both)"),
            maxResults = MaxResults,
            derivedFile = Str("Absolute .cs path; only derived types declared in it"),
            projectPath = ProjectPath,
            transitive = BoolFilter("false lists direct subclasses only (default true)"),
            namespaceFilter = NamespaceFilter,
            accessibilityFilter = AccessibilityFilter,
            kindFilter = KindFilter,
            nameFilter = NameFilter,
            abstractFilter = AbstractFilter,
            summary = Bool(false, "Counts of derived types per file over all matches, no derived-type rows; maxResults does not apply")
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

            var args = JsonSerializer.Deserialize<GetTypeHierarchyArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new GetTypeHierarchyOperation(context);
            var @params = new GetTypeHierarchyParams
            {
                SourceFile = args.SourceFile,
                SymbolName = args.SymbolName,
                Line = args.Line,
                Column = args.Column,
                Direction = args.Direction,
                MaxResults = args.MaxResults,
                DerivedFile = args.DerivedFile,
                ProjectPath = args.ProjectPath,
                Transitive = args.Transitive,
                NamespaceFilter = args.NamespaceFilter,
                AccessibilityFilter = args.AccessibilityFilter,
                KindFilter = args.KindFilter,
                NameFilter = args.NameFilter,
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

    private sealed class GetTypeHierarchyArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public string? SymbolName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public string? Direction { get; init; }
        public int? MaxResults { get; init; }
        public string? DerivedFile { get; init; }
        public string? ProjectPath { get; init; }
        public bool? Transitive { get; init; }
        public string? NamespaceFilter { get; init; }
        public string? AccessibilityFilter { get; init; }
        public string? KindFilter { get; init; }
        public string? NameFilter { get; init; }
        public bool? AbstractFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
