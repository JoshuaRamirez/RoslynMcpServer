using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Signature;
using RoslynMcp.Core.Refactoring.Utilities;
using RoslynMcp.Core.Resolution;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Signature;

/// <summary>
/// Operation-level tests for <see cref="ChangeReturnTypeOperation"/>.
/// </summary>
public class ChangeReturnTypeOperationTests
{
    #region Input Validation

    [Fact]
    public void Validate_MissingSourceFile_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(ValidParams(sourceFile: "")));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
    }

    [Fact]
    public void Validate_MissingMethodName_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(ValidParams(methodName: "")));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
    }

    [Fact]
    public void Validate_MissingNewReturnType_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(ValidParams(newReturnType: "")));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
    }

    [Fact]
    public void Validate_RelativePath_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(ValidParams(sourceFile: "Worker.cs")));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [Fact]
    public void Validate_MissingFile_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(ValidParams()));

        Assert.Equal(ErrorCodes.SourceFileNotFound, ex.ErrorCode);
    }

    [Fact]
    public void Validate_InvalidTypeSyntax_Throws()
    {
        var path = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnInvalidType.cs");
        File.WriteAllText(path, "class C {}");
        try
        {
            var ex = Assert.Throws<RefactoringException>(() =>
                ChangeReturnTypeOperation.Validate(ValidParams(sourceFile: path, newReturnType: "int int")));

            Assert.Equal(ErrorCodes.InvalidReturnType, ex.ErrorCode);
            Assert.Equal("1015", ex.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IsValidReturnType_RejectsInvalidSyntax()
    {
        Assert.False(ChangeReturnTypeOperation.IsValidReturnType("int int"));
        Assert.False(ChangeReturnTypeOperation.IsValidReturnType("@@@"));
        Assert.True(ChangeReturnTypeOperation.IsValidReturnType("int"));
        Assert.True(ChangeReturnTypeOperation.IsValidReturnType("void"));
        Assert.True(ChangeReturnTypeOperation.IsValidReturnType("List<string>"));
    }

    [Fact]
    public void Validate_AllFilesFalse_WithoutSourceFile_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
            {
                AllFiles = false,
                MethodName = "Process",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Contains("sourceFile", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_AllFilesTrue_WithoutSourceFileOrMethodName_DoesNotThrow()
    {
        ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });
    }

    [Fact]
    public void Validate_AllFilesTrue_WithRelativeSourceFile_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
            {
                AllFiles = true,
                SourceFile = "Worker.cs",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [Fact]
    public void Validate_AllFilesTrue_WithNonCSharpSourceFile_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
            {
                AllFiles = true,
                SourceFile = "/tmp/Worker.txt",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.InvalidSourcePath, ex.ErrorCode);
    }

    [Fact]
    public void Validate_AllFilesTrue_WithMissingSourceFile_DoesNotThrow()
    {
        ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
        {
            AllFiles = true,
            SourceFile = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnTypeMissingAllFiles.cs"),
            NewReturnType = "long"
        });
    }

    [Fact]
    public void Validate_AllFilesTrue_WithMethodName_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
            {
                AllFiles = true,
                MethodName = "Process",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Contains("methodName", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_AllFilesTrue_WithLine_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
            {
                AllFiles = true,
                Line = 1,
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Contains("line", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_AllFilesTrue_WithColumn_Throws()
    {
        var ex = Assert.Throws<RefactoringException>(() =>
            ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
            {
                AllFiles = true,
                Column = 1,
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Contains("column", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildAllFilesDescription_SingularAndPlural()
    {
        Assert.Equal("Change return type", ChangeReturnTypeOperation.BuildAllFilesDescription(1));
        Assert.Equal("Change 2 return types", ChangeReturnTypeOperation.BuildAllFilesDescription(2));
    }

    #endregion

    #region Happy Path

    [SkippableFact]
    public async Task ChangeReturnType_SimpleChange_UpdatesDeclaration()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.False(result.Preview);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public long Process()", text);
        Assert.Contains("return 1;", text);
        Assert.DoesNotContain("public int Process()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ImplicitConversion_LeavesReturnExpression()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "object"
        });

        Assert.True(result.Success);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public object Process()", text);
        Assert.Contains("return 1;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_NonVoidToVoid_StripsReturnExpressions()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "void"
        });

        Assert.True(result.Success);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public void Process()", text);
        Assert.Contains("return;", text);
        Assert.DoesNotContain("return 1;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_VoidToNonVoid_AddsDefaultReturn()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public void Process()
                {
                    System.Console.WriteLine("hi");
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "int"
        });

        Assert.True(result.Success);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Process()", text);
        Assert.Contains("return default(int);", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_VoidReturnToNonVoid_ReplacesBareReturn()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public void Process(bool skip)
                {
                    if (skip)
                        return;
                    System.Console.WriteLine("go");
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "int"
        });

        Assert.True(result.Success);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Process(bool skip)", text);
        Assert.Contains("return default(int);", text);
        Assert.DoesNotContain("\n            return;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_OverrideAndInterface_UpdatesChain()
    {
        const string source = """
            namespace TestApp;

            public interface IWorker
            {
                int Process();
            }

            public class Worker : IWorker
            {
                public virtual int Process()
                {
                    return 1;
                }
            }

            public class Derived : Worker
            {
                public override int Process()
                {
                    return 2;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "object",
            Line = 10
        });

        Assert.True(result.Success);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("object Process();", text);
        Assert.Contains("public virtual object Process()", text);
        Assert.Contains("public override object Process()", text);
        Assert.Contains("return 1;", text);
        Assert.Contains("return 2;", text);
        Assert.DoesNotContain("int Process()", text);
        Assert.DoesNotContain("int Process();", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_Preview_ReturnsChangesAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Preview = true
        });

        Assert.True(result.Success);
        Assert.True(result.Preview);
        Assert.NotNull(result.PendingChanges);
        Assert.NotEmpty(result.PendingChanges);
        Assert.Contains(result.PendingChanges, c =>
            c.AfterSnippet != null &&
            c.AfterSnippet.Contains("public long Process()") &&
            c.AfterSnippet.Contains("return 1;"));

        var after = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Equal(original, after);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExpressionBodiedVoidToValue_AddsDefault()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public void Process() => System.Console.WriteLine("hi");
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "int"
        });

        Assert.True(result.Success);

        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Process()", text);
        Assert.Contains("return default(int);", text);
    }

    #endregion

    #region Rejects

    [SkippableFact]
    public async Task ChangeReturnType_SameType_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.SameLocation, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_Incompatible_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public string Process()
                {
                    return "hi";
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal("3133", ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_OverloadCollision_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }

                public string Process()
                {
                    return "a";
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "string",
                Line = 5
            }));

        Assert.Equal(ErrorCodes.SignatureMatchesOverload, ex.ErrorCode);
        Assert.Equal("3132", ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_MethodGroup_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }

                public void Run()
                {
                    System.Func<int> fn = Process;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "object"
            }));

        Assert.Equal(ErrorCodes.UnsupportedCallSite, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverResultContext_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int Run()
                {
                    dynamic d = this;
                    int b = d.Get();
                    return b;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal("3133", ex.ErrorCode);
        Assert.Contains("dynamic", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverArgument_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    Show(d.Get());
                }

                private static void Show(int x) { }
                private static void Show(long x) { }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal("3133", ex.ErrorCode);
        Assert.Contains("dynamic", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverDifferentMethodName_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int Run()
                {
                    dynamic d = this;
                    return d.Other();
                }

                public int Other() => 1;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverUnusedConditionalAccess_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    d?.Get();
                    _ = d?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverConsumedDiscardAssignment_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    int? x = (_ = d?.Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal("3133", ex.ErrorCode);
        Assert.Contains("dynamic", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverVoidExpressionLambda_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    Action run = () => d.Get();
                    run();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverVoidExpressionBodyMethod_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run() => ((dynamic)this).Get();
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverForIterators_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    for (d.Get(); false; d.Get())
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverDifferentArgumentCountOverload_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int Get(int value) => value;

                public int Run()
                {
                    dynamic d = this;
                    return d.Get(1);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = 7,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverMatchingOverload_StillThrows()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int Get(int value) => value;

                public int Run()
                {
                    dynamic d = this;
                    int b = d.Get(1);
                    return b;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                Line = 9,
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Contains("dynamic", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverDifferentGenericArity_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int Get<T>(T value) => 0;

                public int Run()
                {
                    dynamic d = this;
                    return d.Get<int>(1);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = 7,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_StaticTargetIgnoredByDynamicReceiverScan_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public static class Helpers
            {
                public static int Get() => 7;
            }

            public class Other
            {
                public int Get() => 1;
            }

            public class Runner
            {
                public void Run()
                {
                    dynamic d = new Other();
                    int x = d.Get();
                    Console.WriteLine(x);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public static int Get()"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public static long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalDiscardAssignmentToVoid_Throws()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    Worker c = this;
                    _ = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "void"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAccessToRefLikeType_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public string Get() => "x";

                public void Run()
                {
                    Worker c = this;
                    c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "ReadOnlySpan<char>"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalDiscardToRefLikeType_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public string Get() => "x";

                public void Run()
                {
                    Worker c = this;
                    _ = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "ReadOnlySpan<char>"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NestedConditionalAccessToRefLikeType_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public Worker Next => this;

                public string Get() => "x";

                public void Run()
                {
                    Worker c = this;
                    _ = c?.Next?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "ReadOnlySpan<char>"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAccessToUnconstrainedTypeParameter_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker<T>
            {
                public string Get() => default;

                public void Run()
                {
                    Worker<T> c = this;
                    _ = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAccessToAllowsRefStructTypeParameter_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker<T> where T : struct, allows ref struct
            {
                public string Get() => default;

                public void Run()
                {
                    Worker<T> c = this;
                    _ = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAccessToConstructedTypeParameter_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker<T>
            {
                public object Get() => throw new System.NotSupportedException();
            }

            public class Other
            {
                public void Run()
                {
                    Worker<int> c = new();
                    _ = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "T"
        });

        Assert.True(result.Success);
        Assert.Contains("public T Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicArgumentConditionalAccessUnconstrainedTypeParameter_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker<T>
            {
                public object Get(int x) => throw new System.NotSupportedException();

                public void Run()
                {
                    dynamic arg = 1;
                    Worker<T> worker = this;
                    worker?.Get(arg);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "T"
        });

        Assert.True(result.Success);
        Assert.Contains("public T Get(int x)", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverInterfaceDeclarationExcluded_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public interface IWorker
            {
                int Get();
            }

            public class Worker : IWorker
            {
                int IWorker.Get() => 1;
            }

            public class Other
            {
                public int Use()
                {
                    dynamic d = new Worker();
                    return d.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "int Get();"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get();", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverInaccessiblePrivateTarget_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class A
            {
                private int Get() => 7;

                public long Read() => Get();
            }

            public class B
            {
                public int Get() => 1;

                public int Use()
                {
                    dynamic d = this;
                    return d.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "private int Get()"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("private long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAssignmentToRealUnderscoreLocal_Throws()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    int? _ = null;
                    Worker c = this;
                    _ = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_MissingMethod_Throws()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Other() => 1;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MethodNotFound, ex.ErrorCode);
    }

    [Fact]
    public void ChangeReturnType_UneditableDocument_Throws()
    {
        var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("P", LanguageNames.CSharp);
        var document = workspace.AddDocument(project.Id, "Generated.cs", SourceText.From("class C {}"));

        var ex = Assert.Throws<RefactoringException>(() =>
            DocumentEditableHelpers.ValidateDocumentIsEditable(document, workspace));

        Assert.Equal(ErrorCodes.DocumentNotEditable, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConvertDisabledVoidToValue_Throws()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public void Process()
                {
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "int",
                ConvertReturnStatements = false
            }));

        Assert.Equal(ErrorCodes.CannotConvertReturn, ex.ErrorCode);
        Assert.Equal("3134", ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_InvocationResultContext_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }

                public void Run()
                {
                    int value = Process();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DiscardedInvocation_AllowsWidening()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process()
                {
                    return 1;
                }

                public void Run()
                {
                    Process();
                    var inferred = Process();
                    object boxed = Process();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public long Process()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_UneditableOverrideContract_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public override int GetHashCode()
                {
                    return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "GetHashCode",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UneditableInterfaceContract_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker : System.IDisposable
            {
                public void Dispose()
                {
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Dispose",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AsyncTask_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public async System.Threading.Tasks.Task Process()
                {
                    return;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "System.Threading.Tasks.Task<int>"
            }));

        Assert.Equal(ErrorCodes.AsyncReturnTypeUnsupported, ex.ErrorCode);
        Assert.Equal("3135", ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_Iterator_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public System.Collections.Generic.IEnumerable<int> Process()
                {
                    yield return 1;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "System.Collections.Generic.IEnumerable<string>"
            }));

        Assert.Equal(ErrorCodes.ContainsYield, ex.ErrorCode);
        Assert.Equal("3031", ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_QualifiesTypeInOtherDocument()
    {
        const string worker = """
            using Text = System.String;

            namespace TestApp;

            public class Worker
            {
                public virtual object Process()
                {
                    return "";
                }
            }
            """;
        const string derived = """
            namespace TestApp;

            public class Derived : Worker
            {
                public override object Process()
                {
                    return "";
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(
            ("Worker.cs", worker),
            ("Derived.cs", derived));
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "Text",
            Line = 7
        });

        Assert.True(result.Success);

        var workerText = await File.ReadAllTextAsync(workspace.SourcePath);
        var derivedText = await File.ReadAllTextAsync(Path.Combine(workspace.DirectoryPath, "Derived.cs"));
        Assert.Contains("virtual Text Process()", workerText);
        Assert.DoesNotContain("Text Process()", derivedText);
        Assert.True(
            derivedText.Contains("override string Process()") ||
            derivedText.Contains("override System.String Process()"),
            "Derived file should use a context-valid string type, not the originating alias.\n" + derivedText);
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverAsyncTaskExpressionBodies_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class Worker
            {
                public Worker() { }

                public int Get() => 7;

                public async Task Run() => ((dynamic)this).Get();

                public void Start()
                {
                    dynamic d = this;
                    Func<Task> run = async () => d.Get();
                    run();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverConstructorExpressionBody_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public Worker() => ((dynamic)this).Get();

                public int Get() => 7;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConsumedDiscardAssignment_UsesOuterConversion()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    long x = (_ = Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericSubstitutionToDynamic_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get<T>() => default;

                public void Run()
                {
                    int x = Get<dynamic>();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalDiscardLiftedResult_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Value
            {
                public static implicit operator int(Value v) => 1;
            }

            public class Worker
            {
                public Value Get() => default;

                public void Run()
                {
                    Worker c = this;
                    int x = (_ = c?.Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                Line = FindLine(source, "public Value Get()"),
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_VarInferredDiscardAssignment_Succeeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    var x = (_ = Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverParenthesizedDiscard_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    _ = (d.Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("long Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    #endregion

    #region Covering-span column

    private const string SameLineOverloadsSource = """
        namespace TestApp;

        public class Worker
        {
            public int Process(int x) { return x; } public int Process(int x, int y) { return x + y; }
        }
        """;

    [Fact]
    public void Validate_InvalidColumn_Throws()
    {
        var path = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnTypeInvalidColumn.cs");
        File.WriteAllText(path, "class C {}");
        try
        {
            var ex = Assert.Throws<RefactoringException>(() =>
                ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
                {
                    SourceFile = path,
                    MethodName = "Process",
                    NewReturnType = "long",
                    Column = 0
                }));

            Assert.Equal(ErrorCodes.InvalidColumnNumber, ex.ErrorCode);
            Assert.Equal("1007", ex.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Validate_NegativeColumn_Throws()
    {
        var path = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnTypeNegativeColumn.cs");
        File.WriteAllText(path, "class C {}");
        try
        {
            var ex = Assert.Throws<RefactoringException>(() =>
                ChangeReturnTypeOperation.Validate(new ChangeReturnTypeParams
                {
                    SourceFile = path,
                    MethodName = "Process",
                    NewReturnType = "long",
                    Column = -1
                }));

            Assert.Equal(ErrorCodes.InvalidColumnNumber, ex.ErrorCode);
            Assert.Equal("1007", ex.ErrorCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FindMethod_ColumnPicksIdentifierCoverage()
    {
        var tree = CSharpSyntaxTree.ParseText(SameLineOverloadsSource);
        var root = tree.GetRoot();
        var line = FindLine(SameLineOverloadsSource, "public int Process(int x) { return x; }");
        var first = FindMethodHelpers.FindMethod(
            root, "Process", line, ColumnOf(SameLineOverloadsSource, "Process(int x) { return x; }"));
        var second = FindMethodHelpers.FindMethod(
            root, "Process", line, ColumnOf(SameLineOverloadsSource, "Process(int x, int y) { return x + y; }"));
        var omitted = FindMethodHelpers.FindMethod(root, "Process", line, column: null);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(omitted);
        Assert.Equal(["x"], ParameterNames(first));
        Assert.Equal(["x", "y"], ParameterNames(second));
    }

    [Fact]
    public void FindMethod_ColumnOnContinuationLine_PicksMethod()
    {
        const string source = """
            class C
            {
                public int
                Process(int x) { return x; }

                public int Process(int x, int y) { return x + y; }
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(source);
        var root = tree.GetRoot();
        var startLine = FindLine(source, "public int");
        var identifierLine = FindLine(source, "Process(int x) { return x; }");
        Assert.NotEqual(startLine, identifierLine);

        // Omitted column keeps today's start-line filter — the split
        // signature does not start on the identifier line. Column still
        // selects it.
        var byStartLineOnly = FindMethodHelpers.FindMethod(root, "Process", identifierLine, column: null);
        var byColumn = FindMethodHelpers.FindMethod(
            root, "Process", identifierLine, ColumnOf(source, "Process(int x) { return x; }"));

        Assert.Null(byStartLineOnly);
        Assert.NotNull(byColumn);
        Assert.Equal(["x"], ParameterNames(byColumn));
    }

    [Fact]
    public void FindMethod_AdjacentMethods_ExclusiveEndDoesNotStealNextMethod()
    {
        const string source = """
            class C
            {
                public int Other(int x){return x;}public int Process(int x){return x;}
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(source);
        var root = tree.GetRoot();
        var line = FindLine(source, "public int Other");
        var secondStart = ColumnOf(source, "public int Process");
        var secondId = ColumnOf(source, "Process(int x){return x;}");

        var atSecondStart = FindMethodHelpers.FindMethod(root, "Process", line, secondStart);
        var atSecondId = FindMethodHelpers.FindMethod(root, "Process", line, secondId);
        var atFirstId = FindMethodHelpers.FindMethod(root, "Other", line, ColumnOf(source, "Other(int x)"));
        var firstAtSecondStart = FindMethodHelpers.FindMethod(root, "Other", line, secondStart);

        Assert.NotNull(atSecondStart);
        Assert.NotNull(atSecondId);
        Assert.NotNull(atFirstId);
        Assert.Equal("Process", atSecondStart.Identifier.Text);
        Assert.Equal("Process", atSecondId.Identifier.Text);
        Assert.Equal("Other", atFirstId.Identifier.Text);
        Assert.Null(firstAtSecondStart);
    }

    [Fact]
    public void SpanCoversColumn_TreatsEndAsExclusive()
    {
        const string source = "class C { public int A(int x){return x;}public int B(int x){return x;} }";
        var tree = CSharpSyntaxTree.ParseText(source);
        var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .First(m => m.Identifier.Text == "A");
        var span = method.GetLocation().GetLineSpan();
        var line = span.StartLinePosition.Line + 1;
        var startCol = span.StartLinePosition.Character + 1;
        var endCol = span.EndLinePosition.Character + 1;

        Assert.True(SpanCoverage.SpanCoversColumn(span, line, startCol));
        Assert.True(SpanCoverage.SpanCoversColumn(span, line, endCol - 1));
        Assert.False(SpanCoverage.SpanCoversColumn(span, line, endCol));
        Assert.False(SpanCoverage.SpanCoversColumn(span, line, startCol - 1));
    }

    [SkippableFact]
    public async Task ChangeReturnType_OmittedColumn_SameLineOverloads_ThrowsSymbolAmbiguous()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameLineOverloadsSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var line = FindLine(SameLineOverloadsSource, "public int Process(int x) { return x; }");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "long",
                Line = line
            }));

        Assert.Equal(ErrorCodes.SymbolAmbiguous, ex.ErrorCode);
        Assert.Equal("2004", ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_Column_SelectsSecondOverloadOnSameLine()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameLineOverloadsSource);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var line = FindLine(SameLineOverloadsSource, "public int Process(int x) { return x; }");
        var secondColumn = ColumnOf(SameLineOverloadsSource, "Process(int x, int y) { return x + y; }");

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Line = line,
            Column = secondColumn
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(workspace.SourcePath);
        var processMethods = GetMethods(updated, "Process");
        Assert.Equal(2, processMethods.Count);
        Assert.Contains(processMethods, m => ParameterNames(m) is ["x"] && ReturnTypeText(m) == "int");
        Assert.Contains(processMethods, m => ParameterNames(m) is ["x", "y"] && ReturnTypeText(m) == "long");
        Assert.DoesNotContain(processMethods, m => ParameterNames(m) is ["x", "y"] && ReturnTypeText(m) == "int");
    }

    [SkippableFact]
    public async Task ChangeReturnType_Column_SelectsFirstOverloadOnSameLine()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameLineOverloadsSource);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var line = FindLine(SameLineOverloadsSource, "public int Process(int x) { return x; }");
        var firstColumn = ColumnOf(SameLineOverloadsSource, "Process(int x) { return x; }");

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Line = line,
            Column = firstColumn
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(workspace.SourcePath);
        var processMethods = GetMethods(updated, "Process");
        Assert.Equal(2, processMethods.Count);
        Assert.Contains(processMethods, m => ParameterNames(m) is ["x"] && ReturnTypeText(m) == "long");
        Assert.Contains(processMethods, m => ParameterNames(m) is ["x", "y"] && ReturnTypeText(m) == "int");
        Assert.DoesNotContain(processMethods, m => ParameterNames(m) is ["x"] && ReturnTypeText(m) == "int");
    }

    [SkippableFact]
    public async Task ChangeReturnType_ColumnOnContinuationLine_ChangesThatMethod()
    {
        const string source = """
            namespace TestApp;

            public class Split
            {
                public int
                Process(int x) { return x; }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Line = FindLine(source, "Process(int x) { return x; }"),
            Column = ColumnOf(source, "Process(int x) { return x; }")
        });

        Assert.True(result.Success);
        var updated = (await File.ReadAllTextAsync(workspace.SourcePath)).Replace("\r\n", "\n");
        Assert.Contains("public long", updated);
        Assert.Contains("Process(int x)", updated);
        Assert.DoesNotContain("public int\n                Process", updated);
    }

    [SkippableFact]
    public async Task ChangeReturnType_OmittedColumn_ContinuationLineIdentifier_ThrowsMethodNotFound()
    {
        const string source = """
            namespace TestApp;

            public class Split
            {
                public int
                Process(int x) { return x; }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "long",
                Line = FindLine(source, "Process(int x) { return x; }")
            }));

        Assert.Equal(ErrorCodes.MethodNotFound, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AdjacentMethods_ColumnOnSecondDoesNotRewriteFirst()
    {
        const string source = """
            namespace TestApp;

            public class Adjacent
            {
                public int Other(int x){return x;}public int Process(int x){return x;}
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Line = FindLine(source, "public int Other"),
            Column = ColumnOf(source, "Process(int x){return x;}")
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Other(int x)", updated);
        Assert.Contains("public long Process(int x)", updated);
        Assert.DoesNotContain("public long Other", updated);
        Assert.DoesNotContain("public int Process", updated);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ColumnWithoutLine_SameIndentOverloads_ThrowsSymbolAmbiguous()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Foo(int x)
                {
                    return x;
                }

                public int Foo(int x, int y)
                {
                    return x + y;
                }
            }
            """;

        var column = ColumnOf(source, "Foo(int x)");
        Assert.Equal(column, ColumnOf(source, "Foo(int x, int y)"));

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Foo",
                NewReturnType = "long",
                Column = column
            }));

        Assert.Equal(ErrorCodes.SymbolAmbiguous, ex.ErrorCode);
        Assert.Equal("2004", ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_Preview_Column_DescribesRewriteAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(SameLineOverloadsSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var line = FindLine(SameLineOverloadsSource, "public int Process(int x) { return x; }");
        var secondColumn = ColumnOf(SameLineOverloadsSource, "Process(int x, int y) { return x + y; }");

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Line = line,
            Column = secondColumn,
            Preview = true
        });

        Assert.True(result.Success);
        Assert.True(result.Preview);
        Assert.NotNull(result.PendingChanges);
        Assert.Contains(result.PendingChanges, change =>
            change.AfterSnippet != null &&
            change.AfterSnippet.Contains("long Process(int x, int y)", StringComparison.Ordinal) &&
            change.AfterSnippet.Contains("int Process(int x)", StringComparison.Ordinal) &&
            !change.AfterSnippet.Contains("int Process(int x, int y)", StringComparison.Ordinal));
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_Column_UpdateOverridesAndImplementations_StillUpdatesChain()
    {
        const string source = """
            namespace TestApp;

            public interface IWorker
            {
                int Process();
            }

            public class Worker : IWorker
            {
                public virtual int Process() { return 1; } public int Process(string name) { return 2; }
            }

            public class Derived : Worker
            {
                public override int Process()
                {
                    return 3;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "object",
            Line = FindLine(source, "public virtual int Process"),
            Column = ColumnOf(source, "Process() { return 1; }"),
            UpdateOverrides = true,
            UpdateImplementations = true
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("object Process();", text);
        Assert.Contains("public virtual object Process()", text);
        Assert.Contains("public override object Process()", text);
        Assert.Contains("public int Process(string name)", text);
        Assert.Contains("return 1;", text);
        Assert.Contains("return 2;", text);
        Assert.Contains("return 3;", text);
        Assert.DoesNotContain("int Process();", text);
        Assert.DoesNotContain("virtual int Process()", text);
        Assert.DoesNotContain("override int Process()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_Column_UpdateOverridesAndImplementationsFalse_OnlySelectedMethod()
    {
        const string source = """
            namespace TestApp;

            public interface IWorker
            {
                int Process();
            }

            public class Worker : IWorker
            {
                public virtual int Process() { return 1; } public int Process(string name) { return 2; }
            }

            public class Derived : Worker
            {
                public override int Process()
                {
                    return 3;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        // Column picks the non-virtual same-line sibling so false flags stay
        // compiling: only that declaration changes. The virtual / interface /
        // override chain is left alone — same rewrite rules as today.
        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long",
            Line = FindLine(source, "public virtual int Process"),
            Column = ColumnOf(source, "Process(string name) { return 2; }"),
            UpdateOverrides = false,
            UpdateImplementations = false
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("int Process();", text);
        Assert.Contains("public virtual int Process()", text);
        Assert.Contains("public override int Process()", text);
        Assert.Contains("public long Process(string name)", text);
        Assert.DoesNotContain("public int Process(string name)", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_Column_ConvertReturnStatements_StillConvertsSelected()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process(int x) { return x; } public void Process(int x, int y) { }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "int",
            Line = FindLine(source, "public int Process(int x)"),
            Column = ColumnOf(source, "Process(int x, int y)"),
            ConvertReturnStatements = true
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(workspace.SourcePath);
        var processMethods = GetMethods(updated, "Process");
        Assert.Equal(2, processMethods.Count);
        Assert.Contains(processMethods, m => ParameterNames(m) is ["x"] && ReturnTypeText(m) == "int");
        Assert.Contains(processMethods, m => ParameterNames(m) is ["x", "y"] && ReturnTypeText(m) == "int");
        Assert.Contains("return default(int);", updated.Replace("\r\n", "\n"));
        Assert.DoesNotContain("void Process", updated);
    }

    [SkippableFact]
    public async Task ChangeReturnType_Column_ConvertReturnStatementsFalse_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Process(int x) { return x; } public void Process(int x, int y) { }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Process",
                NewReturnType = "int",
                Line = FindLine(source, "public int Process(int x)"),
                Column = ColumnOf(source, "Process(int x, int y)"),
                ConvertReturnStatements = false
            }));

        Assert.Equal(ErrorCodes.CannotConvertReturn, ex.ErrorCode);
        Assert.Equal("3134", ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    #endregion


    #region allFiles

    private const string EligibleFileA = """
        public class FileA
        {
            public int Process() => 1;
            public int Other() => 2;
            public string KeepString() => "x";
        }
        """;

    private const string EligibleFileB = """
        public class FileB
        {
            public int Process() => 3;
        }
        """;

    private const string IneligibleFileC = """
        using System.Threading.Tasks;
        public class FileC
        {
            public async Task<int> Bad() => 1;
            public long AlreadyLong() => 1L;
        }
        """;

    [SkippableFact]
    public async Task ChangeReturnType_OmittedAllFiles_KeepsSingleSiteRewrite()
    {
        const string source = """
            public class Worker
            {
                public int Process() => 1;
                public int Other() => 2;
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Process",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Equal("long", ReturnTypeText(GetMethods(updated, "Process").Single()));
        Assert.Equal("int", ReturnTypeText(GetMethods(updated, "Other").Single()));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_AppliesToEligibleMethodsAcrossFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB),
            ("FileC.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var pathA = Path.Combine(workspace.DirectoryPath, "FileA.cs");
        var pathB = Path.Combine(workspace.DirectoryPath, "FileB.cs");
        var pathC = Path.Combine(workspace.DirectoryPath, "FileC.cs");
        var beforeC = await File.ReadAllTextAsync(pathC);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.False(result.Preview);
        var updatedA = await File.ReadAllTextAsync(pathA);
        var updatedB = await File.ReadAllTextAsync(pathB);
        Assert.Equal("long", ReturnTypeText(GetMethods(updatedA, "Process").Single()));
        Assert.Equal("long", ReturnTypeText(GetMethods(updatedA, "Other").Single()));
        Assert.Equal("string", ReturnTypeText(GetMethods(updatedA, "KeepString").Single()));
        Assert.Equal("long", ReturnTypeText(GetMethods(updatedB, "Process").Single()));
        Assert.Equal(beforeC, await File.ReadAllTextAsync(pathC));
        Assert.True(result.Changes!.FilesModified.Count >= 2);
        Assert.Contains(result.Changes.FilesModified, p => PathsEqual(p, pathA));
        Assert.Contains(result.Changes.FilesModified, p => PathsEqual(p, pathB));
        Assert.DoesNotContain(result.Changes.FilesModified, p => PathsEqual(p, pathC));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_WithoutSourceFileOrMethodName_Succeeds()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB));
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.True(result.Changes!.FilesModified.Count >= 2);
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesFalse_WithoutSourceFile_MissingRequiredParam()
    {
        await using var workspace = await TempWorkspace.CreateAsync(EligibleFileA);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                AllFiles = false,
                MethodName = "Process",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Contains("sourceFile", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_WithMethodName_Rejects()
    {
        await using var workspace = await TempWorkspace.CreateAsync(EligibleFileA);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                AllFiles = true,
                MethodName = "Process",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.MissingRequiredParam, ex.ErrorCode);
        Assert.Contains("methodName", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public async Task ChangeReturnType_PreviewAllFiles_AggregatesChangedFilesAndWritesNothing()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB),
            ("FileC.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var pathA = Path.Combine(workspace.DirectoryPath, "FileA.cs");
        var pathB = Path.Combine(workspace.DirectoryPath, "FileB.cs");
        var pathC = Path.Combine(workspace.DirectoryPath, "FileC.cs");
        var beforeA = await File.ReadAllTextAsync(pathA);
        var beforeB = await File.ReadAllTextAsync(pathB);
        var beforeC = await File.ReadAllTextAsync(pathC);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long",
            Preview = true
        });

        Assert.True(result.Success);
        Assert.True(result.Preview);
        Assert.NotNull(result.PendingChanges);
        Assert.Contains(result.PendingChanges, c => PathsEqual(c.File, pathA));
        Assert.Contains(result.PendingChanges, c => PathsEqual(c.File, pathB));
        Assert.DoesNotContain(result.PendingChanges, c => PathsEqual(c.File, pathC));
        Assert.Equal(beforeA, await File.ReadAllTextAsync(pathA));
        Assert.Equal(beforeB, await File.ReadAllTextAsync(pathB));
        Assert.Equal(beforeC, await File.ReadAllTextAsync(pathC));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_EveryFileIneligible_SucceedsWithEmptyChanges()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileC.cs", IneligibleFileC),
            ("FileC2.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Empty(result.Changes!.FilesModified);
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_OptionalSourceFile_LimitsWalk()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB),
            ("FileC.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var pathA = Path.Combine(workspace.DirectoryPath, "FileA.cs");
        var pathB = Path.Combine(workspace.DirectoryPath, "FileB.cs");
        var beforeB = await File.ReadAllTextAsync(pathB);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            SourceFile = pathA,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var updatedA = await File.ReadAllTextAsync(pathA);
        Assert.Equal("long", ReturnTypeText(GetMethods(updatedA, "Process").Single()));
        Assert.Equal(beforeB, await File.ReadAllTextAsync(pathB));
        Assert.Contains(result.Changes!.FilesModified, p => PathsEqual(p, pathA));
        Assert.DoesNotContain(result.Changes.FilesModified, p => PathsEqual(p, pathB));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_OptionalSourceFile_MatchesIgnoreCase()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB),
            ("FileC.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var pathA = Path.Combine(workspace.DirectoryPath, "FileA.cs");
        var pathB = Path.Combine(workspace.DirectoryPath, "FileB.cs");
        var beforeB = await File.ReadAllTextAsync(pathB);
        var flipped = FlipPathCasing(pathA);

        // Shared AllFilesDocumentHelpers default path returns ignore-case workspace
        // matches even when File.Exists(flipped) is false (case-sensitive volumes).
        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            SourceFile = flipped,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var updatedA = await File.ReadAllTextAsync(pathA);
        Assert.Equal("long", ReturnTypeText(GetMethods(updatedA, "Process").Single()));
        Assert.Equal(beforeB, await File.ReadAllTextAsync(pathB));
        Assert.Contains(result.Changes!.FilesModified, p => PathsEqual(p, pathA));
        Assert.DoesNotContain(result.Changes.FilesModified, p => PathsEqual(p, pathB));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_OptionalSourceFile_OutsideWorkspace_Throws()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB),
            ("FileC.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var outsideDir = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnType_Outside_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outsideDir);
        var outsidePath = Path.Combine(outsideDir, "Outside.cs");

        try
        {
            await File.WriteAllTextAsync(outsidePath, "namespace TestApp; public class Outside { public int Process() => 1; }");

            var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
                operation.ExecuteAsync(new ChangeReturnTypeParams
                {
                    AllFiles = true,
                    SourceFile = outsidePath,
                    NewReturnType = "long"
                }));

            Assert.Equal(ErrorCodes.SourceNotInWorkspace, ex.ErrorCode);
        }
        finally
        {
            Directory.Delete(outsideDir, recursive: true);
        }
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_OptionalSourceFile_MissingPath_ThrowsSourceFileNotFound()
    {
        await using var workspace = await TempWorkspace.CreateAsync(
            ("FileA.cs", EligibleFileA),
            ("FileB.cs", EligibleFileB),
            ("FileC.cs", IneligibleFileC));
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var missing = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnType_Missing_" + Guid.NewGuid().ToString("N"), "Missing.cs");

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                AllFiles = true,
                SourceFile = missing,
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.SourceFileNotFound, ex.ErrorCode);
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_LinkedDocument_CoalescesIdenticalRewrites()
    {
        const string sharedSource = """
            namespace TestApp;

            public static class Shared
            {
                public static int Process() => 1;
            }
            """;
        const string anchorASource = """
            namespace TestApp;

            public static class AnchorA
            {
            }
            """;
        const string anchorBSource = """
            namespace TestApp;

            public static class AnchorB
            {
            }
            """;

        await using var workspace = await TempWorkspace.CreateWithLinkedProjectsAsync(
            sharedSource, anchorASource, anchorBSource);
        var linkedDocuments = workspace.Context.Solution.Projects
            .SelectMany(p => p.Documents)
            .Where(d => PathsEqual(d.FilePath!, workspace.SourcePaths["Shared.cs"]))
            .ToList();
        Assert.Equal(2, linkedDocuments.Count);

        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains(result.Changes!.FilesModified, p => PathsEqual(p, workspace.SourcePaths["Shared.cs"]));
        var updated = await File.ReadAllTextAsync(workspace.SourcePaths["Shared.cs"]);
        Assert.Equal("long", ReturnTypeText(GetMethods(updated, "Process").Single()));

        var texts = new List<string>();
        foreach (var document in linkedDocuments)
        {
            var current = workspace.Context.Solution.GetDocument(document.Id);
            Assert.NotNull(current);
            texts.Add((await current!.GetTextAsync()).ToString());
        }

        Assert.Equal(2, texts.Count);
        Assert.Equal(texts[0], texts[1], StringComparer.Ordinal);
        Assert.Equal("long", ReturnTypeText(GetMethods(texts[0], "Process").Single()));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_LinkedDocument_SkipsWhenSiblingCannotHonor()
    {
        // Shared physical file linked into two projects with different defines.
        // ProjectA sees int Process(); ProjectB already sees long Process() via
        // #else — primary could rewrite int→long, but sibling TryChangeOne is a
        // no-op (TypesEquivalent), so LinkedViewsCanHonor must skip coalesce.
        const string sharedSource = """
            namespace TestApp;

            public static class Shared
            {
            #if PROJ_A
                public static int Process() => 1;
            #else
                public static long Process() => 1L;
            #endif
            }
            """;
        const string anchorASource = """
            namespace TestApp;

            public static class AnchorA
            {
            }
            """;
        const string anchorBSource = """
            namespace TestApp;

            public static class AnchorB
            {
            }
            """;

        await using var workspace = await TempWorkspace.CreateWithLinkedProjectsAsync(
            sharedSource, anchorASource, anchorBSource,
            projectADefineConstants: "PROJ_A",
            projectBDefineConstants: "PROJ_B");
        var linkedDocuments = workspace.Context.Solution.Projects
            .SelectMany(p => p.Documents)
            .Where(d => PathsEqual(d.FilePath!, workspace.SourcePaths["Shared.cs"]))
            .ToList();
        Assert.Equal(2, linkedDocuments.Count);

        var before = await File.ReadAllTextAsync(workspace.SourcePaths["Shared.cs"]);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePaths["Shared.cs"]));
        Assert.DoesNotContain(result.Changes!.FilesModified, p => PathsEqual(p, workspace.SourcePaths["Shared.cs"]));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_LinkedDocument_SkipsWhenSiblingCallerIncompatible()
    {
        // Caller lives only in ProjectB's compilation and binds the sibling
        // IMethodSymbol. FindReferences on the primary linked symbol misses it;
        // sibling rematch must reject changing int→string.
        const string sharedSource = """
            namespace TestApp;

            public static class Shared
            {
                public static int Process() => 1;
            }
            """;
        const string anchorASource = """
            namespace TestApp;

            public static class AnchorA
            {
            }
            """;
        const string anchorBSource = """
            namespace TestApp;

            public static class AnchorB
            {
                public static int Use()
                {
                    int x = Shared.Process();
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateWithLinkedProjectsAsync(
            sharedSource, anchorASource, anchorBSource);
        var linkedDocuments = workspace.Context.Solution.Projects
            .SelectMany(p => p.Documents)
            .Where(d => PathsEqual(d.FilePath!, workspace.SourcePaths["Shared.cs"]))
            .ToList();
        Assert.Equal(2, linkedDocuments.Count);

        var before = await File.ReadAllTextAsync(workspace.SourcePaths["Shared.cs"]);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "string"
        });

        Assert.True(result.Success);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePaths["Shared.cs"]));
        Assert.DoesNotContain(result.Changes!.FilesModified, p => PathsEqual(p, workspace.SourcePaths["Shared.cs"]));
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private static string FlipPathCasing(string path)
    {
        var chars = path.ToCharArray();
        for (var i = chars.Length - 1; i >= 0; i--)
        {
            if (char.IsLetter(chars[i]))
            {
                chars[i] = char.IsUpper(chars[i])
                    ? char.ToLowerInvariant(chars[i])
                    : char.ToUpperInvariant(chars[i]);
                break;
            }
        }

        return new string(chars);
    }

    [SkippableFact]
    public async Task ChangeReturnType_VarInferredDiscardAssignmentToVoid_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    Worker c = this;
                    var x = (_ = c?.Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "void"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal("3133", ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_LiftedConditionalAccessToNarrowerValueType_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public long Get() => 7;

                public void Run()
                {
                    Worker c = this;
                    long? x = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "int"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Get()", text);
        Assert.Contains("long? x = c?.Get()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_SubstitutedDynamicToObject_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public int Get<T>() => default;

                public void Run()
                {
                    object x = Get<dynamic>();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "T"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public T Get<T>()", text);
        Assert.Contains("object x = Get<dynamic>()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicArgumentConditionalAccessValueResult_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public object Get(int x) => 7;

                public void Run()
                {
                    dynamic arg = 1;
                    Worker worker = this;
                    int value = worker?.Get(arg);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "int"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Get(int x)", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_UsingDeclarationDiscardInitializer_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public IDisposable Get() => null;

                public void Run()
                {
                    Worker c = this;
                    using var resource = (_ = c?.Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AwaitUsingStatementDiscardInitializer_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class Resource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class Worker
            {
                public Resource Get() => new Resource();

                public async Task Run()
                {
                    Worker c = this;
                    await using (var resource = (_ = c?.Get()))
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverUninferableGenericOverload_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int Get<T>() => 1;

                public int Run()
                {
                    dynamic d = this;
                    int x = d.Get();
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get<T>()"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get<T>()", await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public int Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NestedConditionalAccessConsumerType_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Box
            {
                public static implicit operator Box(int v) => new Box();

                public Box Next => this;

                public Box Get() => 7;
            }

            public class Runner
            {
                public object Run(Box c)
                {
                    object x = c?.Next?.Get();
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public Box Get() => 7;"),
            NewReturnType = "int"
        });

        Assert.True(result.Success);
        Assert.Contains("public int Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverDeconstructionDiscard_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    dynamic d = this;
                    (_, _) = (d.Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverRefLikeContainingType_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public ref struct Buffer
            {
                public int Get() => 7;
            }

            public class Runner
            {
                public long Run()
                {
                    dynamic d = new object();
                    return d.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get() => 7;"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverRequiredRefModifierMismatch_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get(ref int value) => value;

                public int Run()
                {
                    dynamic d = this;
                    return d.Get(1);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get(ref int value) => value;"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get(ref int value) => value;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalDiscardAssignment_UsesOuterConversion()
    {
        const string source = """
            namespace TestApp;

            public class Box
            {
                public static implicit operator Box(int v) => new Box();
            }

            public class Worker
            {
                public Box Get() => 7;

                public void Run()
                {
                    Worker c = this;
                    object x = (_ = c?.Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "int"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public int Get()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_StaticDeconstructionReturnVoid_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker
            {
                public int Get() => 7;

                public void Run()
                {
                    (_, _) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "void"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverImpossibleArgumentConversion_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get(string value) => 0;

                public int Get(int value) => value;

                public int Run()
                {
                    dynamic d = this;
                    int x = d.Get(1);
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get(string value)"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public long Get(string value) => 0;", text);
        Assert.Contains("public int Get(int value) => value;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAccessVarInferenceDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public dynamic Run()
                {
                    Calc c = this;
                    var x = c?.Get();
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    #endregion

    #region Resource and tuple element result contexts

    [SkippableFact]
    public async Task ChangeReturnType_UsingDeclarationConditionalResourceInitializer_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public IDisposable Get() => default;

                public void Run()
                {
                    Worker c = this;
                    using var resource = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AwaitUsingStatementConditionalResourceInitializer_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class Resource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class Worker
            {
                public Resource Get() => default;

                public async Task Run()
                {
                    Worker c = this;
                    await using (var resource = c?.Get())
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UsingDeclarationResourceInitializer_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Worker
            {
                public IDisposable Get() => default;

                public void Run()
                {
                    using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConsumedDeconstructionDiscard_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    (int, int) pair = ((_, _) = (Get(), 0));
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DeconstructionDiscardToRefLikeType_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public object Get() => default;

                public void Run()
                {
                    (_, _) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "System.Span<int>"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DiscardedDeconstructionAssignment_AllowsWidening()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    (_, _) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DiscardedNestedDeconstructionAssignment_AllowsWidening()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    _ = ((_, _) = (Get(), 0));
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UsingDeclarationResourceInitializerToOtherDisposable_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class ResourceA : IDisposable
            {
                public void Dispose() { }
            }

            public class ResourceB : IDisposable
            {
                public void Dispose() { }
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public void Run()
                {
                    using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "ResourceB"
        });

        Assert.True(result.Success);
        Assert.Contains("public ResourceB Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AwaitUsingDeclarationResourceInitializerToOtherAsyncDisposable_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class ResourceB : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "ResourceB"
        });

        Assert.True(result.Success);
        Assert.Contains("public ResourceB Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AwaitUsingResourceInitializerToSyncOnlyDisposable_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class SyncOnly : IDisposable
            {
                public void Dispose() { }
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "SyncOnly"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UsingDeclarationPatternOnlyClass_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class ResourceA : IDisposable
            {
                public void Dispose() { }
            }

            public class PatternOnly
            {
                public void Dispose() { }
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public void Run()
                {
                    using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternOnly"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UsingDeclarationRefStructPatternResource_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class ResourceA : IDisposable
            {
                public void Dispose() { }
            }

            public ref struct RefResource
            {
                public void Dispose() { }
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public void Run()
                {
                    using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "RefResource"
        });

        Assert.True(result.Success);
        Assert.Contains("public RefResource Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AwaitUsingBadIsCompletedGetter_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class BadAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public struct Awaitable
            {
                public BadAwaiter GetAwaiter() => default;
            }

            public struct BadAwaiter : INotifyCompletion
            {
                public int IsCompleted => 0;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "BadAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalAccessNonLiftedDynamicToObject_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public object? Run(Calc? calc)
                {
                    object? x = calc?.Get();
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericDisposeAsyncPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class GenericAsync
            {
                public ValueTask DisposeAsync<T>() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "GenericAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExtensionGetAwaiterForAsyncDispose_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class PatternAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public struct Awaitable
            {
            }

            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public static class AwaitableExtensions
            {
                public static Awaiter GetAwaiter(this Awaitable awaitable) => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "PatternAsync"
        });

        Assert.True(result.Success);
        Assert.Contains("public PatternAsync Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ChainedDiscardAssignments_AllowsWidening()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    _ = (_ = Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_HiddenBaseDisposeAsyncPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class BaseAsync
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class Derived : BaseAsync
            {
                public new int DisposeAsync() => 0;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "Derived"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DiscardedVoidArrowAndLambdaDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run() => Get();

                public Action Act => () => Get();
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_InheritedIsCompletedAwaiter_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class PatternAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public class Awaitable
            {
                public Awaiter GetAwaiter() => default;
            }

            public class BaseAwaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public class Awaiter : BaseAwaiter
            {
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "PatternAsync"
        });

        Assert.True(result.Success);
        Assert.Contains("public PatternAsync Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverConstantStringArgument_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get(int value) => value;

                public int Get(string value) => 0;

                public int Run()
                {
                    dynamic d = this;
                    int x = d.Get("text");
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get(int value)"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public long Get(int value) => value;", text);
        Assert.Contains("public int Get(string value) => 0;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverOutOfRangeConstantArgument_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get(byte value) => value;

                public int Get(string value) => 0;

                public int Run()
                {
                    dynamic d = this;
                    int x = d.Get(300);
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get(byte value)"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("public long Get(byte value) => value;", text);
        Assert.Contains("public int Get(string value) => 0;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicReceiverInRangeConstantArgument_StillThrows()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get(byte value) => value;

                public int Get(string value) => 0;

                public int Run()
                {
                    dynamic d = this;
                    int x = d.Get(1);
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                Line = FindLine(source, "public int Get(byte value)"),
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DeconstructionDiscardToGenericAllowsRefStructWrapper_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Holder<T> where T : allows ref struct { }

            public class Calc
            {
                public object Get() => default;

                public void Run()
                {
                    (_, _) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "Holder<System.Span<int>>"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("Holder<", text);
        Assert.Contains("Get() => default;", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExtensionGetAwaiterWithUninferableTypeArgument_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class PatternAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public struct Awaitable
            {
            }

            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public static class AwaitableExtensions
            {
                public static Awaiter GetAwaiter<T>(this Awaitable awaitable) => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_InvocableFieldHidingBaseDisposeAsync_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class BaseAsync
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class Derived : BaseAsync
            {
                public new Func<int> DisposeAsync = () => 0;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "Derived"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DiscardedForLoopListsDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    for (Get(); false; Get())
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExplicitIAsyncDisposableWithBadPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class ExplicitBad : IAsyncDisposable
            {
                ValueTask IAsyncDisposable.DisposeAsync() => ValueTask.CompletedTask;

                public int DisposeAsync() => 0;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "ExplicitBad"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousExtensionGetAwaiter_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class PatternAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public struct Awaitable
            {
            }

            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public static class AwaitableExtensionsA
            {
                public static Awaiter GetAwaiter(this Awaitable awaitable) => default;
            }

            public static class AwaitableExtensionsB
            {
                public static Awaiter GetAwaiter(this Awaitable awaitable) => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_InheritedInterfaceDisposeAsyncPattern_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface IDisposalPattern
            {
                ValueTask DisposeAsync();
            }

            public interface IResource : IDisposalPattern
            {
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "IResource"
        });

        Assert.True(result.Success);
        Assert.Contains("public IResource Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ParenthesizedVarInferredDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var value = (Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousInheritedInterfaceDisposeAsync_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface IA
            {
                ValueTask DisposeAsync();
            }

            public interface IB
            {
                ValueTask DisposeAsync();
            }

            public interface IResource : IA, IB
            {
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "IResource"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousInheritedInterfaceGetAwaiter_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface ILeft
            {
                TaskAwaiter GetAwaiter();
            }

            public interface IRight
            {
                TaskAwaiter GetAwaiter();
            }

            public interface IAwaitable : ILeft, IRight
            {
            }

            public class Resource
            {
                public IAwaitable DisposeAsync() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "Resource"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousInheritedInterfaceGetResult_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface ILeft
            {
                void GetResult();
            }

            public interface IRight
            {
                void GetResult();
            }

            public interface IAwaitable : INotifyCompletion, ILeft, IRight
            {
                bool IsCompleted { get; }
            }

            public class PatternAsync
            {
                public IAwaitable GetAwaiter() => default;

                public IAwaitable DisposeAsync() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericExtensionGetAwaiterPreferredOverObject_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public struct Awaitable<T>
            {
            }

            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public static class AwaitableExtensions
            {
                public static Awaiter GetAwaiter<T>(this Awaitable<T> awaitable) => default;

                public static int GetAwaiter(this object awaitable) => 0;
            }

            public class PatternAsync
            {
                public Awaitable<int> DisposeAsync() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "PatternAsync"
        });

        Assert.True(result.Success);
        var text = await File.ReadAllTextAsync(workspace.SourcePath);
        Assert.Contains("PatternAsync Get()", text);
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericOverloadWithOptionalOnlyTypeParameter_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get(int value) => value;

                public int Get<T>(int value, T extra = default) => value;

                public int Run()
                {
                    dynamic d = this;
                    int x = d.Get(1);
                    return x;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            Line = FindLine(source, "public int Get<T>(int value, T extra = default)"),
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get<T>(int value, T extra = default)", await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("public int Get(int value)", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicDisposeAwaiterReturn_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class PatternAsync
            {
                public dynamic GetAwaiter() => null;

                public PatternAsync DisposeAsync() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NonGenericExtensionGetAwaiterPreferredOverGeneric_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public struct Awaitable<T>
            {
            }

            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public static class AwaitableExtensions
            {
                public static Awaiter GetAwaiter<T>(this Awaitable<T> awaitable) => default;

                public static Awaiter GetAwaiter(this Awaitable<int> awaitable) => default;
            }

            public class PatternAsync
            {
                public Awaitable<int> DisposeAsync() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "PatternAsync"
        });

        Assert.True(result.Success);
        Assert.Contains("PatternAsync Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_WritableRefExtensionGetAwaiter_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class PatternAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public struct Awaitable
            {
            }

            public struct Awaiter : INotifyCompletion
            {
                public bool IsCompleted => true;

                public void OnCompleted(Action continuation) { }

                public void GetResult() { }
            }

            public static class AwaitableExtensions
            {
                public static Awaiter GetAwaiter(this ref Awaitable awaitable) => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ProtectedDisposeAsyncThroughBaseResource_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class BaseResource
            {
                protected ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class DerivedWorker : BaseResource
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "BaseResource"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DerivedOptionalGetAwaiterOverloadSelected_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class AwaitableBase
            {
                public TaskAwaiter GetAwaiter() => default;
            }

            public class AwaitableDerived : AwaitableBase
            {
                public int GetAwaiter(int unused = 0) => 0;
            }

            public class OldResource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class NewResource
            {
                public AwaitableDerived DisposeAsync() => default;
            }

            public class Worker
            {
                public OldResource Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "NewResource"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_TypeParameterConstraintDisposeAsyncPattern_StillSucceeds()
    {
        const string source = """
            using System.Threading.Tasks;

            namespace TestApp;

            public interface IResource
            {
                ValueTask DisposeAsync();
            }

            public class Worker<T> where T : IResource
            {
                public IResource Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "T"
        });

        Assert.True(result.Success);
        Assert.Contains("public T Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_EnclosingGenericTypeArgumentSubstituted_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Outer<T>
            {
                public class Inner
                {
                    public object Get() => default;
                }

                public string? Run(Outer<string>.Inner? inner)
                {
                    return inner?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "T"
        });

        Assert.True(result.Success);
        Assert.Contains("public T Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AllFilesTrue_DynamicReceiverScanStillValidatesPerMethod()
    {
        const string source = """
            namespace TestApp;

            public class DynamicTarget
            {
                public int Get() => 7;

                public int Run()
                {
                    dynamic d = this;
                    int b = d.Get();
                    return b;
                }
            }

            public class PlainTarget
            {
                public int Compute() => 8;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var path = workspace.SourcePath;
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            AllFiles = true,
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        var updated = await File.ReadAllTextAsync(path);
        var dynamicGet = GetMethods(updated, "Get").Single();
        var plainCompute = GetMethods(updated, "Compute").Single();
        Assert.Equal("int", ReturnTypeText(dynamicGet));
        Assert.Equal("long", ReturnTypeText(plainCompute));
    }

    #endregion

    [SkippableFact]
    public async Task ChangeReturnType_LateBoundInvocationIndexDoesNotPinSupersededTrees()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);
        var reference = IndexLateBoundTree(operation);
        for (var i = 0; i < 5 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(reference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference IndexLateBoundTree(ChangeReturnTypeOperation operation)
    {
        var tree = CSharpSyntaxTree.ParseText("class C { void M() { dynamic d = this; d.Get(); } }");
        operation.GetLateBoundInvocationIndex(tree.GetRoot());
        return new WeakReference(tree);
    }

    [SkippableFact]
    public async Task ChangeReturnType_ImplicitlyTypedArrayElement_DynamicStillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var values = new[] { Get() };
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExplicitlyTypedArrayElement_DynamicThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public int[] Run() => new int[] { Get() };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "dynamic"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ClassConstraintMemberPrecedence_StillSucceeds()
    {
        const string source = """
            using System.Threading.Tasks;

            namespace TestApp;

            public interface IPattern
            {
                ValueTask DisposeAsync();
            }

            public class Base
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class Worker<T> where T : Base, IPattern
            {
                public Base Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "T"
        });

        Assert.True(result.Success);
        Assert.Contains("public T Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_StaticDerivedGetAwaiterHidingBaseInstance_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class AwaitableBase
            {
                public TaskAwaiter GetAwaiter() => default;
            }

            public class AwaitableDerived : AwaitableBase
            {
                public new static int GetAwaiter() => 0;
            }

            public class OldResource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class NewResource
            {
                public AwaitableDerived DisposeAsync() => default;
            }

            public class Worker
            {
                public OldResource Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "NewResource"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_InferredTupleElement_DynamicStillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var pair = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_MultidimensionalImplicitArrayElement_DynamicStillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var values = new[,] { { Get() } };
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_InheritedInterfaceIsCompletedProperty_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public interface ICompletion
            {
                bool IsCompleted { get; }
            }

            public interface IAwaiter : ICompletion, INotifyCompletion
            {
                void GetResult();
            }

            public class NewAwaitable
            {
                public IAwaiter GetAwaiter() => null;
            }

            public class OldResource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class NewResource
            {
                public NewAwaitable DisposeAsync() => default;
            }

            public class Worker
            {
                public OldResource Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "NewResource"
        });

        Assert.True(result.Success);
        Assert.Contains("public NewResource Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    #region Helpers

    private static List<MethodDeclarationSyntax> GetMethods(string source, string methodName) =>
        CSharpSyntaxTree.ParseText(source).GetRoot()
            .DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => m.Identifier.Text == methodName)
            .ToList();

    private static string[] ParameterNames(MethodDeclarationSyntax method) =>
        method.ParameterList.Parameters.Select(p => p.Identifier.Text).ToArray();

    private static string ReturnTypeText(MethodDeclarationSyntax method) =>
        method.ReturnType.ToString();

    private static int FindLine(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");

        var line = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
                line++;
        }

        return line;
    }

    private static int ColumnOf(string source, string snippet)
    {
        var index = source.IndexOf(snippet, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Snippet not found: {snippet}");

        var lineStart = source.LastIndexOf('\n', index);
        return index - lineStart;
    }

    private static ChangeReturnTypeParams ValidParams(
        string? sourceFile = null,
        string methodName = "Process",
        string newReturnType = "long") => new()
        {
            SourceFile = sourceFile ?? Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnTypeMissing.cs"),
            MethodName = methodName,
            NewReturnType = newReturnType
        };

    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string ProjectPath { get; init; }
        public required string SourcePath { get; init; }
        public Dictionary<string, string> SourcePaths { get; init; } = new(StringComparer.Ordinal);
        public required WorkspaceContext Context { get; init; }

        public static Task<TempWorkspace> CreateAsync(string source, string fileName = "Worker.cs") =>
            CreateAsync((fileName, source));

        public static async Task<TempWorkspace> CreateAsync(params (string FileName, string Source)[] files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnType_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);

            string? sourcePath = null;
            foreach (var (fileName, source) in files)
            {
                var path = Path.Combine(directory, fileName);
                await File.WriteAllTextAsync(path, source);
                sourcePath ??= path;
            }

            sourcePath ??= Path.Combine(directory, "Worker.cs");

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                if (context.GetDocumentByPath(sourcePath) == null)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = projectPath,
                    SourcePath = sourcePath,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public static async Task<TempWorkspace> CreateWithLinkedProjectsAsync(
            string sharedSource,
            string anchorASource,
            string anchorBSource,
            string? projectADefineConstants = null,
            string? projectBDefineConstants = null)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpChangeReturnTypeLinked_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var solutionPath = Path.Combine(directory, "TestApp.sln");
            var sharedPath = Path.Combine(directory, "Shared.cs");
            var rootProjectPath = Path.Combine(directory, "ProjectA.csproj");
            var referencedProjectPath = Path.Combine(directory, "ProjectB.csproj");
            var anchorAPath = Path.Combine(directory, "AnchorA.cs");
            var anchorBPath = Path.Combine(directory, "AnchorB.cs");
            var projectTypeGuid = "{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}";
            var projectAGuid = Guid.NewGuid().ToString("B").ToUpperInvariant();
            var projectBGuid = Guid.NewGuid().ToString("B").ToUpperInvariant();

            await File.WriteAllTextAsync(sharedPath, sharedSource);
            await File.WriteAllTextAsync(anchorAPath, anchorASource);
            await File.WriteAllTextAsync(anchorBPath, anchorBSource);
            await File.WriteAllTextAsync(solutionPath, $$"""
                Microsoft Visual Studio Solution File, Format Version 12.00
                # Visual Studio Version 17
                VisualStudioVersion = 17.0.31903.59
                MinimumVisualStudioVersion = 10.0.40219.1
                Project("{{projectTypeGuid}}") = "ProjectA", "ProjectA.csproj", "{{projectAGuid}}"
                EndProject
                Project("{{projectTypeGuid}}") = "ProjectB", "ProjectB.csproj", "{{projectBGuid}}"
                EndProject
                Global
                	GlobalSection(SolutionConfigurationPlatforms) = preSolution
                		Debug|Any CPU = Debug|Any CPU
                		Release|Any CPU = Release|Any CPU
                	EndGlobalSection
                	GlobalSection(ProjectConfigurationPlatforms) = postSolution
                		{{projectAGuid}}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                		{{projectAGuid}}.Debug|Any CPU.Build.0 = Debug|Any CPU
                		{{projectAGuid}}.Release|Any CPU.ActiveCfg = Release|Any CPU
                		{{projectAGuid}}.Release|Any CPU.Build.0 = Release|Any CPU
                		{{projectBGuid}}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
                		{{projectBGuid}}.Debug|Any CPU.Build.0 = Debug|Any CPU
                		{{projectBGuid}}.Release|Any CPU.ActiveCfg = Release|Any CPU
                		{{projectBGuid}}.Release|Any CPU.Build.0 = Release|Any CPU
                	EndGlobalSection
                EndGlobal
                """);

            string ProjectXml(string anchorFile, string? defineConstants)
            {
                var defineLine = string.IsNullOrWhiteSpace(defineConstants)
                    ? ""
                    : $"\n                    <DefineConstants>{defineConstants}</DefineConstants>";
                return $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
                    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
                    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>{defineLine}
                  </PropertyGroup>
                  <ItemGroup>
                    <Compile Include="{anchorFile}" />
                    <Compile Include="Shared.cs" Link="Shared.cs" />
                  </ItemGroup>
                </Project>
                """;
            }

            await File.WriteAllTextAsync(rootProjectPath, ProjectXml("AnchorA.cs", projectADefineConstants));
            await File.WriteAllTextAsync(referencedProjectPath, ProjectXml("AnchorB.cs", projectBDefineConstants));

            var sourcePaths = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Shared.cs"] = sharedPath,
                ["AnchorA.cs"] = anchorAPath,
                ["AnchorB.cs"] = anchorBPath
            };

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(solutionPath);
                foreach (var sourcePath in sourcePaths.Values)
                {
                    if (context.GetDocumentByPath(sourcePath) == null)
                    {
                        context.Dispose();
                        throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                    }
                }

                var linkedCount = context.Solution.Projects
                    .SelectMany(proj => proj.Documents)
                    .Count(d => d.FilePath != null &&
                                string.Equals(Path.GetFullPath(d.FilePath), Path.GetFullPath(sharedPath), StringComparison.OrdinalIgnoreCase));
                if (linkedCount < 2)
                {
                    context.Dispose();
                    throw new InvalidOperationException($"Expected linked document in both projects, found {linkedCount}.");
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = rootProjectPath,
                    SourcePath = sharedPath,
                    SourcePaths = sourcePaths,
                    Context = context
                };
            }
            catch (Exception ex) when (ex is not SkipException)
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch
                {
                    // ignore cleanup failures
                }

                Skip.If(true, $"Workspace load failed: {ex.Message}");
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Context.Dispose();
            await Task.Run(() =>
            {
                try
                {
                    Directory.Delete(DirectoryPath, recursive: true);
                }
                catch
                {
                    // ignore locked temp files
                }
            });
        }
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousInheritedIsCompletedAwaiter_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface ILeft
            {
                bool IsCompleted { get; }
            }

            public interface IRight
            {
                bool IsCompleted { get; }
            }

            public interface IAwaiter : ILeft, IRight, INotifyCompletion
            {
                void GetResult();
            }

            public class PatternAsync
            {
                public Awaitable DisposeAsync() => default;
            }

            public class Awaitable
            {
                public IAwaiter GetAwaiter() => default;
            }

            public class Worker
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "PatternAsync"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_IsCompletedFromTypeParameterConstraint_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface IAwaiter : INotifyCompletion
            {
                bool IsCompleted { get; }
                void GetResult();
            }

            public class Awaitable<TAwaiter> where TAwaiter : IAwaiter
            {
                public TAwaiter GetAwaiter() => default;
            }

            public class PatternAsync<TAwaiter> where TAwaiter : IAwaiter
            {
                public Awaitable<TAwaiter> DisposeAsync() => default;
            }

            public class Worker<TAwaiter> where TAwaiter : IAwaiter
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "PatternAsync<TAwaiter>"
        });

        Assert.True(result.Success);
        Assert.Contains("public PatternAsync<TAwaiter> Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConditionalExpressionVarInferenceDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var flag = true;
                    var value = flag ? Get() : 0;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DerivedParamsGetAwaiterOverloadSelected_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class AwaitableBase
            {
                public TaskAwaiter GetAwaiter() => default;
            }

            public class AwaitableDerived : AwaitableBase
            {
                public int GetAwaiter(params object[] unused) => 0;
            }

            public class OldResource : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public class NewResource
            {
                public AwaitableDerived DisposeAsync() => default;
            }

            public class Worker
            {
                public OldResource Get() => default;

                public async Task Run(Worker? worker)
                {
                    await using var resource = worker?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "NewResource"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_TypePatternOperandDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    if (Get() is int value)
                    {
                        Console.WriteLine(value);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExpressionTreeActionLambdaDynamic_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Linq.Expressions;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public Expression<Action> Action => () => Get();
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SharedIsCompletedAcrossTypeParameterConstraints_StillSucceeds()
    {
        const string source = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;

            namespace TestApp;

            public class ResourceA : IAsyncDisposable
            {
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public interface ICompletion
            {
                bool IsCompleted { get; }
            }

            public interface ILeft : ICompletion, INotifyCompletion
            {
                void GetResult();
            }

            public interface IRight : ICompletion
            {
            }

            public class Awaitable<TAwaiter> where TAwaiter : ILeft, IRight
            {
                public TAwaiter GetAwaiter() => default;
            }

            public class PatternAsync<TAwaiter> where TAwaiter : ILeft, IRight
            {
                public Awaitable<TAwaiter> DisposeAsync() => default;
            }

            public class Worker<TAwaiter> where TAwaiter : ILeft, IRight
            {
                public ResourceA Get() => default;

                public async Task Run()
                {
                    await using var resource = Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "PatternAsync<TAwaiter>"
        });

        Assert.True(result.Success);
        Assert.Contains("public PatternAsync<TAwaiter> Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }


    [SkippableFact]
    public async Task ChangeReturnType_TypePatternNumericConversion_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    if (Get() is int value)
                    {
                        Console.WriteLine(value);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "long"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UnTypedRecursivePropertyPatternOnObject_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public string Get() => "text";

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "object"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_TypedRecursivePropertyPatternToObject_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public string Get() => "text";

                public void Run()
                {
                    if (Get() is string { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "object"
        });

        Assert.True(result.Success);
        Assert.Contains("public object Get() => \"text\";", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExpressionTreeDiscardedSpanReturn_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Linq.Expressions;

            namespace TestApp;

            public class Calc
            {
                public int Get() => default;

                public Expression<Action> Action => () => Get();
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "System.Span<int>"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_RelationalPatternIncompatibleNewType_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => default;

                public void Run()
                {
                    if (Get() is > 0)
                    {
                        Console.WriteLine("positive");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "string"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConstantPatternIncompatibleNewType_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 1;

                public void Run()
                {
                    if (Get() is 1)
                    {
                        Console.WriteLine("one");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "string"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_RelationalPatternCompatibleNewType_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 1;

                public void Run()
                {
                    if (Get() is > 0)
                    {
                        Console.WriteLine("positive");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "long"
        });

        Assert.True(result.Success);
        Assert.Contains("public long Get() => 1;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_PrivatePropertyGetterPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
            }

            public class After
            {
                public int Length { private get; set; }
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExplicitInterfacePropertyPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public interface ILength
            {
                int Length { get; }
            }

            public class Before
            {
            }

            public class After : ILength
            {
                int ILength.Length => 0;
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_PrivateDeconstructPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
            }

            public class After
            {
                private void Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var first, var second))
                    {
                        Console.WriteLine(first + second);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_IsTypeExpressionDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public bool Check() => Get() is int;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_VarPatternOperandToVoid_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public bool Check() => Get() is var value;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "void"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_PropertyPatternOperandToVoid_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public bool Check() => Get() is { };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "void"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousInterfacePropertyPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
                public int Length => 0;
            }

            public interface ILeft
            {
                int Length { get; }
            }

            public interface IRight
            {
                int Length { get; }
            }

            public interface IAfter : ILeft, IRight
            {
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "IAfter"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SharedInterfacePropertyPattern_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
                public int Length => 0;
            }

            public interface ICommon
            {
                int Length { get; }
            }

            public interface ILeft : ICommon
            {
            }

            public interface IRight : ICommon
            {
            }

            public interface IAfter : ILeft, IRight
            {
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "IAfter"
        });

        Assert.True(result.Success);
        Assert.Contains("public IAfter Get() => default;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousDeconstructPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
            }

            public class After
            {
                public void Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }

                public void Deconstruct(out string first, out string second)
                {
                    first = string.Empty;
                    second = string.Empty;
                }
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var first, var second))
                    {
                        Console.WriteLine(first + second);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AsExpressionToDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public string Get() => "text";

                public object Run()
                {
                    var value = Get() as string;
                    return value;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchExpressionOperandToDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public string Run()
                {
                    return Get() switch
                    {
                        0 => "zero",
                        _ => "other"
                    };
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ConstantPatternUserDefinedConversion_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public readonly struct Quantity
            {
                public Quantity(int value) => Value = value;
                public int Value { get; }
                public static implicit operator Quantity(int value) => new Quantity(value);
            }

            public class Calc
            {
                public int Get() => default;

                public bool Run() => Get() is 1;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "Quantity"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_StaticHiddenPropertyPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Base
            {
                public int Length => 1;
            }

            public class After : Base
            {
                public new static int Length => 0;
            }

            public class Before
            {
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("len");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_UninferableGenericDeconstructPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
            }

            public class After
            {
                public void Deconstruct<T>(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var first, var second))
                    {
                        Console.WriteLine(first + second);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }


    [SkippableFact]
    public async Task ChangeReturnType_SwitchStatementOrdinaryCaseLabel_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => default;

                public void Run()
                {
                    switch (Get())
                    {
                        case 1:
                            break;
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "string"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NullableRecursivePatternMember_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
                public bool HasValue => true;
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { HasValue: true })
                    {
                        Console.WriteLine("has value");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int?"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NamedPositionalPatternNames_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public record Before(int X, int Y);

            public record After(int A, int B);

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() is (X: var x, Y: var y);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NullForgivingVarInitializerToDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public string Get() => "text";

                public void Run()
                {
                    var value = Get()!;
                    Console.WriteLine(value);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ProtectedPatternMemberThroughDerivedReceiver_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Base
            {
                protected int Length => 1;
            }

            public class Before : Base
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is { Length: > 0 })
                    {
                        Console.WriteLine("x");
                    }
                }
            }

            public class After : Base
            {
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_HiddenBaseDeconstructNotUsed_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
            }

            public class Base
            {
                public void Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }
            }

            public class After : Base
            {
                public new int Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                    return 0;
                }
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var first, var second))
                    {
                        Console.WriteLine(first + second);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NullCoalescingVarInitializerToDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public string Get() => "text";

                public void Run()
                {
                    var value = Get() ?? "fallback";
                    Console.WriteLine(value);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }
    [SkippableFact]
    public async Task ChangeReturnType_NullForgivingUsingVarToObject_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.IO;

            namespace TestApp;

            public class Calc
            {
                public Stream Get() => default;

                public void Run()
                {
                    using var resource = Get()!;
                    Console.WriteLine(resource);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "object"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ProtectedDeconstructThroughDerivedReceiver_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Base
            {
                protected void Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }
            }

            public class Before : Base
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var first, var second))
                    {
                        Console.WriteLine(first + second);
                    }
                }
            }

            public class After : Base
            {
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AnonymousObjectMemberToDynamic_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var wrapper = new { Value = Get() };
                    Console.WriteLine(wrapper.Value);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }
    [SkippableFact]
    public async Task ChangeReturnType_NestedDynamicPropertyPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
                public string Child => "text";
            }

            public class After
            {
                public dynamic Child => "text";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() is { Child: { Length: > 0 } };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchArmRoundedConstantsToFloat_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => default;

                public int Run() => Get() switch
                {
                    16777216 => 1,
                    16777217 => 2,
                    _ => 0
                };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "float"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchCaseRoundedConstantsToFloat_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => default;

                public int Run()
                {
                    switch (Get())
                    {
                        case 16777216:
                            return 1;
                        case 16777217:
                            return 2;
                        default:
                            return 0;
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "float"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchDistinctConstantsToFloat_StillSucceeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get() => default;

                public int Run() => Get() switch
                {
                    1 => 1,
                    2 => 2,
                    _ => 0
                };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "float"
        });

        Assert.True(result.Success);
        Assert.Contains("public float Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_AmbiguousParentDeconstructs_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
                public void Deconstruct(out int x, out int y)
                {
                    x = 0;
                    y = 0;
                }
            }

            public interface ILeft
            {
                void Deconstruct(out int x, out int y);
            }

            public interface IRight
            {
                void Deconstruct(out int x, out int y);
            }

            public interface IAfter : ILeft, IRight
            {
            }

            public class Calc
            {
                public Before Get() => new Before();

                public void Run()
                {
                    if (Get() is (var x, var y))
                    {
                        Console.WriteLine(x + y);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "IAfter"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NullableIntermediatePropertyPath_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Child
            {
                public bool HasValue => true;
            }

            public class Before
            {
                public Child Child { get; } = new Child();
            }

            public class After
            {
                public int? Child { get; } = 0;
            }

            public class Calc
            {
                public Before Get() => new Before();

                public void Run()
                {
                    if (Get() is { Child.HasValue: true })
                    {
                        Console.WriteLine("yes");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicWithAndPatternNarrowing_Succeeds()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public string Get() => "text";

                public void Run()
                {
                    if (Get() is string and { Length: > 0 })
                    {
                        Console.WriteLine("text");
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicListPatternOnDynamicProperty_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
                public int[] Items { get; } = new[] { 1 };
            }

            public class After
            {
                public dynamic Items { get; } = new[] { 1 };
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() is { Items: [1] };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicImplicitArrayElementWithFixedTarget_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get<T>() => default;

                public void Run()
                {
                    int[] values = new[] { Get<dynamic>() };
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicResultInNaturallyTypedLambda_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var factory = () => Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_EnumRelationalPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public enum Kind { Zero, One }

            public class Calc
            {
                public int Get() => 0;

                public bool Run() => Get() is > 0;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "Kind"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NullPatternOnStructTypeParameter_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker<T> where T : struct
            {
                public string Get() => default;

                public bool Run() => Get() is null;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NullCaseLabelOnStructTypeParameter_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Worker<T> where T : struct
            {
                public string Get() => default;

                public int Run()
                {
                    switch (Get())
                    {
                        case null:
                            return 0;
                        default:
                            return 1;
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DeconstructPropertyHidingBaseMethod_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Base
            {
                public void Deconstruct(out int x, out int y)
                {
                    x = 0;
                    y = 0;
                }
            }

            public class Before
            {
            }

            public class After : Base
            {
                public new int Deconstruct => 0;
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var x, var y))
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_LiftedConditionalAwaitUsingPatternDisposal_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;
            using System.Threading.Tasks;

            namespace TestApp;

            public struct After
            {
                public ValueTask DisposeAsync() => default;
            }

            public class Calc
            {
                public IAsyncDisposable? Get() => null;

                public async Task Run(Calc? c)
                {
                    await using var resource = c?.Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_PointerPatternOperand_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public unsafe class Calc
            {
                public int Get() => default;

                public void Run()
                {
                    if (Get() is { })
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "int*"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_VarDeconstructionDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var (value, other) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExplicitDeconstructionDynamic_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    (int value, int other) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "dynamic"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }


    [SkippableFact]
    public async Task ChangeReturnType_StaticHiddenBaseDeconstruct_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Before
            {
            }

            public class Base
            {
                public void Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }
            }

            public class After : Base
            {
                public new static void Deconstruct(out int first, out int second)
                {
                    first = 0;
                    second = 0;
                }
            }

            public class Calc
            {
                public Before Get() => default;

                public void Run()
                {
                    if (Get() is (var first, var second))
                    {
                        Console.WriteLine(first + second);
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NestedVarDeconstructionDynamic_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var ((x, y), z) = (Get(), 0);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "dynamic"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NestedTupleVarDeconstructionDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var ((x, y), z) = ((Get(), 0), 1);
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchExpressionResultArmToDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run(bool flag)
                {
                    var value = flag switch
                    {
                        true => Get(),
                        _ => Get()
                    };
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchExpressionGuardWithRetypedPatternVariable_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public string Count { get; set; } = "";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() switch
                {
                    { Count: var n } when n > 0 => true,
                    _ => false
                };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchExpressionGuardWithSamePatternVariableType_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public int Count { get; set; }
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() switch
                {
                    { Count: var n } when n > 0 => true,
                    _ => false
                };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "After"
        });

        Assert.True(result.Success);
        Assert.Contains("public After Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_NestedPointerMemberPattern_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Child;
            }

            public unsafe class After
            {
                public int* Child;
            }

            public unsafe class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() is { Child: { } };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_BlockBodiedNaturallyTypedLambda_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var factory = () => { return Get(); };
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_IsPatternWithRetypedPatternVariableConsumer_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public string Count { get; set; } = "";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() is { Count: var n } && n > 0;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_IsPatternWithSamePatternVariableType_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public int Count { get; set; }
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() is { Count: var n } && n > 0;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "After"
        });

        Assert.True(result.Success);
        Assert.Contains("public After Get()", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericLambdaArgumentToDynamic_StillSucceeds()
    {
        const string source = """
            using System.Linq;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var values = new[] { 1 }.Select(_ => Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExplicitGenericLambdaArgumentToDynamic_ThrowsAndWritesNothing()
    {
        const string source = """
            using System.Linq;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var values = new[] { 1 }.Select<int, int>(_ => Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "dynamic"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_DynamicPositionalPatternTupleFallback_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public (int, int) Get() => (1, 2);

                public bool Run() => Get() is (var _, var _);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => (1, 2);", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_IsPatternConsumerAfterDeclaringStatement_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public string Count { get; set; } = "";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run()
                {
                    if (!(Get() is { Count: var n })) return false;
                    return n > 0;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericLambdaOutputInferenceViolatingConstraint_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get<T>() => default;

                public void Consume<U>(Func<U> f) where U : struct
                {
                }

                public void Run()
                {
                    Consume(() => Get<dynamic>());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_QueryProjectionToDynamic_StillSucceeds()
    {
        const string source = """
            using System.Linq;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var values = from x in new[] { 1 } select Get();
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    #endregion

    [SkippableFact]
    public async Task ChangeReturnType_SwitchExpressionArmWithRetypedPatternVariable_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public string Count { get; set; } = "";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run() => Get() switch
                {
                    { Count: var n } => n > 0,
                    _ => false
                };
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_SwitchStatementSectionWithRetypedPatternVariable_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public string Count { get; set; } = "";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run()
                {
                    switch (Get())
                    {
                        case { Count: var n }:
                            return n > 0;
                        default:
                            return false;
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_LockOperandToDynamic_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calc
            {
                public string Get() => "gate";

                public void Run()
                {
                    lock (Get())
                    {
                    }
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => \"gate\";", await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_IsPatternInitializerConsumerInSameBlock_ThrowsAndWritesNothing()
    {
        const string source = """
            namespace TestApp;

            public class Before
            {
                public int Count { get; set; }
            }

            public class After
            {
                public string Count { get; set; } = "";
            }

            public class Calc
            {
                public Before Get() => default;

                public bool Run()
                {
                    bool matched = Get() is var n;
                    bool positive = n.Count > 0;
                    return matched && positive;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "After"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_GenericLambdaOutputInferenceSelfReferentialConstraint_ThrowsAndWritesNothing()
    {
        const string source = """
            using System;

            namespace TestApp;

            public class Calc
            {
                public int Get<T>() => default;

                public void Consume<U>(Func<U> f) where U : IComparable<U>
                {
                }

                public void Run()
                {
                    Consume(() => Get<dynamic>());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var original = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ChangeReturnTypeParams
            {
                SourceFile = workspace.SourcePath,
                MethodName = "Get",
                NewReturnType = "T"
            }));

        Assert.Equal(ErrorCodes.ReturnTypeIncompatible, ex.ErrorCode);
        Assert.Equal(original, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ChangeReturnType_ExpressionTreeOutputInferredLambdaToDynamic_StillSucceeds()
    {
        const string source = """
            using System.Linq;

            namespace TestApp;

            public class Calc
            {
                public int Get() => 7;

                public void Run()
                {
                    var values = new[] { 1 }.AsQueryable().Select(_ => Get());
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ChangeReturnTypeOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ChangeReturnTypeParams
        {
            SourceFile = workspace.SourcePath,
            MethodName = "Get",
            NewReturnType = "dynamic"
        });

        Assert.True(result.Success);
        Assert.Contains("public dynamic Get() => 7;", await File.ReadAllTextAsync(workspace.SourcePath));
    }
}
