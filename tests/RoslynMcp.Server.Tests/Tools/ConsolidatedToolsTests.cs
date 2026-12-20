using System.Text.Json;
using System.Text.Json.Nodes;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// The mode parameters of the consolidated tools: each mode value routes to its backend, a missing or unknown mode
/// and an argument refused for the mode are errors, find_references defaults to references, and renamed arguments
/// reach the backend under the backend's own names. Also workspace-backed checks of find_references in callers mode
/// and of organize_usings.
/// </summary>
public class ConsolidatedToolsTests
{
    private static ModeToolHandler Create(string tool, IWorkspaceProvider provider) => tool switch
    {
        "find_references" => ConsolidatedTools.FindReferences(provider),
        "inline_symbol" => ConsolidatedTools.InlineSymbol(provider),
        "set_static" => ConsolidatedTools.SetStatic(provider),
        "edit_braces" => ConsolidatedTools.EditBraces(provider),
        "analyze_flow" => ConsolidatedTools.AnalyzeFlow(provider),
        "convert_to_named_type" => ConsolidatedTools.ConvertToNamedType(provider),
        "convert_statement" => ConsolidatedTools.ConvertStatement(provider),
        "implement_members" => ConsolidatedTools.ImplementMembers(provider),
        _ => throw new ArgumentOutOfRangeException(nameof(tool), tool, null)
    };

    #region Routing

    [Theory]
    [InlineData("find_references", "references", typeof(FindReferencesTool))]
    [InlineData("find_references", "callers", typeof(FindCallersTool))]
    [InlineData("inline_symbol", "variable", typeof(InlineVariableTool))]
    [InlineData("inline_symbol", "method", typeof(InlineMethodTool))]
    [InlineData("inline_symbol", "constant", typeof(InlineConstantTool))]
    [InlineData("set_static", "true", typeof(MakeStaticTool))]
    [InlineData("set_static", "false", typeof(MakeNonStaticTool))]
    [InlineData("edit_braces", "add", typeof(AddBracesTool))]
    [InlineData("edit_braces", "remove", typeof(RemoveBracesTool))]
    [InlineData("analyze_flow", "control", typeof(AnalyzeControlFlowTool))]
    [InlineData("analyze_flow", "data", typeof(AnalyzeDataFlowTool))]
    [InlineData("convert_to_named_type", "anonymous", typeof(ConvertAnonymousToClassTool))]
    [InlineData("convert_to_named_type", "tuple", typeof(ConvertTupleToStructTool))]
    [InlineData("convert_statement", "foreach_to_linq", typeof(ConvertForeachLinqTool))]
    [InlineData("convert_statement", "interpolated_string", typeof(ConvertToInterpolatedStringTool))]
    [InlineData("convert_statement", "pattern_matching", typeof(ConvertToPatternMatchingTool))]
    [InlineData("convert_statement", "invert_if", typeof(InvertIfTool))]
    [InlineData("implement_members", "interface", typeof(ImplementInterfaceTool))]
    [InlineData("implement_members", "abstract", typeof(ImplementAbstractTool))]
    public void GetBackend_EachMode_RoutesToItsBackend(string tool, string mode, Type backend)
    {
        var handler = Create(tool, new ThrowingWorkspaceProvider());

        Assert.Equal(tool, handler.Name);
        Assert.IsType(backend, handler.GetBackend(mode));
        Assert.Contains(mode, handler.Modes);
    }

    [Theory]
    [InlineData("find_references", "mode", 2)]
    [InlineData("inline_symbol", "kind", 3)]
    [InlineData("set_static", "isStatic", 2)]
    [InlineData("edit_braces", "action", 2)]
    [InlineData("analyze_flow", "kind", 2)]
    [InlineData("convert_to_named_type", "from", 2)]
    [InlineData("convert_statement", "kind", 4)]
    [InlineData("implement_members", "kind", 2)]
    public void Schema_HasTheModeProperty_AndOnlyTheListedModes(string tool, string modeProperty, int modeCount)
    {
        var handler = Create(tool, new ThrowingWorkspaceProvider());
        var schema = JsonSerializer.SerializeToElement(handler.InputSchema);

        Assert.True(schema.GetProperty("properties").TryGetProperty(modeProperty, out _));
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(modeCount, handler.Modes.Count);
        Assert.Null(handler.GetBackend("no_such_mode"));
    }

