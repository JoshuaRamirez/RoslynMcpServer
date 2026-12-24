namespace RoslynMcp.Contracts.Models;

/// <summary>
/// Parameters for the get_document_outline query.
/// </summary>
public sealed class GetDocumentOutlineParams
{
    /// <summary>
    /// Absolute path to the source file.
    /// </summary>
    public required string SourceFile { get; init; }

    /// <summary>
    /// Maximum number of outline nodes to return (DFS pre-order budget). Omit for no cap (return full tree).
    /// </summary>
    public int? MaxResults { get; init; }

    /// <summary>
    /// Maximum outline tree depth to return (1 = root entries only). Entries deeper than this are dropped
    /// before the <see cref="MaxResults"/> node budget is applied. Omit for no depth cap (return full tree).
    /// </summary>
    public int? MaxDepth { get; init; }

    /// <summary>
    /// Optional symbol kind to keep (same values and case-insensitive parsing as <c>search_symbols</c>
    /// <c>kindFilter</c>: Class, Struct, Interface, Enum, Record, Delegate, Method, Property, Field, Event,
    /// Constant, Local, Parameter, Namespace; <c>Local</c> and <c>Parameter</c> are accepted but never match an
    /// outline entry, so they return an empty outline). Only a single exact kind name is accepted. When set, an outline entry is kept if its kind matches or any descendant
    /// matches (non-matching ancestors are kept only as containers); subtrees with no match are dropped.
    /// Constructors match <c>Method</c> and enum members match <c>Constant</c>. Applied before
    /// <see cref="MaxDepth"/> and <see cref="MaxResults"/>, so <c>TotalCount</c> / <c>Truncated</c>
    /// reflect the kind-filtered tree. An unrecognized value (including numeric
    /// values such as <c>"6"</c> and comma-separated combinations) fails with <c>InvalidSymbolKind</c>.
    /// Omit, empty, or whitespace for no kind filter (return every declaration).
    /// </summary>
    public string? KindFilter { get; init; }

    /// <summary>
    /// Optional name substring to keep. When set, an outline entry is kept if its name contains this value
    /// (ordinal, case-insensitive; leading/trailing whitespace is ignored) or any descendant matches
    /// (non-matching ancestors are kept only as containers); subtrees with no match are dropped, exactly
    /// like <see cref="KindFilter"/>. Combined with <see cref="KindFilter"/>, an entry matches only when it
    /// satisfies both. Applied before <see cref="MaxDepth"/> and <see cref="MaxResults"/>, so
    /// <c>TotalCount</c> / <c>Truncated</c> reflect the name-filtered tree; no match returns an empty outline.
    /// Omit, empty, or whitespace for no name filter (return every declaration).
    /// </summary>
    public string? NameFilter { get; init; }

    /// <summary>
    /// Optional declared accessibility to keep (same values and parsing as <c>search_symbols</c>
    /// <c>accessibilityFilter</c>): one of the C# spellings <c>public</c>, <c>internal</c>, <c>protected</c>,
    /// <c>private</c>, <c>protected internal</c>, or <c>private protected</c> (case-insensitive; surrounding
    /// whitespace trimmed and inner whitespace runs collapsed; <c>internal protected</c> /
    /// <c>protected private</c> also accepted). When set, an outline entry is kept if its declared symbol's
    /// <c>ISymbol.DeclaredAccessibility</c> equals it exactly or any descendant matches (non-matching
    /// ancestors are kept only as containers); subtrees with no match are dropped, exactly like
    /// <see cref="KindFilter"/>. Semantic, so implicit defaults count (a top-level type with no modifier is
    /// <c>internal</c>, a class member with no modifier is <c>private</c>, an interface member or enum member
    /// is <c>public</c>) even though the entry's syntactic <c>Accessibility</c> stays <c>null</c>; the match is
    /// exact (<c>protected internal</c> is not matched by <c>protected</c> or <c>internal</c>); namespaces never
    /// match. Combined with <see cref="KindFilter"/> / <see cref="NameFilter"/>, an entry matches only when it
    /// satisfies all of them. Applied before <see cref="MaxDepth"/> and <see cref="MaxResults"/>, so
    /// <c>TotalCount</c> / <c>Truncated</c> reflect the filtered tree; no match returns an empty outline. An
    /// unrecognized value fails with <c>InvalidVisibility</c>. Omit, empty, or whitespace for no
    /// accessibility filter (return every declaration).
    /// </summary>
    public string? AccessibilityFilter { get; init; }

