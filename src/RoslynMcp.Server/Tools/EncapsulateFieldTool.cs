using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Encapsulate;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for encapsulate_field operation.
/// </summary>
public sealed class EncapsulateFieldTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new encapsulate field tool.
    /// </summary>
    public EncapsulateFieldTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "encapsulate_field";

    /// <inheritdoc />
    public string Description =>
        "Wrap a field in a property, keeping the field as its private backing field; references in the same class stay on the field. Without allFiles, sourceFile is required; allFiles encapsulates every eligible field and excludes fieldName, line, column and propertyName.";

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
            fieldName = Str("Field to encapsulate"),
            line = Line,
            column = Column,
            propertyName = Str("Property name; omitted derives it (_name -> Name)"),
            readOnly = Bool(false, "Getter only"),
            updateReferences = Bool(true, "Point references outside the class at the property"),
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

            var args = JsonSerializer.Deserialize<EncapsulateFieldArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new EncapsulateFieldOperation(context);
            var @params = new EncapsulateFieldParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                FieldName = args.FieldName,
                Line = args.Line,
                Column = args.Column,
                PropertyName = args.PropertyName,
                ReadOnly = args.ReadOnly ?? false,
                UpdateReferences = args.UpdateReferences ?? true,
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

    private sealed class EncapsulateFieldArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? FieldName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public string? PropertyName { get; init; }
        public bool? ReadOnly { get; init; }
        public bool? UpdateReferences { get; init; }
        public bool? Preview { get; init; }
    }
}
