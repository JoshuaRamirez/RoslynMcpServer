using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Cli;
using RoslynMcp.Contracts.Predicates;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Cli.Tests;

public sealed class QuerySymbolsSummaryTests : IDisposable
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
    private readonly ToolEntry _tool = ToolRegistry.BuildDefault().GetTool("query-symbols")!;

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void Help_ShowsSummaryFlag()
    {
        var help = HelpGenerator.GenerateToolHelp(_tool);

        Assert.Contains("summary (optional boolean, --summary", _tool.Description, StringComparison.Ordinal);
        Assert.Contains("kindCount", _tool.Description, StringComparison.Ordinal);
        var optionalIdx = help.IndexOf("OPTIONAL:", StringComparison.Ordinal);
        Assert.True(optionalIdx >= 0, "OPTIONAL section should exist");
        Assert.Contains("--summary", help[optionalIdx..]);
        Assert.Null(ArgsToJsonConverter.FindOptionMissingValue(["summary"], typeof(QuerySymbolsRequest)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SummaryFlag_IsBoundFromCommandLine(bool bare)
    {
        string[] argv = bare
            ? ["/tmp/App.sln", "query-symbols", "--max-results", "1", "--summary"]
            : ["/tmp/App.sln", "query-symbols", "--max-results", "1", "--summary", "true"];
        var parsed = CliArgs.Parse(argv);
        Assert.Null(ArgsToJsonConverter.FindOptionMissingValue(parsed.ValuelessOptions, _tool.ParamsType));
        var json = JsonNode.Parse(ArgsToJsonConverter.Convert(parsed.Options, _tool.ParamsType))!.AsObject();
        Assert.True(json["summary"]!.GetValue<bool>());
        json["predicate"] = new JsonObject { ["nameMatches"] = "Match*" };

        var result = await ExecuteAsync(json.ToJsonString());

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
        var result = await ExecuteAsync(
            "{\"predicate\":{\"nameMatches\":\"Match*\",\"accessibilityIn\":[\"Public\"],\"symbolKindIn\":[\"Method\",\"Struct\",\"Property\"]},\"maxResults\":1,\"summary\":true}");

        Assert.Equal(6, result.GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { "Method:3", "Struct:2", "Property:1" }, Kinds(result));
    }

    [Fact]
    public async Task Summary_NoMatches_ReturnsEmptyKinds()
    {
        var result = await ExecuteAsync("{\"predicate\":{\"nameMatches\":\"DoesNotExist*\"},\"summary\":true}");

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
        string[] argv = summary is null
            ? ["/tmp/App.sln", "query-symbols", "--max-results", "2"]
            : ["/tmp/App.sln", "query-symbols", "--max-results", "2", "--summary", summary];
        var parsed = CliArgs.Parse(argv);
        var json = JsonNode.Parse(ArgsToJsonConverter.Convert(parsed.Options, _tool.ParamsType))!.AsObject();
        json["predicate"] = new JsonObject { ["nameMatches"] = "Match*" };

        var result = await ExecuteAsync(json.ToJsonString());

        Assert.Equal(2, result.GetProperty("symbols").GetArrayLength());
        Assert.Equal(11, result.GetProperty("totalCount").GetInt32());
        Assert.True(result.GetProperty("truncated").GetBoolean());
        Assert.False(result.TryGetProperty("kinds", out _));
        Assert.False(result.TryGetProperty("kindCount", out _));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    public async Task NonBooleanSummary_IsRejected(string value)
    {
        var parsed = CliArgs.Parse(["/tmp/App.sln", "query-symbols", "--summary", value]);
        var json = JsonNode.Parse(ArgsToJsonConverter.Convert(parsed.Options, _tool.ParamsType))!.AsObject();
        json["predicate"] = new JsonObject();

        await Assert.ThrowsAnyAsync<JsonException>(async () =>
            await _tool.Execute(CreateContext(), json.ToJsonString(), CancellationToken.None));
    }

    private WorkspaceContext CreateContext()
    {
        // WorkspaceContext is internal-only to construct; the query needs just its solution.
        var context = (WorkspaceContext)RuntimeHelpers.GetUninitializedObject(typeof(WorkspaceContext));
        typeof(WorkspaceContext).GetField("_solution", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(context, _workspace.CurrentSolution);
        return context;
    }

    private async Task<JsonElement> ExecuteAsync(string json)
    {
        var result = await _tool.Execute(CreateContext(), json, CancellationToken.None);
        using var doc = JsonDocument.Parse(OutputFormatter.FormatJson(result));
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