    /// <summary>
    /// Optional namespace to keep (same normalization and matching as <c>search_symbols</c> /
    /// <c>get_type_hierarchy</c> <c>namespaceFilter</c>). When set, an outline entry is kept if its declared
    /// symbol lives in this namespace or one nested inside it, or any descendant matches (non-matching
    /// ancestors are kept only as containers); subtrees with no match are dropped, exactly like
    /// <see cref="KindFilter"/>. Type and member entries match when their containing namespace equals the
    /// filter or is nested inside it; namespace entries match when the namespace itself does (e.g.
    /// <c>App.Services</c> matches the entries <c>App.Services</c> and <c>App.Services.Orders</c> and the
    /// types/members declared in them, not <c>App.ServicesExtra</c>). A block namespace declaration that
    /// syntactically encloses a match (<c>Outer</c> in <c>namespace Outer { namespace Inner { ... } }</c> for
    /// <c>Outer.Inner</c>) is kept as a container too, though nested namespaces remain sibling outline roots.
    /// Compared with <c>StringComparison.Ordinal</c>; surrounding whitespace is trimmed and a leading <c>global::</c> is
    /// accepted. Symbols in the global namespace never match a named filter. Combined with
    /// <see cref="KindFilter"/> / <see cref="NameFilter"/> / <see cref="AccessibilityFilter"/>, an entry matches
    /// only when it satisfies all of them. Applied before <see cref="MaxDepth"/> and <see cref="MaxResults"/>,
    /// so <c>TotalCount</c> / <c>Truncated</c> reflect the filtered tree; no match returns an empty outline.
    /// Omit, blank, or a bare <c>global::</c> (the root namespace) for no namespace filter (return every
    /// declaration).
    /// </summary>
    public string? NamespaceFilter { get; init; }

    /// <summary>
    /// Optional static filter. <c>true</c> keeps outline entries whose declared symbol has
    /// <c>ISymbol.IsStatic</c> true (static methods, properties, fields, events, static constructors and
    /// static classes; <c>const</c> fields and enum members count as static, as Roslyn reports them);
    /// <c>false</c> keeps entries whose declared symbol is not static (instance members, instance
    /// constructors, non-static types, delegates); <c>null</c> keeps every entry. Namespaces
    /// never match either value. A matching type keeps only its matching children; a non-matching type (or
    /// namespace) is kept only as a container for matching descendants, and subtrees with no match are dropped,
    /// exactly like <see cref="KindFilter"/>. The outline never lists operators (including conversion
    /// operators), indexers, finalizers, property/event accessors, local functions, or delegates declared
    /// inside a type, so <see cref="StaticFilter"/> can never return them (operators are always static).
    /// Explicit interface implementations are listed and judged by <c>ISymbol.IsStatic</c> (normally instance;
    /// a static abstract interface implementation counts as static), unlike <c>get_symbol_info</c>
    /// <c>Members</c>. Like <c>get_symbol_info</c> / <c>search_symbols</c> / <c>find_implementations</c>
    /// <c>staticFilter</c>, this judges each entry's declared symbol itself, unlike <c>find_references</c> /
    /// <c>find_callers</c> / <c>get_diagnostics</c> <c>staticFilter</c>, which judge the enclosing site
    /// symbol of each usage / call / diagnostic. Combined with <see cref="KindFilter"/> /
    /// <see cref="NameFilter"/> / <see cref="AccessibilityFilter"/> / <see cref="NamespaceFilter"/>, an entry
    /// matches only when it satisfies all of them. Applied before <see cref="MaxDepth"/> and
    /// <see cref="MaxResults"/>, so <c>TotalCount</c> / <c>Truncated</c> reflect the filtered tree; no match
    /// returns an empty outline. A non-boolean value (e.g. <c>"yes"</c>, the string <c>"true"</c>, or
    /// <c>1</c>) is rejected by the <c>get_document_outline</c> tool with <c>INTERNAL_ERROR</c>.
    /// </summary>
    public bool? StaticFilter { get; init; }