    [Theory]
    [InlineData("inline_symbol", "kind")]
    [InlineData("set_static", "isStatic")]
    [InlineData("edit_braces", "action")]
    [InlineData("analyze_flow", "kind")]
    [InlineData("convert_to_named_type", "from")]
    [InlineData("convert_statement", "kind")]
    [InlineData("implement_members", "kind")]
    public void Schema_RequiresTheMode_WhenThereIsNoDefault(string tool, string modeProperty)
    {
        var schema = JsonSerializer.SerializeToElement(Create(tool, new ThrowingWorkspaceProvider()).InputSchema);
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.Contains("solutionPath", required);
        Assert.Contains(modeProperty, required);
    }

    [Fact]
    public void FindReferences_Schema_DoesNotRequireMode()
    {
        var schema = JsonSerializer.SerializeToElement(ConsolidatedTools.FindReferences(new ThrowingWorkspaceProvider()).InputSchema);
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();

        Assert.DoesNotContain("mode", required);
    }

    #endregion

    #region Missing, unknown and refused modes

    [Theory]
    [InlineData("inline_symbol", "kind")]
    [InlineData("set_static", "isStatic")]
    [InlineData("edit_braces", "action")]
    [InlineData("analyze_flow", "kind")]
    [InlineData("convert_to_named_type", "from")]
    [InlineData("convert_statement", "kind")]
    [InlineData("implement_members", "kind")]
    public async Task ExecuteAsync_MissingRequiredMode_IsAnErrorNamingTheAcceptedValues(string tool, string modeProperty)
    {
        var handler = Create(tool, new ThrowingWorkspaceProvider());

        var result = await handler.ExecuteAsync(Args(new { solutionPath = "C:/test/test.sln" }));

        Assert.True(result.IsError);
        var text = Text(result);
        Assert.Contains($"{modeProperty} must be one of: ", text);
        foreach (var mode in handler.Modes)
        {
            Assert.Contains(mode, text);
        }
    }

    [Theory]
    [InlineData("find_references", "mode")]
    [InlineData("inline_symbol", "kind")]
    [InlineData("set_static", "isStatic")]
    [InlineData("edit_braces", "action")]
    [InlineData("analyze_flow", "kind")]
    [InlineData("convert_to_named_type", "from")]
    [InlineData("convert_statement", "kind")]
    [InlineData("implement_members", "kind")]
    public async Task ExecuteAsync_UnknownMode_IsAnErrorNamingTheAcceptedValues(string tool, string modeProperty)
    {
        var handler = Create(tool, new ThrowingWorkspaceProvider());
        var args = new JsonObject { ["solutionPath"] = "C:/test/test.sln", [modeProperty] = "no_such_mode" };

        var result = await handler.ExecuteAsync(JsonSerializer.SerializeToElement(args));

        Assert.True(result.IsError);
        var text = Text(result);
        Assert.Contains($"{modeProperty} must be one of: ", text);
        Assert.Contains("INVALID_PARAMETER", text);
        foreach (var mode in handler.Modes)
        {
            Assert.Contains(mode, text);
        }
    }

    [Fact]
    public async Task ExecuteAsync_SetStatic_NonBooleanMode_IsAnError()
    {
        var handler = ConsolidatedTools.SetStatic(new ThrowingWorkspaceProvider());

        var result = await handler.ExecuteAsync(Args(new { solutionPath = "C:/test/test.sln", isStatic = 1 }));

        Assert.True(result.IsError);
        Assert.Contains("isStatic must be one of: true, false.", Text(result));
    }

