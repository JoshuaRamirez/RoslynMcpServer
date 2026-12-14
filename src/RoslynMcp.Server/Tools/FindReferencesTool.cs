using System.Text.Json;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// MCP tool handler for find_references query.
/// </summary>
public sealed class FindReferencesTool : IToolHandler
{
    private readonly IWorkspaceProvider _workspaceProvider;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new find references tool.
    /// </summary>
    public FindReferencesTool(IWorkspaceProvider workspaceProvider)
    {
        _workspaceProvider = workspaceProvider;
        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <inheritdoc />
    public string Name => "find_references";

    /// <inheritdoc />
    public string Description => "Find all references to a C# symbol across the solution. Returns file locations, context snippets, and whether each reference is a definition or usage. Optional includeDeclaration (default true) set to false returns usages only, excluding the symbol's own definition locations before maxResults is applied. sourceFile locates the target symbol; optional referenceFile restricts reported locations to those in that file (definition locations included only when they are in that file; applied before maxResults, so totalCount/truncated reflect the filtered set). Optional projectPath (absolute .csproj path of a project in the loaded solution) restricts reported locations to documents in that project, applied before maxResults. Optional namespaceFilter restricts reported locations to reference sites (the code enclosing each location, not the target symbol) whose containing namespace equals it or is nested inside it (ordinal; e.g. App.Services matches App.Services.Orders, not App.ServicesExtra; same matching as search_symbols namespaceFilter), combined with the other filters and applied before maxResults. Optional accessibilityFilter (public, internal, protected, private, protected internal, or private protected; case-insensitive; same values as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy / find_callers accessibilityFilter) keeps only locations whose reference site's enclosing symbol (the member or type enclosing each usage, not the target symbol; definition locations are judged by the declared symbol itself) has a DeclaredAccessibility equal to it exactly (implicit defaults count: a class member with no modifier is private), combined with the other filters and applied before maxResults. Optional nameFilter (ordinal, case-insensitive substring; surrounding whitespace trimmed; same matching as get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy nameFilter) keeps only locations whose reference site's enclosing symbol (the same site symbol accessibilityFilter judges: the member or type enclosing each usage, not the target symbol; definition locations are judged by the declared symbol itself; namespace-level sites never match) has a simple name containing it, combined with the other filters and applied before maxResults. Optional kindFilter (a single kind name such as Method, Property, Field, Event, Constant; case-insensitive; same values and InvalidSymbolKind error as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy / find_callers kindFilter) keeps only locations whose reference site's enclosing symbol (the same site symbol accessibilityFilter / nameFilter judge) has that kind (methods, constructors, and property/event accessors are Method; a field initializer is Field; an auto-property initializer is Property, not its synthesized backing field; a field-like event initializer is Event; a property definition is Property; top-level statements, enclosed by the synthesized <Main>$, are namespace-level sites and never match any kind, including Method; a site inside a delegate's Invoke/BeginInvoke/EndInvoke/.ctor is classified as the delegate itself, so it matches Delegate, not Method), combined with the other filters and applied before maxResults. Optional staticFilter (boolean) keeps only locations whose reference site (the same enclosing site symbol accessibilityFilter / nameFilter / kindFilter judge; definition locations judged by the declared symbol itself) is static when true (ISymbol.IsStatic: static methods, static constructors, operators, static properties / events and their accessors, static and const fields, static types) or instance when false. Edge rules: a site in a member's signature (a field's, property's, or event's type, or a method's return or parameter types) is judged on the containing type, not the member, so public static App.T Field2; in an instance class, or the return type of public static T Make() in a non-static class, is kept by false, and true misses static-member signatures; attributes and attribute arguments on a member (e.g. [DefaultValue(T.Base)] on a static method) and a cref in a member's doc comment are likewise judged on the containing type; an attribute, attribute argument, or cref on a type declaration is judged on that type; a nested type's base list is judged on the outer type; a method's type-parameter constraint is judged on the method, while a top-level type's type-parameter constraint and a top-level type's base list are namespace-level and never match; nameof and default parameter values are judged on the method; local functions (static or not, including a non-static local function in a static method) and lambdas (including static lambdas) are judged on the member declaring them; a finalizer is instance; an indexer is instance (C# has no static indexers); a site in a custom event accessor follows the event's staticness; an auto-property initializer is judged on the property, not its synthesized backing field (staticness is unchanged); a field-like event initializer is judged on the event; a const initializer that references another const is static; members of a nested type are judged on their own staticness, not the containing type's; a site inside a delegate's synthesized members is judged on the delegate type (never static); top-level statements, including top-level local functions, are namespace-level and never match either value, as are using aliases and a namespace's own declaration. Same IsStatic test as get_symbol_info / get_document_outline / search_symbols / find_callers / find_implementations / get_diagnostics staticFilter, but the sites differ from find_callers: find_callers counts top-level statements as static (<Main>$ is kept by true) while find_references never matches them; find_callers judges a local function as its own calling symbol while find_references judges it on the declaring member; both judge an auto-property initializer on the property, not its synthesized backing field, and a field-like event initializer on the event; signature, attribute, cref, constraint, and base-list sites have no find_callers counterpart (they are not calls). get_diagnostics also looks local functions and lambdas through to the declaring member and never matches top-level statements, but judges a declaration-attached site (a member's return or parameter type, an attribute on a member, or a doc-comment cref) on that member, not the containing type, and judges a top-level type's base list and type-parameter constraints on that type rather than as namespace-level. The target symbol's own staticness is irrelevant. Combined with the other filters and applied before maxResults so totalCount/truncated reflect the filtered set; a non-boolean value is rejected with INTERNAL_ERROR. summary returns per-file counts instead of rows.";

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
                description = "Name of the symbol to find references for"
            },
            line = new
            {
                type = "integer",
                description = "1-based line number for position-based symbol resolution",
                minimum = 1
            },
            column = new
            {
                type = "integer",
                description = "1-based column number for position-based symbol resolution",
                minimum = 1
            },
            maxResults = new
            {
                type = "integer",
                description = "Maximum number of references to return",
                minimum = 1
            },
            includeDeclaration = new
            {
                type = "boolean",
                description = "Include the symbol's own definition locations (default true). false returns usages only; applied before maxResults so totalCount/truncated reflect usages only"
            },
            referenceFile = new
            {
                type = "string",
                description = "Absolute path to a .cs file to restrict reported reference locations to those located in that file, including definition locations when includeDeclaration is on (optional; omit for the whole solution)"
            },
            projectPath = new
            {
                type = "string",
                description = "Absolute path to a .csproj in the loaded solution to restrict reported reference locations to those whose document belongs to that project, including definition locations when includeDeclaration is on (optional; omit for the whole solution). Every target framework of a multi-targeted project is included; combined with referenceFile and applied before maxResults so totalCount/truncated reflect the project-scoped set; sourceFile may be in another project; a relative or non-.csproj path is rejected and a path matching no project in the workspace returns a source-not-in-workspace error"
            },
            namespaceFilter = new
            {
                type = "string",
                description = "Namespace to restrict reported reference locations to (optional; omit for all namespaces). Keeps locations whose reference site (the member, type, or namespace declaration enclosing the location; not the target symbol's namespace), including definition locations when includeDeclaration is on, lives in a namespace that equals it or is nested inside it, e.g. App.Services matches App.Services.Orders but not App.ServicesExtra; ordinal (case-sensitive); surrounding whitespace trimmed; a leading global:: is accepted and a bare global:: filters nothing; global-namespace sites (top-level statements, usings outside any namespace) never match a named filter. Same matching as search_symbols namespaceFilter; combined with referenceFile/projectPath/includeDeclaration/accessibilityFilter/nameFilter/kindFilter and applied before maxResults so totalCount/truncated reflect the filtered set"
            },
            accessibilityFilter = new
            {
                type = "string",
                description = "Declared accessibility to restrict reported reference locations to (optional; omit for all accessibilities): public, internal, protected, private, protected internal, or private protected (case-insensitive; surrounding whitespace trimmed and inner whitespace runs collapsed; internal protected / protected private also accepted). Keeps usage locations whose reference site's enclosing symbol (the member, type, or namespace declaration enclosing the location, the same site notion as namespaceFilter; not the target symbol; lambdas and local functions are looked through to their declaring member; namespace-level sites never match) has a DeclaredAccessibility equal to it exactly (implicit defaults count: a class member with no modifier is private; protected internal is not matched by protected or internal). Definition locations, when includeDeclaration is on, are judged by the declared symbol itself (an internal method on a public type is internal), or for a local / parameter / local function by the member declaring it. Same values and InvalidVisibility error as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy / find_callers accessibilityFilter; combined with referenceFile/projectPath/namespaceFilter/nameFilter/kindFilter/includeDeclaration and applied before maxResults so totalCount/truncated reflect the filtered set"
            },
            nameFilter = new
            {
                type = "string",
                description = "Name substring to restrict reported reference locations to (optional; omit, empty, or whitespace for all names). Keeps locations whose reference site's enclosing symbol (the same site symbol accessibilityFilter judges: the member or type enclosing the location, not the target symbol; lambdas and local functions are looked through to their declaring member) has a simple name containing it (ordinal, case-insensitive; surrounding whitespace trimmed; inner whitespace not collapsed), e.g. Handle for usages inside HandleOrder or OrderHandler. The name is Roslyn's ISymbol.Name, so accessors read get_X/set_X, constructors .ctor. Definition locations, when includeDeclaration is on, are judged by the declared symbol itself, or for a local / parameter / local function by the member declaring it; namespace-level sites (using aliases, a top-level type's base list, top-level statements) never match. Same matching as get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy nameFilter; combined with referenceFile/projectPath/namespaceFilter/accessibilityFilter/kindFilter/includeDeclaration and applied before maxResults so totalCount/truncated reflect the filtered set; no match returns an empty success"
            },
            kindFilter = new
            {
                type = "string",
                description = "Symbol kind to restrict reported reference locations to (optional; omit for all kinds): Class, Struct, Interface, Enum, Record, Delegate, Method, Property, Field, Event, Constant, Local, Parameter, Namespace (a single kind name; case-insensitive; surrounding whitespace trimmed; numeric or comma-combined values are rejected with InvalidSymbolKind). Keeps locations whose reference site's enclosing symbol (the same site symbol accessibilityFilter / nameFilter judge: the member or type enclosing the location, not the target symbol; lambdas and local functions are looked through to their declaring member) has that kind via SymbolKindMapper: methods, constructors, operators, and property/event accessors are Method; a field initializer is Field (Constant for a const); an auto-property initializer is Property, not its synthesized backing field; a field-like event initializer is Event; a property definition site is Property, e.g. Method for usages inside methods and accessors. Definition locations, when includeDeclaration is on, are judged by the declared symbol itself, or for a local / parameter / local function by the member declaring it; namespace-level sites never match a named kind filter: top-level statements, enclosed by the synthesized <Main>$, are namespace-level and never match any kind, including Method. A site inside a delegate's Invoke/BeginInvoke/EndInvoke/.ctor is classified as the delegate itself, so it matches Delegate, not Method. Same values and parsing as search_symbols / get_document_outline / get_symbol_info / find_implementations / get_type_hierarchy / find_callers kindFilter; combined with referenceFile/projectPath/namespaceFilter/accessibilityFilter/nameFilter/includeDeclaration and applied before maxResults so totalCount/truncated reflect the filtered set; a kind no site has returns an empty success"
            },
            staticFilter = new
            {
                type = "boolean",
                description = "Keep only reference locations whose reference site (the same enclosing site symbol accessibilityFilter / nameFilter / kindFilter judge; a definition location is judged by the declared symbol itself) is static when true (ISymbol.IsStatic: static methods, static constructors, operators, static properties / events and their accessors, static and const fields — Roslyn reports const as static — and static types) or instance when false (optional; omit = no static filter). Edge rules: a site in a member's signature (a field's, property's, or event's type, or a method's return or parameter types) is judged on the containing type, not the member, so public static App.T Field2; in an instance class, or the return type of public static T Make() in a non-static class, is kept by false, and true misses static-member signatures; attributes and attribute arguments on a member (e.g. [DefaultValue(T.Base)] on a static method) and a cref in a member's doc comment are likewise judged on the containing type; an attribute, attribute argument, or cref on a type declaration is judged on that type; a nested type's base list is judged on the outer type; a method's type-parameter constraint is judged on the method, while a top-level type's type-parameter constraint and a top-level type's base list are namespace-level and never match; nameof and default parameter values are judged on the method; local functions (static or not, including a non-static local function in a static method) and lambdas (including static lambdas) are judged on the member declaring them; a finalizer is instance; an indexer is instance (C# has no static indexers); a site in a custom event accessor follows the event's staticness; an auto-property initializer is judged on the property, not its synthesized backing field (staticness is unchanged); a field-like event initializer is judged on the event; a const initializer that references another const is static; members of a nested type are judged on their own staticness, not the containing type's; a site inside a delegate's synthesized members is judged on the delegate type (never static); top-level statements, including top-level local functions, are namespace-level and never match either value, as are using aliases and a namespace's own declaration. Same IsStatic test as get_symbol_info / get_document_outline / search_symbols / find_callers / find_implementations / get_diagnostics staticFilter, but the sites differ from find_callers: find_callers counts top-level statements as static (<Main>$ is kept by true) while find_references never matches them; find_callers judges a local function as its own calling symbol while find_references judges it on the declaring member; both judge an auto-property initializer on the property, not its synthesized backing field, and a field-like event initializer on the event; signature, attribute, cref, constraint, and base-list sites have no find_callers counterpart (they are not calls). get_diagnostics also looks local functions and lambdas through to the declaring member and never matches top-level statements, but judges a declaration-attached site (a member's return or parameter type, an attribute on a member, or a doc-comment cref) on that member, not the containing type, and judges a top-level type's base list and type-parameter constraints on that type rather than as namespace-level. The target symbol's own staticness is irrelevant. Combined with referenceFile/projectPath/namespaceFilter/accessibilityFilter/nameFilter/kindFilter/includeDeclaration and applied before maxResults so totalCount/truncated reflect the filtered set; no match → empty references, totalCount = 0, truncated = false. A non-boolean value (e.g. 'yes', the string 'true', or 1) is rejected with INTERNAL_ERROR."
            },
            summary = new
            {
                type = "boolean",
                @default = false,
                description = "Return counts per file over all matches, no rows; maxResults does not apply"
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

            var args = JsonSerializer.Deserialize<FindReferencesArgs>(arguments.Value.GetRawText(), _jsonOptions);
            if (args == null)
                return ToolResult.Error("Failed to parse arguments");

            using var context = await _workspaceProvider.CreateContextAsync(args.SolutionPath, cancellationToken);

            var operation = new FindReferencesOperation(context);
            var @params = new FindReferencesParams
            {
                SourceFile = args.SourceFile,
                SymbolName = args.SymbolName,
                Line = args.Line,
                Column = args.Column,
                MaxResults = args.MaxResults,
                IncludeDeclaration = args.IncludeDeclaration,
                ReferenceFile = args.ReferenceFile,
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

    private sealed class FindReferencesArgs
    {
        public string SolutionPath { get; init; } = "";
        public string SourceFile { get; init; } = "";
        public string? SymbolName { get; init; }
        public int? Line { get; init; }
        public int? Column { get; init; }
        public int? MaxResults { get; init; }
        public bool? IncludeDeclaration { get; init; }
        public string? ReferenceFile { get; init; }
        public string? ProjectPath { get; init; }
        public string? NamespaceFilter { get; init; }
        public string? AccessibilityFilter { get; init; }
        public string? NameFilter { get; init; }
        public string? KindFilter { get; init; }
        public bool? StaticFilter { get; init; }
        public bool? Summary { get; init; }
    }
}
