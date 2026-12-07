using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;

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
    public string Description => "Get compiler diagnostics (errors, warnings) for the solution or a specific file. Useful for checking compilation status before or after refactoring. Optional diagnosticIds restricts results to the given IDs (e.g. CS0168; case-insensitive; omit = all IDs). Optional excludeDiagnosticIds drops the given IDs (e.g. CS1591; case-insensitive; wins over diagnosticIds on overlap; omit = exclude none). Optional projectPath restricts results to one project of the solution (absolute .csproj path; omit = whole solution). Optional namespaceFilter restricts results to diagnostics whose diagnostic site — the member / type / namespace declaration enclosing the diagnostic location — lives in a namespace that equals it or is nested inside it (ordinal; e.g. App.Services matches App.Services.Orders, not App.ServicesExtra; same matching as find_references / find_callers namespaceFilter; global-namespace sites and diagnostics with no source location never match), combined with the other filters and applied before maxResults. Optional accessibilityFilter (public, internal, protected, private, protected internal, or private protected; case-insensitive; same values as search_symbols / find_references accessibilityFilter) keeps only diagnostics whose diagnostic site's DeclaredAccessibility equals it exactly (implicit defaults count: a class member with no modifier is private; declaration-attached diagnostics such as CS0169 resolve to the declared member; lambdas / local functions looked through to declaring member; namespace-level sites and diagnostics with no source location never match), combined with the other filters and applied before maxResults. Optional messageFilter keeps only diagnostics whose message contains it (ordinal, case-insensitive substring; surrounding whitespace trimmed; same matching as get_document_outline / find_references nameFilter; diagnostics with no source location are included when their message matches; omit, empty, or whitespace = no message filter), combined with the other filters and applied before maxResults. Optional kindFilter (a single SymbolKind name such as Method, Field, Property, Class; case-insensitive; same values and parsing as search_symbols / find_references / find_callers kindFilter) keeps only diagnostics whose diagnostic site — the same site accessibilityFilter / namespaceFilter resolve (declaration-attached members such as CS0169 on a field; otherwise the enclosing member / type, with lambdas / local functions looked through to the declaring member; methods / constructors / accessors → Method; fields → Field or Constant; namespace-level sites and diagnostics with no source location never match) — has that kind via SymbolKindMapper, combined with the other filters and applied before maxResults (invalid → InvalidSymbolKind; omit / blank = no kind filter; no match → empty success). Optional nameFilter (ordinal, case-insensitive substring; surrounding whitespace trimmed; same matching as find_references / find_callers nameFilter) keeps only diagnostics whose diagnostic site — the same site accessibilityFilter / kindFilter judge — has a simple name (Roslyn ISymbol.Name: accessors get_X / set_X, constructors .ctor) containing it, e.g. Handle for diagnostics inside HandleOrder; namespace-level sites and diagnostics with no source location never match; combined with the other filters and applied before maxResults (omit / blank = no name filter; no match → empty success). A diagnostic inside a delegate's synthesized Invoke / BeginInvoke / EndInvoke / .ctor site resolves to the delegate itself, so nameFilter matches the delegate's name and filters like Invoke or .ctor never match such a site. Matching is a plain ordinal, case-insensitive Contains, so wildcards such as * and ? are not supported and are matched literally. Optional staticFilter (boolean) keeps only diagnostics whose diagnostic site — the same site accessibilityFilter / kindFilter / nameFilter judge — is static when true (ISymbol.IsStatic: static methods, static constructors, operators, static properties / events and their accessors, static and const fields — Roslyn reports const as static — static classes, and members of a static class) or instance when false (optional; omit = no static filter). Edge rules: unlike find_references, a declaration-attached diagnostic is judged on the member or type it is attached to, not the containing type — a member's return or parameter type (public static MissingType Make()), an attribute on a member ([Missing] public static void M()) or on a type ([Missing] static class Util), and a field, const, or auto-property initializer (static int S = Missing;, static int P { get; } = Missing;) follow that member's or type's own staticness, as does the body of an expression-bodied property (static int P => Missing;, judged on its static getter); likewise unlike find_references, a top-level type's base list (class B1 : MissingBase is kept by false) and its type-parameter constraints are judged on the type (find_references treats both as namespace-level and never matches them), a method's type-parameter constraints are judged on the method, and doc-comment diagnostics (CS1574 unresolved cref, CS1591 missing XML comment) are judged on the documented member or type (find_references judges a member's cref on the containing type); lambdas and local functions, including static lambdas, static local functions, and a non-static local function inside a static method, are looked through to the declaring member and judged on its staticness (unlike find_callers, which judges a local function as its own calling symbol); a finalizer, an indexer (C# has no static indexers), and a delegate type (including a diagnostic in its signature or synthesized Invoke / BeginInvoke / EndInvoke / .ctor) are instance; a custom event accessor follows the event; an extension method and a static interface member are static, a default interface member is instance; members of a nested type are judged on their own staticness, not the containing type's, so instance members of a class nested in a static class are kept by false; records, record structs, and structs are judged like classes. Parser / missing-token errors are judged on the declaration containing the missing token (CS1002 on the } of static void M() { int x = 1 } is kept by true). Enum members are static: a diagnostic on an enum member or its initializer (e.g. CS1591 on E.A, or B = Missing) is kept by true, while one on the enum type itself is kept by false. Explicit implementations of instance interface members are instance, while an explicit implementation of a static abstract / static virtual member is static, as are static abstract / static virtual interface members themselves. Class and record primary-constructor parameters (and a primary constructor's base-type arguments) follow the instance constructor / type, so they are kept by false; a : this(Missing) initializer follows its constructor; default parameter values follow their member; field-like event initializers follow the event. A #warning / #error directive between members of a type is judged on that type, and one inside a member body on that member. Namespace-level sites — unused usings, [assembly: X] attributes, #warning / #error directives between namespace-level declarations (outside any type), and top-level statements, including a static lambda or static local function declared at top level (enclosed by the synthesized <Main>$, which find_callers counts as static) — never match either value, and diagnostics with no source location (e.g. CS5001) never match either value, so true and false together return every in-source, non-namespace-level diagnostic exactly once. Same ISymbol.IsStatic test as get_symbol_info / get_document_outline / search_symbols / find_callers / find_references / find_implementations staticFilter; combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/namespaceFilter/accessibilityFilter/messageFilter/kindFilter/nameFilter (a diagnostic must satisfy all that are set) and applied before maxResults so totalCount/truncated reflect the filtered set; no match → empty diagnostics, totalCount = 0, truncated = false. A non-boolean value (e.g. 'yes', the string 'true', or 1) is rejected with INTERNAL_ERROR. Optional maxResults caps the returned list (omit = 500, so a whole-solution call on a broken build cannot flood the client); optional offset pages through the rest. When the list is cut, truncated is true and note says how many more there are and which offset comes next.";

    /// <inheritdoc />
    public object InputSchema => new
    {
        type = "object",
        required = new[] { "solutionPath" },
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
                description = "Absolute path to a .cs file to restrict diagnostics to (optional)"
            },
            severityFilter = new
            {
                type = "string",
                description = "Minimum severity: Error, Warning (default), Info, Hidden, or All",
                @default = "Warning"
            },
            maxResults = new
            {
                type = "integer",
                description = "Maximum number of diagnostics to return (optional; omit = 500). When more match, truncated is true and note says how many more and the offset of the next page.",
                minimum = 1
            },
            offset = new
            {
                type = "integer",
                description = "Zero-based index of the first matching diagnostic to return, for paging with maxResults (optional; omit = 0). Applied after every filter.",
                minimum = 0
            },
            diagnosticIds = new
            {
                type = "array",
                items = new { type = "string" },
                description = "Diagnostic IDs to restrict results to, e.g. [\"CS0168\", \"CS8019\"] (optional; case-insensitive; omit or empty = all IDs). Applied before maxResults."
            },
            excludeDiagnosticIds = new
            {
                type = "array",
                items = new { type = "string" },
                description = "Diagnostic IDs to drop from results, e.g. [\"CS1591\", \"CS8019\"] (optional; case-insensitive; omit or empty = exclude none). Exclusion wins when an ID is also in diagnosticIds. Applied before maxResults."
            },
            projectPath = new
            {
                type = "string",
                description = "Absolute path to a .csproj in the loaded solution to restrict diagnostics to (optional; omit = whole solution). Only that project is compiled and scanned (all target frameworks of a multi-targeted project). Combined with sourceFile and the ID / severity filters, applied before maxResults. A path matching no project → SourceNotInWorkspace."
            },
            namespaceFilter = new
            {
                type = "string",
                description = "Namespace to restrict diagnostics to (optional; omit for all namespaces). Keeps diagnostics whose diagnostic site — the member, type, or namespace declaration enclosing the diagnostic location — lives in a namespace that equals it or is nested inside it, e.g. App.Services matches App.Services.Orders but not App.ServicesExtra; ordinal (case-sensitive); surrounding whitespace trimmed; a leading global:: is accepted and a bare global:: filters nothing; global-namespace sites and diagnostics with no source location never match a named filter. Same matching as find_references / find_callers / search_symbols namespaceFilter; combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/accessibilityFilter/messageFilter/kindFilter/nameFilter/staticFilter and applied before maxResults so totalCount/truncated reflect the filtered set"
            },
            accessibilityFilter = new
            {
                type = "string",
                description = "Declared accessibility to restrict diagnostics to (optional; omit for all accessibilities): public, internal, protected, private, protected internal, or private protected (case-insensitive; same values as search_symbols / find_references accessibilityFilter; whitespace trimmed/collapsed; internal protected / protected private also accepted). Keeps diagnostics whose diagnostic site — the nearest declared member at a declaration-attached location (e.g. CS0169 on a field), otherwise the member / type enclosing the location (lambdas and local functions looked through to their declaring member; namespace-level sites never match) — has a DeclaredAccessibility equal to it exactly (implicit defaults count: a class member with no modifier is private; protected internal is not matched by protected or internal). Diagnostics with no source location never match. Combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/namespaceFilter/messageFilter/kindFilter/nameFilter/staticFilter and applied before maxResults so totalCount/truncated reflect the filtered set; invalid value → InvalidVisibility"
            },
            messageFilter = new
            {
                type = "string",
                description = "Keep only diagnostics whose message contains this value (optional; ordinal, case-insensitive substring on the same text returned in each diagnostic's message; surrounding whitespace trimmed). Same matching as get_document_outline / find_references nameFilter. Diagnostics with no source location are kept when their message matches. Combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/namespaceFilter/accessibilityFilter/kindFilter/nameFilter/staticFilter (a diagnostic must satisfy all that are set) and applied before maxResults so totalCount/truncated reflect the filtered set; omit, empty, or whitespace = no message filter"
            },
            kindFilter = new
            {
                type = "string",
                description = "Symbol kind to restrict diagnostics to (optional; omit for all kinds): a single SymbolKind name — Class, Struct, Interface, Enum, Record, Delegate, Method, Property, Field, Event, Constant, Local, Parameter, Namespace (case-insensitive; same values and parsing as search_symbols / find_references / find_callers kindFilter; whitespace trimmed; numeric / comma-combined values rejected). Keeps diagnostics whose diagnostic site — the nearest declared member at a declaration-attached location (e.g. CS0169 on a field), otherwise the member / type enclosing the location (lambdas and local functions looked through to their declaring member; methods / constructors / accessors → Method, including an expression-bodied property / indexer body such as int P => Missing (its getter); fields → Field or Constant; property declarations → Property; namespace-level sites never match, including Namespace) — has that kind via SymbolKindMapper. Diagnostics with no source location never match. Combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/namespaceFilter/accessibilityFilter/messageFilter/nameFilter/staticFilter (a diagnostic must satisfy all that are set) and applied before maxResults so totalCount/truncated reflect the filtered set; invalid value → InvalidSymbolKind; no match → empty success"
            },
            nameFilter = new
            {
                type = "string",
                description = "Name substring to restrict diagnostics to (optional; omit, empty, or whitespace for all names). Keeps diagnostics whose diagnostic site — the same site accessibilityFilter / kindFilter judge: the nearest declared member at a declaration-attached location (e.g. CS0169 on a field), otherwise the member / type enclosing the location (lambdas and local functions looked through to their declaring member) — has a simple name containing it (ordinal, case-insensitive; surrounding whitespace trimmed; inner whitespace not collapsed), e.g. Handle for diagnostics inside HandleOrder or OrderHandler. The name is Roslyn's ISymbol.Name, so accessors read get_X/set_X (including an expression-bodied property's implicit getter) and constructors .ctor. Namespace-level sites (unused usings, top-level statements) and diagnostics with no source location never match. Same matching as find_references / find_callers / get_document_outline nameFilter; combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/namespaceFilter/accessibilityFilter/messageFilter/kindFilter/staticFilter (a diagnostic must satisfy all that are set) and applied before maxResults so totalCount/truncated reflect the filtered set; no match → empty success. A diagnostic inside a delegate's synthesized Invoke / BeginInvoke / EndInvoke / .ctor site resolves to the delegate itself, so nameFilter matches the delegate's name and filters like Invoke or .ctor never match such a site. Matching is a plain ordinal, case-insensitive Contains, so wildcards such as * and ? are not supported and are matched literally."
            },
            staticFilter = new
            {
                type = "boolean",
                description = "Keep only diagnostics whose diagnostic site (the same declaring site symbol accessibilityFilter / kindFilter / nameFilter judge: the nearest declared member at a declaration-attached location, otherwise the member / type enclosing the location) is static when true (ISymbol.IsStatic: static methods, static constructors, operators, static properties / events and their accessors, static and const fields — Roslyn reports const as static — static classes, and members of a static class) or instance when false (optional; omit = no static filter). Edge rules: unlike find_references, a declaration-attached diagnostic is judged on the member or type it is attached to, not the containing type — a member's return or parameter type (public static MissingType Make()), an attribute on a member ([Missing] public static void M()) or on a type ([Missing] static class Util), and a field, const, or auto-property initializer (static int S = Missing;, static int P { get; } = Missing;) follow that member's or type's own staticness, as does the body of an expression-bodied property (static int P => Missing;, judged on its static getter); likewise unlike find_references, a top-level type's base list (class B1 : MissingBase is kept by false) and its type-parameter constraints are judged on the type (find_references treats both as namespace-level and never matches them), a method's type-parameter constraints are judged on the method, and doc-comment diagnostics (CS1574 unresolved cref, CS1591 missing XML comment) are judged on the documented member or type (find_references judges a member's cref on the containing type); lambdas and local functions, including static lambdas, static local functions, and a non-static local function inside a static method, are looked through to the declaring member and judged on its staticness (unlike find_callers, which judges a local function as its own calling symbol); a finalizer, an indexer (C# has no static indexers), and a delegate type (including a diagnostic in its signature or synthesized Invoke / BeginInvoke / EndInvoke / .ctor) are instance; a custom event accessor follows the event; an extension method and a static interface member are static, a default interface member is instance; members of a nested type are judged on their own staticness, not the containing type's, so instance members of a class nested in a static class are kept by false; records, record structs, and structs are judged like classes. Parser / missing-token errors are judged on the declaration containing the missing token (CS1002 on the } of static void M() { int x = 1 } is kept by true). Enum members are static: a diagnostic on an enum member or its initializer (e.g. CS1591 on E.A, or B = Missing) is kept by true, while one on the enum type itself is kept by false. Explicit implementations of instance interface members are instance, while an explicit implementation of a static abstract / static virtual member is static, as are static abstract / static virtual interface members themselves. Class and record primary-constructor parameters (and a primary constructor's base-type arguments) follow the instance constructor / type, so they are kept by false; a : this(Missing) initializer follows its constructor; default parameter values follow their member; field-like event initializers follow the event. A #warning / #error directive between members of a type is judged on that type, and one inside a member body on that member. Namespace-level sites — unused usings, [assembly: X] attributes, #warning / #error directives between namespace-level declarations (outside any type), and top-level statements, including a static lambda or static local function declared at top level (enclosed by the synthesized <Main>$, which find_callers counts as static) — never match either value, and diagnostics with no source location (e.g. CS5001) never match either value, so true and false together return every in-source, non-namespace-level diagnostic exactly once. Same ISymbol.IsStatic test as get_symbol_info / get_document_outline / search_symbols / find_callers / find_references / find_implementations staticFilter; combined with sourceFile/projectPath/severityFilter/diagnosticIds/excludeDiagnosticIds/namespaceFilter/accessibilityFilter/messageFilter/kindFilter/nameFilter (a diagnostic must satisfy all that are set) and applied before maxResults so totalCount/truncated reflect the filtered set; no match → empty diagnostics, totalCount = 0, truncated = false. A non-boolean value (e.g. 'yes', the string 'true', or 1) is rejected with INTERNAL_ERROR."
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
                StaticFilter = args.StaticFilter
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
    }
}
