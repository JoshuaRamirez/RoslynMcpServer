using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Extract;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3319: <c>extract_variable</c> / <c>introduce_field</c> hoisted
/// an interpolation hole out of an <c>[InterpolatedStringHandler]</c> argument whose
/// handler can skip holes (<c>out bool shouldAppend</c>), making it run every time.
/// </summary>
public partial class ExtractVariableOperationTests
{
    internal const string HandlerPrelude = """
        using System;
        using System.Runtime.CompilerServices;
        using System.Text;

        class Logger
        {
            public bool Enabled;
            public void Log([InterpolatedStringHandlerArgument("")] ref LogHandler h)
            {
                if (Enabled) Console.WriteLine(h.ToStringAndClear());
            }
        }

        [InterpolatedStringHandler]
        ref struct LogHandler
        {
            StringBuilder? _sb;
            public LogHandler(int literalLength, int formattedCount, Logger logger, out bool shouldAppend)
            {
                shouldAppend = logger.Enabled;
                _sb = shouldAppend ? new StringBuilder() : null;
            }
            public void AppendLiteral(string s) => _sb!.Append(s);
            public void AppendFormatted<T>(T v) => _sb!.Append(v);
            public string ToStringAndClear() => _sb?.ToString() ?? "";
        }

        """;

    // #3319 follow-up: a handler whose AppendLiteral / AppendFormatted return bool is
    // also conditional; a false return skips every later part of the string.
    internal const string BoolAppendHandlerPrelude = """
        using System;
        using System.Runtime.CompilerServices;

        class Stop
        {
            public static void Log(ref StopHandler h) { }
        }

        [InterpolatedStringHandler]
        ref struct StopHandler
        {
            public StopHandler(int literalLength, int formattedCount) { }
            public bool AppendLiteral(string s) => false;
            public bool AppendFormatted<T>(T v) => false;
        }

        """;

    internal const string VoidAppendHandlerPrelude = """
        using System;
        using System.Runtime.CompilerServices;

        class Always
        {
            public static void Log(ref AlwaysHandler h) { }
        }

        [InterpolatedStringHandler]
        ref struct AlwaysHandler
        {
            public AlwaysHandler(int literalLength, int formattedCount) { }
            public void AppendLiteral(string s) { }
            public void AppendFormatted<T>(T v) { }
        }

        """;


    private const string HandlerHoleSource = HandlerPrelude + """
        class P
        {
            static int calls;
            static int Expensive() { calls++; return 42; }
            static void Main()
            {
                var log = new Logger { Enabled = false };
                log.Log($"value = {Expensive()}");
                Console.WriteLine($"calls={calls}");
            }
        }
        """;

