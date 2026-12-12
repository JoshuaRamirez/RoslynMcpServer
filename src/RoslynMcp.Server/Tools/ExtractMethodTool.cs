using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for extract_method operation.
/// </summary>
public sealed class ExtractMethodTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new extract method tool.
    /// </summary>
    public ExtractMethodTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "extract_method";

    /// <inheritdoc />
    public string Description =>
        "Extract a selection into a new method; parameters and return values are detected. Single-site needs sourceFile, the selection range and methodName. allFiles applies to every eligible run of 2+ statements (naming each method from its text) and excludes the range and methodName; sites that cannot honor visibility or makeStatic are skipped.";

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
            startLine = LineOf("selection start"),
            startColumn = ColumnOf("selection start"),
            endLine = LineOf("selection end"),
            endColumn = ColumnOf("selection end"),
            methodName = Str("New method name"),
            visibility = new
            {
                type = "string",
                description = "New method's visibility",
                @enum = new[] { "private", "internal", "protected", "public" },
                @default = "private"
            },
            makeStatic = BoolFilter("Force static; omitted, detected"),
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
                required = new[] { "solutionPath", "sourceFile", "startLine", "startColumn", "endLine", "endColumn", "methodName" }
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
                        new { required = new[] { "startLine" } },
                        new { required = new[] { "startColumn" } },
                        new { required = new[] { "endLine" } },
                        new { required = new[] { "endColumn" } },
                        new { required = new[] { "methodName" } }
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

            var args = JsonSerializer.Deserialize<ExtractMethodArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new ExtractMethodOperation(context);
            var @params = new ExtractMethodParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                StartLine = args.StartLine,
                StartColumn = args.StartColumn,
                EndLine = args.EndLine,
                EndColumn = args.EndColumn,
                MethodName = args.MethodName,
                Visibility = args.Visibility ?? "private",
                MakeStatic = args.MakeStatic,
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

    private sealed class ExtractMethodArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public int? StartLine { get; init; }
        public int? StartColumn { get; init; }
        public int? EndLine { get; init; }
        public int? EndColumn { get; init; }
        public string? MethodName { get; init; }
        public string? Visibility { get; init; }
        public bool? MakeStatic { get; init; }
        public bool? Preview { get; init; }
    }
}
