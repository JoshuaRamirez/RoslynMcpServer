using System.Text.Json;
using RoslynMcp.Core.Workspace;
using RoslynMcp.Server.Logging;
using RoslynMcp.Server.Tools;
using RoslynMcp.Server.Transport;

namespace RoslynMcp.Server;

/// <summary>
/// Manages MCP server lifecycle: initialize, handle requests, shutdown.
/// </summary>
public sealed class McpServerHost : IAsyncDisposable
{
    private readonly StdioTransport _transport;
    private readonly ToolRegistry _toolRegistry;
    private readonly SolutionSessionManager _sessionManager;
    private readonly JsonSerializerOptions _jsonOptions;

    /// <summary>
    /// Creates a new MCP server host.
    /// </summary>
    /// <param name="workspaceProvider">Workspace provider for refactoring operations.</param>
    public McpServerHost(IWorkspaceProvider workspaceProvider)
        : this(workspaceProvider, new StdioTransport())
    {
    }

    /// <summary>
    /// Creates a new MCP server host over a custom transport (for testing).
    /// </summary>
    /// <param name="workspaceProvider">Workspace provider for refactoring operations.</param>
    /// <param name="transport">Transport the message loop reads from and writes to.</param>
    public McpServerHost(IWorkspaceProvider workspaceProvider, StdioTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _toolRegistry = new ToolRegistry();
        _sessionManager = new SolutionSessionManager(workspaceProvider);

        ToolCatalog.RegisterAll(_toolRegistry, workspaceProvider, _sessionManager);

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
    }

    /// <summary>
    /// Runs the MCP server message loop.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        // Log startup
        FileLogger.Log("McpServerHost.RunAsync starting message loop...");
        await LogAsync("Roslyn MCP Server starting...");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var request = await _transport.ReadMessageAsync(cancellationToken);
                if (request == null)
                {
                    // Stream closed
                    FileLogger.Log("Transport stream closed, exiting message loop.");
                    break;
                }

                FileLogger.Log($"Received request: method={request.Method}, id={request.Id}");
                var response = await HandleRequestAsync(request, cancellationToken);

                // JSON-RPC notifications do not include an id and must not receive a response.
                if (request.Id != null)
                {
                    await _transport.WriteMessageAsync(response, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                FileLogger.Log("Operation cancelled, exiting message loop.");
                break;
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Failed to parse MCP message"))
            {
                // JSON parse error - send proper JSON-RPC error response
                // Per JSON-RPC spec, use error code -32700 for parse errors
                // ID is null because we couldn't parse the request to get an ID
                FileLogger.LogError("JSON parse error", ex);
                await LogAsync($"JSON parse error: {ex.Message}");
                var errorResponse = McpResponse.Failure(null, -32700, $"Parse error: {ex.InnerException?.Message ?? ex.Message}");
                await _transport.WriteMessageAsync(errorResponse, cancellationToken);
            }
            catch (Exception ex)
            {
                FileLogger.LogError("Error handling request", ex);
                await LogAsync($"Error handling request: {ex.Message}");
            }
        }

        FileLogger.Log("McpServerHost.RunAsync message loop ended.");
        await LogAsync("Roslyn MCP Server shutting down...");
    }

    private async Task<McpResponse> HandleRequestAsync(McpRequest request, CancellationToken cancellationToken)
    {
        return request.Method switch
        {
            "initialize" => HandleInitialize(request),
            "initialized" => HandleInitialized(request),
            "notifications/initialized" => HandleInitialized(request),
            "tools/list" => HandleToolsList(request),
            "tools/call" => await HandleToolCallAsync(request, cancellationToken),
            "shutdown" => HandleShutdown(request),
            // MCP base protocol: the receiver of a ping MUST answer promptly with an empty result.
            "ping" => McpResponse.Success(request.Id, new { }),
            _ => McpResponse.Failure(request.Id, -32601, $"Method not found: {request.Method}")
        };
    }

    private McpResponse HandleInitialize(McpRequest request)
    {
        return McpResponse.Success(request.Id, new
        {
            protocolVersion = "2024-11-05",
            capabilities = new
            {
                tools = new { }
            },
            serverInfo = new
            {
                name = "roslyn-mcp",
                version = typeof(McpServerHost).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"
            }
        });
    }

    private McpResponse HandleInitialized(McpRequest request)
    {
        // Notification, no response needed (but we return success for compatibility)
        return McpResponse.Success(request.Id, new { });
    }

    private McpResponse HandleToolsList(McpRequest request)
    {
        var tools = _toolRegistry.GetToolDefinitions();
        return McpResponse.Success(request.Id, new { tools });
    }

    private async Task<McpResponse> HandleToolCallAsync(McpRequest request, CancellationToken cancellationToken)
    {
        if (request.Params == null)
        {
            return McpResponse.Failure(request.Id, -32602, "Missing params");
        }

        ToolCallParams? callParams;
        try
        {
            callParams = JsonSerializer.Deserialize<ToolCallParams>(
                request.Params.Value.GetRawText(),
                _jsonOptions);
        }
        catch
        {
            return McpResponse.Failure(request.Id, -32602, "Invalid params");
        }

        if (callParams == null || string.IsNullOrEmpty(callParams.Name))
        {
            return McpResponse.Failure(request.Id, -32602, "Missing tool name");
        }

        var handler = _toolRegistry.GetHandler(callParams.Name);
        if (handler == null)
        {
            FileLogger.LogWarning($"Unknown tool requested: {callParams.Name}");
            return McpResponse.Failure(request.Id, -32602, $"Unknown tool: {callParams.Name}");
        }

        try
        {
            FileLogger.Log($"Executing tool: {callParams.Name}");
            var result = await handler.ExecuteAsync(callParams.Arguments, cancellationToken);
            FileLogger.Log($"Tool completed successfully: {callParams.Name}");
            var limited = ToolResultLimiter.Limit(result, callParams.Name);
            if (!ReferenceEquals(limited, result))
                FileLogger.LogWarning($"Tool result over {ToolResultLimiter.DefaultMaxTextChars} characters was truncated: {callParams.Name}");
            return McpResponse.Success(request.Id, limited);
        }
        catch (Exception ex)
        {
            FileLogger.LogError($"Tool execution failed: {callParams.Name}", ex);
            return McpResponse.Failure(request.Id, -32603, $"Tool execution failed: {ex.Message}");
        }
    }

    private McpResponse HandleShutdown(McpRequest request)
    {
        return McpResponse.Success(request.Id, new { });
    }

    private async Task LogAsync(string message)
    {
        // Use MCP logging notification
        await _transport.WriteNotificationAsync("notifications/message", new
        {
            level = "info",
            logger = "roslyn-mcp",
            data = message
        });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _sessionManager.Dispose();
        _transport.Dispose();
        await Task.CompletedTask;
    }
}
