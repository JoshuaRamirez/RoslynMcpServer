using System.Text.Json;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// Unit tests for GetTypeHierarchyTool.
/// </summary>
public class GetTypeHierarchyToolTests
{
    private readonly GetTypeHierarchyTool _tool;

    public GetTypeHierarchyToolTests()
    {
        _tool = new GetTypeHierarchyTool(new ThrowingWorkspaceProvider());
    }

    [Fact]
    public void GetDefinition_Summary_IsOptionalBooleanDefaultFalse()
    {
        var doc = JsonDocument.Parse(JsonSerializer.Serialize(_tool.InputSchema));
        var summary = doc.RootElement.GetProperty("properties").GetProperty("summary");

        Assert.Equal("boolean", summary.GetProperty("type").GetString());
        Assert.False(summary.GetProperty("default").GetBoolean());
        Assert.Contains("maxResults does not apply", summary.GetProperty("description").GetString(), StringComparison.Ordinal);

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("summary", required);
        Assert.Contains("summary returns per-file derived-type counts", _tool.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void GetDefinition_ReturnsCorrectName()
    {
        Assert.Equal("get_type_hierarchy", _tool.Name);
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
        Assert.True(properties.TryGetProperty("derivedFile", out _));
        Assert.True(properties.TryGetProperty("projectPath", out _));
        Assert.True(properties.TryGetProperty("transitive", out _));
        Assert.True(properties.TryGetProperty("namespaceFilter", out _));
    }

    [Fact]
    public void GetDefinition_DerivedFile_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var derivedFile = doc.RootElement.GetProperty("properties").GetProperty("derivedFile");

        Assert.Equal("string", derivedFile.GetProperty("type").GetString());

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("derivedFile", required);
    }

    [Fact]
    public void GetDefinition_ProjectPath_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var projectPath = doc.RootElement.GetProperty("properties").GetProperty("projectPath");

        Assert.Equal("string", projectPath.GetProperty("type").GetString());
        Assert.Contains(".csproj", projectPath.GetProperty("description").GetString());

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("projectPath", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public void GetDefinition_DescriptionStatesFiltersApplyOnlyToDerivedTypes()
    {
        Assert.Contains("maxResults", _tool.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("only to DerivedTypes", _tool.Description);
        Assert.Contains("BaseTypes and Interfaces are never filtered", _tool.Description);
        Assert.True(_tool.Description.Length < 500);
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
    public async Task ExecuteAsync_ProjectPathString_ParsesAndReachesWorkspace()
    {
        // Arrange - well-formed projectPath parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""projectPath"": ""C:/test/App/App.csproj""
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_ProjectPathNonString_ReturnsParseError()
    {
        // Arrange - a number is not a string; deserialization fails before workspace creation
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""projectPath"": 42
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_Transitive_IsOptionalBoolean()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var transitive = doc.RootElement.GetProperty("properties").GetProperty("transitive");

        Assert.Equal("boolean", transitive.GetProperty("type").GetString());
        Assert.Contains("direct subclasses", transitive.GetProperty("description").GetString());

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("transitive", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_TransitiveBoolean_ParsesAndReachesWorkspace()
    {
        // Arrange - well-formed transitive parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""transitive"": false
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_TransitiveNonBoolean_ReturnsParseError()
    {
        // Arrange - a string is not a boolean; deserialization fails before workspace creation
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""transitive"": ""no""
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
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
        Assert.Contains("nested in it", namespaceFilter.GetProperty("description").GetString());

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("namespaceFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_NamespaceFilterString_ParsesAndReachesWorkspace()
    {
        // Arrange - well-formed namespaceFilter parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""namespaceFilter"": ""App.Services""
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_NamespaceFilterNonString_ReturnsParseError()
    {
        // Arrange - a number is not a string; deserialization fails before workspace creation
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""namespaceFilter"": 42
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_AccessibilityFilter_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var accessibilityFilter = doc.RootElement.GetProperty("properties").GetProperty("accessibilityFilter");

        Assert.Equal("string", accessibilityFilter.GetProperty("type").GetString());
        Assert.Contains("private protected", accessibilityFilter.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("accessibilityFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_AccessibilityFilterString_ParsesAndReachesWorkspace()
    {
        // Arrange - well-formed accessibilityFilter parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""accessibilityFilter"": ""public""
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_AccessibilityFilterNonString_ReturnsParseError()
    {
        // Arrange - a number is not a string; deserialization fails before workspace creation
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""accessibilityFilter"": 42
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_KindFilter_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var kindFilter = doc.RootElement.GetProperty("properties").GetProperty("kindFilter");

        Assert.Equal("string", kindFilter.GetProperty("type").GetString());
        Assert.Contains("Record", kindFilter.GetProperty("enum").EnumerateArray().Select(e => e.GetString()));

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("kindFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_KindFilterString_ParsesAndReachesWorkspace()
    {
        // Arrange - well-formed kindFilter parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""kindFilter"": ""Record""
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_KindFilterNonString_ReturnsParseError()
    {
        // Arrange - a number is not a string; deserialization fails before workspace creation
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Shape.cs"",
            ""symbolName"": ""Shape"",
            ""kindFilter"": 1
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_NameFilter_IsOptionalString()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var nameFilter = doc.RootElement.GetProperty("properties").GetProperty("nameFilter");

        Assert.Equal("string", nameFilter.GetProperty("type").GetString());
        var description = nameFilter.GetProperty("description").GetString();
        Assert.Contains("case-insensitive", description);
        Assert.Contains("before maxResults", _tool.Description);

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("nameFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task ExecuteAsync_NameFilterString_ParsesAndReachesWorkspace()
    {
        // Arrange - well-formed nameFilter parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Controller.cs"",
            ""symbolName"": ""Controller"",
            ""nameFilter"": ""Admin""
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public async Task ExecuteAsync_NameFilterNonString_ReturnsParseError()
    {
        // Arrange - a number is not a string; deserialization fails before workspace creation
        var args = JsonDocument.Parse(@"{
            ""solutionPath"": ""C:/test/test.sln"",
            ""sourceFile"": ""C:/test/Lib/Controller.cs"",
            ""symbolName"": ""Controller"",
            ""nameFilter"": 1
        }").RootElement;

        // Act
        var result = await _tool.ExecuteAsync(args);

        // Assert
        Assert.True(result.IsError);
        Assert.DoesNotContain("Workspace creation should not have been attempted", result.Content.FirstOrDefault()?.Text ?? "");
    }

    [Fact]
    public void GetDefinition_AbstractFilter_IsOptionalBoolean()
    {
        var json = JsonSerializer.Serialize(_tool.InputSchema);
        var doc = JsonDocument.Parse(json);
        var properties = doc.RootElement.GetProperty("properties");
        var abstractFilter = properties.GetProperty("abstractFilter");

        Assert.Equal("boolean", abstractFilter.GetProperty("type").GetString());
        var description = abstractFilter.GetProperty("description").GetString()!;
        Assert.Contains("non-abstract", description);

        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.DoesNotContain("abstractFilter", required);
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task ExecuteAsync_AbstractFilterBoolean_ParsesAndReachesWorkspace(string value)
    {
        // Arrange - well-formed abstractFilter parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Lib/Shape.cs",
                "symbolName": "Shape",
                "abstractFilter": {{value}}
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
    public async Task ExecuteAsync_AbstractFilterNonBoolean_ReturnsInternalError(string value)
    {
        // Arrange - a non-boolean value fails deserialization before workspace creation
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Lib/Shape.cs",
                "symbolName": "Shape",
                "abstractFilter": {{value}}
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

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task ExecuteAsync_SummaryBoolean_ParsesAndReachesWorkspace(string value)
    {
        // Arrange - well-formed summary parses; the throwing provider proves parsing succeeded
        var args = JsonDocument.Parse($$"""
            {
                "solutionPath": "C:/test/test.sln",
                "sourceFile": "C:/test/Lib/Shape.cs",
                "symbolName": "Shape",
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
                "sourceFile": "C:/test/Lib/Shape.cs",
                "symbolName": "Shape",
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
