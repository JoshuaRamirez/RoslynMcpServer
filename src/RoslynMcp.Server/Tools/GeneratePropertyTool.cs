using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for generate_property operation.
/// </summary>
public sealed class GeneratePropertyTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new generate property tool.
    /// </summary>
    public GeneratePropertyTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "generate_property";

    /// <inheritdoc />
    public string Description =>
        "Generate an auto-property, or with fieldName a property wrapping that field. The field must be private and have no serialization attribute; use encapsulate_field for a non-private field. Give propertyName and propertyType unless fieldName is set. Without allFiles, give sourceFile and typeName; line/column pick among same-named types. allFiles applies to every eligible type and excludes typeName, line and column.";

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
            typeName = Str("Type to add the property to"),
            line = Line,
            column = Column,
            propertyName = Str("Property name; derived from fieldName when omitted"),
            propertyType = Str("Property type; inferred from fieldName when set"),
            fieldName = Str("Private field to wrap; a non-private or serialization-attributed field is refused. With allFiles, types without a wrappable field of this name are skipped"),
            visibility = new { type = "string", description = "Accessibility of the property", @default = "public" },
            initOnly = Bool(false, "Generate { get; init; }"),
            replaceExisting = Bool(false, "Replace a same-named property instead of failing"),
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

            var args = JsonSerializer.Deserialize<GeneratePropertyArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new GeneratePropertyOperation(context);
            var @params = new GeneratePropertyParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                TypeName = args.TypeName,
                Line = args.Line,
                Column = args.Column,
                PropertyName = args.PropertyName,
                PropertyType = args.PropertyType,
                FieldName = args.FieldName,
                Visibility = args.Visibility,
                InitOnly = args.InitOnly ?? false,
                ReplaceExisting = args.ReplaceExisting ?? false,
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

    private sealed class GeneratePropertyArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? TypeName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public string? PropertyName { get; init; }
        public string? PropertyType { get; init; }
        public string? FieldName { get; init; }
        public string? Visibility { get; init; }
        public bool? InitOnly { get; init; }
        public bool? ReplaceExisting { get; init; }
        public bool? Preview { get; init; }
    }
}
