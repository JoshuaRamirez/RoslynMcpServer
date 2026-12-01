using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Shared SyntaxFacts-based identifier validation and <c>@</c>-prefix
/// normalization used by inline_constant, encapsulate_field,
/// generate_method_stub / generate_property, add_parameter /
/// remove_parameter / introduce_parameter,
/// convert_anonymous_to_class / convert_tuple_to_struct name checks,
/// and <see cref="NormalizeQualifiedTypeName"/> for move_type_to_file /
/// move_type_to_namespace qualified symbol names.
/// Applies verbatim <c>@</c>-keyword and reserved-keyword rules via
/// <see cref="SyntaxFacts"/>. Distinct from char-based
/// <see cref="IdentifierValidation"/>.
/// </summary>
internal static class SyntaxIdentifierValidation
{
    /// <summary>
    /// True when <paramref name="name"/> is a non-whitespace C# identifier
    /// per <see cref="SyntaxFacts"/>, allowing verbatim <c>@</c>-prefixed
    /// keywords and rejecting reserved keywords without the verbatim prefix
    /// (same body as the InlineConstant / GenerateMethodStub /
    /// GenerateProperty / AddParameter / ConvertAnonymous / ConvertTuple copies).
    /// </summary>
    internal static bool IsValidIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (name.StartsWith('@') && name.Length > 1)
        {
            var bare = name[1..];
            // Only one verbatim prefix is allowed: SyntaxFacts accepts
            // "@Foo", so "@@Foo" would otherwise pass.
            if (bare.StartsWith('@'))
                return false;

            return SyntaxFacts.IsValidIdentifier(bare) ||
                   SyntaxFacts.GetKeywordKind(bare) != SyntaxKind.None;
        }

        if (!SyntaxFacts.IsValidIdentifier(name))
            return false;

        var keywordKind = SyntaxFacts.GetKeywordKind(name);
        return keywordKind == SyntaxKind.None || !SyntaxFacts.IsReservedKeyword(keywordKind);
    }

    /// <summary>
    /// Strips a leading verbatim <c>@</c> prefix when present (e.g.
    /// <c>@class</c> → <c>class</c>); bare names and a lone <c>@</c> are
    /// returned unchanged. Same body as the former InlineConstant /
    /// AddParameter / RemoveParameter private copies.
    /// </summary>
    internal static string NormalizeIdentifier(string name) =>
        name.StartsWith('@') && name.Length > 1 ? name[1..] : name;

    /// <summary>
    /// True when <paramref name="identifier"/> matches <paramref name="typeName"/>
    /// using <c>ValueText</c> after stripping one leading <c>@</c>, so
    /// <c>class</c> and <c>@class</c> both find a type declared as
    /// <c>@class</c> (#3653).
    /// </summary>
    internal static bool TypeNameMatches(SyntaxToken identifier, string typeName) =>
        NormalizeIdentifier(identifier.ValueText) == NormalizeIdentifier(typeName);

    /// <summary>
    /// Strips a leading verbatim <c>@</c> from each dot-separated segment
    /// of a qualified type name, so <c>Ns.@class</c>,
    /// <c>global::Ns.@class</c>, and <c>Billing.@class</c> compare equal
    /// to <c>Ns.class</c> / <c>Billing.class</c> (#3653). An optional
    /// leading <c>global::</c> prefix is preserved. Generic arity and
    /// other non-dot separators in a segment are left unchanged.
    /// </summary>
    internal static string NormalizeQualifiedTypeName(string qualifiedName)
    {
        const string globalPrefix = "global::";
        var hasGlobal = qualifiedName.StartsWith(globalPrefix, StringComparison.Ordinal);
        var rest = hasGlobal ? qualifiedName[globalPrefix.Length..] : qualifiedName;
        if (rest.Length == 0)
            return qualifiedName;

        var parts = rest.Split('.');
        for (var i = 0; i < parts.Length; i++)
            parts[i] = NormalizeIdentifier(parts[i]);

        var normalized = string.Join(".", parts);
        return hasGlobal ? globalPrefix + normalized : normalized;
    }
}
