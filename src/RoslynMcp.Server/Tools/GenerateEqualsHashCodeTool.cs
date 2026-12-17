using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for generate_equals_hashcode operation.
/// </summary>
public sealed class GenerateEqualsHashCodeTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new generate equals/hashcode tool.
    /// </summary>
    public GenerateEqualsHashCodeTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "generate_equals_hashcode";

    /// <inheritdoc />
    public string Description => "Generate Equals and GetHashCode overrides for a type from its fields and properties. Without allFiles, give sourceFile and typeName; line/column pick among same-named types. allFiles applies to every eligible type and excludes typeName, fields, line and column.";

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
            implementIEquatable = Bool(false, "Also implement IEquatable<T>"),
            generateOperators = Bool(false, "Also generate == and !="),
            replaceExisting = Bool(false, "Replace existing members instead of failing"),
            useHashCodeCombine = Bool(true, "Use HashCode.Combine; false: prime-multiply"),
            callSuper = Bool(false, "Fold base Equals/GetHashCode in; base must not be object/ValueType"),
            includeInheritedMembers = Bool(false, "Also use base types' instance fields/properties"),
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

            var args = JsonSerializer.Deserialize<GenerateEqualsHashCodeArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            // Create workspace context
            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            // Execute operation
            var operation = new GenerateEqualsHashCodeOperation(context);
            var @params = new GenerateEqualsHashCodeParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                TypeName = args.TypeName,
                Line = args.Line,
                Column = args.Column,
                Fields = args.Fields,
                IncludeProperties = args.IncludeProperties ?? true,
                ImplementIEquatable = args.ImplementIEquatable ?? false,
                GenerateOperators = args.GenerateOperators ?? false,
                ReplaceExisting = args.ReplaceExisting ?? false,
                UseHashCodeCombine = args.UseHashCodeCombine ?? true,
                CallSuper = args.CallSuper ?? false,
                IncludeInheritedMembers = args.IncludeInheritedMembers ?? false,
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

    private sealed class GenerateEqualsHashCodeArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? TypeName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public List<string>? Fields { get; init; }
        public bool? IncludeProperties { get; init; }
        public bool? ImplementIEquatable { get; init; }
        public bool? GenerateOperators { get; init; }
        public bool? ReplaceExisting { get; init; }
        public bool? UseHashCodeCombine { get; init; }
        public bool? CallSuper { get; init; }
        public bool? IncludeInheritedMembers { get; init; }
        public bool? Preview { get; init; }
    }
}
