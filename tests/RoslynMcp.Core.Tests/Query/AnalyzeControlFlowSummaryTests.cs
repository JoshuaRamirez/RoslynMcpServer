using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Errors;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Query;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Workspace;
using Xunit;

namespace RoslynMcp.Core.Tests.Query;

public sealed class AnalyzeControlFlowSummaryTests : IDisposable
{
    private const string Source = """
class Sample
{
public void Outer(int x)
{
if (x == 100) goto First;
if (x == 101) goto Second;
goto Third;
First:
if (x == 11) return;
Second:
if (x == 12) return;
if (x == 13) goto First;
goto Third;
Third:
x++;
}
public void Flow(int x)
{
while (true)
{
if (x == 1) return;
if (x == 2) return;
if (x == 8) return;
if (x == 3) break;
if (x == 4) break;
if (x == 5) continue;
if (x == 6) continue;
if (x == 7) goto End;
x++;
}
End:
x++;
}
public void Columns(int x)
{
if (x == 1) return; if (x == 2) goto Done; return;
Done:
x = 2;
}
}
""";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] SummaryFields = ["exitKinds", "entryKinds", "returnCount", "exitCount", "entryCount"];

    private readonly string _path;
    private readonly AdhocWorkspace _workspace = new();
    private readonly WorkspaceContext _context;

    public AnalyzeControlFlowSummaryTests()
    {
        _path = Path.Combine(Path.GetTempPath(), "RoslynMcpControlFlowSummary_" + Guid.NewGuid().ToString("N") + ".cs");
        File.WriteAllText(_path, Source);

        var projectId = ProjectId.CreateNewId();
        _workspace.AddProject(ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "App",
            "App",
            LanguageNames.CSharp,
            metadataReferences: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]));
        _workspace.AddDocument(DocumentInfo.Create(
            DocumentId.CreateNewId(projectId),
            "Service.cs",
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(Source), VersionStamp.Create())),
            filePath: _path));

        _context = (WorkspaceContext)RuntimeHelpers.GetUninitializedObject(typeof(WorkspaceContext));
        typeof(WorkspaceContext).GetField("_solution", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_context, _workspace.CurrentSolution);
    }

    public void Dispose()
    {
        _workspace.Dispose();
        File.Delete(_path);
    }

    [Fact]
    public async Task Summary_CountsExitKinds_SortedWithOrdinalTies()
    {
        var plain = await RunAsync(21, 29);
        var result = await RunAsync(21, 29, true);

        AssertNoRows(result);
        Assert.Equal(new[] { "Return:3", "Break:2", "Continue:2", "Goto:1" }, Kinds(result, "exitKinds"));
        Assert.Empty(result.GetProperty("entryKinds").EnumerateArray());
        Assert.Equal(3, result.GetProperty("returnCount").GetInt32());
        Assert.Equal(8, result.GetProperty("exitCount").GetInt32());
        Assert.Equal(0, result.GetProperty("entryCount").GetInt32());
        AssertMatches(plain, result);
    }

    [Fact]
    public async Task Summary_CountsEntryKinds_AndBreaksExitTiesOrdinally()
    {
        var plain = await RunAsync(8, 13);
        var result = await RunAsync(8, 13, true);

        AssertNoRows(result);
        Assert.Equal(new[] { "Goto:2", "Return:2" }, Kinds(result, "exitKinds"));
        Assert.Equal(new[] { "Label:2" }, Kinds(result, "entryKinds"));
        Assert.Equal(2, result.GetProperty("returnCount").GetInt32());
        Assert.Equal(4, result.GetProperty("exitCount").GetInt32());
        Assert.Equal(2, result.GetProperty("entryCount").GetInt32());
        AssertMatches(plain, result);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Summary_HonorsRegionColumns(bool useStart, bool useEnd)
    {
        int? startColumn = useStart ? 21 : null;
        int? endColumn = useEnd ? 43 : null;
        var plain = await RunAsync(36, 36, null, startColumn, endColumn);
        var result = await RunAsync(36, 36, true, startColumn, endColumn);

        AssertNoRows(result);
        var returns = (useStart ? 0 : 1) + (useEnd ? 0 : 1);
        Assert.Equal(returns, result.GetProperty("returnCount").GetInt32());
        string[] expected = returns switch
        {
            0 => ["Goto:1"],
            1 => ["Goto:1", "Return:1"],
            _ => ["Return:2", "Goto:1"]
        };
        Assert.Equal(expected, Kinds(result, "exitKinds"));
        Assert.Equal(1 + returns, result.GetProperty("exitCount").GetInt32());
        Assert.Equal(useEnd, result.GetProperty("endPointReachable").GetBoolean());
        AssertMatches(plain, result);
    }

    [Fact]
    public async Task Summary_NoExitsOrEntries_ReturnsEmptyKindsAndZeroCounts()
    {
        var plain = await RunAsync(38, 38);
        var result = await RunAsync(38, 38, true);

        AssertNoRows(result);
        Assert.Empty(result.GetProperty("exitKinds").EnumerateArray());
        Assert.Empty(result.GetProperty("entryKinds").EnumerateArray());
        Assert.Equal(0, result.GetProperty("returnCount").GetInt32());
        Assert.Equal(0, result.GetProperty("exitCount").GetInt32());
        Assert.Equal(0, result.GetProperty("entryCount").GetInt32());
        AssertMatches(plain, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task WithoutSummary_ReturnsRowsAndOmitsSummaryFields(bool? summary)
    {
        var plain = await RunAsync(8, 13, summary);

        Assert.Equal(2, plain.GetProperty("returnStatements").GetArrayLength());
        Assert.Equal(4, plain.GetProperty("exitPoints").GetArrayLength());
        Assert.Equal(2, plain.GetProperty("entryPoints").GetArrayLength());
        Assert.Equal("return;", plain.GetProperty("returnStatements")[0].GetProperty("text").GetString());
        Assert.Equal(
            new[] { "startPointReachable", "endPointReachable", "returnStatements", "exitPoints", "entryPoints" },
            plain.EnumerateObject().Select(p => p.Name).ToArray());
        foreach (var field in SummaryFields)
            Assert.False(plain.TryGetProperty(field, out _), field);

        var omitted = await RunAsync(8, 13);
        Assert.Equal(JsonSerializer.Serialize(omitted), JsonSerializer.Serialize(plain));
    }

    private async Task<JsonElement> RunAsync(int start, int end, bool? summary = null, int? startColumn = null, int? endColumn = null)
    {
        var p = new AnalyzeControlFlowParams
        {
            SourceFile = _path,
            StartLine = start,
            EndLine = end,
            StartColumn = startColumn,
            EndColumn = endColumn,
            Summary = summary
        };
        if (summary is null)
        {
            p = new AnalyzeControlFlowParams
            {
                SourceFile = _path,
                StartLine = start,
                EndLine = end,
                StartColumn = startColumn,
                EndColumn = endColumn
            };
        }

        var result = await new AnalyzeControlFlowOperation(_context).ExecuteAsync(p);
        Assert.True(result.Success);
        return JsonSerializer.SerializeToElement(result.Data, JsonOptions);
    }

    [Theory]
    [InlineData("\"yes\"")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Params_NonBooleanSummary_IsRejected(string value)
    {
        var json = Args(21, 29);
        json["summary"] = JsonNode.Parse(value);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AnalyzeControlFlowParams>(json.ToJsonString(), JsonOptions));
    }

    [Fact]
    public async Task Summary_InvalidRegion_KeepsExistingError()
    {
        var operation = new AnalyzeControlFlowOperation(_context);
        var plain = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(
            new AnalyzeControlFlowParams { SourceFile = _path, StartLine = 0, EndLine = 1 }));
        var summary = await Assert.ThrowsAsync<RefactoringException>(() => operation.ExecuteAsync(
            new AnalyzeControlFlowParams { SourceFile = _path, StartLine = 0, EndLine = 1, Summary = true }));
        Assert.Equal(ErrorCodes.InvalidLineNumber, summary.ErrorCode);
        Assert.Equal(plain.ErrorCode, summary.ErrorCode);
        Assert.Equal(plain.Message, summary.Message);
    }

    private JsonObject Args(int start, int end, bool? summary = null, int? startColumn = null, int? endColumn = null)
    {
        var args = new JsonObject
        {
            ["sourceFile"] = _path,
            ["startLine"] = start,
            ["endLine"] = end
        };
        if (summary.HasValue)
            args["summary"] = summary.Value;
        if (startColumn.HasValue)
            args["startColumn"] = startColumn.Value;
        if (endColumn.HasValue)
            args["endColumn"] = endColumn.Value;
        return args;
    }

    private static void AssertNoRows(JsonElement result)
    {
        Assert.Empty(result.GetProperty("returnStatements").EnumerateArray());
        Assert.Empty(result.GetProperty("exitPoints").EnumerateArray());
        Assert.Empty(result.GetProperty("entryPoints").EnumerateArray());
        Assert.DoesNotContain("\"text\"", result.GetRawText(), StringComparison.Ordinal);
    }

    private static void AssertMatches(JsonElement plain, JsonElement summary)
    {
        Assert.Equal(plain.GetProperty("startPointReachable").GetBoolean(), summary.GetProperty("startPointReachable").GetBoolean());
        Assert.Equal(plain.GetProperty("endPointReachable").GetBoolean(), summary.GetProperty("endPointReachable").GetBoolean());
        Assert.Equal(plain.GetProperty("returnStatements").GetArrayLength(), summary.GetProperty("returnCount").GetInt32());
        Assert.Equal(plain.GetProperty("exitPoints").GetArrayLength(), summary.GetProperty("exitCount").GetInt32());
        Assert.Equal(plain.GetProperty("entryPoints").GetArrayLength(), summary.GetProperty("entryCount").GetInt32());
        Assert.Equal(summary.GetProperty("exitCount").GetInt32(),
            summary.GetProperty("exitKinds").EnumerateArray().Sum(k => k.GetProperty("count").GetInt32()));
        Assert.Equal(summary.GetProperty("entryCount").GetInt32(),
            summary.GetProperty("entryKinds").EnumerateArray().Sum(k => k.GetProperty("count").GetInt32()));

        foreach (var (rows, kinds) in new[] { ("exitPoints", "exitKinds"), ("entryPoints", "entryKinds") })
        {
            var actualRows = plain.GetProperty(rows).EnumerateArray()
                .GroupBy(r => r.GetProperty("kind").GetString()!)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var counts = summary.GetProperty(kinds).EnumerateArray()
                .ToDictionary(k => k.GetProperty("kind").GetString()!, k => k.GetProperty("count").GetInt32(), StringComparer.Ordinal);
            Assert.Equal(
                actualRows.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + ":" + k.Value),
                counts.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + ":" + k.Value));
        }
    }

    private static string[] Kinds(JsonElement result, string field) =>
        result.GetProperty(field).EnumerateArray()
            .Select(k =>
            {
                Assert.Equal(new[] { "kind", "count" }, k.EnumerateObject().Select(p => p.Name).ToArray());
                return k.GetProperty("kind").GetString() + ":" + k.GetProperty("count").GetInt32();
            })
            .ToArray();
}
