using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace RoslynMcp.Server.Tests;

/// <summary>
/// The global tools target net9.0. Without a roll-forward policy they refuse to start on a machine that has
/// .NET 10 or later but no .NET 9 runtime (#3708). LatestMajor lets them run on the newest installed runtime,
/// which also lets MSBuildLocator load MSBuild from the newest SDK.
/// </summary>
public class ToolRollForwardTests
{
    [Theory]
    [InlineData("RoslynMcp.Server")]
    [InlineData("RoslynMcp.Cli")]
    public void ToolProject_RollsForwardToLatestMajor(string project)
    {
        var csproj = Path.Combine(FindRepositoryRoot(), "src", project, project + ".csproj");
        var rollForward = XDocument.Load(csproj)
            .Descendants("RollForward")
            .Select(e => e.Value.Trim())
            .SingleOrDefault();

        Assert.Equal("LatestMajor", rollForward);
    }

    [Theory]
    [InlineData("RoslynMcp.Server")]
    [InlineData("RoslynMcp.Cli")]
    public void BuiltToolRuntimeConfig_RollsForwardToLatestMajor(string project)
    {
        // The referenced tool is built before the tests, in the same configuration and target framework folder.
        var baseDirectory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = baseDirectory.Parent!.Name;
        var runtimeConfig = Path.Combine(
            FindRepositoryRoot(), "src", project, "bin", configuration, baseDirectory.Name, project + ".runtimeconfig.json");

        Assert.True(File.Exists(runtimeConfig), $"Built runtimeconfig not found: {runtimeConfig}");

        using var document = JsonDocument.Parse(File.ReadAllText(runtimeConfig));
        var options = document.RootElement.GetProperty("runtimeOptions");
        Assert.True(options.TryGetProperty("rollForward", out var rollForward), $"{runtimeConfig} has no rollForward setting");
        Assert.Equal("LatestMajor", rollForward.GetString());
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RoslynMcp.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (RoslynMcp.sln) not found above " + AppContext.BaseDirectory);
    }
}
