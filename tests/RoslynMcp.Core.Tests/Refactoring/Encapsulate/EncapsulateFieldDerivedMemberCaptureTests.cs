using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Encapsulate;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring;

/// <summary>
/// Regression tests for #3482: <c>encapsulate_field</c> rewrote a reference inside a
/// derived class that declares its own member with the property's name, so the
/// rewritten use bound to the derived member (result 1 became 99) while the
/// operation reported success.
/// </summary>
public partial class EncapsulateFieldOperationTests
{
    private const string DerivedMemberSource = """
        class Base
        {
            public int foo = 1;
        }

        class Derived : Base
        {
            public int Foo = 99;
            public int Get() => foo;
        }
        """;

    private const string DerivedNoMemberSource = """
        class Base
        {
            public int foo = 1;
        }

        class Derived : Base
        {
            public int Get() => foo;
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncapsulateField_RewrittenUseCapturedByDerivedMember_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedMemberSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new EncapsulateFieldOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = "foo",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.NameCollision, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_DerivedClassWithoutSameNamedMember_StillEncapsulates()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DerivedNoMemberSource);
        var operation = new EncapsulateFieldOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = "foo"
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Get() => Foo;", updated);
    }


    // #3482 review: receiver.foo, receiver?.foo and object-initializer targets whose
    // rewritten name (the property Foo) would bind to Derived.Foo.
    [SkippableTheory]
    [InlineData("int M(Derived d) => d.foo;")]
    [InlineData("int? M(Derived d) => d?.foo;")]
    [InlineData("Derived M() => new Derived { foo = 5 };")]
    public async Task EncapsulateField_QualifiedOrInitializerUseCapturedByDerivedMember_Refuses(string use)
    {
        var source = "class Base\n{\n    private int foo = 1;\n\n    class Derived : Base\n    {\n        public int Foo => 99;\n        " + use + "\n    }\n}\n";
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new EncapsulateFieldOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = "foo"
        }));

        Assert.Equal(ErrorCodes.NameCollision, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task EncapsulateField_ThisQualifiedUseInDerivedWithoutSameNamedMember_Rewrites()
    {
        const string source = """
            class Base
            {
                private int foo = 1;

                class Derived : Base
                {
                    public int Get() => this.foo;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new EncapsulateFieldOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = "foo"
        });

        Assert.True(result.Success);
        var lines = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath)).Split('\n').Select(l => l.Trim());
        Assert.Contains("public int Get() => this.Foo;", lines);
    }

    [SkippableFact]
    public async Task EncapsulateField_BaseQualifiedUseInDerivedWithSameNamedMember_Rewrites()
    {
        const string source = """
            class Base
            {
                private int foo = 1;

                class Derived : Base
                {
                    public int Foo => 99;
                    public int Get() => base.foo;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new EncapsulateFieldOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new EncapsulateFieldParams
        {
            SourceFile = workspace.SourcePath,
            FieldName = "foo"
        });

        Assert.True(result.Success);
        var lines = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath)).Split('\n').Select(l => l.Trim());
        Assert.Contains("public int Get() => base.Foo;", lines);
    }

    [SkippableFact]
    public async Task EncapsulateField_AllFiles_SkipsFieldCapturedByDerivedMember_ButEncapsulatesSibling()
    {
        const string source = """
            class Base
            {
                private int foo = 1;
                private int bar = 2;

                class Derived : Base
                {
                    public int Foo => 99;
                    public int Get() => foo;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new EncapsulateFieldOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new EncapsulateFieldParams
        {
            AllFiles = true
        });

        Assert.True(result.Success);
        var lines = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath)).Split('\n').Select(l => l.Trim()).ToList();
        Assert.Contains("private int foo = 1;", lines);
        Assert.Contains("public int Get() => foo;", lines);
        Assert.Contains("private int _bar= 2;", lines);
        Assert.DoesNotContain("private int bar = 2;", lines);
        Assert.DoesNotContain("private int _foo = 1;", lines);
    }
}
