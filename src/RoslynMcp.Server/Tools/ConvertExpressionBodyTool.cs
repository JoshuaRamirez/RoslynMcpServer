using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Convert;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for convert_expression_body operation.
/// </summary>
public sealed class ConvertExpressionBodyTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new convert expression body tool.
    /// </summary>
    public ConvertExpressionBodyTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "convert_expression_body";

    /// <inheritdoc />
    public string Description =>
        "Convert a member between expression body (=>) and block body. Without allFiles, give sourceFile and memberName or line; column picks among members on that line. allFiles applies to every eligible member and excludes memberName, line and column.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "direction" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = SourceFileOrAll,
            allFiles = AllFiles,
            direction = Str("ToExpressionBody or ToBlockBody"),
            memberName = Str("Member to convert"),
            line = Line,
            column = Column,
            preview = Preview
        },
        additionalProperties = false
    };

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments == null)
            {
                return ToolResult.Error("Arguments required");
            }

            var args = JsonSerializer.Deserialize<ConvertExpressionBodyArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new ConvertExpressionBodyOperation(context);
            var @params = new ConvertExpressionBodyParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                Direction = args.Direction,
                MemberName = args.MemberName,
                Line = args.Line,
                Column = args.Column,
                Preview = args.Preview ?? false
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

    private sealed class ConvertExpressionBodyArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string Direction { get; init; } = "";
        public string? MemberName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public bool? Preview { get; init; }
    }
}
