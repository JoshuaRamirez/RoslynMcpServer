using System.Runtime;

namespace RoslynMcp.Server.Memory;

/// <summary>
/// Gives a server's memory back to the operating system while it sits idle: after the idle timeout with no tool
/// call, or when another server asks through the <see cref="WorkspaceLeaseRegistry"/>, it unloads the loaded
/// workspaces and runs a compacting garbage collection. The process keeps running, and the next tool call loads
/// its solution again from the solution path that call carries.
/// </summary>
public sealed class IdleMemoryReclaimer : IDisposable
{
    private readonly object _gate = new();
    private readonly Action _unload;
    private readonly Action _compact;
    private readonly WorkspaceLeaseRegistry? _leases;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string>? _log;
    private Timer? _timer;
    private int _inFlight;
    private bool _holding;
    private string? _lastSolution;
    private DateTimeOffset _lastActivity;
    private bool _disposed;

    /// <summary>
    /// Creates a reclaimer.
    /// </summary>
    /// <param name="idleTimeout">Idle time before unloading; <see cref="TimeSpan.Zero"/> turns the idle unload off.</param>
    /// <param name="unload">Drops every loaded workspace and cache.</param>
    /// <param name="compact">Returns freed memory to the operating system; defaults to <see cref="CompactMemory"/>.</param>
    /// <param name="leases">Machine-wide cap on loaded servers; null turns the cap off.</param>
    /// <param name="clock">Time source; defaults to <see cref="DateTimeOffset.UtcNow"/>.</param>
    /// <param name="log">Optional log callback.</param>
    public IdleMemoryReclaimer(
        TimeSpan idleTimeout,
        Action unload,
        Action? compact = null,
        WorkspaceLeaseRegistry? leases = null,
        Func<DateTimeOffset>? clock = null,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(unload);
        IdleTimeout = idleTimeout < TimeSpan.Zero ? TimeSpan.Zero : idleTimeout;
        _unload = unload;
        _compact = compact ?? CompactMemory;
        _leases = leases;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _log = log;
        _lastActivity = _clock();
    }

    /// <summary>Idle time before unloading; <see cref="TimeSpan.Zero"/> means the idle unload is off.</summary>
    public TimeSpan IdleTimeout { get; }

    /// <summary>The machine-wide lease registry, when the cap is on.</summary>
    public WorkspaceLeaseRegistry? Leases => _leases;

    /// <summary>How many times memory has been reclaimed.</summary>
    public int ReclaimCount { get; private set; }

    /// <summary>Whether a tool call has used a workspace since the last reclaim.</summary>
    public bool IsHolding
    {
        get
        {
            lock (_gate)
            {
                return _holding;
            }
        }
    }

    /// <summary>
    /// Marks the start of a tool call. With a solution path, asks other holders to unload if the cap is reached.
    /// </summary>
    /// <param name="solutionPath">Solution or project the call works on, if any.</param>
    public void BeginCall(string? solutionPath)
    {
        lock (_gate)
        {
            _inFlight++;
            _lastActivity = _clock();
            if (!string.IsNullOrWhiteSpace(solutionPath) && _leases is not null)
            {
                var asked = _leases.BeforeLoad(solutionPath, _lastActivity);
                if (asked.Count > 0)
                {
                    _log?.Invoke($"Loaded-server cap reached; asked process(es) {string.Join(", ", asked)} to unload.");
                }
            }
        }
    }

    /// <summary>
    /// Marks the end of a tool call.
    /// </summary>
    /// <param name="solutionPath">Solution or project the call worked on, if any.</param>
    public void EndCall(string? solutionPath)
    {
        lock (_gate)
        {
            _inFlight = Math.Max(0, _inFlight - 1);
            _lastActivity = _clock();
            if (!string.IsNullOrWhiteSpace(solutionPath))
            {
                _holding = true;
                _lastSolution = solutionPath;
                _leases?.Touch(solutionPath, _lastActivity);
            }
        }
    }

    /// <summary>
    /// Checks once whether to reclaim: never during a tool call; otherwise when holding a workspace and either idle
    /// past the timeout or asked to unload by another server.
    /// </summary>
    /// <returns><c>true</c> when memory was reclaimed.</returns>
    public bool Tick()
    {
        lock (_gate)
        {
            if (_disposed || _inFlight > 0)
            {
                return false;
            }

            var requested = _leases?.TakeUnloadRequest(_lastActivity) ?? false;
            if (!_holding)
            {
                return false;
            }

            var idleFor = _clock() - _lastActivity;
            var idle = IdleTimeout > TimeSpan.Zero && idleFor >= IdleTimeout;
            if (!idle && !requested)
            {
                return false;
            }

            var reason = requested ? "another server asked (loaded-server cap)" : $"idle for {idleFor.TotalMinutes:F1} min";
            _log?.Invoke($"Unloading workspace(s) ({reason}); last solution: {_lastSolution}.");
            try
            {
                _unload();
            }
            finally
            {
                _holding = false;
                _leases?.Release();
                ReclaimCount++;
            }

            _compact();
            return true;
        }
    }

    /// <summary>
    /// Starts checking on a timer.
    /// </summary>
    /// <param name="period">How often to check.</param>
    public void Start(TimeSpan period)
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null)
            {
                return;
            }

            _timer = new Timer(_ => SafeTick(), null, period, period);
        }
    }

    /// <summary>
    /// The timer period for an idle timeout: a quarter of it, between 1 and 30 seconds.
    /// </summary>
    /// <param name="idleTimeout">Idle timeout.</param>
    /// <returns>Timer period.</returns>
    public static TimeSpan CheckPeriodFor(TimeSpan idleTimeout)
    {
        var max = TimeSpan.FromSeconds(30);
        if (idleTimeout <= TimeSpan.Zero)
        {
            return max;
        }

        var quarter = idleTimeout / 4;
        return quarter < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : quarter > max ? max : quarter;
    }

    /// <summary>
    /// Runs a blocking, compacting, aggressive collection of every generation including the large object heap,
    /// so the freed managed memory is decommitted and returned to the operating system.
    /// </summary>
    public static void CompactMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void SafeTick()
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Idle memory check failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _leases?.Release();
        }
    }
}
