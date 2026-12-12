using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for remove_parameter operation.
/// </summary>
public sealed class RemoveParameterTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new remove parameter tool.
    /// </summary>
    public RemoveParameterTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "remove_parameter";

    /// <inheritdoc />
    public string Description =>
        "Remove a parameter from a method and update call sites, overrides and interface implementations. Without allFiles, give sourceFile and methodName; allFiles removes parameterName from every eligible method and excludes methodName, line and column.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "parameterName" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = SourceFileOrAll,
            allFiles = AllFiles,
            methodName = Str("Method to change"),
            parameterName = Str("Parameter to remove"),
            line = Line,
            column = Column,
            force = Bool(false, "Remove even if the method body uses it"),
            updateOverrides = Bool(true, "Also update the virtual/override chain"),
            updateImplementations = Bool(true, "Also update interface declarations and implementations"),
            preview = Preview
        },
        oneOf = new object[]
        {
            new
            {
                properties = new
                {
                    allFiles = new
                    {
                        @enum = new[] { false }
                    }
                },
                required = new[] { "solutionPath", "sourceFile", "methodName", "parameterName" }
            },
            new
            {
                properties = new
                {
                    allFiles = new
                    {
                        @const = true
                    }
                },
                required = new[] { "solutionPath", "allFiles", "parameterName" },
                not = new
                {
                    anyOf = new object[]
                    {
                        new { required = new[] { "methodName" } },
                        new { required = new[] { "line" } },
                        new { required = new[] { "column" } }
                    }
                }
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
            {
                return ToolResult.Error("Arguments required");
            }

            var args = JsonSerializer.Deserialize<RemoveParameterArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new RemoveParameterOperation(context);
            var @params = new RemoveParameterParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                MethodName = args.MethodName,
                ParameterName = args.ParameterName,
                Line = args.Line,
                Column = args.Column,
                Force = args.Force ?? false,
                UpdateOverrides = args.UpdateOverrides ?? true,
                UpdateImplementations = args.UpdateImplementations ?? true,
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

    private sealed class RemoveParameterArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? MethodName { get; init; }
        public string ParameterName { get; init; } = "";
        public int? Line { get; init; }
        public int? Column { get; init; }
        public bool? Force { get; init; }
        public bool? UpdateOverrides { get; init; }
        public bool? UpdateImplementations { get; init; }
        public bool? Preview { get; init; }
    }
}
