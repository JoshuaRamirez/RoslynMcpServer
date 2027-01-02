using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for analyze_control_flow query.
/// </summary>
public sealed class AnalyzeControlFlowTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new analyze control flow tool.
    /// </summary>
    public AnalyzeControlFlowTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "analyze_control_flow";

    /// <inheritdoc />
    public string Description => "Analyze control flow for a region of C# code. Returns reachability information, return statements, exit points (break, continue, goto, throw), and entry points (nodes that transfer control into the region from outside, e.g. goto-targeted labeled statements). startColumn / endColumn (optional) trim the region (1-based; Roslyn Character = column - 1); omitted keeps today's whole-line span (start of startLine through end of endLine). Do not force column 1 when omitted. summary returns per-kind exit and entry counts (exitKinds, entryKinds) and totals (returnCount, exitCount, entryCount) instead of rows.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "sourceFile", "startLine", "endLine" },
        properties = new
        {
            solutionPath = new
            {
                type = "string",
                description = "Absolute path to the .sln or .csproj file"
            },
            sourceFile = new
            {
                type = "string",
                description = "Absolute path to the source file"
            },
            startLine = new
            {
                type = "integer",
                description = "1-based start line of the region to analyze",
                minimum = 1
            },
            endLine = new
            {
                type = "integer",
                description = "1-based end line of the region to analyze",
                minimum = 1
            },
            startColumn = new
            {
                type = "integer",
                description = "Optional 1-based start column on startLine (Roslyn Character = column - 1). When set, the region starts at that column. Omitted keeps today's start-of-line. Do not force column 1 when omitted.",
                minimum = 1
            },
            endColumn = new
            {
                type = "integer",
                description = "Optional 1-based end column on endLine (Roslyn Character = column - 1; exclusive-ish as TextLine.End). When set, the region ends at that column. Omitted keeps today's end-of-line. Do not force column 1 when omitted.",
                minimum = 1
            },
            summary = SchemaParts.Bool(false, "Counts of exit points and entry points per kind (exitKinds, entryKinds) and totals (returnCount, exitCount, entryCount), no statement rows; region parameters still apply")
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

            var args = JsonSerializer.Deserialize<AnalyzeControlFlowArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new AnalyzeControlFlowOperation(context);
            var @params = new AnalyzeControlFlowParams
            {
                SourceFile = args.SourceFile,
                StartLine = args.StartLine,
                EndLine = args.EndLine,
                StartColumn = args.StartColumn,
                EndColumn = args.EndColumn,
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

    private sealed class AnalyzeControlFlowArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public int StartLine { get; init; }
        public int EndLine { get; init; }
        public int? StartColumn { get; init; }
        public int? EndColumn { get; init; }
        public bool? Summary { get; init; }
    }
}
