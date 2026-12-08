using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring.Extract;
using Xunit;

namespace RoslynMcp.Core.Tests.Refactoring.Extract;

/// <summary>
/// Regression tests for #3359: extract_constant refused every non-public
/// visibility (including the default private) for literals in interface
/// default members, and allFiles silently skipped them. C# 8+ allows
/// non-public interface constants.
/// </summary>
public class ExtractConstantInterfaceVisibilityTests
{
    private const string Source = """
        namespace TestApp;

        public interface IHost
        {
            int Run() => 42;
        }
        """;

    [SkippableTheory]
    [InlineData(null, "private const int Default = 42;")]
    [InlineData("internal", "internal const int Default = 42;")]
    [InlineData("protected", "protected const int Default = 42;")]
    [InlineData("protected internal", "protected internal const int Default = 42;")]
    [InlineData("private protected", "private protected const int Default = 42;")]
    public async Task ExtractConstant_SingleSite_NonPublicVisibility_OnInterface_Extracts(string? visibility, string expected)
    {
        await using var workspace = await ExtractConstantOperationTests.TempWorkspace.CreateAsync(Source);
        var operation = new ExtractConstantOperation(workspace.Context);
        var span = ExtractConstantOperationTests.FindSpan(Source, "42");

        var parameters = new ExtractConstantParams
        {
            Visibility = visibility ?? "private",
            SourceFile = workspace.SourcePath,
            StartLine = span.StartLine,
            StartColumn = span.StartColumn,
            EndLine = span.EndLine,
            EndColumn = span.EndColumn,
            ConstantName = "Default"
        };
        var result = await operation.ExecuteAsync(parameters);

        Assert.True(result.Success, result.Error?.Message);
        var updated = ExtractConstantOperationTests.NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains(expected, updated, StringComparison.Ordinal);
        Assert.Contains("int Run() => Default;", updated, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task ExtractConstant_AllFilesTrue_DefaultVisibility_ExtractsInterfaceDefaultMemberLiterals()
    {
        await using var workspace = await ExtractConstantOperationTests.TempWorkspace.CreateAsync(Source);
        var operation = new ExtractConstantOperation(workspace.Context);

        var result = await operation.ExecuteAsync(new ExtractConstantParams { AllFiles = true });

        Assert.True(result.Success, result.Error?.Message);
        var updated = ExtractConstantOperationTests.NormalizeNewlines(await File.ReadAllTextAsync(workspace.SourcePath));
        Assert.Contains("private const int _42 = 42;", updated, StringComparison.Ordinal);
        Assert.Contains("int Run() => _42;", updated, StringComparison.Ordinal);
    }
}
