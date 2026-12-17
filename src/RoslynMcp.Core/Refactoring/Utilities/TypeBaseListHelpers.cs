using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Shared base-list insertion used by <c>extract_interface</c> and
/// <c>extract_base_class</c>. A trivia-less <see cref="BaseListSyntax"/>
/// glued the last base type onto a following <c>where</c> clause
/// (<c>:IBoxwhere</c> / <c>:BoxBasewhere</c>, #2601).
/// </summary>
internal static class TypeBaseListHelpers
{
    /// <summary>
    /// Adds <paramref name="baseTypeName"/> to <paramref name="type"/>'s
    /// base list. When <paramref name="insertFirst"/> is true, the new type
    /// is inserted before existing base types (a class base); otherwise it
    /// is appended (an interface). Ensures a space after the colon and, when
    /// constraint clauses follow, a trailing space so the last base type is
    /// not glued to <c>where</c>.
    /// </summary>
    internal static T WithAddedBaseType<T>(T type, string baseTypeName, bool insertFirst = false)
        where T : TypeDeclarationSyntax
    {
        var baseType = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName(baseTypeName));
        return (T)type.WithBaseList(AddBaseType(type, baseType, insertFirst));
    }

    internal static BaseListSyntax AddBaseType(
        TypeDeclarationSyntax type,
        BaseTypeSyntax baseType,
        bool insertFirst)
    {
        if (type.BaseList == null)
        {
            var created = SyntaxFactory.BaseList(
                ColonWithTrailingSpace(SyntaxFactory.Token(SyntaxKind.ColonToken)),
                SyntaxFactory.SingletonSeparatedList(baseType));
            return WithConstraintSpacing(created, type);
        }

        BaseListSyntax updated;
        if (insertFirst)
        {
            var types = new[] { baseType }.Concat(type.BaseList.Types).ToArray();
            var separators = new List<SyntaxToken>(Math.Max(types.Length - 1, 0));
            if (types.Length > 1)
            {
                separators.Add(CommaWithSpace());
                separators.AddRange(type.BaseList.Types.GetSeparators());
            }

            updated = SyntaxFactory.BaseList(
                ColonWithTrailingSpace(type.BaseList.ColonToken),
                SyntaxFactory.SeparatedList<BaseTypeSyntax>(types, separators));
        }
        else
        {
            updated = type.BaseList.AddTypes(baseType)
                .WithColonToken(ColonWithTrailingSpace(type.BaseList.ColonToken));
        }

        return WithConstraintSpacing(updated, type);
    }

    private static BaseListSyntax WithConstraintSpacing(BaseListSyntax baseList, TypeDeclarationSyntax type)
    {
        if (type.ConstraintClauses.Count == 0)
            return baseList;

        return EnsureRealTrailingSpace(baseList);
    }

    private static SyntaxToken ColonWithTrailingSpace(SyntaxToken colon) =>
        colon.WithTrailingTrivia(WithRealTrailingSpace(colon.TrailingTrivia));

    private static BaseListSyntax EnsureRealTrailingSpace(BaseListSyntax baseList) =>
        baseList.WithTrailingTrivia(WithRealTrailingSpace(baseList.GetTrailingTrivia()));

    /// <summary>
    /// Replaces elastic / empty whitespace with a real <c> </c> so the
    /// written text has a space after <c>:</c> and before <c>where</c>.
    /// Comments and end-of-line trivia are preserved.
    /// </summary>
    private static SyntaxTriviaList WithRealTrailingSpace(SyntaxTriviaList trivia)
    {
        var kept = new List<SyntaxTrivia>();
        var hasSpace = false;
        foreach (var item in trivia)
        {
            if (item.IsKind(SyntaxKind.WhitespaceTrivia))
            {
                if (!hasSpace)
                {
                    kept.Add(SyntaxFactory.Space);
                    hasSpace = true;
                }

                continue;
            }

            if (item.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                kept.Add(item);
                hasSpace = true;
                continue;
            }

            kept.Add(item);
        }

        if (!hasSpace)
            kept.Add(SyntaxFactory.Space);

        return SyntaxFactory.TriviaList(kept);
    }

    private static SyntaxToken CommaWithSpace() =>
        SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(SyntaxFactory.Space);
}
