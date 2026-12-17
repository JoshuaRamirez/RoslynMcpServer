using System.Text.Json;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tests.TestHelpers;
using RoslynMcp.Server.Tools;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// The served tool list: which names it holds, which tools take <c>tidy</c>, and how large it is.
/// </summary>
public class ToolCatalogTests
{
    private static readonly string[] RemovedNames =
    [
        "add_missing_usings", "remove_unused_usings", "sort_usings", "find_callers", "inline_variable",
        "inline_method", "inline_constant", "make_static", "make_non_static", "add_braces", "remove_braces",
        "analyze_control_flow", "analyze_data_flow", "convert_anonymous_to_class", "convert_tuple_to_struct",
        "convert_foreach_linq", "convert_to_interpolated_string", "convert_to_pattern_matching", "invert_if",
        "implement_interface", "implement_abstract"
    ];

    private static readonly string[] NotTidied =
    [
        "diagnose", "find_references", "go_to_definition", "get_symbol_info", "find_implementations",
        "search_symbols", "get_type_hierarchy", "get_document_outline", "roslyn_query_symbols", "get_diagnostics",
        "get_code_metrics", "analyze_flow", "organize_usings", "format_document", "rename_file_to_match_type",
        "roslyn_transaction"
    ];

    private static ToolRegistry BuildRegistry()
    {
        var registry = new ToolRegistry();
        var provider = new ThrowingWorkspaceProvider();
        ToolCatalog.RegisterAll(registry, provider, new SolutionSessionManager(provider));
        return registry;
    }

    [Fact]
    public void RegisterAll_Serves55Tools_WithoutTheRemovedNames()
    {
        var names = BuildRegistry().GetToolNames();

        Assert.Equal(55, names.Count);
        foreach (var removed in RemovedNames)
        {
            Assert.DoesNotContain(removed, names);
        }

        foreach (var added in new[] { "organize_usings", "inline_symbol", "set_static", "edit_braces", "analyze_flow",
                     "convert_to_named_type", "convert_statement", "implement_members", "find_references" })
        {
            Assert.Contains(added, names);
        }
    }

    [Fact]
    public void RegisterAll_EditToolsTakeTidy_ReadAndHygieneToolsDoNot()
    {
        var registry = BuildRegistry();

        foreach (var definition in registry.GetToolDefinitions())
        {
            var properties = JsonSerializer.SerializeToElement(definition.InputSchema).GetProperty("properties");
            var hasTidy = properties.TryGetProperty("tidy", out _);
            Assert.True(hasTidy != NotTidied.Contains(definition.Name), $"{definition.Name}: tidy present = {hasTidy}");
        }
    }

    [Fact]
    public void RegisterAll_EverySchemaIsAnObjectWithProperties()
    {
        foreach (var definition in BuildRegistry().GetToolDefinitions())
        {
            var schema = JsonSerializer.SerializeToElement(definition.InputSchema);
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Object, schema.GetProperty("properties").ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(definition.Description), definition.Name);
        }
    }
}
