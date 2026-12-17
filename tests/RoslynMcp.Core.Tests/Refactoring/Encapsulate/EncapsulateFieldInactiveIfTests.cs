using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Encapsulate;
using Xunit;
using TempWorkspace = RoslynMcp.Core.Tests.Refactoring.EncapsulateFieldStructDefiniteAssignmentTests.TempWorkspace;

namespace RoslynMcp.Core.Tests.Refactoring.Encapsulate;

/// <summary>
/// Regression tests for #3477: encapsulate_field left uses in inactive #if
/// code un-renamed when the backing field was renamed (foo -> _foo). Inactive
/// text is unbound, so only unqualified / this.-qualified uses positioned
/// inside the containing type are rewritten; everything ambiguous is left
/// alone or refused.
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

    private static async Task<(bool Success, string? ErrorCode, string? Error, string After)> EncapsulateAsync(
        string source,
        string fieldName,
        string? propertyName,
        bool updateReferences = true)
    {
        await using var workspace = await TempWorkspace.CreateAsync(source);
        try
        {
            var result = await new EncapsulateFieldOperation(workspace.Context).ExecuteAsync(new EncapsulateFieldParams
            {
                SourceFile = workspace.SourcePath,
                FieldName = fieldName,
                PropertyName = propertyName,
                UpdateReferences = updateReferences
            });

            return (result.Success, result.Error?.Code, result.Error?.Message, await File.ReadAllTextAsync(workspace.SourcePath));
        }
        catch (RefactoringException ex)
        {
            return (false, ex.ErrorCode, ex.Message, await File.ReadAllTextAsync(workspace.SourcePath));
        }
    }

    /// <summary>
    /// Everything after the generated property (the output up to and
    /// including the property's closing brace is the same in every case), so
    /// the assertions compare the rest of the file exactly.
    /// </summary>
    private static string AfterProperty(string after)
    {
        var normalized = after.ReplaceLineEndings("\n");
        var setIndex = normalized.IndexOf("    set\n", StringComparison.Ordinal);
        Assert.True(setIndex >= 0, normalized);
        var end = normalized.IndexOf("\n}\n", setIndex, StringComparison.Ordinal);
        Assert.True(end >= 0, normalized);
        return normalized[(end + 3)..].TrimEnd();
    }

    private static void AssertRest(string expected, string after) =>
        Assert.Equal(expected.ReplaceLineEndings("\n").TrimEnd(), AfterProperty(after));

    [SkippableFact]
    public async Task EncapsulateField_SameTypeUseInInactiveIf_IsRenamedToBackingField()
    {
        var (success, _, error, after) = await EncapsulateAsync(InactiveSameTypeSource, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

            public int Active() => _foo + 1;

        #if !DEBUG
            public int Release() => _foo + 2;
            public string Describe() => $"{_foo} {_foo} {_foo.ToString()}";
            public string Literal() => "foo"; // foo
            public int Other() => foobar + food;
        #endif
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveInterpolationHole_IsRenamed_LiteralsAndCommentsUntouched()
    {
        var (success, _, error, after) = await EncapsulateAsync(InactiveSameTypeSource, "foo", "Foo");

        Assert.True(success, error);
        var normalized = after.ReplaceLineEndings("\n");
        Assert.Equal(
            """
            #if !DEBUG
                public int Release() => _foo + 2;
                public string Describe() => $"{_foo} {_foo} {_foo.ToString()}";
                public string Literal() => "foo"; // foo
                public int Other() => foobar + food;
            #endif
            }
            """.ReplaceLineEndings("\n"),
            normalized[normalized.IndexOf("#if", StringComparison.Ordinal)..].TrimEnd());
    }

    [SkippableFact]
    public async Task EncapsulateField_ExternalUseInInactiveIf_IsLeftAlone()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;
            }

            public class Reader
            {
                public int Active(Counter c) => c.foo;

            #if !DEBUG
                public int Release(Counter c) => c.foo + 1;
            #endif
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Count");

        Assert.True(success, error);
        AssertRest("""
        }

        public class Reader
        {
            public int Active(Counter c) => c.Count;

        #if !DEBUG
            public int Release(Counter c) => c.foo + 1;
        #endif
        }
        """, after);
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
        var (success, _, error, after) = await EncapsulateAsync(source, "@foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

        #if !DEBUG
            public int Release() => _foo + _foo;
        #endif
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveOtherTypeSameNamedField_IsLeftAlone()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;
            }

            public class Dto
            {
                public int foo;
            }

            public class Box<T, U>
            {
                public static int foo;
            }

            public class Other
            {
                public int foo;

            #if !DEBUG
                public int Use(Other o) => foo + o.foo + this.foo + Box<int, int>.foo;
                public Dto Make() => new Dto { foo = 1 };
                public (int, int) Tuple() => (foo: 1, 2);
            #endif
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""
        }

        public class Dto
        {
            public int foo;
        }

        public class Box<T, U>
        {
            public static int foo;
        }

        public class Other
        {
            public int foo;

        #if !DEBUG
            public int Use(Other o) => foo + o.foo + this.foo + Box<int, int>.foo;
            public Dto Make() => new Dto { foo = 1 };
            public (int, int) Tuple() => (foo: 1, 2);
        #endif
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveUseOnOtherReceiverInsideType_IsLeftAlone()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

            #if !DEBUG
                public int Compare(Counter o) => o.foo + this.foo + foo;
            #endif
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

        #if !DEBUG
            public int Compare(Counter o) => o.foo + this._foo + _foo;
        #endif
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveLocalParameterAndLabel_AreLeftAlone()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

                private static int M(int foo) => foo;

            #if !DEBUG
                public int P(int foo) => foo + 1;
                public int L()
                {
                    int foo = 2;
                    return foo;
                }
                public int Q() => M(foo: foo);
            #endif
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

            private static int M(int foo) => foo;

        #if !DEBUG
            public int P(int foo) => foo + 1;
            public int L()
            {
                int foo = 2;
                return foo;
            }
            public int Q() => M(foo: _foo);
        #endif
        }
        """, after);
    }


    [SkippableFact]
    public async Task EncapsulateField_InactiveConstructorThisFoo_IsRenamed_ParameterLeftAlone()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

            #if !DEBUG
                public Counter(int foo) { this.foo = foo; }
            #endif
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

        #if !DEBUG
            public Counter(int foo) { this._foo = foo; }
        #endif
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveLambdaParameter_DoesNotHideSiblingFieldUses()
    {
        const string source = """
            using System;

            public class Counter
            {
                public int foo = 1;

            #if !DEBUG
                public void Run()
                {
                    int Local() => foo + 1;
                    Func<int> f = () => foo * 2;
                    Func<int, int> g = foo => foo + 1;
                }
            #endif
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

        #if !DEBUG
            public void Run()
            {
                int Local() => _foo + 1;
                Func<int> f = () => _foo * 2;
                Func<int, int> g = foo => foo + 1;
            }
        #endif
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveBlockInsideMethodWithActiveParameter_RewritesThisFoo()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

                public int M(int foo)
                {
            #if !DEBUG
                    return this.foo + foo;
            #endif
                    return this.foo + foo;
                }
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

            public int M(int foo)
            {
        #if !DEBUG
                return this._foo + foo;
        #endif
                return this._foo + foo;
            }
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveBlockDeclaringNewName_IsRefusedWithNameCollision()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

            #if !DEBUG
                public int Shadow()
                {
                    int _foo = 5;
                    return foo + _foo;
                }
            #endif
            }
            """;
        var (success, code, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.False(success);
        Assert.Equal(ErrorCodes.NameCollision, code);
        Assert.Contains("_foo", error, StringComparison.Ordinal);
        Assert.Equal(source, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveBlockInsideMethodWithActiveLocalOfNewName_IsRefusedWithNameCollision()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

                public int Shadow()
                {
                    int _foo = 5;
            #if !DEBUG
                    return foo + _foo;
            #endif
                    return _foo;
                }
            }
            """;
        var (success, code, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.False(success);
        Assert.Equal(ErrorCodes.NameCollision, code);
        Assert.Contains("_foo", error, StringComparison.Ordinal);
        Assert.Equal(source, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactiveBlockBeforeNestedType_UsesBackingFieldNotProperty()
    {
        const string source = """
            public class Counter
            {
                public int foo = 1;

            #if !DEBUG
                public int Release() => foo + 2;
            #endif

                public class Nested
                {
                }
            }
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

        #if !DEBUG
            public int Release() => _foo + 2;
        #endif

            public class Nested
            {
            }
        }
        """, after);
    }

    [SkippableFact]
    public async Task EncapsulateField_InactivePartialAtEndOfFile_IsLeftAlone()
    {
        const string source = """
            public partial class Counter
            {
                public int foo = 1;

                public void Bump(ref int x) { }
            }

            #if !DEBUG
            public partial class Counter
            {
                public void Run() => Bump(ref foo);
            }
            #endif
            """;
        var (success, _, error, after) = await EncapsulateAsync(source, "foo", "Foo");

        Assert.True(success, error);
        AssertRest("""

            public void Bump(ref int x) { }
        }

        #if !DEBUG
        public partial class Counter
        {
            public void Run() => Bump(ref foo);
        }
        #endif
        """, after);
    }
}
