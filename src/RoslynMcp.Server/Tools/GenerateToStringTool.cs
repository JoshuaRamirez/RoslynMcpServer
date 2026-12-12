using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for generate_tostring operation.
/// </summary>
public sealed class GenerateToStringTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new generate tostring tool.
    /// </summary>
    public GenerateToStringTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "generate_tostring";

    /// <inheritdoc />
    public string Description => "Generate a ToString override for a type that formats its fields and properties. Without allFiles, give sourceFile and typeName; line/column pick among same-named types. allFiles applies to every eligible type and excludes typeName, fields, line and column.";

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
            typeName = Str("Type to generate for"),
            line = Line,
            column = Column,
            fields = Strings("Field/property names to use; default: instance fields (+ properties)"),
            includeProperties = Bool(true, "Use readable instance properties as members"),
            format = Enum("Output style; default interpolated", "interpolated", "stringbuilder"),
            includeInheritedMembers = Bool(false, "Also use base types' instance fields/properties"),
            replaceExisting = Bool(false, "Replace an existing ToString instead of failing"),
            callSuper = Bool(false, "Fold base ToString in; base must not be object/ValueType"),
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

            var args = JsonSerializer.Deserialize<GenerateToStringArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            // Create workspace context
            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            // Execute operation
            var operation = new GenerateToStringOperation(context);
            var @params = new GenerateToStringParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                TypeName = args.TypeName,
                Line = args.Line,
                Column = args.Column,
                Fields = args.Fields,
                IncludeProperties = args.IncludeProperties ?? true,
                Format = args.Format,
                IncludeInheritedMembers = args.IncludeInheritedMembers ?? false,
                ReplaceExisting = args.ReplaceExisting ?? false,
                CallSuper = args.CallSuper ?? false,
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

    private sealed class GenerateToStringArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? TypeName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public List<string>? Fields { get; init; }
        public bool? IncludeProperties { get; init; }
        public string? Format { get; init; }
        public bool? IncludeInheritedMembers { get; init; }
        public bool? ReplaceExisting { get; init; }
        public bool? CallSuper { get; init; }
        public bool? Preview { get; init; }
    }
}
