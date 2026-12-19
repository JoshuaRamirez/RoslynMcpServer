using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for find_callers query.
/// </summary>
public sealed class FindCallersTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new find callers tool.
    /// </summary>
    public FindCallersTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "find_callers";

    /// <inheritdoc />
    public string Description => "Find all callers of a C# method or symbol across the solution. Returns the calling symbol name, file location, and a code snippet for each call site. sourceFile locates the target symbol; optional callerFile restricts reported call sites to callers located in that file (applied before maxResults, so totalCount/truncated reflect the filtered set). Optional projectPath (absolute .csproj path of a project in the loaded solution) restricts reported call sites to documents in that project, applied before maxResults. Optional namespaceFilter restricts reported call sites to those whose containing namespace (the code enclosing each call site, not the target symbol) equals it or is nested inside it (ordinal; e.g. App.Services matches App.Services.Orders, not App.ServicesExtra; same matching as search_symbols / find_implementations / find_references namespaceFilter), combined with the other filters and applied before maxResults. Optional accessibilityFilter (public, internal, protected, private, protected internal, or private protected; case-insensitive; same values as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy accessibilityFilter) keeps only call sites whose calling symbol's DeclaredAccessibility equals it exactly (implicit defaults count: a class member with no modifier is private), combined with the other filters and applied before maxResults. Optional nameFilter (ordinal, case-insensitive substring; surrounding whitespace trimmed; same matching as get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy / find_references nameFilter) keeps only call sites whose calling symbol (the same CallingSymbol accessibilityFilter judges) has a simple name containing it, combined with the other filters and applied before maxResults. Optional kindFilter (a single kind name such as Method, Property, Field, Event, Constant; case-insensitive; same values and InvalidSymbolKind error as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy kindFilter) keeps only call sites whose calling symbol (the same CallingSymbol accessibilityFilter / nameFilter judge) has that kind (methods, constructors, and lambdas are Method; a property accessor body is Property; an auto-property initializer is Property, not its synthesized backing field; a field-like event initializer is Event; a field initializer is Field), combined with the other filters and applied before maxResults. Optional staticFilter (boolean) keeps only call sites whose calling symbol (the same CallingSymbol accessibilityFilter / nameFilter / kindFilter judge) is static when true (ISymbol.IsStatic: static methods, static constructors, operators, static property bodies, static field and const initializers) or instance when false (instance methods, constructors, property bodies, and field initializers); same IsStatic test as get_symbol_info / get_document_outline / search_symbols / find_implementations staticFilter, but find_callers can judge callers those tools never list (local functions, indexers, event accessors, and <Main>$ appear in none of them; finalizers never appear in get_document_outline); the target symbol's own staticness is irrelevant. Unlike find_references / get_diagnostics staticFilter, which also judge an enclosing site but look local functions through to the declaring member and never match top-level statements, find_callers judges a local function as its own calling symbol and counts top-level statements (<Main>$) as static. Edge callers: a non-static local function (even inside a static method) is its own calling symbol and counts as instance, while a static local function counts as static; lambdas, including static lambdas, are reported as and judged on the enclosing member; a finalizer is reported as Finalize and counts as instance; an indexer is reported as this[] and judged on the indexer; a call in a custom event accessor (add / remove) is reported as the event and judged on it; an auto-property initializer is reported as the property and judged on it (static for a static property); a field-like event initializer is reported as the event; members of a nested type are judged on their own staticness, not the containing type's; a const initializer that references another const is judged on the referencing const (static); top-level statements are reported as the synthesized entry point <Main>$, which is static. Combined with the other filters and applied before maxResults so totalCount/truncated reflect the filtered set; a non-boolean value is rejected with INTERNAL_ERROR. summary returns per-file counts (files, fileCount) instead of rows without reading snippets, and ignores maxResults.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath", "sourceFile" },
        properties = new
        {
            solutionPath = new
            {
                type = "string",
                description = "Absolute path to the .sln or .csproj file"
            },
            sourceFile = new
            {
                type = "string",
                description = "Absolute path to the source file containing the symbol"
            },
            symbolName = new
            {
                type = "string",
                description = "Name of the symbol to find callers for"
            },
            line = new
            {
                type = "integer",
                description = "1-based line number for position-based resolution",
                minimum = 1
            },
            column = new
            {
                type = "integer",
                description = "1-based column number for position-based resolution",
                minimum = 1
            },
            maxResults = new
            {
                type = "integer",
                description = "Maximum number of callers to return",
                minimum = 1
            },
            callerFile = new
            {
                type = "string",
                description = "Absolute path to a .cs file to restrict reported call sites to callers located in that file (optional; omit for the whole solution)"
            },
            projectPath = new
            {
                type = "string",
                description = "Absolute path to a .csproj in the loaded solution to restrict reported call sites to those whose document belongs to that project (optional; omit for the whole solution). Every target framework of a multi-targeted project is included; combined with callerFile and applied before maxResults so totalCount/truncated reflect the project-scoped set; sourceFile may be in another project; a relative or non-.csproj path is rejected and a path matching no project in the workspace returns a source-not-in-workspace error"
            },
            namespaceFilter = new
            {
                type = "string",
                description = "Namespace to restrict reported call sites to (optional; omit for all namespaces). Keeps call sites whose call site (the member, type, or namespace declaration enclosing the location; not the target symbol's namespace) lives in a namespace that equals it or is nested inside it, e.g. App.Services matches App.Services.Orders but not App.ServicesExtra; ordinal (case-sensitive); surrounding whitespace trimmed; a leading global:: is accepted and a bare global:: filters nothing; global-namespace sites never match a named filter. Same matching as search_symbols / find_implementations / find_references namespaceFilter; combined with callerFile/projectPath/accessibilityFilter/nameFilter/kindFilter and applied before maxResults so totalCount/truncated reflect the filtered set"
            },
            accessibilityFilter = new
            {
                type = "string",
                description = "Declared accessibility to restrict reported call sites to (optional; omit for all accessibilities): public, internal, protected, private, protected internal, or private protected (case-insensitive; surrounding whitespace trimmed and inner whitespace runs collapsed; internal protected / protected private also accepted). Keeps call sites whose calling symbol's DeclaredAccessibility equals it exactly (implicit defaults count: a class member with no modifier is private; protected internal is not matched by protected or internal). Same values and InvalidVisibility error as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy accessibilityFilter; combined with callerFile/projectPath/namespaceFilter/nameFilter/kindFilter and applied before maxResults so totalCount/truncated reflect the filtered set"
            },
            nameFilter = new
            {
                type = "string",
                description = "Name substring to restrict reported call sites to (optional; omit, empty, or whitespace for all names). Keeps call sites whose calling symbol (the same CallingSymbol accessibilityFilter judges) has a simple name containing it (ordinal, case-insensitive; surrounding whitespace trimmed; inner whitespace not collapsed), e.g. Handle for callers named HandleOrder or OrderHandler. The matched name is exactly the reported callerName (both use the calling symbol's ISymbol.Name); a call inside a property accessor body reports the property itself, so it matches as the property name (e.g. Total, not get_Total). Same matching as get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy / find_references nameFilter; combined with callerFile/projectPath/namespaceFilter/accessibilityFilter/kindFilter and applied before maxResults so totalCount/truncated reflect the filtered set; no match returns an empty success"
            },
            kindFilter = new
            {
                type = "string",
                description = "Symbol kind to restrict reported call sites to (optional; omit for all kinds): Class, Struct, Interface, Enum, Record, Delegate, Method, Property, Field, Event, Constant, Local, Parameter, Namespace (a single kind name; case-insensitive; surrounding whitespace trimmed; numeric or comma-combined values are rejected with InvalidSymbolKind). Keeps call sites whose calling symbol (the same CallingSymbol accessibilityFilter / nameFilter judge) has that kind: methods, constructors, operators, local functions, and lambdas are Method; a call inside a property accessor body is reported as the property itself, so it is Property; an auto-property initializer is Property, not its synthesized backing field; a field-like event initializer is Event; a field initializer is Field (Constant for a const), e.g. Property for the properties that call the target. Same values and parsing as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy kindFilter; combined with callerFile/projectPath/namespaceFilter/accessibilityFilter/nameFilter and applied before maxResults so totalCount/truncated reflect the filtered set; a kind no calling symbol has returns an empty success"
            },
            staticFilter = new
            {
                type = "boolean",
                description = "Keep only call sites whose calling symbol (the same CallingSymbol accessibilityFilter / nameFilter / kindFilter judge) is static when true (ISymbol.IsStatic: static methods, static constructors, operators, static properties — a call inside a property accessor body is reported as the property itself — and static field and const initializers, which Roslyn reports as static) or instance when false (instance methods, instance constructors, instance properties, and instance field initializers) (optional; omit = no static filter). Same IsStatic test as get_symbol_info / get_document_outline / search_symbols / find_implementations staticFilter, but find_callers can judge callers those tools never list (local functions, indexers, event accessors, and <Main>$ appear in none of them; finalizers never appear in get_document_outline); the target symbol's own staticness is irrelevant. Unlike find_references / get_diagnostics staticFilter, which also judge an enclosing site but look local functions through to the declaring member and never match top-level statements, find_callers judges a local function as its own calling symbol and counts top-level statements (<Main>$) as static. Edge callers: a non-static local function (even inside a static method) is its own calling symbol and counts as instance, while a static local function counts as static; lambdas, including static lambdas, are reported as and judged on the enclosing member; a finalizer is reported as Finalize and counts as instance; an indexer is reported as this[] and judged on the indexer; a call in a custom event accessor (add / remove) is reported as the event and judged on it; an auto-property initializer is reported as the property and judged on it (static for a static property); a field-like event initializer is reported as the event; members of a nested type are judged on their own staticness, not the containing type's; a const initializer that references another const is judged on the referencing const (static); top-level statements are reported as the synthesized entry point <Main>$, which is static. Combined with callerFile/projectPath/namespaceFilter/accessibilityFilter/nameFilter/kindFilter and applied before maxResults so totalCount/truncated reflect the filtered set; no match → empty callers, totalCount = 0, truncated = false. A non-boolean value (e.g. 'yes', the string 'true', or 1) is rejected with INTERNAL_ERROR."
            },
            summary = new
            {
                type = "boolean",
                @default = false,
                description = "Counts per file over all matches, no rows or snippets; maxResults does not apply"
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
                return ToolResult.Error("Arguments required");

            var args = JsonSerializer.Deserialize<FindCallersArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new FindCallersOperation(context);
            var @params = new FindCallersParams
            {
                SourceFile = args.SourceFile,
                SymbolName = args.SymbolName,
                Line = args.Line,
                Column = args.Column,
                MaxResults = args.MaxResults,
                CallerFile = args.CallerFile,
                ProjectPath = args.ProjectPath,
                NamespaceFilter = args.NamespaceFilter,
                AccessibilityFilter = args.AccessibilityFilter,
                NameFilter = args.NameFilter,
                KindFilter = args.KindFilter,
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

    private sealed class FindCallersArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public string? SymbolName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public int? MaxResults { get; init; }
        public string? CallerFile { get; init; }
        public string? ProjectPath { get; init; }
        public string? NamespaceFilter { get; init; }
        public string? AccessibilityFilter { get; init; }
        public string? NameFilter { get; init; }
        public string? KindFilter { get; init; }
        public bool? StaticFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