    [Theory]
    [InlineData("find_references", "mode", "callers", "includeDeclaration")]
    [InlineData("inline_symbol", "kind", "variable", "typeName")]
    [InlineData("inline_symbol", "kind", "variable", "callSiteLocation")]
    [InlineData("inline_symbol", "kind", "variable", "removeDeclaration")]
    [InlineData("inline_symbol", "kind", "method", "typeName")]
    [InlineData("inline_symbol", "kind", "constant", "callSiteLocation")]
    [InlineData("convert_statement", "kind", "interpolated_string", "preferQuerySyntax")]
    [InlineData("convert_statement", "kind", "pattern_matching", "preferQuerySyntax")]
    [InlineData("convert_statement", "kind", "invert_if", "preferQuerySyntax")]
    [InlineData("implement_members", "kind", "abstract", "interfaceName")]
    [InlineData("implement_members", "kind", "abstract", "explicitImplementation")]
    public async Task ExecuteAsync_ArgumentRefusedForTheMode_IsAnError(string tool, string modeProperty, string mode, string argument)
    {
        var handler = Create(tool, new ThrowingWorkspaceProvider());
        var args = new JsonObject
        {
            ["solutionPath"] = "C:/test/test.sln",
            [modeProperty] = mode,
            [argument] = true
        };

        var result = await handler.ExecuteAsync(JsonSerializer.SerializeToElement(args));

        Assert.True(result.IsError);
        Assert.Contains($"{argument} does not apply when {modeProperty} is {mode}.", Text(result));
    }

    [Theory]
    [InlineData("find_references", "mode", "references", "includeDeclaration")]
    [InlineData("inline_symbol", "kind", "method", "removeDeclaration")]
    [InlineData("inline_symbol", "kind", "method", "callSiteLocation")]
    [InlineData("inline_symbol", "kind", "constant", "typeName")]
    [InlineData("inline_symbol", "kind", "constant", "removeDeclaration")]
    [InlineData("convert_statement", "kind", "foreach_to_linq", "preferQuerySyntax")]
    [InlineData("implement_members", "kind", "interface", "interfaceName")]
    [InlineData("implement_members", "kind", "interface", "explicitImplementation")]
    public async Task ExecuteAsync_ArgumentAllowedForTheMode_ReachesTheBackend(string tool, string modeProperty, string mode, string argument)
    {
        var handler = Create(tool, new ThrowingWorkspaceProvider());
        var args = new JsonObject
        {
            ["solutionPath"] = "C:/test/test.sln",
            [modeProperty] = mode,
            [argument] = argument switch
            {
                "callSiteLocation" => new JsonObject { ["file"] = "C:/test/Test.cs", ["line"] = 1, ["column"] = 1 },
                "typeName" or "interfaceName" => "Foo",
                _ => true
            }
        };

        var result = await handler.ExecuteAsync(JsonSerializer.SerializeToElement(args));

        // The backend ran: ThrowingWorkspaceProvider refuses the workspace it asks for.
        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", Text(result));
        Assert.DoesNotContain("does not apply", Text(result));
    }

    [Fact]
    public async Task ExecuteAsync_NullArguments_IsAnError()
    {
        var result = await ConsolidatedTools.InlineSymbol(new ThrowingWorkspaceProvider()).ExecuteAsync(null);

        Assert.True(result.IsError);
        Assert.Contains("Arguments required", Text(result));
    }

    #endregion

    #region Defaults and renames

    [Fact]
    public async Task FindReferences_WithoutMode_RunsReferences()
    {
        var handler = ConsolidatedTools.FindReferences(new ThrowingWorkspaceProvider());

        // includeDeclaration is refused in callers mode, so reaching the backend with it proves the references route.
        var result = await handler.ExecuteAsync(Args(new
        {
            solutionPath = "C:/test/test.sln",
            sourceFile = "C:/test/Test.cs",
            symbolName = "Foo",
            includeDeclaration = false
        }));

        Assert.True(result.IsError);
        Assert.Contains("Workspace creation should not have been attempted", Text(result));
        Assert.DoesNotContain("does not apply", Text(result));
        Assert.DoesNotContain("must be one of", Text(result));
    }

    [Fact]
    public async Task ModeToolHandler_RemovesTheMode_AndRenamesArguments_ForTheBackend()
    {
        var backend = new RecordingTool();
        var handler = new ModeToolHandler(
            "demo",
            "Demo tool.",
            new { type = "object" },
            "kind",
            null,
            new Dictionary<string, ModeRoute>
            {
                ["one"] = new(backend, Renames: new Dictionary<string, string> { ["name"] = "variableName" })
            });

        var result = await handler.ExecuteAsync(Args(new { solutionPath = "C:/test/test.sln", kind = "ONE", name = "x", line = 3 }));

        Assert.False(result.IsError, Text(result));
        var received = backend.Received!.Value;
        Assert.False(received.TryGetProperty("kind", out _));
        Assert.False(received.TryGetProperty("name", out _));
        Assert.Equal("x", received.GetProperty("variableName").GetString());
        Assert.Equal(3, received.GetProperty("line").GetInt32());
        Assert.Equal("C:/test/test.sln", received.GetProperty("solutionPath").GetString());
    }

