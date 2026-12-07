using RoslynMcp.Core.Workspace;
using RoslynMcp.Server;
using RoslynMcp.Server.Logging;

if (args.Length > 0 && (args[0] is "--version" or "-v"))
{
    var version = typeof(McpServerHost).Assembly.GetName().Version;
    Console.WriteLine(version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "0.19.1");
    return;
}

// Stdout carries JSON-RPC frames only. The transport writes them through its own raw stdout stream
// (Console.OpenStandardOutput), so point Console.Out at stderr: any stray Console.Write from MSBuild,
// Roslyn, an analyzer or a source generator loaded into this process then lands on stderr instead of
// corrupting the protocol stream.
Console.SetOut(Console.Error);

// Log startup
FileLogger.Log($"RoslynMcp Server starting. Log file: {FileLogger.LogFilePath}");
FileLogger.Log($"Process ID: {Environment.ProcessId}");
FileLogger.Log($"Working directory: {Environment.CurrentDirectory}");
FileLogger.Log($".NET Version: {Environment.Version}");

// Wire up logging callbacks for MSBuildWorkspaceProvider
MSBuildWorkspaceProvider.LogCallback = FileLogger.Log;
MSBuildWorkspaceProvider.LogErrorCallback = FileLogger.LogError;

// Create cancellation token for graceful shutdown
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    FileLogger.Log("Received cancel signal, initiating graceful shutdown...");
    cts.Cancel();
};

// Create workspace provider
FileLogger.Log("Creating MSBuildWorkspaceProvider...");
var workspaceProvider = new MSBuildWorkspaceProvider();
FileLogger.Log("MSBuildWorkspaceProvider created successfully.");

// Create and run server
FileLogger.Log("Creating McpServerHost...");
await using var server = new McpServerHost(workspaceProvider);
FileLogger.Log("McpServerHost created, starting message loop...");

try
{
    await server.RunAsync(cts.Token);
    FileLogger.Log("Server message loop ended normally.");
}
catch (Exception ex)
{
    FileLogger.LogError("Server message loop failed with exception", ex);
    throw;
}
finally
{
    FileLogger.Log("RoslynMcp Server shutting down.");
}
