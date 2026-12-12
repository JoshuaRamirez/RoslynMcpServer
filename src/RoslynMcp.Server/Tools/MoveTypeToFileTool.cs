using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for move_type_to_file operation.
/// </summary>
public sealed class MoveTypeToFileTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new move type to file tool.
    /// </summary>
    public MoveTypeToFileTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "move_type_to_file";

    /// <inheritdoc />
    public string Description =>
        "Move a C# type declaration to another file and update references. Single-site needs sourceFile, symbolName and targetFile; several same-named top-level types without a picking line (declaration or identifier line, plus column) fail as ambiguous. allFiles moves every eligible top-level type to {directory}/{TypeName}.cs and excludes symbolName, targetFile, line and column.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = SourceFileOrAll,
            allFiles = AllFiles,
            symbolName = Str("Type to move, simple or fully qualified"),
            line = Line,
            column = Column,
            targetFile = Str("Absolute destination .cs path"),
            createTargetFile = Bool(true, "Create the target file if missing; when false, a missing one skips"),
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

            var args = JsonSerializer.Deserialize<MoveTypeToFileArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            // Create workspace context
            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            // Execute operation
            var operation = new MoveTypeToFileOperation(context);
            var @params = new MoveTypeToFileParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                SymbolName = args.SymbolName,
                Line = args.Line,
                Column = args.Column,
                TargetFile = args.TargetFile,
                CreateTargetFile = args.CreateTargetFile ?? true,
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

    private sealed class MoveTypeToFileArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? SymbolName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public string? TargetFile { get; init; }
        public bool? CreateTargetFile { get; init; }
        public bool? Preview { get; init; }
    }
}
