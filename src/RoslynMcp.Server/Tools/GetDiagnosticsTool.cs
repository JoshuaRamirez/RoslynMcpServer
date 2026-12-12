using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for get_diagnostics query.
/// </summary>
public sealed class GetDiagnosticsTool : IToolHandler
{
    /// <summary>
    /// Cap applied when the caller omits maxResults. A whole-solution call on a solution whose
    /// references failed to load can match tens of thousands of errors; uncapped, that one response
    /// passed 16 MB and the client dropped the server (2026-12-07).
    /// </summary>
    public const int DefaultMaxResults = 500;

    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new get diagnostics tool.
    /// </summary>
    public GetDiagnosticsTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "get_diagnostics";

    /// <inheritdoc />
    public string Description => "Compiler diagnostics for the solution, one project or one file. The site filters (namespace, accessibility, kind, name, static) judge each diagnostic's site: the member it is attached to, else the enclosing member or type, looking through lambdas and local functions; namespace-level diagnostics and those with no source location never match them. All filters combine with AND and apply before maxResults; when truncated, note gives the next offset. summary returns per-ID counts instead of rows.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath" },
        properties = new
        {
            solutionPath = SolutionPath,
            sourceFile = Str("Absolute .cs path; only diagnostics in it"),
            severityFilter = new
            {
                type = "string",
                description = "Minimum severity: Error, Warning, Info, Hidden or All",
                @default = "Warning"
            },
            maxResults = new { type = "integer", minimum = 1, description = "Cap on returned diagnostics (omit = 500)" },
            offset = new { type = "integer", minimum = 0, description = "Zero-based index of the first diagnostic, for paging" },
            diagnosticIds = Strings("Only these IDs, e.g. CS0168 (case-insensitive)"),
            excludeDiagnosticIds = Strings("Drop these IDs; wins over diagnosticIds"),
            projectPath = ProjectPath,
            namespaceFilter = NamespaceFilter,
            accessibilityFilter = AccessibilityFilter,
            messageFilter = Str("Only diagnostics whose message contains this (case-insensitive)"),
            kindFilter = KindFilter,
            nameFilter = NameFilter,
            staticFilter = StaticFilter,
            summary = Bool(false, "Return counts per ID and severity over all matches, no rows; offset and maxResults do not apply")
        },
        additionalProperties = false
    };

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            if (arguments == null)
                return ToolResult.Error("Arguments required");

            var args = JsonSerializer.Deserialize<GetDiagnosticsArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new GetDiagnosticsOperation(context);
            var @params = new GetDiagnosticsParams
            {
                SourceFile = args.SourceFile,
                SeverityFilter = args.SeverityFilter,
                MaxResults = args.MaxResults ?? DefaultMaxResults,
                Offset = args.Offset,
                DiagnosticIds = args.DiagnosticIds,
                ExcludeDiagnosticIds = args.ExcludeDiagnosticIds,
                ProjectPath = args.ProjectPath,
                NamespaceFilter = args.NamespaceFilter,
                AccessibilityFilter = args.AccessibilityFilter,
                MessageFilter = args.MessageFilter,
                KindFilter = args.KindFilter,
                NameFilter = args.NameFilter,
                StaticFilter = args.StaticFilter,
                Summary = args.Summary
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

    private sealed class GetDiagnosticsArgs
    {
        public string SolutionPath { get; init; } = "";
        public string? SourceFile { get; init; }
        public string? SeverityFilter { get; init; }
        public int? MaxResults { get; init; }
        public int? Offset { get; init; }
        public List<string>? DiagnosticIds { get; init; }
        public List<string>? ExcludeDiagnosticIds { get; init; }
        public string? ProjectPath { get; init; }
        public string? NamespaceFilter { get; init; }
        public string? AccessibilityFilter { get; init; }
        public string? MessageFilter { get; init; }
        public string? KindFilter { get; init; }
        public string? NameFilter { get; init; }
        public bool? StaticFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
