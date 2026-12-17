using System.Text.Json;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// Unit tests for edit_braces with action remove (served by RemoveBracesTool).
/// Tests tool definition and argument validation.
/// </summary>
public class RemoveBracesToolTests
{
    private readonly IToolHandler _tool;

    public RemoveBracesToolTests()
    {
        _tool = new ModeArgs(ConsolidatedTools.EditBraces(new ThrowingWorkspaceProvider()), "action", "remove");
    }

    #region GetDefinition Tests

    [Fact]
    public void GetDefinition_ReturnsCorrectName()
    {
        Assert.Equal("edit_braces", _tool.Name);
    }

    [Fact]
    public void GetDefinition_ReturnsNonEmptyDescription()
    {
        Assert.NotNull(_tool.Description);
        Assert.NotEmpty(_tool.Description);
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
        {
            requiredFields.Add(item.GetString()!);
        }

        Assert.Contains("solutionPath", requiredFields);
        Assert.Contains("action", requiredFields);
        Assert.DoesNotContain("sourceFile", requiredFields);
        Assert.DoesNotContain("allFiles", requiredFields);
        Assert.DoesNotContain("line", requiredFields);
        Assert.DoesNotContain("scope", requiredFields);
        Assert.DoesNotContain("typeName", requiredFields);
        Assert.Equal(2, requiredFields.Count);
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
        Assert.True(properties.TryGetProperty("action", out _));
        Assert.True(properties.TryGetProperty("allFiles", out _));
        Assert.True(properties.TryGetProperty("line", out _));
        Assert.True(properties.TryGetProperty("column", out _));
        Assert.True(properties.TryGetProperty("scope", out _));
        Assert.True(properties.TryGetProperty("typeName", out _));
        Assert.True(properties.TryGetProperty("preview", out _));
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());

        var column = properties.GetProperty("column");
        Assert.Equal("integer", column.GetProperty("type").GetString());
        Assert.Contains("control keyword", column.GetProperty("description").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void GetDefinition_AllFilesProperty_DefaultsToFalse()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var allFiles = doc.RootElement.GetProperty("properties").GetProperty("allFiles");

        Assert.Equal("boolean", allFiles.GetProperty("type").GetString());
        Assert.False(allFiles.GetProperty("default").GetBoolean());
        var description = allFiles.GetProperty("description").GetString();
        Assert.Contains("every eligible site", description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_SourceFileProperty_MentionsLimitWalkWhenAllFiles()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var sourceFile = doc.RootElement.GetProperty("properties").GetProperty("sourceFile");
        var description = sourceFile.GetProperty("description").GetString();
        Assert.Contains("limits the walk", description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_AllFilesProperty_MentionsEveryEligibleSite()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var allFiles = doc.RootElement.GetProperty("properties").GetProperty("allFiles");
        var description = allFiles.GetProperty("description").GetString();
        Assert.Contains("every eligible site", description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no single-site selectors", description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_Description_MentionsAddOrRemoveOnSingleStatementBodies()
    {
        Assert.Contains("Add or remove braces", _tool.Description, StringComparison.Ordinal);
        Assert.Contains("single-statement bodies", _tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_ScopeProperty_HasNoUnconditionalDefault()
    {
        var schema = _tool.InputSchema;
        var json = JsonSerializer.Serialize(schema);
        var doc = JsonDocument.Parse(json);
        var scope = doc.RootElement.GetProperty("properties").GetProperty("scope");

        Assert.Equal("string", scope.GetProperty("type").GetString());
        Assert.False(scope.TryGetProperty("default", out _),
            "Unconditional scope=statement default would be materialized onto allFiles: true.");
        var description = scope.GetProperty("description").GetString();
        Assert.Contains("allFiles uses file", description, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region ExecuteAsync Argument Validation Tests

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
    public async Task ExecuteAsync_AllFilesTrueWithoutSourceFile_AcceptsArgs()
    {
        var args = JsonDocument.Parse("""
            {
                "solutionPath": "C:/test/test.sln",
                "allFiles": true
            }
            """).RootElement;

        var result = await _tool.ExecuteAsync(args);

        // ThrowingWorkspaceProvider rejects workspace creation; args including allFiles parsed.
        Assert.True(result.IsError);
        Assert.DoesNotContain("Failed to parse arguments", GetResultText(result));
        Assert.DoesNotContain("Arguments required", GetResultText(result));
    }

    #endregion

    #region Helper Methods

    private static string GetResultText(ToolResult result)
    {
        return result.Content.FirstOrDefault()?.Text ?? string.Empty;
    }

    #endregion
}
