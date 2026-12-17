using System.Text;
using System.Text.Json;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Tools;
using Xunit;

namespace RoslynMcp.Server.Tests.Tools;

/// <summary>
/// An edit tool run with <c>tidy: true</c> writes the file twice (the edit, then the tidy pass). Both writes keep the
/// file's original byte order mark: a file without a BOM gets none, and a file with one keeps it.
/// </summary>
public class TidyEncodingPreservationTests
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
        }
        """;

    [Fact]
    public async Task RenameWithTidy_FileWithoutBom_WritesNoBom()
    {
        var bytes = await RenameCountToTotalWithTidyAsync(withBom: false);

        Assert.False(StartsWithUtf8Bom(bytes), "rename_symbol with tidy added a UTF-8 BOM to a file that had none.");
        AssertEditedAndTidied(Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task RenameWithTidy_FileWithBom_KeepsBom()
    {
        var bytes = await RenameCountToTotalWithTidyAsync(withBom: true);

        Assert.True(StartsWithUtf8Bom(bytes), "rename_symbol with tidy dropped the file's UTF-8 BOM.");
        var body = bytes.AsSpan(3).ToArray();
        Assert.False(StartsWithUtf8Bom(body), "rename_symbol with tidy wrote a second BOM.");
        AssertEditedAndTidied(Encoding.UTF8.GetString(body));
    }

    private static void AssertEditedAndTidied(string text)
    {
        text = text.Replace("\r\n", "\n");
        // The tidy pass formats only the renamed lines; the usings the rename did not touch stay as they were.
        Assert.StartsWith("using System.Text;\nusing System.Collections.Generic;\nusing System;\n", text);
        Assert.Contains("public int Total() { return new List<int>().Count; }", text);
    }

    private static async Task<byte[]> RenameCountToTotalWithTidyAsync(bool withBom)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RoslynMcpTidyEncoding_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var projectPath = Path.Combine(directory, "TestApp.csproj");
            await File.WriteAllTextAsync(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net9.0</TargetFramework>
                    <OutputType>Library</OutputType>
                  </PropertyGroup>
                </Project>
                """);
            var file = Path.Combine(directory, "Widget.cs");
            var body = Encoding.UTF8.GetBytes(Source);
            await File.WriteAllBytesAsync(file, withBom ? [0xEF, 0xBB, 0xBF, .. body] : body);

            var tool = new TidyToolHandler(new RenameSymbolTool(new MSBuildWorkspaceProvider()));
            var args = JsonSerializer.SerializeToElement(new
            {
                solutionPath = projectPath,
                sourceFile = file,
                symbolName = "Count",
                newName = "Total",
                tidy = true
            });

            var result = await tool.ExecuteAsync(args);
            var json = result.Content[0].Text ?? string.Empty;
            Assert.False(result.IsError, json);
            Assert.True(JsonDocument.Parse(json).RootElement.TryGetProperty("tidy", out _), json);

            return await File.ReadAllBytesAsync(file);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private static bool StartsWithUtf8Bom(byte[] bytes) =>
        bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
}
