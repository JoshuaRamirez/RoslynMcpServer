namespace RoslynMcp.Server.Tools;

/// <summary>
/// Shared JSON Schema property definitions, so the same argument reads the same, briefly, in every tool.
/// </summary>
public static class SchemaParts
{
    /// <summary>Accessibility values accepted by the accessibility filters.</summary>
    public static readonly string[] Accessibilities =
        ["public", "internal", "protected", "private", "protected internal", "private protected"];

    /// <summary>Symbol kinds accepted by the kind filters.</summary>
    public static readonly string[] Kinds =
    [
        "Class", "Struct", "Interface", "Enum", "Record", "Delegate", "Method", "Property", "Field", "Event",
        "Constant", "Local", "Parameter", "Namespace"
    ];

    /// <summary><c>solutionPath</c>.</summary>
    public static object SolutionPath => new { type = "string", description = "Absolute .sln, .slnx or .csproj path" };

    /// <summary><c>sourceFile</c> for single-file tools.</summary>
    public static object SourceFile => new { type = "string", description = "Absolute .cs path" };

    /// <summary><c>sourceFile</c> for tools that also take <c>allFiles</c>.</summary>
    public static object SourceFileOrAll => new { type = "string", description = "Absolute .cs path; with allFiles, limits the walk to it" };

    /// <summary><c>allFiles</c>.</summary>
    public static object AllFiles => new
    {
        type = "boolean",
        @default = false,
        description = "Apply to every eligible site in the solution; no single-site selectors"
    };

    /// <summary><c>preview</c>.</summary>
    public static object Preview => new { type = "boolean", @default = false, description = "Return the changes without writing" };

    /// <summary><c>line</c> used to pick among same-named candidates.</summary>
    public static object Line => new { type = "integer", minimum = 1, description = "1-based line, to pick among matches" };

    /// <summary><c>column</c> used with <c>line</c>.</summary>
    public static object Column => new { type = "integer", minimum = 1, description = "1-based column on line, to pick among matches" };

    /// <summary>A 1-based line with a given meaning.</summary>
    public static object LineOf(string what) => new { type = "integer", minimum = 1, description = $"1-based line of {what}" };

    /// <summary>A 1-based column with a given meaning.</summary>
    public static object ColumnOf(string what) => new { type = "integer", minimum = 1, description = $"1-based column of {what}" };

    /// <summary>A plain string argument.</summary>
    public static object Str(string description) => new { type = "string", description };

    /// <summary>A boolean argument with a default.</summary>
    public static object Bool(bool @default, string description) => new { type = "boolean", @default, description };

    /// <summary>An optional boolean filter.</summary>
    public static object BoolFilter(string description) => new { type = "boolean", description };

    /// <summary>A string array argument.</summary>
    public static object Strings(string description) => new { type = "array", items = new { type = "string" }, description };

    /// <summary>A string enum argument.</summary>
    public static object Enum(string description, params string[] values) => new { type = "string", @enum = values, description };

    /// <summary><c>maxResults</c>.</summary>
    public static object MaxResults => new { type = "integer", minimum = 1, description = "Cap on returned items; truncated and totalCount report the rest" };

    /// <summary><c>projectPath</c> filter.</summary>
    public static object ProjectPath => new { type = "string", description = "Absolute .csproj path; only results in that project" };

    /// <summary><c>namespaceFilter</c>.</summary>
    public static object NamespaceFilter => new { type = "string", description = "Only results in this namespace or one nested in it" };

    /// <summary><c>accessibilityFilter</c>.</summary>
    public static object AccessibilityFilter => new { type = "string", @enum = Accessibilities, description = "Only results with exactly this declared accessibility" };

    /// <summary><c>kindFilter</c>.</summary>
    public static object KindFilter => new { type = "string", @enum = Kinds, description = "Only results of this symbol kind" };

    /// <summary><c>nameFilter</c>.</summary>
    public static object NameFilter => new { type = "string", description = "Only results whose name contains this (case-insensitive)" };

    /// <summary><c>staticFilter</c>.</summary>
    public static object StaticFilter => new { type = "boolean", description = "true: static only; false: instance only" };

    /// <summary><c>abstractFilter</c>.</summary>
    public static object AbstractFilter => new { type = "boolean", description = "true: abstract only; false: non-abstract only" };

    /// <summary><c>sealedFilter</c>.</summary>
    public static object SealedFilter => new { type = "boolean", description = "true: sealed only; false: unsealed only" };

    /// <summary><c>symbolName</c> for symbol lookups.</summary>
    public static object SymbolName => new { type = "string", description = "Symbol name; or give line/column" };
}
