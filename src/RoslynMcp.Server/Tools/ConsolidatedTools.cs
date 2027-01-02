using RoslynMcp.Core.Workspace;
using static RoslynMcp.Server.Tools.SchemaParts;

namespace RoslynMcp.Server.Tools;

/// <summary>
/// Tools that serve several related operations through one mode argument. Each mode runs the operation's own
/// backend tool, so behavior per mode is unchanged.
/// </summary>
public static class ConsolidatedTools
{
    /// <summary>
    /// <c>find_references</c>: references (default) or call sites of a symbol.
    /// </summary>
    public static ModeToolHandler FindReferences(IWorkspaceProvider provider) => new(
        "find_references",
        "Find references to a C# symbol (mode references) or its call sites (mode callers). Locate it by sourceFile plus symbolName or line/column. Filters judge each site's enclosing member (in callers mode, the calling member), combine with AND, and apply before maxResults. summary returns per-file counts instead of rows.",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "sourceFile" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = Str("Absolute .cs path containing the symbol"),
                symbolName = SymbolName,
                line = LineOf("the symbol"),
                column = ColumnOf("the symbol"),
                mode = Enum("references (default) or callers", "references", "callers"),
                includeDeclaration = Bool(true, "references mode: include the declarations"),
                referenceFile = Str("Absolute .cs path; only sites in that file"),
                projectPath = ProjectPath,
                namespaceFilter = NamespaceFilter,
                accessibilityFilter = AccessibilityFilter,
                kindFilter = KindFilter,
                nameFilter = NameFilter,
                staticFilter = StaticFilter,
                maxResults = MaxResults,
                summary = Bool(false, "Counts per file over all matches, no rows; maxResults does not apply")
            },
            additionalProperties = false
        },
        "mode",
        "references",
        new Dictionary<string, ModeRoute>
        {
            ["references"] = new(new FindReferencesTool(provider)),
            ["callers"] = new(
                new FindCallersTool(provider),
                Renames: new Dictionary<string, string> { ["referenceFile"] = "callerFile" },
                NotAllowed: ["includeDeclaration"])
        });

    /// <summary>
    /// <c>inline_symbol</c>: inline a local variable, method or constant.
    /// </summary>
    public static ModeToolHandler InlineSymbol(IWorkspaceProvider provider) => new(
        "inline_symbol",
        "Inline a local variable (its initializer), a method (its body at call sites) or a const field (its value) by kind.",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "kind" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = SourceFileOrAll,
                kind = Enum("What to inline", "variable", "method", "constant"),
                name = Str("Name of the local, method or constant"),
                typeName = Str("constant: containing type, to pick among same-named constants"),
                line = Line,
                column = Column,
                callSiteLocation = new
                {
                    type = "object",
                    description = "method: inline only this call site and keep the method",
                    required = new[] { "file", "line", "column" },
                    properties = new
                    {
                        file = Str("Absolute .cs path"),
                        line = new { type = "integer" },
                        column = new { type = "integer" }
                    }
                },
                removeDeclaration = Bool(true, "method/constant: remove the declaration when no references remain"),
                allFiles = AllFiles,
                preview = Preview
            },
            additionalProperties = false
        },
        "kind",
        null,
        new Dictionary<string, ModeRoute>
        {
            ["variable"] = new(
                new InlineVariableTool(provider),
                Renames: new Dictionary<string, string> { ["name"] = "variableName" },
                NotAllowed: ["typeName", "callSiteLocation", "removeDeclaration"]),
            ["method"] = new(
                new InlineMethodTool(provider),
                Renames: new Dictionary<string, string> { ["name"] = "methodName", ["removeDeclaration"] = "removeMethod" },
                NotAllowed: ["typeName"]),
            ["constant"] = new(
                new InlineConstantTool(provider),
                Renames: new Dictionary<string, string> { ["name"] = "constantName", ["removeDeclaration"] = "removeConstant" },
                NotAllowed: ["callSiteLocation"])
        });

    /// <summary>
    /// <c>set_static</c>: make a method static or an instance method.
    /// </summary>
    public static ModeToolHandler SetStatic(IWorkspaceProvider provider)
    {
        var selection = "of the selected method";
        return new(
            "set_static",
            "Make a method static (isStatic true; it must not use instance state) or an instance method (false; needs an instance receiver), and update call sites and method groups.",
            new
            {
                type = "object",
                required = new[] { "solutionPath", "isStatic" },
                properties = new
                {
                    solutionPath = SolutionPath,
                    sourceFile = SourceFileOrAll,
                    isStatic = new { type = "boolean", description = "true: make static; false: make instance" },
                    startLine = LineOf($"the start {selection}"),
                    startColumn = ColumnOf($"the start {selection}"),
                    endLine = LineOf($"the end {selection}"),
                    endColumn = ColumnOf($"the end {selection}"),
                    symbolName = Str("Method name, to confirm the selection"),
                    allFiles = AllFiles,
                    preview = Preview
                },
                additionalProperties = false
            },
            "isStatic",
            null,
            new Dictionary<string, ModeRoute>
            {
                ["true"] = new(new MakeStaticTool(provider)),
                ["false"] = new(new MakeNonStaticTool(provider))
            });
    }

    /// <summary>
    /// <c>edit_braces</c>: add or remove braces on single-statement control bodies.
    /// </summary>
    public static ModeToolHandler EditBraces(IWorkspaceProvider provider) => new(
        "edit_braces",
        "Add or remove braces around single-statement bodies of if, else, for, foreach, while and using, preserving semantics.",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "action" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = SourceFileOrAll,
                action = Enum("add or remove", "add", "remove"),
                scope = Enum("statement (default; the one at line), file, or type (inside typeName). allFiles uses file", "statement", "file", "type"),
                line = LineOf("the control keyword"),
                column = ColumnOf("the control keyword"),
                typeName = Str("Type to process when scope is type"),
                allFiles = AllFiles,
                preview = Preview
            },
            additionalProperties = false
        },
        "action",
        null,
        new Dictionary<string, ModeRoute>
        {
            ["add"] = new(new AddBracesTool(provider)),
            ["remove"] = new(new RemoveBracesTool(provider))
        });

    /// <summary>
    /// <c>analyze_flow</c>: control-flow or data-flow analysis of a region.
    /// </summary>
    public static ModeToolHandler AnalyzeFlow(IWorkspaceProvider provider) => new(
        "analyze_flow",
        "Analyze a region of C# code. kind control: reachability, returns, exit points (break, continue, goto, throw) and entry points. kind data: variables read, written, captured, and flowing in and out. The region is whole lines unless startColumn/endColumn trim it. kind control: summary returns per-kind exit and entry counts (exitKinds, entryKinds) and totals (returnCount, exitCount, entryCount) instead of rows.",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "sourceFile", "kind", "startLine", "endLine" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = SourceFile,
                kind = Enum("control or data", "control", "data"),
                startLine = LineOf("the region start"),
                endLine = LineOf("the region end"),
                startColumn = ColumnOf("the region start on startLine"),
                endColumn = ColumnOf("the region end on endLine"),
                summary = Bool(false, "kind control: counts of exit points and entry points per kind (exitKinds, entryKinds) and totals (returnCount, exitCount, entryCount), no statement rows; region parameters still apply. Does not apply to kind data")
            },
            additionalProperties = false
        },
        "kind",
        null,
        new Dictionary<string, ModeRoute>
        {
            ["control"] = new(new AnalyzeControlFlowTool(provider)),
            ["data"] = new(new AnalyzeDataFlowTool(provider), NotAllowed: ["summary"])
        });

    /// <summary>
    /// <c>convert_to_named_type</c>: anonymous type to class/record, or tuple to struct/record struct.
    /// </summary>
    public static ModeToolHandler ConvertToNamedType(IWorkspaceProvider provider) => new(
        "convert_to_named_type",
        "Convert the anonymous type (to a class) or tuple (to a struct) at line into a named type, and replace same-shape creations in the solution.",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "sourceFile", "from", "line", "newTypeName" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = SourceFile,
                from = Enum("anonymous or tuple", "anonymous", "tuple"),
                line = LineOf("the creation expression"),
                column = ColumnOf("the creation expression"),
                newTypeName = Str("Name of the new type"),
                asRecord = Bool(false, "Make a record (anonymous) or record struct (tuple)"),
                preview = Preview
            },
            additionalProperties = false
        },
        "from",
        null,
        new Dictionary<string, ModeRoute>
        {
            ["anonymous"] = new(new ConvertAnonymousToClassTool(provider)),
            ["tuple"] = new(new ConvertTupleToStructTool(provider))
        });

    /// <summary>
    /// <c>convert_statement</c>: semantics-preserving rewrites of the statement or expression at a line.
    /// </summary>
    public static ModeToolHandler ConvertStatement(IWorkspaceProvider provider) => new(
        "convert_statement",
        "Rewrite the statement at line, preserving semantics. kind foreach_to_linq: Add/accumulate foreach loops to LINQ. interpolated_string: string.Format or concatenation to $\"...\". pattern_matching: if/is chains and switch statements to switch expressions. invert_if: negate the condition and swap branches.",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "kind" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = SourceFileOrAll,
                kind = Enum("Which rewrite", "foreach_to_linq", "interpolated_string", "pattern_matching", "invert_if"),
                line = LineOf("the statement"),
                column = ColumnOf("the statement keyword or expression"),
                preferQuerySyntax = Bool(false, "foreach_to_linq: emit query syntax where possible"),
                allFiles = AllFiles,
                preview = Preview
            },
            additionalProperties = false
        },
        "kind",
        null,
        new Dictionary<string, ModeRoute>
        {
            ["foreach_to_linq"] = new(new ConvertForeachLinqTool(provider)),
            ["interpolated_string"] = new(new ConvertToInterpolatedStringTool(provider), NotAllowed: ["preferQuerySyntax"]),
            ["pattern_matching"] = new(new ConvertToPatternMatchingTool(provider), NotAllowed: ["preferQuerySyntax"]),
            ["invert_if"] = new(new InvertIfTool(provider), NotAllowed: ["preferQuerySyntax"])
        });

    /// <summary>
    /// <c>implement_members</c>: stubs for interface members or inherited abstract members.
    /// </summary>
    public static ModeToolHandler ImplementMembers(IWorkspaceProvider provider) => new(
        "implement_members",
        "Generate stubs on a type for the members of an interface it declares (kind interface) or for inherited abstract members (kind abstract).",
        new
        {
            type = "object",
            required = new[] { "solutionPath", "kind" },
            properties = new
            {
                solutionPath = SolutionPath,
                sourceFile = SourceFileOrAll,
                kind = Enum("interface or abstract", "interface", "abstract"),
                typeName = Str("Type to implement on"),
                interfaceName = Str("interface: the interface (simple or qualified)"),
                members = Strings("Only these members (default all missing)"),
                explicitImplementation = Bool(false, "interface: explicit implementations"),
                throwNotImplemented = Bool(true, "Stub bodies throw NotImplementedException"),
                replaceExisting = Bool(false, "Replace members already implemented"),
                line = Line,
                column = Column,
                allFiles = AllFiles,
                preview = Preview
            },
            additionalProperties = false
        },
        "kind",
        null,
        new Dictionary<string, ModeRoute>
        {
            ["interface"] = new(new ImplementInterfaceTool(provider)),
            ["abstract"] = new(new ImplementAbstractTool(provider), NotAllowed: ["interfaceName", "explicitImplementation"])
        });
}