    /// <summary>
    /// Optional abstract filter; <c>null</c> keeps every entry. When set, keeps only entries whose declared
    /// symbol has <c>ISymbol.IsAbstract</c> equal to the value (<c>true</c>: abstract classes / records, interfaces,
    /// abstract members, interface members without a default body including <c>static abstract</c> ones; <c>false</c>:
    /// concrete / <c>sealed</c> / <c>static</c> types, structs, enums, delegates, members with bodies, <c>virtual</c> /
    /// <c>override</c> members, fields, constants, enum members, constructors, default interface members), plus the
    /// namespaces/types that contain them (a block namespace enclosing a match is kept too). Namespaces never match
    /// either value. A matching type keeps only its matching children; a non-matching type is kept only as a container
    /// for matching descendants (e.g. a concrete class is kept for <c>true</c> only to hold an abstract nested type).
    /// An abstract class with no abstract members matches <c>true</c> itself and drops its concrete members; under
    /// <c>false</c> it is kept only as a container for its concrete members (and dropped if it has none). Edge kinds: a
    /// field-like event is <c>false</c>, while abstract and interface field-like events are <c>true</c>; an override
    /// event is <c>false</c>; a <c>sealed override</c> is <c>false</c>; a <c>static abstract</c> interface member is
    /// <c>true</c>; <c>static virtual</c> and default interface members are <c>false</c>; explicit interface
    /// implementations are listed and <c>false</c>, while interface re-abstractions (<c>abstract void IRun.Run();</c>)
    /// are listed and <c>true</c>; abstract indexers and operators (including <c>static abstract</c> operators) are
    /// never listed, because the outline never lists indexers, operators, finalizers, accessors, local functions, or
    /// delegates declared inside a type. Peer <c>abstractFilter</c> differences: <c>get_document_outline</c> judges
    /// only one document's syntax entries and never lists indexers or operators; <c>get_symbol_info</c> filters only
    /// one target's <c>Members</c>, never removes the target, and works on metadata targets; <c>search_symbols</c> is
    /// source-only via <c>GetSymbolsWithName</c> and drops namespaces when the filter is set; <c>get_type_hierarchy</c>
    /// judges only derived types (including metadata types) and returns empty for an interface root;
    /// <c>find_implementations</c> counts metadata implementers in <c>totalCount</c> before skipping them as not in
    /// source (when no <c>implementationFile</c> / <c>projectPath</c> is set), and a class target returns nothing.
    /// Combined (AND) with <c>kindFilter</c> / <c>nameFilter</c> / <c>accessibilityFilter</c> / <c>namespaceFilter</c>
    /// / <c>staticFilter</c>; applied before <c>maxDepth</c> / <c>maxResults</c> so <c>totalCount</c> /
    /// <c>truncated</c> reflect the filtered tree; no match returns an empty outline; omitted = no abstract filter. A
    /// non-boolean MCP value (e.g. <c>"yes"</c>, the string <c>"true"</c>, or <c>1</c>) is rejected with
    /// <c>INTERNAL_ERROR</c>; on the CLI a bare <c>--abstract-filter</c> means <c>true</c> and a value other than
    /// <c>true</c> / <c>false</c> (case-insensitive) is rejected.
    /// </summary>
    public bool? AbstractFilter { get; init; }

    /// <summary>
    /// When <c>true</c>, return outline entry counts per kind instead of the tree: <see cref="GetDocumentOutlineResult.Entries"/>
    /// is empty, <see cref="GetDocumentOutlineResult.Kinds"/> has one entry per outline kind present in the filtered
    /// tree (kind, count, and the line of the first entry of that kind) and <see cref="GetDocumentOutlineResult.KindCount"/>
    /// is the number of kinds. The counts cover every node of the filtered tree, including containing types and
    /// namespaces that a filter keeps as containers, the same nodes <c>TotalCount</c> counts, so they add up to
    /// <c>TotalCount</c>. <see cref="MaxDepth"/> and <see cref="MaxResults"/> do not apply, so <c>Truncated</c> is
    /// <c>false</c>. Omit or <c>false</c> for the usual tree. CLI: bare <c>--summary</c> = <c>true</c>.
    /// </summary>
    public bool? Summary { get; init; }
}
