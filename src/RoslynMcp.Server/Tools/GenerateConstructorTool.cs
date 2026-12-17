using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Generate;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for generate_constructor operation.
/// </summary>
public sealed class GenerateConstructorTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new generate constructor tool.
    /// </summary>
    public GenerateConstructorTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "generate_constructor";

    /// <inheritdoc />
    public string Description => "Generate a constructor that initializes a type's fields and/or properties. Without allFiles, sourceFile is required; allFiles generates one for every eligible type and excludes typeName, members, line and column.";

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
            typeName = Str("Type to add the constructor to"),
            line = Line,
            column = Column,
            members = Strings("Fields/properties to initialize; omitted = instance fields plus settable properties"),
            includeProperties = Bool(true, "Include settable instance properties"),
            includeInheritedMembers = Bool(false, "Also include accessible members declared on base types"),
            addNullChecks = Bool(false, "Null-check reference type parameters"),
            replaceExisting = Bool(false, "Replace a constructor with the same signature instead of failing"),
            visibility = new
            {
                type = "string",
                description = "public, private, protected, internal, protected internal or private protected; structs reject protected forms",
                @default = "public"
            },
            copyConstructor = Bool(false, "Generate a copy constructor taking one instance of the type"),
            classBaseCopy = Bool(false, "With copyConstructor, on a class also call the base copy constructor"),
            callBase = Bool(false, "On a class or record class, call a matching base(...); conflicts with copyConstructor"),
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

            var args = JsonSerializer.Deserialize<GenerateConstructorArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            // Create workspace context
            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            // Execute operation
            var operation = new GenerateConstructorOperation(context);
            var @params = new GenerateConstructorParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                TypeName = args.TypeName,
                Line = args.Line,
                Column = args.Column,
                Members = args.Members,
                IncludeProperties = args.IncludeProperties ?? true,
                IncludeInheritedMembers = args.IncludeInheritedMembers ?? false,
                AddNullChecks = args.AddNullChecks ?? false,
                ReplaceExisting = args.ReplaceExisting ?? false,
                Visibility = args.Visibility,
                CopyConstructor = args.CopyConstructor ?? false,
                ClassBaseCopy = args.ClassBaseCopy ?? false,
                CallBase = args.CallBase ?? false,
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

    private sealed class GenerateConstructorArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? TypeName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public List<string>? Members { get; init; }
        public bool? IncludeProperties { get; init; }
        public bool? IncludeInheritedMembers { get; init; }
        public bool? AddNullChecks { get; init; }
        public bool? ReplaceExisting { get; init; }
        public string? Visibility { get; init; }
        public bool? CopyConstructor { get; init; }
        public bool? ClassBaseCopy { get; init; }
        public bool? CallBase { get; init; }
        public bool? Preview { get; init; }
    }
}
