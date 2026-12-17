using System.Text.Json;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// Unit tests for analyze_flow with kind control (served by AnalyzeControlFlowTool).
/// </summary>
public class AnalyzeControlFlowToolTests
{
    private readonly IToolHandler _tool;

    public AnalyzeControlFlowToolTests()
    {
        _tool = new ModeArgs(ConsolidatedTools.AnalyzeFlow(new ThrowingWorkspaceProvider()), "kind", "control");
    }

    [Fact]
    public void GetDefinition_ReturnsCorrectName()
    {
        Assert.Equal("analyze_flow", _tool.Name);
    }

    [Fact]
    public void GetDefinition_ReturnsNonEmptyDescription()
    {
        Assert.NotNull(_tool.Description);
        Assert.NotEmpty(_tool.Description);
        Assert.Contains("startColumn", _tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("endColumn", _tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_ReturnsCorrectSchema()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.True(root.TryGetProperty("properties", out _));
        Assert.True(root.TryGetProperty("required", out _));
    }

    [Fact]
    public void GetDefinition_HasRequiredFields()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var required = doc.RootElement.GetProperty("required");

        var requiredFields = new List<string>();
        foreach (var item in required.EnumerateArray())
            requiredFields.Add(item.GetString()!);

        Assert.Contains("solutionPath", requiredFields);
        Assert.Contains("sourceFile", requiredFields);
        Assert.Contains("kind", requiredFields);
        Assert.Contains("startLine", requiredFields);
        Assert.Contains("endLine", requiredFields);
        Assert.DoesNotContain("startColumn", requiredFields);
        Assert.DoesNotContain("endColumn", requiredFields);
    }

    [Fact]
    public void GetDefinition_HasProperties_ForAllParameters()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var properties = doc.RootElement.GetProperty("properties");

        Assert.True(properties.TryGetProperty("solutionPath", out _));
        Assert.True(properties.TryGetProperty("sourceFile", out _));
        Assert.True(properties.TryGetProperty("kind", out _));
        Assert.True(properties.TryGetProperty("startLine", out _));
        Assert.True(properties.TryGetProperty("endLine", out _));
        Assert.True(properties.TryGetProperty("startColumn", out _));
        Assert.True(properties.TryGetProperty("endColumn", out _));
    }

    [Fact]
    public void GetDefinition_HasOptionalStartAndEndColumn()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var properties = doc.RootElement.GetProperty("properties");
        var required = doc.RootElement.GetProperty("required");

        var requiredFields = new List<string>();
        foreach (var item in required.EnumerateArray())
            requiredFields.Add(item.GetString()!);

        Assert.True(properties.TryGetProperty("startColumn", out var startColumn));
        Assert.Equal("integer", startColumn.GetProperty("type").GetString());
        Assert.Equal(1, startColumn.GetProperty("minimum").GetInt32());
        Assert.DoesNotContain("startColumn", requiredFields);
        var startDescription = startColumn.GetProperty("description").GetString();
        Assert.Contains("1-based", startDescription);
        Assert.Contains("column", startDescription, StringComparison.OrdinalIgnoreCase);

        Assert.True(properties.TryGetProperty("endColumn", out var endColumn));
        Assert.Equal("integer", endColumn.GetProperty("type").GetString());
        Assert.Equal(1, endColumn.GetProperty("minimum").GetInt32());
        Assert.DoesNotContain("endColumn", requiredFields);
        var endDescription = endColumn.GetProperty("description").GetString();
        Assert.Contains("1-based", endDescription);
        Assert.Contains("column", endDescription, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_Description_MentionsColumns()
    {
        Assert.Contains("startColumn", _tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("endColumn", _tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("whole lines", _tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_NullArguments_ReturnsError()
    {
        var result = await _tool.ExecuteAsync(null);
        Assert.True(result.IsError);
        Assert.Contains("Arguments required", GetResultText(result));
    }

    [Fact]
    public async Task ExecuteAsync_EmptyArguments_ReturnsError()
    {
        var args = JsonDocument.Parse("{}").RootElement;
        var result = await _tool.ExecuteAsync(args);
        Assert.True(result.IsError);
    }

    [Fact]
    public async Task ExecuteAsync_MissingSourceFile_ReturnsError()
    {
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""startLine"": 1,
            ""endLine"": 5
        }").RootElement;

        var result = await _tool.ExecuteAsync(args);
        Assert.True(result.IsError);
    }

    private static string GetResultText(ToolResult result)
    {
        return result.Content.FirstOrDefault()?.Text ?? string.Empty;
    }
}