    [Fact]
    public async Task InlineSymbol_Variable_NameReachesTheBackendAsVariableName()
    {
        const string source = """
            namespace Demo;

            public class Calc
            {
                public int Run()
                {
                    var seed = 41;
                    return seed + 1;
                }
            }
            """;

        await WithProjectAsync(new Dictionary<string, string> { ["Calc.cs"] = source }, async (projectPath, directory) =>
        {
            var sourceFile = Path.Combine(directory, "Calc.cs");
            var tool = ConsolidatedTools.InlineSymbol(new MSBuildWorkspaceProvider());

            var withoutName = await tool.ExecuteAsync(Args(new { solutionPath = projectPath, kind = "variable", sourceFile, line = 7, preview = true }));
            Assert.True(withoutName.IsError, Text(withoutName));
            Assert.Contains("name is required.", Text(withoutName));
            Assert.DoesNotContain("variableName", Text(withoutName));

            var withName = await tool.ExecuteAsync(Args(new { solutionPath = projectPath, kind = "variable", sourceFile, name = "seed", line = 7 }));
            Assert.False(withName.IsError, Text(withName));

            var after = await File.ReadAllTextAsync(sourceFile);
            Assert.DoesNotContain("var seed", after);
            Assert.Contains("41 + 1", after);
        });
    }

    [Fact]
    public async Task InlineSymbol_Constant_RemoveDeclarationReachesTheBackendAsRemoveConstant()
    {
        const string source = """
            namespace Demo;

            public class Limits
            {
                public const int Max = 5;

                public int Twice() => Max * 2;
            }
            """;

        await WithProjectAsync(new Dictionary<string, string> { ["Limits.cs"] = source }, async (projectPath, directory) =>
        {
            var sourceFile = Path.Combine(directory, "Limits.cs");
            var tool = ConsolidatedTools.InlineSymbol(new MSBuildWorkspaceProvider());

            var result = await tool.ExecuteAsync(Args(new
            {
                solutionPath = projectPath,
                kind = "constant",
                sourceFile,
                name = "Max",
                removeDeclaration = false
            }));
            Assert.False(result.IsError, Text(result));

            var after = await File.ReadAllTextAsync(sourceFile);
            Assert.Contains("public const int Max = 5;", after);
            Assert.Contains("5 * 2", after);
        });
    }

    #endregion

    #region Workspace-backed: find_references callers mode, organize_usings

    [Fact]
    public async Task FindReferences_CallersMode_ReferenceFileLimitsCallersToThatFile()
    {
        var files = new Dictionary<string, string>
        {
            ["Target.cs"] = """
                namespace Demo;

                public static class Target
                {
                    public static int Ping() => 1;
                }
                """,
            ["First.cs"] = """
                namespace Demo;

                public class First
                {
                    public int CallFromFirst() => Target.Ping();
                }
                """,
            ["Second.cs"] = """
                namespace Demo;

                public class Second
                {
                    public int CallFromSecond() => Target.Ping();
                }
                """
        };

        await WithProjectAsync(files, async (projectPath, directory) =>
        {
            var tool = ConsolidatedTools.FindReferences(new MSBuildWorkspaceProvider());
            var sourceFile = Path.Combine(directory, "Target.cs");

            var all = await tool.ExecuteAsync(Args(new { solutionPath = projectPath, sourceFile, symbolName = "Ping", mode = "callers" }));
            Assert.False(all.IsError, Text(all));
            var allNames = CallerNames(Text(all));
            Assert.Contains("CallFromFirst", allNames);
            Assert.Contains("CallFromSecond", allNames);

            var limited = await tool.ExecuteAsync(Args(new
            {
                solutionPath = projectPath,
                sourceFile,
                symbolName = "Ping",
                mode = "callers",
                referenceFile = Path.Combine(directory, "Second.cs")
            }));
            Assert.False(limited.IsError, Text(limited));
            var limitedNames = CallerNames(Text(limited));
            Assert.Equal(["CallFromSecond"], limitedNames);

            var summary = await tool.ExecuteAsync(Args(new
            {
                solutionPath = projectPath,
                sourceFile,
                symbolName = "Ping",
                mode = "callers",
                summary = true
            }));
            Assert.False(summary.IsError, Text(summary));
            var data = JsonDocument.Parse(Text(summary)).RootElement.GetProperty("data");
            Assert.Equal(0, data.GetProperty("callers").GetArrayLength());
            Assert.Equal(2, data.GetProperty("totalCount").GetInt32());
            Assert.Equal(2, data.GetProperty("fileCount").GetInt32());
            Assert.Equal(2, data.GetProperty("files").GetArrayLength());
            Assert.False(data.GetProperty("truncated").GetBoolean());
        });
    }

