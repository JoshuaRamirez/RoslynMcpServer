namespace RoslynMcp.Server.Memory;

/// <summary>
/// Settings for giving idle memory back to the operating system: how long the server waits with no tool call
/// before it unloads its workspaces, and how many servers on the machine may hold a loaded workspace at once.
/// </summary>
/// <param name="IdleTimeout">Idle time after which loaded workspaces are unloaded; <see cref="TimeSpan.Zero"/> turns the idle unload off.</param>
/// <param name="MaxLoadedServers">Most servers on the machine that may hold a loaded workspace at once; 0 turns the cap off.</param>
/// <param name="LeaseDirectory">Directory holding the per-process lease and unload-request files; null turns the cap off.</param>
public sealed record MemoryReclaimOptions(TimeSpan IdleTimeout, int MaxLoadedServers, string? LeaseDirectory)
{
    /// <summary>Environment variable holding the idle minutes before unloading (default 5; 0 turns it off).</summary>
    public const string IdleMinutesVariable = "ROSLYN_MCP_IDLE_UNLOAD_MINUTES";

    /// <summary>Environment variable holding the most servers that may hold a loaded workspace at once (default 6; 0 turns it off).</summary>
    public const string MaxLoadedServersVariable = "ROSLYN_MCP_MAX_LOADED_SERVERS";

    /// <summary>Environment variable overriding the lease directory.</summary>
    public const string LeaseDirectoryVariable = "ROSLYN_MCP_LEASE_DIR";

    /// <summary>Default idle time before loaded workspaces are unloaded.</summary>
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Default most servers that may hold a loaded workspace at once.</summary>
    public const int DefaultMaxLoadedServers = 6;

    /// <summary>Options with the idle unload and the machine-wide cap both off.</summary>
    public static MemoryReclaimOptions Disabled { get; } = new(TimeSpan.Zero, 0, null);

    /// <summary>
    /// Reads the options from the environment variables, using the defaults for anything unset or unreadable.
    /// </summary>
    /// <param name="getVariable">Variable reader; defaults to <see cref="Environment.GetEnvironmentVariable(string)"/>.</param>
    /// <returns>The options to run with.</returns>
    public static MemoryReclaimOptions FromEnvironment(Func<string, string?>? getVariable = null)
    {
        getVariable ??= Environment.GetEnvironmentVariable;
        var idle = ParseIdleTimeout(getVariable(IdleMinutesVariable));
        var cap = ParseMaxLoadedServers(getVariable(MaxLoadedServersVariable));
        var directory = getVariable(LeaseDirectoryVariable);
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = DefaultLeaseDirectory();
        }

        return new MemoryReclaimOptions(idle, cap, cap > 0 ? directory : null);
    }

    /// <summary>
    /// Parses an idle-minutes value; unset or unreadable gives the default, 0 or less turns the idle unload off.
    /// </summary>
    /// <param name="value">Minutes as text, fractions allowed.</param>
    /// <returns>The idle timeout.</returns>
    public static TimeSpan ParseIdleTimeout(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !double.TryParse(value.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var minutes) ||
            double.IsNaN(minutes) || double.IsInfinity(minutes))
        {
            return DefaultIdleTimeout;
        }

        return minutes <= 0 ? TimeSpan.Zero : TimeSpan.FromMinutes(minutes);
    }

    /// <summary>
    /// Parses a cap value; unset or unreadable gives the default, 0 or less turns the cap off.
    /// </summary>
    /// <param name="value">Whole number as text.</param>
    /// <returns>The cap.</returns>
    public static int ParseMaxLoadedServers(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !int.TryParse(value.Trim(), out var cap))
        {
            return DefaultMaxLoadedServers;
        }

        return Math.Max(0, cap);
    }

    /// <summary>
    /// The default lease directory: <c>$XDG_STATE_HOME/roslyn-mcp/leases</c>, else <c>~/.local/state/roslyn-mcp/leases</c>
    /// (on Windows, under the local application data folder).
    /// </summary>
    /// <returns>Absolute directory path.</returns>
    public static string DefaultLeaseDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "roslyn-mcp", "leases");
        }

        var stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrWhiteSpace(stateHome))
        {
            stateHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        }

        return Path.Combine(stateHome, "roslyn-mcp", "leases");
    }
}
