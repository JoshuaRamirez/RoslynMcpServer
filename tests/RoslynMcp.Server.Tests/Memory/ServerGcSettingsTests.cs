using System.Xml.Linq;
using Xunit;

namespace RoslynMcp.Server.Tests.Memory;

/// <summary>
/// The server runs with workstation, non-concurrent garbage collection and conserve-memory set, so an idle server
/// keeps a small heap on a many-core machine.
/// </summary>
public sealed class ServerGcSettingsTests
{
    private static XDocument ServerProject()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RoslynMcp.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return XDocument.Load(Path.Combine(dir!.FullName, "src", "RoslynMcp.Server", "RoslynMcp.Server.csproj"));
    }

    private static string? Property(XDocument project, string name) =>
        project.Descendants(name).Select(e => e.Value.Trim()).LastOrDefault();

    [Fact]
    public void ServerProject_UsesWorkstationNonConcurrentGc()
    {
        var project = ServerProject();

        Assert.Equal("false", Property(project, "ServerGarbageCollection"));
        Assert.Equal("false", Property(project, "ConcurrentGarbageCollection"));
    }

    [Fact]
    public void ServerProject_SetsConserveMemory()
    {
        var project = ServerProject();

        var option = project.Descendants("RuntimeHostConfigurationOption")
            .SingleOrDefault(e => (string?)e.Attribute("Include") == "System.GC.ConserveMemory");

        Assert.NotNull(option);
        Assert.Equal("7", (string?)option!.Attribute("Value"));
    }
}
