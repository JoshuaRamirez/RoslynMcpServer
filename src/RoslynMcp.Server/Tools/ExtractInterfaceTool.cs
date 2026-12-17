using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for extract_interface operation.
/// </summary>
public sealed class ExtractInterfaceTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new extract interface tool.
    /// </summary>
    public ExtractInterfaceTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "extract_interface";

    /// <inheritdoc />
    public string Description =>
        "Extract an interface from a type's public members, indexers included. Single-site needs sourceFile, typeName and interfaceName; line and column pick among same-named types. allFiles writes I{TypeName} to a sibling I{TypeName}.cs for every eligible non-static type and excludes typeName, line, column, interfaceName, members and targetFile.";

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
            typeName = Str("Type to extract from"),
            line = Line,
            column = Column,
            interfaceName = Str("New interface name"),
            members = Strings("Members to include, default all public instance; indexer: Item, this[] or this[int i]"),
            targetFile = Str("Absolute interface file path; wins over separateFile; omitted, same file"),
            separateFile = Bool(false, "Write {InterfaceName}.cs beside the source when targetFile is omitted"),
            addInterfaceToType = Bool(true, "Add the interface to the type's base list"),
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
                required = new[] { "solutionPath", "sourceFile", "typeName", "interfaceName" }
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
                required = new[] { "solutionPath", "allFiles" },
                not = new
                {
                    anyOf = new object[]
                    {
                        new { required = new[] { "typeName" } },
                        new { required = new[] { "line" } },
                        new { required = new[] { "column" } },
                        new { required = new[] { "interfaceName" } },
                        new { required = new[] { "members" } },
                        new { required = new[] { "targetFile" } }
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

            var args = JsonSerializer.Deserialize<ExtractInterfaceArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new ExtractInterfaceOperation(context);
            var @params = new ExtractInterfaceParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                TypeName = args.TypeName,
                Line = args.Line,
                Column = args.Column,
                InterfaceName = args.InterfaceName,
                Members = args.Members,
                TargetFile = args.TargetFile,
                SeparateFile = args.SeparateFile ?? false,
                AddInterfaceToType = args.AddInterfaceToType ?? true,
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

    private sealed class ExtractInterfaceArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? TypeName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public string? InterfaceName { get; init; }
        public List<string>? Members { get; init; }
        public string? TargetFile { get; init; }
        public bool? SeparateFile { get; init; }
        public bool? AddInterfaceToType { get; init; }
        public bool? Preview { get; init; }
    }
}
