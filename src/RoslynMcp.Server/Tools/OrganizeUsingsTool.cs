using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Organize;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for organize_usings: add missing, remove unused and sort using directives in one call.
/// </summary>
public sealed class OrganizeUsingsTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    /// <summary>
    /// Creates a new organize usings tool.
    /// </summary>
    public OrganizeUsingsTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
    }

    /// <inheritdoc />
    public string Name => "organize_usings";

    /// <inheritdoc />
    public string Description => "Organize using directives: add missing, remove unused, then sort (each step on by default). In preview, each step is computed against the current file.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = Str("Absolute .cs path; required unless allFiles"),
            allFiles = new { type = "boolean", @default = false, description = "Every C# file (or only sourceFile if given)" },
            add = Bool(true, "Add usings for unbound type names"),
            removeUnused = Bool(true, "Remove unused usings"),
            sort = Bool(true, "Sort usings"),
            systemFirst = Bool(true, "Sort System.* first"),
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

            var args = JsonSerializer.Deserialize<OrganizeUsingsArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var allFiles = args.AllFiles ?? false;
            var preview = args.Preview ?? false;
            var steps = new List<RefactoringResult>();

            if (args.Add ?? true)
            {
                steps.Add(await new AddMissingUsingsOperation(context).ExecuteAsync(
                    new AddMissingUsingsParams { SourceFile = args.SourceFile, AllFiles = allFiles, Preview = preview },
                    cancellationToken));
            }

            if (args.RemoveUnused ?? true)
            {
                steps.Add(await new RemoveUnusedUsingsOperation(context).ExecuteAsync(
                    new RemoveUnusedUsingsParams { SourceFile = args.SourceFile, AllFiles = allFiles, Preview = preview },
                    cancellationToken));
            }

            if (args.Sort ?? true)
            {
                steps.Add(await new SortUsingsOperation(context).ExecuteAsync(
                    new SortUsingsParams { SourceFile = args.SourceFile, AllFiles = allFiles, SystemFirst = args.SystemFirst ?? true, Preview = preview },
                    cancellationToken));
            }

            if (steps.Count == 0)
            {
                return ToolResult.Error(JsonSerializer.Serialize(new
                {
                    success = false,
                    error = new { code = "INVALID_PARAMETER", message = "Enable at least one of add, removeUnused, sort." }
                }, _jsonOptions));
            }

            var failed = steps.FirstOrDefault(s => !s.Success);
            if (failed != null)
            {
                var failedJson = JsonSerializer.Serialize(failed, _jsonOptions);
                return ToolResult.Error(failedJson);
            }

            var result = new
            {
                success = true,
                preview,
                usingDirectivesAdded = steps.Sum(s => s.UsingDirectivesAdded),
                usingDirectivesRemoved = steps.Sum(s => s.UsingDirectivesRemoved),
                changes = new
                {
                    filesModified = Distinct(steps.SelectMany(s => s.Changes?.FilesModified ?? [])),
                    filesCreated = Distinct(steps.SelectMany(s => s.Changes?.FilesCreated ?? [])),
                    filesDeleted = Distinct(steps.SelectMany(s => s.Changes?.FilesDeleted ?? []))
                },
                pendingChanges = preview ? steps.SelectMany(s => s.PendingChanges ?? []).ToList() : null,
                executionTimeMs = steps.Sum(s => s.ExecutionTimeMs)
            };

            return ToolResult.Success(JsonSerializer.Serialize(result, _jsonOptions));
        }
        catch (RefactoringException ex)
        {
            var error = ex.ToError();
            return ToolResult.Error(JsonSerializer.Serialize(new { success = false, error }, _jsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(JsonSerializer.Serialize(new
            {
                success = false,
                error = new { code = "INTERNAL_ERROR", message = ex.Message }
            }, _jsonOptions));
        }
    }

    private static List<string> Distinct(IEnumerable<string> files) => files.Distinct(StringComparer.Ordinal).ToList();

    private sealed class OrganizeUsingsArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public bool? Add { get; init; }
        public bool? RemoveUnused { get; init; }
        public bool? Sort { get; init; }
        public bool? SystemFirst { get; init; }
        public bool? Preview { get; init; }
    }
}