    private const string MessyUsings = """
        using System.Linq;
        using System.IO;
        using System.Collections.Generic;

        namespace Demo;

        public class Widget
        {
            public List<int> Items { get; } = new();

            public StringBuilder Text { get; } = new();
        }
        """;

    [Fact]
    public async Task OrganizeUsings_AddsMissing_RemovesUnused_AndSorts()
    {
        await WithProjectAsync(new Dictionary<string, string> { ["Widget.cs"] = MessyUsings }, async (projectPath, directory) =>
        {
            var sourceFile = Path.Combine(directory, "Widget.cs");
            var tool = new OrganizeUsingsTool(new MSBuildWorkspaceProvider());

            var result = await tool.ExecuteAsync(Args(new { solutionPath = projectPath, sourceFile }));
            Assert.False(result.IsError, Text(result));

            var after = await File.ReadAllTextAsync(sourceFile);
            Assert.Contains("using System.Text;", after);
            Assert.DoesNotContain("using System.Linq;", after);
            Assert.DoesNotContain("using System.IO;", after);
            Assert.Contains("using System.Collections.Generic;", after);
            Assert.True(
                after.IndexOf("using System.Collections.Generic;", StringComparison.Ordinal)
                < after.IndexOf("using System.Text;", StringComparison.Ordinal),
                after);
        });
    }

    [Fact]
    public async Task OrganizeUsings_AllStepsOff_IsAnError_AndLeavesTheFileUnchanged()
    {
        await WithProjectAsync(new Dictionary<string, string> { ["Widget.cs"] = MessyUsings }, async (projectPath, directory) =>
        {
            var sourceFile = Path.Combine(directory, "Widget.cs");
            var tool = new OrganizeUsingsTool(new MSBuildWorkspaceProvider());

            var result = await tool.ExecuteAsync(Args(new
            {
                solutionPath = projectPath,
                sourceFile,
                add = false,
                removeUnused = false,
                sort = false
            }));

            Assert.True(result.IsError);
            Assert.Contains("Enable at least one of add, removeUnused, sort.", Text(result));
            Assert.Equal(MessyUsings, await File.ReadAllTextAsync(sourceFile));
        });
    }

    #endregion

    #region Helpers

    private static JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

    private static string Text(ToolResult result) => result.Content.FirstOrDefault()?.Text ?? string.Empty;

    private static List<string> CallerNames(string json)
    {
        var callers = JsonDocument.Parse(json).RootElement.GetProperty("data").GetProperty("callers");
        return callers.EnumerateArray().Select(c => c.GetProperty("callerName").GetString()!).ToList();
    }

    private static async Task WithProjectAsync(
        IReadOnlyDictionary<string, string> files,
        Func<string, string, Task> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpConsolidatedTools_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                </Project>
                """);
            foreach (var (name, content) in files)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, name), content);
            }

            await test(projectPath, directory);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private sealed class RecordingTool : IToolHandler
    {
        public JsonElement? Received { get; private set; }

        public string Name => "recording";

        public string Description => "Records its arguments.";

        public object InputSchema => new { type = "object" };

        public Task<ToolResult> ExecuteAsync(JsonElement? arguments, CancellationToken cancellationToken = default)
        {
            Received = arguments?.Clone();
            return Task.FromResult(ToolResult.Success("{\"success\":true}"));
        }
    }

    #endregion
}
