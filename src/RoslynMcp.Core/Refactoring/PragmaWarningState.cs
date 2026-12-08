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
        var allDisabled = false;
        var overrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (trivia.SpanStart >= position)
                break;
            if (!trivia.IsKind(SyntaxKind.PragmaWarningDirectiveTrivia))
                continue;
            if (trivia.GetStructure() is not PragmaWarningDirectiveTriviaSyntax pragma || !pragma.IsActive)
                continue;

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
