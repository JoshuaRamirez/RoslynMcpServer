using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

public sealed class RoslynQuerySymbolsSummaryTests : IDisposable
{
    private const string Source = """
        namespace App;

        public struct MatchStructA { }
        public struct MatchStructB { }

        public interface MatchInterface { }

        public class Container
        {
            public void MatchM1() { }
            public void MatchM2() { }
            public void MatchM3() { }
            public int MatchF1;
            public int MatchF2;
            public int MatchP => 0;
            internal void MatchMInternal() { }
            public void Unrelated() { }
        }

        public class MatchClass { }
        """;

    private readonly AdhocWorkspace _workspace = CreateWorkspace();
    private readonly SolutionSessionManager _sessions = new();

    public RoslynQuerySymbolsSummaryTests()
    {
        _sessions.RegisterInMemorySession("/virtual/App.sln", _workspace.CurrentSolution);
    }

    public void Dispose()
    {
        _sessions.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public void Schema_SummaryIsOptionalBooleanDefaultFalse()
    {
        var tool = new RoslynQuerySymbolsTool(new ThrowingWorkspaceProvider());
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(tool.InputSchema));
        var summary = doc.RootElement.GetProperty("properties").GetProperty("summary");
        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Equal("boolean", summary.GetProperty("type").GetString());
        Assert.False(summary.GetProperty("default").GetBoolean());
        Assert.DoesNotContain("summary", required);
        Assert.Contains("summary returns per-kind symbol counts", tool.Description, StringComparison.Ordinal);
        Assert.Equal(200, doc.RootElement.GetProperty("properties").GetProperty("maxResults").GetProperty("default").GetInt32());
    }

    [Fact]
    public async Task Summary_CountsEveryMatchingSymbol_SortedWithOrdinalTies()
    {
        var result = await RunAsync(Args(All(), "true", 1));

        Assert.Empty(result.GetProperty("symbols").EnumerateArray());
        Assert.False(result.GetProperty("truncated").GetBoolean());
        Assert.Equal(11, result.GetProperty("totalCount").GetInt32());
        Assert.Equal(6, result.GetProperty("kindCount").GetInt32());
        Assert.Equal(
            new[] { "Method:4", "Field:2", "Struct:2", "Class:1", "Interface:1", "Property:1" },
            Kinds(result));
    }

    [Fact]
    public async Task Summary_AppliesPredicate()
    {
        var predicate = new JsonObject
        {
            ["nameMatches"] = "Match*",
            ["accessibilityIn"] = new JsonArray("Public"),
            ["symbolKindIn"] = new JsonArray("Method", "Struct", "Property")
        };

        var result = await RunAsync(Args(predicate, "true", 1));

        Assert.Equal(6, result.GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { "Method:3", "Struct:2", "Property:1" }, Kinds(result));
    }

    [Fact]
    public async Task Summary_NoMatches_ReturnsEmptyKinds()
    {
        var result = await RunAsync(Args(new JsonObject { ["nameMatches"] = "DoesNotExist*" }, "true", 1));

        Assert.Empty(result.GetProperty("symbols").EnumerateArray());
        Assert.Empty(result.GetProperty("kinds").EnumerateArray());
        Assert.Equal(0, result.GetProperty("kindCount").GetInt32());
        Assert.Equal(0, result.GetProperty("totalCount").GetInt32());
        Assert.False(result.GetProperty("truncated").GetBoolean());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task WithoutSummary_ReturnsRowsAndOmitsSummaryFields(string? summary)
    {
        var result = await RunAsync(Args(All(), summary, 2));

        Assert.Equal(2, result.GetProperty("symbols").GetArrayLength());
        Assert.Equal(11, result.GetProperty("totalCount").GetInt32());
        Assert.True(result.GetProperty("truncated").GetBoolean());
        Assert.False(result.TryGetProperty("kinds", out _));
        Assert.False(result.TryGetProperty("kindCount", out _));
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("[]")]
    [InlineData("{}")]
    public async Task NonBooleanSummary_ReturnsInternalError(string value)
    {
        var tool = new RoslynQuerySymbolsTool(new ThrowingWorkspaceProvider());
        var args = JsonNode.Parse(Args(All(), "true", 1).GetRawText())!.AsObject();
        args["summary"] = JsonNode.Parse(value);

        var result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(args));

        Assert.True(result.IsError);
        using var doc = JsonDocument.Parse(result.Content[0].Text!);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("INTERNAL_ERROR", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private static JsonObject All() => new() { ["nameMatches"] = "Match*" };

    private static JsonElement Args(JsonObject predicate, string? summary, int maxResults)
    {
        var args = new JsonObject
        {
            ["solutionPath"] = "/virtual/App.sln",
            ["predicate"] = predicate,
            ["maxResults"] = maxResults
        };
        if (summary is not null)
        {
            args["summary"] = bool.Parse(summary);
        }

        return JsonSerializer.SerializeToElement(args);
    }

    private async Task<JsonElement> RunAsync(JsonElement args)
    {
        var tool = new RoslynQuerySymbolsTool(_sessions);
        ToolResult result = await tool.ExecuteAsync(args);
        Assert.False(result.IsError, result.Content[0].Text);
        using var doc = JsonDocument.Parse(result.Content[0].Text!);
        return doc.RootElement.Clone();
    }

    private static string[] Kinds(JsonElement result) =>
        result.GetProperty("kinds").EnumerateArray()
            .Select(k => k.GetProperty("kind").GetString() + ":" + k.GetProperty("count").GetInt32())
            .ToArray();

    private static AdhocWorkspace CreateWorkspace()
    {
        var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        workspace.AddProject(ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "App",
            "App",
            LanguageNames.CSharp,
            metadataReferences: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]));
        workspace.AddDocument(DocumentInfo.Create(
            DocumentId.CreateNewId(projectId),
            "Service.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(Source), VersionStamp.Create())),
            filePath: "/virtual/Service.cs"));
        return workspace;
    }
}
