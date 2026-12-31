using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Predicates;
using RoslynMcp.Core.Query;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

public sealed class SymbolPredicateSummaryTests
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

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Theory]
    [InlineData(1)]
    [InlineData(200)]
    public async Task Summary_CountsEveryMatchingSymbol_SortedWithOrdinalTies(int maxResults)
    {
        using var workspace = CreateWorkspace();

        var result = await SymbolPredicateEvaluator.EvaluateAsync(
            workspace.CurrentSolution, SymbolPredicate.WithName("Match*"), maxResults, summary: true);

        Assert.True(result.Success);
        Assert.Empty(result.Symbols);
        Assert.False(result.Truncated);
        Assert.Equal(11, result.TotalCount);
        Assert.Equal(6, result.KindCount);
        Assert.Equal(
            new[] { ("Method", 4), ("Field", 2), ("Struct", 2), ("Class", 1), ("Interface", 1), ("Property", 1) },
            result.Kinds!.Select(k => (k.Kind, k.Count)).ToArray());
        Assert.Equal(result.TotalCount, result.Kinds!.Sum(k => k.Count));
    }

    [Fact]
    public async Task Summary_AppliesPredicate_AndUsesSameKindStringsAsRows()
    {
        using var workspace = CreateWorkspace();
        var predicate = SymbolPredicate.And(
            SymbolPredicate.WithName("Match*"),
            SymbolPredicate.WithAccessibilities("Public"),
            SymbolPredicate.WithKindNames("Method", "Struct", "Property"));

        var rows = await SymbolPredicateEvaluator.EvaluateAsync(workspace.CurrentSolution, predicate);
        var summary = await SymbolPredicateEvaluator.EvaluateAsync(
            workspace.CurrentSolution, predicate, maxResults: 1, summary: true);

        Assert.Equal(6, summary.TotalCount);
        Assert.Equal(rows.TotalCount, summary.TotalCount);
        Assert.Equal(
            new[] { ("Method", 3), ("Struct", 2), ("Property", 1) },
            summary.Kinds!.Select(k => (k.Kind, k.Count)).ToArray());
        Assert.Equal(
            rows.Symbols.Select(s => s.Kind).Distinct().OrderBy(k => k, StringComparer.Ordinal),
            summary.Kinds!.Select(k => k.Kind).OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Summary_NoMatches_ReturnsEmptyKinds()
    {
        using var workspace = CreateWorkspace();

        var result = await SymbolPredicateEvaluator.EvaluateAsync(
            workspace.CurrentSolution, SymbolPredicate.WithName("DoesNotExist*"), maxResults: 1, summary: true);

        Assert.True(result.Success);
        Assert.Empty(result.Symbols);
        Assert.Empty(result.Kinds!);
        Assert.Equal(0, result.KindCount);
        Assert.Equal(0, result.TotalCount);
        Assert.False(result.Truncated);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task WithoutSummary_ReturnsRowsAndOmitsSummaryFields(int mode)
    {
        using var workspace = CreateWorkspace();
        var predicate = SymbolPredicate.WithName("Match*");

        var result = mode < 0
            ? await SymbolPredicateEvaluator.EvaluateAsync(workspace.CurrentSolution, predicate, maxResults: 2)
            : await SymbolPredicateEvaluator.EvaluateAsync(workspace.CurrentSolution, predicate, maxResults: 2, summary: false);

        Assert.Equal(2, result.Symbols.Count);
        Assert.Equal(11, result.TotalCount);
        Assert.True(result.Truncated);
        Assert.Null(result.Kinds);
        Assert.Null(result.KindCount);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, JsonOptions));
        Assert.Equal(
            new[] { "success", "symbols", "totalCount", "truncated", "executionTimeMs", "error" },
            doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public async Task Summary_SerializesKindsAndKindCount()
    {
        using var workspace = CreateWorkspace();

        var result = await SymbolPredicateEvaluator.EvaluateAsync(
            workspace.CurrentSolution, SymbolPredicate.WithName("Match*"), maxResults: 1, summary: true);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result, JsonOptions));
        var first = doc.RootElement.GetProperty("kinds")[0];
        Assert.Equal("Method", first.GetProperty("kind").GetString());
        Assert.Equal(4, first.GetProperty("count").GetInt32());
        Assert.Equal(6, doc.RootElement.GetProperty("kindCount").GetInt32());
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Request_NonBooleanSummary_IsRejected(string value)
    {
        var json = "{\"predicate\":{},\"summary\":" + value + "}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<QuerySymbolsRequest>(json));
    }

    [Fact]
    public void Request_Defaults_AreUnchanged()
    {
        var request = JsonSerializer.Deserialize<QuerySymbolsRequest>("{\"predicate\":{}}")!;
        Assert.Null(request.Summary);
        Assert.Equal(200, request.MaxResults);
    }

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
