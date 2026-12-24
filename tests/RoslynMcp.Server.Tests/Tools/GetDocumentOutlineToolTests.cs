using System.Text.Json;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// Unit tests for GetDocumentOutlineTool.
/// </summary>
public class GetDocumentOutlineToolTests
{
    private readonly GetDocumentOutlineTool _tool;

    public GetDocumentOutlineToolTests()
    {
        _tool = new GetDocumentOutlineTool(new ThrowingWorkspaceProvider());
    }

    [Fact]
    public void GetDefinition_ReturnsCorrectName()
    {
        Assert.Equal("get_document_outline", _tool.Name);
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
        Assert.True(properties.TryGetProperty("maxResults", out _));
        Assert.True(properties.TryGetProperty("maxDepth", out var maxDepth));
        Assert.Equal("integer", maxDepth.GetProperty("type").GetString());
        Assert.Equal(1, maxDepth.GetProperty("minimum").GetInt32());
        Assert.True(properties.TryGetProperty("kindFilter", out var kindFilter));
        Assert.Equal("string", kindFilter.GetProperty("type").GetString());
        Assert.True(properties.TryGetProperty("nameFilter", out var nameFilter));
        Assert.Equal("string", nameFilter.GetProperty("type").GetString());
        Assert.True(properties.TryGetProperty("accessibilityFilter", out var accessibilityFilter));
        Assert.Equal("string", accessibilityFilter.GetProperty("type").GetString());
        Assert.True(properties.TryGetProperty("namespaceFilter", out var namespaceFilter));
        Assert.Equal("string", namespaceFilter.GetProperty("type").GetString());
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public void GetDefinition_NameFilterIsOptional()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.DoesNotContain("nameFilter", required);
    }

    [Fact]
    public void GetDefinition_DescriptionStatesSharedFilterRules()
    {
        Assert.Contains("AND", _tool.Description, StringComparison.Ordinal);
        Assert.Contains("containing types and namespaces", _tool.Description, StringComparison.Ordinal);
        Assert.Contains("before maxDepth and maxResults", _tool.Description, StringComparison.Ordinal);
        Assert.True(_tool.Description.Length < 600);
    }

    [Fact]
    public void GetDefinition_AccessibilityFilter_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var accessibilityFilter = doc.RootElement.GetProperty("properties").GetProperty("accessibilityFilter");

        Assert.Equal("string", accessibilityFilter.GetProperty("type").GetString());
        var description = accessibilityFilter.GetProperty("description").GetString();
        Assert.False(string.IsNullOrWhiteSpace(description));
        var values = accessibilityFilter.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("protected internal", values);
        Assert.Contains("private protected", values);

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("accessibilityFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_AccessibilityFilterString_ParsesAndReachesWorkspace()
    {
        // A well-formed accessibilityFilter parses; the throwing provider proves parsing succeeded.
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Foo.cs"",
            ""accessibilityFilter"": ""protected internal""
        }").RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_AccessibilityFilterNonString_ReturnsParseError()
    {
        // A boolean is not a string; deserialization fails before workspace creation.
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Foo.cs"",
            ""accessibilityFilter"": true
        }").RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_NamespaceFilter_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var namespaceFilter = doc.RootElement.GetProperty("properties").GetProperty("namespaceFilter");

        Assert.Equal("string", namespaceFilter.GetProperty("type").GetString());
        var description = namespaceFilter.GetProperty("description").GetString();
        Assert.False(string.IsNullOrWhiteSpace(description));
        Assert.Contains("nested", description);

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("namespaceFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_NamespaceFilterString_ParsesAndReachesWorkspace()
    {
        // A well-formed namespaceFilter parses; the throwing provider proves parsing succeeded.
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Foo.cs"",
            ""namespaceFilter"": ""App.Services""
        }").RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_NamespaceFilterNonString_ReturnsParseError()
    {
        // A number is not a string; deserialization fails before workspace creation.
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Foo.cs"",
            ""namespaceFilter"": 42
        }").RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_KindFilterIsOptional()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.DoesNotContain("kindFilter", required);
    }

    [Fact]
    public void GetDefinition_KindFilter_StatesConstructorAndEnumMemberKinds()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var description = doc.RootElement.GetProperty("properties").GetProperty("kindFilter")
            .GetProperty("description").GetString();
        Assert.Contains("constructors are Method", description, StringComparison.Ordinal);
        Assert.Contains("Constant", description, StringComparison.Ordinal);
    }

