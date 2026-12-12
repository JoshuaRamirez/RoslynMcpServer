using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Rename;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for rename_namespace operation.
/// </summary>
public sealed class RenameNamespaceTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new rename-namespace tool.
    /// </summary>
    public RenameNamespaceTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "rename_namespace";

    /// <inheritdoc />
    public string Description =>
        "Rename a C# namespace: declarations, usings and qualified references. Single-site needs sourceFile and namespaceName; line with column picks the smallest namespace covering that column. allFiles applies to every eligible top-level namespace declaration and excludes namespaceName, line and column. renameInComments and renameInStrings apply only to last-segment renames.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "newName" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = SourceFileOrAll,
            allFiles = AllFiles,
            namespaceName = Str("Current namespace, simple or fully qualified"),
            newName = Str("New namespace, simple or fully qualified"),
            line = Line,
            column = Column,
            updateFolders = Bool(false, "Also move folders whose path matches the old namespace"),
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
                required = new[] { "solutionPath", "sourceFile", "namespaceName", "newName" }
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
                required = new[] { "solutionPath", "allFiles", "newName" },
                not = new
                {
                    anyOf = new object[]
                    {
                        new { required = new[] { "namespaceName" } },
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

            var args = JsonSerializer.Deserialize<RenameNamespaceArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new RenameNamespaceOperation(context);
            var @params = new RenameNamespaceParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                NamespaceName = args.NamespaceName,
                NewName = args.NewName,
                Line = args.Line,
                Column = args.Column,
                UpdateFolders = args.UpdateFolders ?? false,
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

    private sealed class RenameNamespaceArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? NamespaceName { get; init; }
        public string NewName { get; init; } = "";
        public int? Line { get; init; }
        public int? Column { get; init; }
        public bool? UpdateFolders { get; init; }
        public bool? RenameInComments { get; init; }
        public bool? RenameInStrings { get; init; }
        public bool? Preview { get; init; }
    }
}
