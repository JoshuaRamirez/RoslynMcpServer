using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Encapsulate;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Encapsulate;

/// <summary>
/// Regression tests for #3477: encapsulate_field left uses in inactive #if
/// code un-renamed when the backing field was renamed (foo -> _foo) or when
/// external uses were redirected to the property, breaking the other build
/// configuration.
/// </summary>
public class EncapsulateFieldInactiveIfTests
{
    private const string InactiveSameTypeSource = """
        public class Counter
        {
            public int foo = 1;

            public int Active() => foo + 1;

        #if !DEBUG
            public int Release() => foo + 2;
            public string Describe() => $"{foo} {@foo} {foo.ToString()}";
            public string Literal() => "foo"; // foo
            public int Other() => foobar + food;
        #endif
        }
        """;

    private const string InactiveExternalSource = """
        public class Counter
        {
            public int foo = 1;
        }

        public class Reader
        {
            public int Active(Counter c) => c.foo;

        #if !DEBUG
            public int Release(Counter c) => c.foo + 1;

            public int Local()
            {
                Counter c = new Counter();
        #if INNER
                return c.foo;
        #endif
                return 0;
            }
        #endif
        }
        """;

    private static async Task<(bool Success, string? Error, string After)> EncapsulateAsync(
        string source,
        string fieldName,
        string? propertyName,
        bool updateReferences = true)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var result = await new EncapsulateFieldOperation(workspace.Context).ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = fieldName,
            PropertyName = propertyName,
            UpdateReferences = updateReferences
        });

        return (result.Success, result.Error?.Message, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_SameTypeUseInInactiveIf_IsRenamedToBackingField()
    {
        var (success, error, after) = await EncapsulateAsync(InactiveSameTypeSource, "foo", "Foo");

        Assert.True(success, error);
        Assert.Contains("_foo", after, StringComparison.Ordinal);
        Assert.Contains("public int Active() => _foo + 1;", after, StringComparison.Ordinal);
        Assert.True(after.Contains("public int Release() => _foo + 2;"), after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveInterpolationHole_IsRenamed_LiteralsAndCommentsUntouched()
    {
        var (success, error, after) = await EncapsulateAsync(InactiveSameTypeSource, "foo", "Foo");

        Assert.True(success, error);
        Assert.True(after.Contains("public string Describe() => $\"{_foo} {_foo} {_foo.ToString()}\";"), after);
        Assert.Contains("public string Literal() => \"foo\"; // foo", after, StringComparison.Ordinal);
        Assert.Contains("public int Other() => foobar + food;", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task EncapsulateField_ExternalUseInInactiveIf_IsRedirectedToProperty()
    {
        var (success, error, after) = await EncapsulateAsync(InactiveExternalSource, "foo", "Count");

        Assert.True(success, error);
        Assert.True(after.Contains("public int Active(Counter c) => c.Count;"), after);
        Assert.True(after.Contains("public int Release(Counter c) => c.Count + 1;"), after);
        Assert.True(after.Contains("return c.Count;"), after);
        Assert.DoesNotContain("c.foo", after, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task EncapsulateField_VerbatimField_InactiveUseIsRenamedToBackingField()
    {
        const string source = """
            public class Counter
            {
                public int @foo = 1;

            #if !DEBUG
                public int Release() => @foo + foo;
            #endif
            }
            """;
        var (success, error, after) = await EncapsulateAsync(source, "@foo", "Foo");

        Assert.True(success, error);
        Assert.True(after.Contains("public int Release() => _foo + _foo;"), after);
    }
}
