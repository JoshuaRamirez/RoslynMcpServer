using System.Text.Json;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tools;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// The server-side <c>tidy</c> option on edit tools: after the edit, usings are added, removed and sorted and the
/// changed files formatted, in the same call.
/// </summary>
public class TidyToolHandlerTests
{
    private const string Source = """
        using System.Text;
        using System.Collections.Generic;
        using System;

        namespace Demo;

        public class Widget
        {
            public int   Count( ) { return new List<int>().Count; }
            public void Use() { Console.WriteLine(Count()); }
            public int   Other( )   { return  1; }
        }
        """;

    [Fact]
    public void InputSchema_AddsTidyPropertyDefaultingToTrue()
    {
        var tool = new TidyToolHandler(new RenameSymbolTool(new MSBuildWorkspaceProvider()));

        var schema = JsonSerializer.SerializeToElement(tool.InputSchema);
        var tidy = schema.GetProperty("properties").GetProperty("tidy");

        Assert.Equal("boolean", tidy.GetProperty("type").GetString());
        Assert.True(tidy.GetProperty("default").GetBoolean());
        Assert.Equal("rename_symbol", tool.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task Rename_WithTidyOnOrOmitted_ChangesOnlyTheRenamedLines(bool? tidy)
    {
        var (text, resultJson) = await RenameCountToTotalAsync(tidy);

        // The two renamed lines are formatted; the usings (unused and unsorted before the edit) and the
        // badly spaced Other line the rename did not touch stay byte for byte as they were.
        var expected = Source
            .Replace("public int   Count( ) { return new List<int>().Count; }", "public int Total() { return new List<int>().Count; }")
            .Replace("WriteLine(Count())", "WriteLine(Total())");
        Assert.Equal(expected, text, ignoreLineEndingDifferences: true);
        Assert.True(resultJson.TryGetProperty("tidy", out var summary), resultJson.GetRawText());
        Assert.Equal(0, summary.GetProperty("usingsRemoved").GetInt32());
    }

    [Fact]
    public async Task Rename_WithTidyOff_LeavesUsingsAndFormattingUnchanged()
    {
        var (text, resultJson) = await RenameCountToTotalAsync(false);

        Assert.Equal(Source.Replace("Count( )", "Total( )").Replace("WriteLine(Count())", "WriteLine(Total())"), text, ignoreLineEndingDifferences: true);
        Assert.False(resultJson.TryGetProperty("tidy", out _));
    }

    [Fact]
    public async Task Rename_WithPreview_DoesNotTidyOrWrite()
    {
        var directory = CreateProject(out var projectPath, out var file);
        try
        {
            var tool = new TidyToolHandler(new RenameSymbolTool(new MSBuildWorkspaceProvider()));
            var args = JsonSerializer.SerializeToElement(new
            {
                solutionPath = projectPath,
                sourceFile = file,
                symbolName = "Count",
                newName = "Total",
                preview = true
            });

            var result = await tool.ExecuteAsync(args);

            Assert.False(result.IsError, result.Content[0].Text);
            Assert.Equal(Source, Normalize(await File.ReadAllTextAsync(file)), ignoreLineEndingDifferences: true);
        }
        finally
        {
            TryDelete(directory);
        }
    }

    [Fact]
    public async Task ExecuteAsync_NonBooleanTidy_IsRejected()
    {
        var tool = new TidyToolHandler(new RenameSymbolTool(new MSBuildWorkspaceProvider()));
        var args = JsonSerializer.SerializeToElement(new { solutionPath = "/nope.sln", symbolName = "A", newName = "B", tidy = "yes" });

        var result = await tool.ExecuteAsync(args);

        Assert.True(result.IsError);
        Assert.Contains("tidy must be a boolean", result.Content[0].Text);
    }

    private static async Task<(string Text, JsonElement Result)> RenameCountToTotalAsync(bool? tidy)
    {
        var directory = CreateProject(out var projectPath, out var file);
        try
        {
            var tool = new TidyToolHandler(new RenameSymbolTool(new MSBuildWorkspaceProvider()));
            var args = tidy is null
                ? JsonSerializer.SerializeToElement(new { solutionPath = projectPath, sourceFile = file, symbolName = "Count", newName = "Total" })
                : JsonSerializer.SerializeToElement(new { solutionPath = projectPath, sourceFile = file, symbolName = "Count", newName = "Total", tidy = tidy.Value });

            var result = await tool.ExecuteAsync(args);
            var json = result.Content[0].Text ?? string.Empty;
            Assert.False(result.IsError, json);

            return (Normalize(await File.ReadAllTextAsync(file)), JsonDocument.Parse(json).RootElement.Clone());
        }
        finally
        {
            TryDelete(directory);
        }
    }

    private static string CreateProject(out string projectPath, out string file)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpTidy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        projectPath = Path.Combine(directory, "TestApp.csproj");
        File.WriteAllText(projectPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net9.0</TargetFramework>
                <OutputType>Library</OutputType>
              </PropertyGroup>
            </Project>
            """);
        file = Path.Combine(directory, "Widget.cs");
        File.WriteAllText(file, Source);
        return directory;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n");

    private static void TryDelete(string directory)
    {
        try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }
}
