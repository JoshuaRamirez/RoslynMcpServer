using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for find_implementations query.
/// </summary>
public sealed class FindImplementationsTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new find implementations tool.
    /// </summary>
    public FindImplementationsTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "find_implementations";

    /// <inheritdoc />
    public string Description => "Find the source implementations of a C# interface or interface member across the solution; class targets and overridden class members return nothing. Filters judge each implementation itself (for a member target, the implementing member), combine with AND and apply before maxResults. Metadata implementers are not listed but count toward totalCount. summary returns per-file counts (files, fileCount, metadataCount) instead of rows and ignores maxResults.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "sourceFile" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = Str("Absolute .cs path containing the target symbol"),
            symbolName = Str("Target interface or member name; or give line/column"),
            line = LineOf("the target symbol"),
            column = ColumnOf("the target symbol"),
            maxResults = MaxResults,
            implementationFile = Str("Absolute .cs path; only implementations declared in it"),
            projectPath = ProjectPath,
            transitive = BoolFilter("Interface targets only; false lists direct implementers only (default true)"),
            namespaceFilter = NamespaceFilter,
            accessibilityFilter = AccessibilityFilter,
            kindFilter = KindFilter,
            nameFilter = NameFilter,
            staticFilter = StaticFilter,
            abstractFilter = AbstractFilter,
            summary = Bool(false, "Counts per file over all matches, no rows; maxResults does not apply")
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

            var args = JsonSerializer.Deserialize<FindImplementationsArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new FindImplementationsOperation(context);
            var @params = new FindImplementationsParams
            {
                SourceFile = args.SourceFile,
                SymbolName = args.SymbolName,
                Line = args.Line,
                Column = args.Column,
                MaxResults = args.MaxResults,
                ImplementationFile = args.ImplementationFile,
                ProjectPath = args.ProjectPath,
                Transitive = args.Transitive,
                NamespaceFilter = args.NamespaceFilter,
                AccessibilityFilter = args.AccessibilityFilter,
                KindFilter = args.KindFilter,
                NameFilter = args.NameFilter,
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

    private sealed class FindImplementationsArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public string? SymbolName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public int? MaxResults { get; init; }
        public string? ImplementationFile { get; init; }
        public string? ProjectPath { get; init; }
        public bool? Transitive { get; init; }
        public string? NamespaceFilter { get; init; }
        public string? AccessibilityFilter { get; init; }
        public string? KindFilter { get; init; }
        public string? NameFilter { get; init; }
        public bool? StaticFilter { get; init; }
        public bool? AbstractFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
