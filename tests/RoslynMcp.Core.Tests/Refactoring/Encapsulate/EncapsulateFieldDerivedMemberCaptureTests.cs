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
}
