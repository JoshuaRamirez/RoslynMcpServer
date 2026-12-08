using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Refactoring;

/// <summary>
/// The <c>#pragma warning disable/restore</c> state in effect at a position
/// in a file, used by move_type_to_file so a moved type keeps the file-level
/// warning suppressions that governed it (#3349). Only directives in active
/// code before the position are applied.
/// <para>
/// Model: a bare <c>#pragma warning disable</c> / <c>restore</c> (no ids) sets
/// or clears an "all warnings" flag and forgets per-id overrides. A per-id
/// directive records an override (disabled or restored) for that id.
/// </para>
/// </summary>
internal sealed class PragmaWarningState
{
    private readonly bool _allDisabled;
    private readonly Dictionary<string, bool> _overrides;

    private PragmaWarningState(bool allDisabled, Dictionary<string, bool> overrides)
    {
        _allDisabled = allDisabled;
        _overrides = overrides;
    }

    /// <summary>
    /// State at <paramref name="position"/> (normally the moved type's
    /// <see cref="SyntaxNode.SpanStart"/>, so directives in its leading trivia count).
    /// </summary>
    internal static PragmaWarningState At(SyntaxNode root, int position)
    {
        var pragmas = new List<PragmaWarningDirectiveTriviaSyntax>();
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (trivia.SpanStart >= position)
                break;
            if (TryGetActivePragma(trivia, out var pragma))
                pragmas.Add(pragma);
        }

        return FromPragmas(pragmas);
    }

    /// <summary>
    /// State produced by the <c>#pragma warning</c> directives that a new
    /// move_type_to_file target carries over verbatim: the directive trivia of
    /// the copied using directives and the moved type's own leading trivia.
    /// Directives inside the type body come after the type's start and do not
    /// count, and comment text that merely mentions a pragma is not a directive.
    /// </summary>
    internal static PragmaWarningState CarriedInto(
        IEnumerable<UsingDirectiveSyntax> usings,
        TypeDeclarationSyntax typeNode)
    {
        var pragmas = new List<PragmaWarningDirectiveTriviaSyntax>();
        foreach (var directive in usings)
        {
            foreach (var trivia in directive.DescendantTrivia(descendIntoTrivia: true))
            {
                if (TryGetActivePragma(trivia, out var pragma))
                    pragmas.Add(pragma);
            }
        }

        foreach (var trivia in typeNode.GetLeadingTrivia())
        {
            if (TryGetActivePragma(trivia, out var pragma))
                pragmas.Add(pragma);
        }

        return FromPragmas(pragmas);
    }

    private static bool TryGetActivePragma(SyntaxTrivia trivia, out PragmaWarningDirectiveTriviaSyntax pragma)
    {
        if (trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia)
            && trivia.GetStructure() is PragmaWarningDirectiveTriviaSyntax candidate
            && candidate.IsActive)
        {
            pragma = candidate;
            return true;
        }

        pragma = null!;
        return false;
    }

    private static PragmaWarningState FromPragmas(IEnumerable<PragmaWarningDirectiveTriviaSyntax> pragmas)
    {
        var allDisabled = false;
        var overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var pragma in pragmas)
        {
            var disable = pragma.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword);
            var ids = pragma.ErrorCodes
                .Select(code => NormalizeId(code.ToString()))
                .Where(code => code.Length > 0)
                .ToList();

            if (ids.Count == 0)
            {
                allDisabled = disable;
                overrides.Clear();
                continue;
            }

            foreach (var id in ids)
            {
                if (disable == allDisabled)
                    overrides.Remove(id);
                else
                    overrides[id] = disable;
            }
        }

        return new PragmaWarningState(allDisabled, overrides);
    }

    /// <summary>
    /// True when both states suppress exactly the same warnings.
    /// </summary>
    internal bool SameAs(PragmaWarningState other)
    {
        if (_allDisabled != other._allDisabled || _overrides.Count != other._overrides.Count)
            return false;

        foreach (var (id, disabled) in _overrides)
        {
            if (!other._overrides.TryGetValue(id, out var otherDisabled) || otherDisabled != disabled)
                return false;
        }

        return true;
    }

    private static string NormalizeId(string id)
    {
        id = id.Trim();
        if (id.Length > 0 && id.All(char.IsDigit))
            return "CS" + id.PadLeft(4, '0');
        if (id.StartsWith("CS", StringComparison.OrdinalIgnoreCase))
            return id.ToUpperInvariant();
        return id;
    }

    /// <summary>
    /// Lines that put a new file into this state (empty when nothing is disabled).
    /// </summary>
    internal string BuildDisableLines()
    {
        var lines = new List<string>();
        if (_allDisabled)
        {
            lines.Add("#pragma warning disable");
            var restored = _overrides.Where(p => !p.Value).Select(p => p.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (restored.Count > 0)
                lines.Add("#pragma warning restore " + string.Join(", ", restored));
        }
        else
        {
            var disabled = _overrides.Where(p => p.Value).Select(p => p.Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (disabled.Count > 0)
                lines.Add("#pragma warning disable " + string.Join(", ", disabled));
        }

        return lines.Count == 0 ? "" : string.Join("\n", lines) + "\n\n";
    }
}
