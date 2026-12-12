using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for rename_symbol operation.
/// </summary>
public sealed class RenameSymbolTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new rename symbol tool.
    /// </summary>
    public RenameSymbolTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "rename_symbol";

    /// <inheritdoc />
    public string Description =>
        "Rename a C# symbol and update every reference in the solution. Single-site needs sourceFile. allFiles applies to every eligible declaration named symbolName and excludes line and column.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "symbolName", "newName" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = SourceFileOrAll,
            allFiles = AllFiles,
            symbolName = Str("Current name"),
            newName = Str("New name"),
            line = Line,
            column = Column,
            renameOverloads = Bool(false, "Rename all overloads of a method"),
            renameImplementations = Bool(true, "Rename interface implementations"),
            renameFile = Bool(true, "Rename a type's file when it matches the type name"),
            renameInComments = Bool(false, "Also rename matching text in comments"),
            renameInStrings = Bool(false, "Also rename matching text in string literals"),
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
                required = new[] { "solutionPath", "sourceFile", "symbolName", "newName" }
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
                required = new[] { "solutionPath", "allFiles", "symbolName", "newName" },
                not = new
                {
                    anyOf = new object[]
                    {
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

            var args = JsonSerializer.Deserialize<RenameSymbolArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new RenameSymbolOperation(context);
            var @params = new RenameSymbolParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                SymbolName = args.SymbolName,
                NewName = args.NewName,
                Line = args.Line,
                Column = args.Column,
                RenameOverloads = args.RenameOverloads ?? false,
                RenameImplementations = args.RenameImplementations ?? true,
                RenameFile = args.RenameFile ?? true,
                RenameInComments = args.RenameInComments ?? false,
                RenameInStrings = args.RenameInStrings ?? false,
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

    private sealed class RenameSymbolArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string SymbolName { get; init; } = "";
        public string NewName { get; init; } = "";
        public int? Line { get; init; }
        public int? Column { get; init; }
        public bool? RenameOverloads { get; init; }
        public bool? RenameImplementations { get; init; }
        public bool? RenameFile { get; init; }
        public bool? RenameInComments { get; init; }
        public bool? RenameInStrings { get; init; }
        public bool? Preview { get; init; }
    }
}
