using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Operation-level tests for <see cref="ExtractVariableOperation"/>, including <c>replaceAll</c>.
/// </summary>
public partial class ExtractVariableOperationTests
{
    private const string DuplicateExpressionSource = """
        namespace TestApp;

        public class Calculator
        {
            public int Compute(int a, int b)
            {
                var first = a + b;
                var second = a + b;
                return first + second;
            }
        }
        """;

    [SkippableFact]
    public async Task ExtractVariable_Default_ReplacesOnlySelectedOccurrence()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var extracted = a + b;", updated);
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("var second = a + b;", updated);
        Assert.DoesNotContain("var second = extracted;", updated);
        Assert.Equal(2, CountOccurrences(updated, "a + b"));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllFalse_ReplacesOnlySelectedOccurrence()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = false
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("var second = a + b;", updated);
        Assert.DoesNotContain("var second = extracted;", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_ReplacesAllEquivalentsInSameScope()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var extracted = a + b;", updated);
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("var second = extracted;", updated);
        Assert.DoesNotContain("var second = a + b;", updated);
        Assert.Equal(1, CountOccurrences(updated, "a + b"));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_SelectedLaterOccurrence_InsertsBeforeFirstUse()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b", occurrence: 2);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        var declarationIndex = updated.IndexOf("var extracted = a + b;", StringComparison.Ordinal);
        var firstUseIndex = updated.IndexOf("var first = extracted;", StringComparison.Ordinal);
        var secondUseIndex = updated.IndexOf("var second = extracted;", StringComparison.Ordinal);
        Assert.True(declarationIndex >= 0 && firstUseIndex > declarationIndex && secondUseIndex > firstUseIndex);
        Assert.DoesNotContain("var first = a + b;", updated);
        Assert.DoesNotContain("var second = a + b;", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_SkipsOccurrenceAfterInterveningWrite()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public int Compute()
                {
                    int x = 0;
                    var first = x + 1;
                    x = 10;
                    var second = x + 1;
                    return first + second;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "x + 1");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var extracted = x + 1;", updated);
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("x = 10;", updated);
        Assert.Contains("var second = x + 1;", updated);
        Assert.DoesNotContain("var second = extracted;", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_DoesNotHoistOutOfGuardedBlocks()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public int Compute(bool ok, int divisor)
                {
                    int result = 0;
                    if (ok)
                    {
                        result += 10 / divisor;
                    }
                    if (ok)
                    {
                        result += 10 / divisor;
                    }
                    return result;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "10 / divisor");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var extracted = 10 / divisor;", updated);
        Assert.Contains("result += extracted;", updated);
        Assert.Equal(1, CountOccurrences(updated, "result += extracted;"));
        Assert.Equal(1, CountOccurrences(updated, "result += 10 / divisor;"));

        var firstIf = updated.IndexOf("if (ok)", StringComparison.Ordinal);
        var secondIf = updated.IndexOf("if (ok)", firstIf + 1, StringComparison.Ordinal);
        var declaration = updated.IndexOf("var extracted = 10 / divisor;", StringComparison.Ordinal);
        Assert.True(firstIf >= 0 && secondIf > firstIf);
        Assert.True(declaration > firstIf && declaration < secondIf);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_PropertyGetter_Fails3038()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                private int _n;

                public int Value => _n++;

                public int Compute()
                {
                    var first = Value;
                    var second = Value;
                    return first + second;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "Value", occurrence: 2);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "extracted",
                ReplaceAll = true
            }));

