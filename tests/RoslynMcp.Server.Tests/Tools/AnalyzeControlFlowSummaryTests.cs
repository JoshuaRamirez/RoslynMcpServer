using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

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
    private readonly Provider _provider;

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
        // The server tool disposes its context after each call; this read-only test context owns no MSBuild workspace.
        typeof(WorkspaceContext).GetField("_disposed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(_context, true);
        _provider = new Provider(_context);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Schema_SummaryIsOptionalBooleanDefaultFalse(bool consolidated)
    {
        var direct = new AnalyzeControlFlowTool(_provider);
        IToolHandler tool = consolidated ? ConsolidatedTools.AnalyzeFlow(_provider) : direct;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(tool.InputSchema));
        var summary = doc.RootElement.GetProperty("properties").GetProperty("summary");
        var required = doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Equal("boolean", summary.GetProperty("type").GetString());
        Assert.False(summary.GetProperty("default").GetBoolean());
        Assert.DoesNotContain("summary", required);
        Assert.Contains("summary returns per-kind exit and entry counts", tool.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"yes\"", false)]
    [InlineData("\"true\"", false)]
    [InlineData("1", false)]
    [InlineData("[]", false)]
    [InlineData("{}", false)]
    [InlineData("\"yes\"", true)]
    [InlineData("\"true\"", true)]
    [InlineData("1", true)]
    [InlineData("[]", true)]
    [InlineData("{}", true)]
    public async Task NonBooleanSummary_ReturnsInternalError(string value, bool consolidated)
    {
        var throwing = new ThrowingWorkspaceProvider();
        IToolHandler tool = consolidated
            ? new ModeArgs(ConsolidatedTools.AnalyzeFlow(throwing), "kind", "control")
            : new AnalyzeControlFlowTool(throwing);
        var args = Args(21, 29);
        args["summary"] = JsonNode.Parse(value);

        var result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(args));

        Assert.True(result.IsError);
        using var doc = JsonDocument.Parse(result.Content[0].Text!);
        Assert.False(doc.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("INTERNAL_ERROR", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Consolidated_DirectAndControlModeReturnSameSummary()
    {
        var args = Args(8, 13);
        args["summary"] = true;
        var direct = await new AnalyzeControlFlowTool(_provider).ExecuteAsync(JsonSerializer.SerializeToElement(args));
        Assert.False(direct.IsError, direct.Content[0].Text);
        using var doc = JsonDocument.Parse(direct.Content[0].Text!);
        Assert.Equal(
            (await RunAsync(8, 13, true)).GetRawText(),
            doc.RootElement.GetProperty("data").GetRawText());
    }

    [Fact]
    public async Task Consolidated_DataModeRejectsSummary()
    {
        var args = Args(21, 29);
        args["kind"] = "data";
        args["summary"] = true;
        var result = await ConsolidatedTools.AnalyzeFlow(new ThrowingWorkspaceProvider())
            .ExecuteAsync(JsonSerializer.SerializeToElement(args));
        Assert.True(result.IsError);
        Assert.Contains("summary does not apply when kind is data", result.Content[0].Text!, StringComparison.Ordinal);
    }

    private async Task<JsonElement> RunAsync(int start, int end, bool? summary = null, int? startColumn = null, int? endColumn = null)
    {
        var args = Args(start, end, summary, startColumn, endColumn);
        IToolHandler tool = new ModeArgs(ConsolidatedTools.AnalyzeFlow(_provider), "kind", "control");
        var result = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(args));
        Assert.False(result.IsError, result.Content[0].Text);
        using var doc = JsonDocument.Parse(result.Content[0].Text!);
        return doc.RootElement.GetProperty("data").Clone();
    }

    private sealed class Provider(WorkspaceContext context) : IWorkspaceProvider
    {
        public Task<WorkspaceContext> CreateContextAsync(string projectOrSolutionPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(context);

        public EnvironmentDiagnostics CheckEnvironment() => throw new NotSupportedException();
    }

    private JsonObject Args(int start, int end, bool? summary = null, int? startColumn = null, int? endColumn = null)
    {
        var args = new JsonObject
        {
            ["solutionPath"] = "/virtual/App.sln",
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
