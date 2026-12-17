using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Hierarchy;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for push_members_down operation.
/// </summary>
public sealed class PushMembersDownTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new push members down tool.
    /// </summary>
    public PushMembersDownTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "push_members_down";

    /// <inheritdoc />
    public string Description =>
        "Move members from a base type down onto its derived types. Without allFiles, give sourceFile, typeName and members; allFiles pushes every pushable member of each eligible base type onto all its direct derived types and excludes typeName, line, column, members and targetDerivedTypes.";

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
            typeName = Str("Base class or interface"),
            line = Line,
            column = Column,
            members = Strings("Members to move; an indexer is Item, this[] or this[int i]"),
            targetDerivedTypes = Strings("Derived types to push to; omitted = all direct ones"),
            leaveAbstract = Bool(false, "Keep abstract declarations on the base, add overrides below"),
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
                required = new[] { "solutionPath", "sourceFile", "typeName", "members" }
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
                        new { required = new[] { "members" } },
                        new { required = new[] { "targetDerivedTypes" } }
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

            var args = JsonSerializer.Deserialize<PushMembersDownArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
            {
                return ToolResult.Error("Failed to parse arguments");
            }

            using var context = await _workspaceProvider.CreateContextAsync(
                args.SolutionPath,
                cancellationToken);

            var operation = new PushMembersDownOperation(context);
            var @params = new PushMembersDownParams
            {
                SourceFile = args.SourceFile,
                AllFiles = args.AllFiles ?? false,
                TypeName = args.TypeName,
                Line = args.Line,
                Column = args.Column,
                Members = args.Members,
                TargetDerivedTypes = args.TargetDerivedTypes,
                LeaveAbstract = args.LeaveAbstract ?? false,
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

    private sealed class PushMembersDownArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public bool? AllFiles { get; init; }
        public string? TypeName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public List<string>? Members { get; init; }
        public List<string>? TargetDerivedTypes { get; init; }
        public bool? LeaveAbstract { get; init; }
        public bool? Preview { get; init; }
    }
}
