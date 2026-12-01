using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using RoslynMcp.Core.Refactoring.Convert;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Defensive tests for #3642: <c>WithMethodName</c> uses
/// <c>EscapedIdentifier</c> so a reserved <c>newName</c> is emitted as a
/// verbatim identifier. <c>convert_to_async</c> does not currently pass a
/// reserved name into this helper — <c>needsRename</c> is only true when
/// the name becomes <c>*Async</c>, which is never a keyword, and with
/// <c>renameToAsync</c> false the original <c>@class()</c> token is left
/// unchanged — so this is hardening rather than a user-visible fix.
/// </summary>
public class ConvertToAsyncEscapedCallSiteNameTests
{
    [Fact]
    public void WithMethodName_ReservedKeyword_EmitsVerbatimIdentifier()
    {
        var name = SyntaxFactory.IdentifierName("x");
        var rewritten = ConvertToAsyncOperation.WithMethodName(name, "class");
        Assert.Equal("@class", rewritten.ToFullString());
        Assert.Equal("class", rewritten.Identifier.ValueText);
    }

    [Theory]
    [InlineData("classAsync", "classAsync")]
    [InlineData("Ordinary", "Ordinary")]
    [InlineData("@class", "@class")]
    public void WithMethodName_NonReservedName_DoesNotAddOrDoubleEscape(string newName, string expected)
    {
        var name = SyntaxFactory.IdentifierName("x");
        var rewritten = ConvertToAsyncOperation.WithMethodName(name, newName);
        Assert.Equal(expected, rewritten.ToFullString());
    }

    [Fact]
    public void WithMethodName_PreservesTrivia()
    {
        var name = SyntaxFactory.IdentifierName(
            SyntaxFactory.Identifier(
                SyntaxFactory.TriviaList(SyntaxFactory.Space),
                "x",
                SyntaxFactory.TriviaList(SyntaxFactory.Space)));
        var rewritten = ConvertToAsyncOperation.WithMethodName(name, "class");
        Assert.Equal(" @class ", rewritten.ToFullString());
    }
}