    private const string PlainStringHoleSource = HandlerPrelude + """
        class P
        {
            static int Expensive() => 42;
            static void Log(string s) { }
            static void Main()
            {
                Log($"value = {Expensive()}");
            }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractVariable_HoleInConditionalInterpolatedStringHandler_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(HandlerHoleSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(HandlerHoleSource, "Expensive()", 2);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "v",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("InterpolatedStringHandler", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_HoleInPlainInterpolatedString_StillExtracts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(PlainStringHoleSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(PlainStringHoleSource, "Expensive()", 2);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "v"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var v = Expensive();", updated);
        Assert.Contains("Log($\"value = {v}\")", updated);
    }

    private const string BoolAppendHoleSource = BoolAppendHandlerPrelude + """
        class P
        {
            static int calls;
            static int Expensive() { calls++; return 42; }
            static void Main()
            {
                Stop.Log($"{1}{Expensive()}");
                Console.WriteLine($"calls={calls}");
            }
        }
        """;

    private const string VoidAppendHoleSource = VoidAppendHandlerPrelude + """
        class P
        {
            static int calls;
            static int Expensive() { calls++; return 42; }
            static void Main()
            {
                Always.Log($"{1}{Expensive()}");
                Console.WriteLine($"calls={calls}");
            }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractVariable_HoleInBoolReturningAppendInterpolatedStringHandler_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoolAppendHoleSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(BoolAppendHoleSource, "Expensive()", 2);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "v",
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.InvalidSelection, ex.ErrorCode);
        Assert.Contains("InterpolatedStringHandler", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task ExtractVariable_HoleInVoidReturningAppendInterpolatedStringHandler_StillExtracts()
    {
        await using var workspace = await TempWorkspace.CreateAsync(VoidAppendHoleSource);
        var operation = new ExtractVariableOperation(workspace.Context);
        var span = FindSpan(VoidAppendHoleSource, "Expensive()", 2);

        var result = await operation.ExecuteAsync(new ExtractVariableParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            VariableName = "v"
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("var v = Expensive();", updated);
        Assert.Contains("Always.Log($\"{1}{v}\")", updated);
    }

}

public partial class IntroduceFieldOperationTests
{
    private const string HandlerHoleSource = ExtractVariableOperationTests.HandlerPrelude + """
        class P
        {
            static int calls;
            static int Expensive() { calls++; return 42; }
            static void Main()
            {
                var log = new Logger { Enabled = false };
                log.Log($"value = {Expensive()}");
                Console.WriteLine($"calls={calls}");
            }
        }
        """;

    private const string PlainStringHoleSource = ExtractVariableOperationTests.HandlerPrelude + """
        class P
        {
            static int Expensive() => 42;
            static void Log(string s) { }
            static void Main()
            {
                Log($"value = {Expensive()}");
            }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IntroduceField_Static_HoleInConditionalInterpolatedStringHandler_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(HandlerHoleSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new IntroduceFieldOperation(workspace.Context);
        var span = FindSpanOccurrence(HandlerHoleSource, "Expensive()", 2);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new IntroduceFieldParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            FieldName = "_v",
            IsStatic = true,
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.ExpressionNotFieldInitializable, ex.ErrorCode);
        Assert.Contains("InterpolatedStringHandler", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }

    [SkippableFact]
    public async Task IntroduceField_Static_HoleInPlainInterpolatedString_StillIntroduces()
    {
        await using var workspace = await TempWorkspace.CreateAsync(PlainStringHoleSource);
        var operation = new IntroduceFieldOperation(workspace.Context);
        var span = FindSpanOccurrence(PlainStringHoleSource, "Expensive()", 2);

        var result = await operation.ExecuteAsync(new IntroduceFieldParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            FieldName = "_v",
            IsStatic = true
        });

        Assert.True(result.Success);
        var updated = NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("static int _v = Expensive();", updated);
    }
    private static (int StartLine, int StartColumn, int EndLine, int EndColumn) FindSpanOccurrence(string source, string snippet, int occurrence)
    {
        var index = -1;
        for (var i = 0; i < occurrence; i++)
            index = source.IndexOf(snippet, index + 1, StringComparison.Ordinal);
        var line = 1;
        var column = 1;
        for (var i = 0; i < index; i++)
        {
            if (source[i] == '\n') { line++; column = 1; }
            else column++;
        }
        var endLine = line;
        var endColumn = column;
        foreach (var c in snippet)
        {
            if (c == '\n') { endLine++; endColumn = 1; }
            else endColumn++;
        }
        return (line, column, endLine, endColumn);
    }

    private const string BoolAppendHoleSource = ExtractVariableOperationTests.BoolAppendHandlerPrelude + """
        class P
        {
            static int calls;
            static int Expensive() { calls++; return 42; }
            static void Main()
            {
                Stop.Log($"{1}{Expensive()}");
                Console.WriteLine($"calls={calls}");
            }
        }
        """;

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IntroduceField_Static_HoleInBoolReturningAppendInterpolatedStringHandler_Refuses(bool preview)
    {
        await using var workspace = await TempWorkspace.CreateAsync(BoolAppendHoleSource);
        var before = await File.ReadAllTextAsync(workspace.SourcePath);
        var operation = new IntroduceFieldOperation(workspace.Context);
        var span = FindSpanOccurrence(BoolAppendHoleSource, "Expensive()", 2);

        var ex = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(new IntroduceFieldParams
        {
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            FieldName = "_v",
            IsStatic = true,
            Preview = preview
        }));

        Assert.Equal(ErrorCodes.ExpressionNotFieldInitializable, ex.ErrorCode);
        Assert.Contains("InterpolatedStringHandler", ex.Message);
        Assert.Equal(before, await File.ReadAllTextAsync(workspace.SourcePath));
    }
}