    [Fact]
    public void GetDefinition_DescriptionMentionsMaxResults()
    {
        Assert.Contains("maxResults", _tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GetDefinition_DescriptionMentionsMaxDepth()
    {
        Assert.Contains("maxDepth", _tool.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_NullArguments_ReturnsError()
    {
        var result = await _tool.ExecuteAsync(null);
        Assert.True(result.IsError);
        Assert.Contains("Arguments required", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_EmptyArguments_ReturnsError()
    {
        var args = JsonDocument.Parse("{}").RootElement;
        var result = await _tool.ExecuteAsync(args);
        Assert.True(result.IsError);
    }

    [Fact]
    public void GetDefinition_StaticFilter_IsOptionalBoolean()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var staticFilter = doc.RootElement.GetProperty("properties").GetProperty("staticFilter");

        Assert.Equal("boolean", staticFilter.GetProperty("type").GetString());

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("staticFilter", required);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    public async Task ExecuteAsync_StaticFilterNonBoolean_ReturnsInternalError(string rawValue)
    {
        // A non-boolean staticFilter fails deserialization before workspace creation.
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Foo.cs",
                "staticFilter": {{rawValue}}
            }
            """).RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        var text = result.Content.FirstOrDefault()?.Text ?? "";
        Assert.Contains("INTERNAL_ERROR", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Workspace creation should not have been attempted", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_StaticFilterBoolean_ParsesAndReachesWorkspace()
    {
        var args = JsonDocument.Parse("""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Foo.cs",
                "staticFilter": true
            }
            """).RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        var text = result.Content.FirstOrDefault()?.Text ?? "";
        Assert.Contains("Workspace creation should not have been attempted", text, StringComparison.Ordinal);
    }

    [Fact]
    public void GetDefinition_AbstractFilter_IsOptionalBoolean()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var abstractFilter = doc.RootElement.GetProperty("properties").GetProperty("abstractFilter");

        Assert.Equal("boolean", abstractFilter.GetProperty("type").GetString());

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("abstractFilter", required);
    }

    [Fact]
    public void GetDefinition_Description_StatesUnlistedKinds()
    {
        Assert.Contains("Operators, indexers, finalizers, accessors and local functions are not listed", _tool.Description, StringComparison.Ordinal);
        Assert.Contains("own symbol", _tool.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    public async Task ExecuteAsync_AbstractFilterNonBoolean_ReturnsInternalError(string rawValue)
    {
        // A non-boolean abstractFilter fails deserialization before workspace creation.
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Foo.cs",
                "abstractFilter": {{rawValue}}
            }
            """).RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        var text = result.Content.FirstOrDefault()?.Text ?? "";
        Assert.Contains("INTERNAL_ERROR", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Workspace creation should not have been attempted", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_AbstractFilterBoolean_ParsesAndReachesWorkspace()
    {
        var args = JsonDocument.Parse("""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Foo.cs",
                "abstractFilter": false
            }
            """).RootElement;

        var result = await _tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        var text = result.Content.FirstOrDefault()?.Text ?? "";
        Assert.Contains("Workspace creation should not have been attempted", text, StringComparison.Ordinal);
    }

    [Fact]
    public void GetDefinition_Summary_IsOptionalBooleanDefaultFalse()
    {
        var doc = JsonDocument.Parse(JsonSerializer.Serialize(_tool.InputSchema));
        var summary = doc.RootElement.GetProperty("properties").GetProperty("summary");

        Assert.Equal("boolean", summary.GetProperty("type").GetString());
        Assert.False(summary.GetProperty("default").GetBoolean());
        Assert.Contains("maxDepth and maxResults do not apply", summary.GetProperty("description").GetString(), StringComparison.Ordinal);

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("summary", required);
        Assert.Contains("summary returns per-kind counts", _tool.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task ExecuteAsync_SummaryBoolean_ParsesAndReachesWorkspace(string value)
    {
        // Arrange - well-formed summary parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Lib/Widget.cs",
                "summary": {{value}}
            }
            """).RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    public async Task ExecuteAsync_SummaryNonBoolean_ReturnsInternalError(string value)
    {
        // Arrange - a non-boolean value fails deserialization before workspace creation
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Lib/Widget.cs",
                "summary": {{value}}
            }
            """).RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        var text = result.Content.FirstOrDefault()?.Text ?? "";
        Assert.Contains("INTERNAL_ERROR", text);
        Assert.DoesNotContain("Workspace creation should not have been attempted", text);
    }

}