        Assert.Equal(ErrorCodes.ExpressionHasSideEffects, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_DoesNotReplaceDifferentBindings()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public int Compute(int a, int b)
                {
                    var first = a + b;
                    {
                        int a = 3;
                        int b = 4;
                        var second = a + b;
                    }
                    return first;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("var second = a + b;", updated);
        Assert.DoesNotContain("var second = extracted;", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_DoesNotReplaceOtherMethod()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public int First(int a, int b)
                {
                    return a + b;
                }

                public int Second(int a, int b)
                {
                    return a + b;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("return extracted;", updated);
        Assert.Equal(1, CountOccurrences(updated, "return a + b;"));
        Assert.Contains("public int Second(int a, int b)", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_NoAdditionalEquivalents_SucceedsAsSingle()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public int Compute(int a, int b)
                {
                    return a + b;
                }
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var extracted = a + b;", updated);
        Assert.Contains("return extracted;", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_UseVarFalse_KeepsExplicitType()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            UseVar = false,
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("int extracted = a + b;", updated);
        Assert.DoesNotContain("var extracted = a + b;", updated);
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("var second = extracted;", updated);
    }

    [SkippableTheory]
    [InlineData("GetValue()", "int GetValue() => 1;")]
    [InlineData("counter++", "int counter = 0;")]
    [InlineData("++counter", "int counter = 0;")]
    [InlineData("counter += 1", "int counter = 0;")]
    [InlineData("new System.Uri(\"https://example.com\")", "")]
    [InlineData("new int[3]", "")]
    public async Task ExtractVariable_ReplaceAllTrue_SideEffectingExpression_Fails3038(
        string expression,
        string extraMember)
    {
        var source = $$"""
            namespace TestApp;

            public class Calculator
            {
                public int Compute()
                {
                    var first = {{expression}};
                    var second = {{expression}};
                    return 0;
                }

                {{extraMember}}
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, expression);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "extracted",
                ReplaceAll = true
            }));

        Assert.Equal(ErrorCodes.ExpressionHasSideEffects, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_AwaitExpression_Fails3038()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public async System.Threading.Tasks.Task<int> Compute()
                {
                    var first = await GetAsync();
                    var second = await GetAsync();
                    return first + second;
                }

                private static System.Threading.Tasks.Task<int> GetAsync() => System.Threading.Tasks.Task.FromResult(1);
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "await GetAsync()");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "extracted",
                ReplaceAll = true
            }));

        Assert.Equal(ErrorCodes.ExpressionHasSideEffects, ex.ErrorCode);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllFalse_SideEffectingExpression_StillSucceeds()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                public int Compute()
                {
                    var first = GetValue();
                    var second = GetValue();
                    return first + second;
                }

                private int GetValue() => 1;
            }
            """;

        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "GetValue()");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = false
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var extracted = GetValue();", updated);
        Assert.Contains("var first = extracted;", updated);
        Assert.Contains("var second = GetValue();", updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_Preview_DoesNotWriteFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            Preview = true
        });

        Assert.True(result.Success);
        Assert.True(result.Preview);
        Assert.NotNull(result.PendingChanges);
        Assert.NotEmpty(result.PendingChanges);
        Assert.Contains("extracted", result.PendingChanges[0].AfterSnippet);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllTrue_Preview_DoesNotWriteFiles()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DuplicateExpressionSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DuplicateExpressionSource, "a + b");
        var before = await File.ReadAllTextAsync(workspace.SourcePath);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "extracted",
            ReplaceAll = true,
            Preview = true
        });

        Assert.True(result.Success);
        Assert.True(result.Preview);
        Assert.NotNull(result.PendingChanges);
        Assert.NotEmpty(result.PendingChanges);
        Assert.Contains("extracted", result.PendingChanges[0].AfterSnippet);
        Assert.Contains("2 replacements", result.PendingChanges[0].Description);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    private const string KeywordFollowerSource = """
        namespace TestApp;

        public record Item(string Name, int Qty);

        public static class P
        {
            static object Make() => "hello";

            public static string Run()
            {
                var copy = new Item("a", 2) with { Qty = 5 };
                bool isText = Make() is string;
                string? asText = Make() as string;
                int code = Make() switch { string => 1, _ => 0 };
                return $"{copy.Qty} {isText} {asText} {code}";
            }
        }
        """;

    [SkippableTheory]
    [InlineData("Make() is", "Make()", "made", "bool isText = made is string;")]
    [InlineData("Make() as", "Make()", "made", "string? asText = made as string;")]
    [InlineData("Make() switch", "Make()", "made", "int code = made switch { string => 1, _ => 0 };")]
    [InlineData("new Item(\"a\", 2) with", "new Item(\"a\", 2)", "item", "var copy = item with { Qty = 5 };")]
    public async Task ExtractVariable_ExpressionFollowedByKeyword_KeepsSeparatingSpace(
        string context,
        string selection,
        string variableName,
        string expectedLine)
    {
        await using var workspace = await TempWorkspace.CreateAsync(KeywordFollowerSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var contextIndex = KeywordFollowerSource.IndexOf(context, StringComparison.Ordinal);
        Assert.True(contextIndex >= 0);
        var occurrence = CountOccurrences(KeywordFollowerSource[..contextIndex], selection) + 1;
        var span = FindSpan(KeywordFollowerSource, selection, occurrence);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = variableName
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains(expectedLine, updated, StringComparison.Ordinal);
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(updated);
        Assert.DoesNotContain(
            tree.GetDiagnostics(),
            d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
    }

    [SkippableTheory]
    [InlineData("2147483648", "big")]
    [InlineData("2_147_483_648", "big")]
    [InlineData("9223372036854775808", "huge")]
    [InlineData("9_223_372_036_854_775_808", "huge")]
    public async Task ExtractVariable_SpecialMinValueUnaryOperand_Fails3116(string operand, string variableName)
    {
        // Selecting only the literal operand of -2147483648 / -9223372036854775808
        // (or digit-separator spellings) must refuse like extract_constant (#3355):
        // extracting it alone types the local as uint/ulong and breaks the build
        // (CS0266 / CS0023) or silently widens int→long under var.
        var source = """
            namespace TestApp;

            public class Limits
            {
                public object Run()
                {
                    var value = -OPERAND;
                    return value;
                }
            }
            """.Replace("OPERAND", operand, StringComparison.Ordinal);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, operand);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = variableName
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("special minimum-value unary expression", ex.Message, StringComparison.Ordinal);
        Assert.Equal(source, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_FullIntMinValueUnaryExpression_Succeeds()
    {
        // Extracting the full -2147483648 expression (not just the operand) stays legal.
        const string source = """
            namespace TestApp;

            public class Limits
            {
                public int Run()
                {
                    int m = -2147483648;
                    return m;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "-2147483648");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "min"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var min = -2147483648;", updated, StringComparison.Ordinal);
        Assert.Contains("int m = min;", updated, StringComparison.Ordinal);
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(updated);
        Assert.DoesNotContain(
            tree.GetDiagnostics(),
            d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
    }

    [SkippableTheory]
    [InlineData("var x = -0x8000000000000000;", "0x8000000000000000")]
    [InlineData("long x = -0x8000000000000000L;", "0x8000000000000000L")]
    [InlineData("long x = -0x8000_0000_0000_0000;", "0x8000_0000_0000_0000")]
    [InlineData("var x = -0b1000000000000000000000000000000000000000000000000000000000000000;", "0b1000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("int x = -0x80000000;", "0x80000000")]
    [InlineData("var x = -0x80000000;", "0x80000000")]
    [InlineData("var x = -0b10000000000000000000000000000000;", "0b10000000000000000000000000000000")]
    [InlineData("long x = -9223372036854775808L;", "9223372036854775808L")]
    public async Task ExtractVariable_HexBinarySuffixedMinValueOperand_Fails3116(string declaration, string operand)
    {
        // The compiler applies the min-value special case by type, not spelling:
        // hex / binary / L-suffixed / digit-separated operands typed uint (ulong)
        // whose negation is int (long) break the same way when extracted alone
        // (CS0023 / CS0266, or a silent int→long change under var) (#3355).
        var source = """
            namespace TestApp;

            public class Limits
            {
                public object Run()
                {
                    DECLARATION
                    return x;
                }
            }
            """.Replace("DECLARATION", declaration, StringComparison.Ordinal);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, operand);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "big"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("special minimum-value unary expression", ex.Message, StringComparison.Ordinal);
        Assert.Equal(source, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableTheory]
    [InlineData("var x = -0x8000000000000000;", "0x8000000000000000")]
    [InlineData("long x = -0x8000000000000000L;", "0x8000000000000000L")]
    [InlineData("long x = -0x8000_0000_0000_0000;", "0x8000_0000_0000_0000")]
    [InlineData("var x = -0b1000000000000000000000000000000000000000000000000000000000000000;", "0b1000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("int x = -0x80000000;", "0x80000000")]
    [InlineData("var x = -0x80000000;", "0x80000000")]
    [InlineData("var x = -0b10000000000000000000000000000000;", "0b10000000000000000000000000000000")]
    [InlineData("long x = -9223372036854775808L;", "9223372036854775808L")]
    public async Task ExtractVariable_AllFiles_HexBinarySuffixedMinValueOperand_NotExtractedAlone(string declaration, string operand)
    {
        // allFiles skips targets that single-site refuses with 3116 (#3355): the
        // operand must never become its own local, and the result must compile.
        var source = """
            namespace TestApp;

            public class Limits
            {
                public object Run()
                {
                    DECLARATION
                    return x;
                }
            }
            """.Replace("DECLARATION", declaration, StringComparison.Ordinal);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            AllFiles = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.DoesNotContain("= " + operand + ";", updated, StringComparison.Ordinal);
        Assert.Contains("-" + operand, updated, StringComparison.Ordinal);
        AssertCompilesWithoutErrors(updated);
    }

    [SkippableTheory]
    [InlineData("2147483648U")]
    [InlineData("2147483648u")]
    [InlineData("0x80000000u")]
    public async Task ExtractVariable_UnsignedSuffixedMinValueOperand_Succeeds(string operand)
    {
        // A U suffix makes the negation ordinary uint negation (result long), so
        // the operand is not the special min-value case and extracts safely (#3355).
        var source = """
            namespace TestApp;

            public class Limits
            {
                public object Run()
                {
                    var value = -OPERAND;
                    return value;
                }
            }
            """.Replace("OPERAND", operand, StringComparison.Ordinal);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, operand);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "big"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var big = " + operand + ";", updated, StringComparison.Ordinal);
        Assert.Contains("var value = -big;", updated, StringComparison.Ordinal);
        AssertCompilesWithoutErrors(updated);
    }

    [SkippableTheory]
    [InlineData("0x80000000")]
    [InlineData("2147483648")]
    public async Task ExtractVariable_IntMinValueOperandConvertedToLong_Succeeds(string operand)
    {
        // `long x = -0x80000000;` types the negation as int and converts it to
        // long; with the operand extracted, -big is ordinary uint negation (long)
        // with the same value, so this stays extractable and compiles (#3355).
        var source = """
            namespace TestApp;

            public class Limits
            {
                public long Run()
                {
                    long x = -OPERAND;
                    return x;
                }
            }
            """.Replace("OPERAND", operand, StringComparison.Ordinal);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, operand);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "big"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var big = " + operand + ";", updated, StringComparison.Ordinal);
        Assert.Contains("long x = -big;", updated, StringComparison.Ordinal);
        AssertCompilesWithoutErrors(updated);
    }

    [SkippableTheory]
    [InlineData("2147483648")]
    [InlineData("0x80000000")]
    public async Task ExtractVariable_IntMinValueOperandInLongArgument_Fails3116(string operand)
    {
        // As an argument the int negation is converted to the long parameter, but
        // extracting the operand would make `-big` a long, so the generic
        // M<T>(T, string) where T : IEquatable<long> becomes applicable and wins:
        // still compiles, different method runs. Refuse outside fixed-type targets (#3355, Copilot).
        var source = """
            namespace TestApp;

            public static class Calls
            {
                public static string M(long x, object y) => "long";
                public static string M<T>(T x, string y) where T : System.IEquatable<long> => "generic";
            }

            public class Host
            {
                public string Run()
                {
                    return Calls.M(-OPERAND, "");
                }
            }
            """.Replace("OPERAND", operand, StringComparison.Ordinal);
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, operand);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() =>
            operation.ExecuteAsync(new ExtractVariableParams
            {
                SourceFile = workspace.SourcePath,
                StartLine = span.StartLine,
                StartColumn = span.StartColumn,
                EndLine = span.EndLine,
                EndColumn = span.EndColumn,
                VariableName = "big"
            }));

        Assert.Equal(ErrorCodes.InvalidTargetType, ex.ErrorCode);
        Assert.Contains("special minimum-value unary expression", ex.Message, StringComparison.Ordinal);
        Assert.Equal(source, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAllFromPlainLiteral_SkipsMinValueUnaryOperand()
    {
        // Selecting the plain 2147483648 with ReplaceAll must not rewrite the
        // operand of -2147483648 into `-big` (CS0266 on int) (#3355).
        const string source = """
            namespace TestApp;

            public class Limits
            {
                public long Run()
                {
                    var upper = 2147483648;
                    var again = 2147483648;
                    int lower = -2147483648;
                    return upper + again + lower;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "2147483648");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "big",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var big = 2147483648;", updated, StringComparison.Ordinal);
        Assert.Contains("var upper = big;", updated, StringComparison.Ordinal);
        Assert.Contains("var again = big;", updated, StringComparison.Ordinal);
        Assert.Contains("int lower = -2147483648;", updated, StringComparison.Ordinal);
        AssertCompilesWithoutErrors(updated);
    }

    private static void AssertCompilesWithoutErrors(string code)
    {
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(code);
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(path));
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "MinValueCheck",
            new[] { tree },
            trustedAssemblies,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        Assert.DoesNotContain(
            compilation.GetDiagnostics(),
            d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
    }

    [SkippableFact]
    public async Task ExtractVariable_ExpressionWithTrailingComment_DoesNotDuplicateComment()
    {
        const string source = """
            namespace TestApp;

            public class Calculator
            {
                private static object Make() => "x";

                public bool Run()
                {
                    bool isText = Make() /* reason */ is string;
                    return isText;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "Make() /*");
        span = (span.StartLine, span.StartColumn, span.EndLine, span.EndColumn - 3);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "made"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(1, CountOccurrences(updated, "/* reason */"));
        Assert.Contains("made /* reason */ is string;", updated, StringComparison.Ordinal);
        Assert.Contains("= Make();", updated, StringComparison.Ordinal);
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(updated);
        Assert.DoesNotContain(
            tree.GetDiagnostics(),
            d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
    }

    #region Declaration placement relative to directive trivia (#2925)

    private const string AfterEndifSource = """
        using System;

        namespace TestApp;

        public static class Program
        {
            static int Price(int qty) => qty * 7;

            public static int Run()
            {
                int qty = 4;
        #if DEBUG
                Console.WriteLine("debug build");
        #endif
                int total = Price(qty) + 1;
                return total;
            }
        }
        """;

    private const string InsideIfSource = """
        using System;

        namespace TestApp;

        public static class Program
        {
            static int _calls;
            static int Next() { _calls++; return _calls * 10; }

            public static string Run()
            {
                int total = 1;
        #if DEBUG
                total += Next() + 5;
        #else
                total += 2;
        #endif
                return $"total={total} calls={_calls}";
            }
        }
        """;

    private const string DebugOnlyMemberSource = """
        using System;

        namespace TestApp;

        public static class Program
        {
        #if DEBUG
            static string Trace(int n) => "trace#" + n;
        #endif

            public static void Run()
            {
                int count = 3;
        #if DEBUG
                Console.WriteLine(Trace(count) + "!");
        #else
                Console.WriteLine("release");
        #endif
                Console.WriteLine("done " + count);
            }
        }
        """;

    private const string InsideIfWithCommentAndPragmaSource = """
        using System;

        namespace TestApp;

        public static class Program
        {
            static int _calls;
            static int Next() { _calls++; return _calls * 10; }

            public static string Run()
            {
                int total = 1;
        #if DEBUG
                // add the debug bonus
        #pragma warning disable CS0168
                total += Next() + 5;
        #pragma warning restore CS0168
        #else
                total += 2;
        #endif
                return $"total={total} calls={_calls}";
            }
        }
        """;

    [SkippableFact]
    public async Task ExtractVariable_InsideIfWithCommentAndPragma_DoesNotDuplicateTrivia()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InsideIfWithCommentAndPragmaSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(InsideIfWithCommentAndPragmaSource, "Next() + 5");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "bonus"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Equal(1, CountOccurrences(updated, "// add the debug bonus"));
        Assert.Equal(1, CountOccurrences(updated, "#pragma warning disable CS0168"));
        var ifIndex = updated.IndexOf("#if DEBUG", StringComparison.Ordinal);
        var declIndex = updated.IndexOf("var bonus = Next() + 5;", StringComparison.Ordinal);
        var elseIndex = updated.IndexOf("#else", StringComparison.Ordinal);
        Assert.True(ifIndex >= 0 && declIndex > ifIndex && declIndex < elseIndex, updated);
        // The moved expression must stay inside the #pragma's scope.
        var pragmaIndex = updated.IndexOf("#pragma warning disable CS0168", StringComparison.Ordinal);
        Assert.True(pragmaIndex > ifIndex && pragmaIndex < declIndex, updated);
        Assert.Contains("total += bonus;", updated, StringComparison.Ordinal);
        Assert.Contains("\n        var bonus = Next() + 5;\n", updated, StringComparison.Ordinal);
        AssertCompilesInDebugAndRelease(updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_AfterEndif_PlacesDeclarationAfterEndif()
    {
        await using var workspace = await TempWorkspace.CreateAsync(AfterEndifSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(AfterEndifSource, "Price(qty)");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "price"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDeclarationAfterClosingDirective(updated, "#endif", "var price = Price(qty);");
        Assert.Contains("int total = price", updated, StringComparison.Ordinal);
        AssertCompilesInDebugAndRelease(updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_InsideIf_KeepsDeclarationInsideIf()
    {
        await using var workspace = await TempWorkspace.CreateAsync(InsideIfSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(InsideIfSource, "Next() + 5");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "bonus"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDeclarationInsideOpeningDirective(updated, "#if DEBUG", "var bonus = Next() + 5;", "#else");
        Assert.Contains("total += bonus;", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("total += Next() + 5;", updated, StringComparison.Ordinal);
        AssertCompilesInDebugAndRelease(updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_DebugOnlyMember_KeepsDeclarationInsideIf()
    {
        await using var workspace = await TempWorkspace.CreateAsync(DebugOnlyMemberSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(DebugOnlyMemberSource, "Trace(count)");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "line"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDeclarationInsideOpeningDirective(updated, "#if DEBUG", "var line = Trace(count);", "#else");
        AssertCompilesInDebugAndRelease(updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_ReplaceAll_AfterEndif_PlacesDeclarationAfterEndif()
    {
        const string source = """
            using System;

            namespace TestApp;

            public static class Program
            {
                public static int Run(int qty)
                {
                    #if DEBUG
                    Console.WriteLine("debug build");
                    #endif
                    int area = (qty * 7) * (qty * 7);
                    return area;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "qty * 7");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "side",
            ReplaceAll = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDeclarationAfterClosingDirective(updated, "#endif", "var side = qty * 7;");
        Assert.Contains("(side) * (side)", updated, StringComparison.Ordinal);
        AssertCompilesInDebugAndRelease(updated);
    }

    [SkippableFact]
    public async Task ExtractVariable_AfterRegion_PlacesDeclarationAfterEndRegion()
    {
        const string source = """
            using System;

            namespace TestApp;

            public static class Program
            {
                static int Price(int qty) => qty * 7;

                public static int Run()
                {
                    int qty = 4;
                    #region Setup
                    Console.WriteLine("setup");
                    #endregion
                    int total = Price(qty) + 1;
                    return total;
                }
            }
            """;
        await using var workspace = await TempWorkspace.CreateAsync(source);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(source, "Price(qty)");

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "price"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        AssertDeclarationAfterClosingDirective(updated, "#endregion", "var price = Price(qty);");
        AssertCompilesInDebugAndRelease(updated);
    }

    private static void AssertDeclarationAfterClosingDirective(string code, string closing, string declaration)
    {
        var closeIndex = code.IndexOf(closing, StringComparison.Ordinal);
        var declIndex = code.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(closeIndex >= 0, $"Missing {closing}");
        Assert.True(declIndex >= 0, $"Missing {declaration}");
        Assert.True(declIndex > closeIndex, $"{declaration} should come after {closing}");
        var between = code[closeIndex..declIndex];
        Assert.DoesNotContain("#if", between, StringComparison.Ordinal);
    }

    private static void AssertDeclarationInsideOpeningDirective(
        string code, string opening, string declaration, string closing)
    {
        var openIndex = code.LastIndexOf(opening, StringComparison.Ordinal);
        // For DebugOnlyMemberSource there is also #if DEBUG on the Trace method.
        // Use the #if that precedes the extracted WriteLine / total += by taking
        // the last opening before the declaration is not reliable if we also
        // require it to be before closing. Prefer the opening immediately
        // before the declaration.
        var declIndex = code.IndexOf(declaration, StringComparison.Ordinal);
        Assert.True(declIndex >= 0, $"Missing {declaration}");
        openIndex = code.LastIndexOf(opening, declIndex, StringComparison.Ordinal);
        var closeIndex = code.IndexOf(closing, declIndex, StringComparison.Ordinal);
        if (closeIndex < 0)
            closeIndex = code.IndexOf(closing, StringComparison.Ordinal);
        Assert.True(openIndex >= 0, $"Missing {opening} before {declaration}");
        Assert.True(closeIndex > declIndex, $"{declaration} should come before {closing}");
        Assert.True(openIndex < declIndex, $"{declaration} should come after {opening}");
    }

    private static void AssertCompilesInDebugAndRelease(string code)
    {
        foreach (var symbols in new[] { Array.Empty<string>(), new[] { "DEBUG" } })
        {
            var options = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(
                preprocessorSymbols: symbols);
            var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(code, options);
            var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(path));
            var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                "DirectivePlacementCheck",
                new[] { tree },
                trustedAssemblies,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                    Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
            Assert.DoesNotContain(
                compilation.GetDiagnostics(),
                d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        }
    }

    #endregion

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n");

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static (int StartLine, int StartColumn, int EndLine, int EndColumn) FindSpan(
        string source,
        string snippet,
        int occurrence = 1)
    {
        var index = -1;
        for (var i = 0; i < occurrence; i++)
        {
            index = source.IndexOf(snippet, index + 1, StringComparison.Ordinal);
            if (index < 0)
                throw new InvalidOperationException($"Snippet not found (occurrence {occurrence}): {snippet}");
        }

        return (GetLineColumn(source, index).Line, GetLineColumn(source, index).Column,
            GetLineColumn(source, index + snippet.Length).Line, GetLineColumn(source, index + snippet.Length).Column);
    }

    private static (int Line, int Column) GetLineColumn(string source, int index)
    {
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }

        return (line, column);
    }




    private sealed class TempWorkspace : IAsyncDisposable
    {
        public required string DirectoryPath { get; init; }
        public required string ProjectPath { get; init; }
        public required string SourcePath { get; init; }
        public required WorkspaceContext Context { get; init; }

        public static Task<TempWorkspace> CreateAsync(string source, string fileName = "Calculator.cs") =>
            CreateAsync((fileName, source));

        public static async Task<TempWorkspace> CreateAsync(params (string FileName, string Source)[] files)
        {
            Skip.IfNot(ModuleInitializer.MsBuildAvailable, ModuleInitializer.MsBuildError ?? "MSBuild not available");
            if (files.Length == 0)
                throw new ArgumentException("At least one source file is required.", nameof(files));

            var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpExtractVariable_" + Guid.NewGuid().ToString("N"));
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

            string? firstSourcePath = null;
            foreach (var (fileName, source) in files)
            {
                var sourcePath = Path.Combine(directory, fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
                await File.WriteAllTextAsync(sourcePath, source);
                firstSourcePath ??= sourcePath;
            }

            try
            {
                var provider = new MSBuildWorkspaceProvider();
                var context = await provider.CreateContextAsync(projectPath);
                foreach (var (fileName, _) in files)
                {
                    var sourcePath = Path.Combine(directory, fileName);
                    if (context.GetDocumentByPath(sourcePath) == null)
                    {
                        context.Dispose();
                        throw new InvalidOperationException($"Workspace loaded but did not include {sourcePath}.");
                    }
                }

                return new TempWorkspace
                {
                    DirectoryPath = directory,
                    ProjectPath = projectPath,
                    SourcePath = firstSourcePath!,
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
}
