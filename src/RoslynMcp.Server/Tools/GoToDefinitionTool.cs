using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for go_to_definition query.
/// </summary>
public sealed class GoToDefinitionTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new go to definition tool.
    /// </summary>
    public GoToDefinitionTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "go_to_definition";

    /// <inheritdoc />
    public string Description => "Find where a C# symbol is declared: file, line and column of each definition (several for partial types). definitionFile and projectPath filter before maxResults and exclude metadata definitions. summary returns per-file definition counts (files, fileCount, metadataCount) instead of rows and ignores maxResults.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "sourceFile" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = Str("Absolute .cs path containing the symbol reference"),
            symbolName = SymbolName,
            line = LineOf("the symbol"),
            column = ColumnOf("the symbol"),
            maxResults = MaxResults,
            definitionFile = Str("Absolute .cs path; only definitions in it"),
            projectPath = ProjectPath,
            summary = Bool(false, "Counts of definitions per source file (plus metadataCount) over every matching definition, no definition rows; maxResults does not apply")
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

            var args = JsonSerializer.Deserialize<GoToDefinitionArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new GoToDefinitionOperation(context);
            var @params = new GoToDefinitionParams
            {
                SourceFile = args.SourceFile,
                SymbolName = args.SymbolName,
                Line = args.Line,
                Column = args.Column,
                MaxResults = args.MaxResults,
                DefinitionFile = args.DefinitionFile,
                ProjectPath = args.ProjectPath,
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

    private sealed class GoToDefinitionArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public string? SymbolName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public int? MaxResults { get; init; }
        public string? DefinitionFile { get; init; }
        public string? ProjectPath { get; init; }
        public bool? Summary { get; init; }
    }
}
