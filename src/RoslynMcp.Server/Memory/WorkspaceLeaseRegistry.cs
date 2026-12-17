using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace RoslynMcp.Server.Memory;

/// <summary>
/// Caps how many server processes on the machine hold a loaded workspace at once.
/// </summary>
/// <remarks>
/// Each server that holds a loaded workspace keeps a lease file <c>&lt;pid&gt;.lease</c> in a shared directory
/// (its process id, start time, solution and last-used time). A server about to load while the cap is already
/// reached writes an unload request <c>&lt;pid&gt;.unload</c> for the least recently used live holder; every
/// server looks for a request addressed to it on its idle timer and unloads. Leases of processes that have
/// exited (or whose process id now belongs to another process) are ignored and removed. The cap is advisory and
/// eventually consistent: a holder unloads on its next timer tick, and a holder used again after the request was
/// written keeps its workspace.
/// </remarks>
public sealed class WorkspaceLeaseRegistry
{
    private const string LeaseExtension = ".lease";
    private const string RequestExtension = ".unload";

    private readonly string _directory;
    private readonly int _maxLoadedServers;
    private readonly int _ownPid;
    private readonly DateTimeOffset _ownStart;
    private readonly Func<int, DateTimeOffset, bool> _isAlive;

    /// <summary>
    /// Creates a registry over <paramref name="directory"/>.
    /// </summary>
    /// <param name="directory">Shared lease directory; created when missing.</param>
    /// <param name="maxLoadedServers">Most servers that may hold a loaded workspace at once (at least 1).</param>
    /// <param name="ownPid">This process's id; defaults to <see cref="Environment.ProcessId"/>.</param>
    /// <param name="ownStart">This process's start time; defaults to the current process's start time.</param>
    /// <param name="isAlive">Tells whether a process id with a recorded start time is still that process; defaults to a process-table check.</param>
    public WorkspaceLeaseRegistry(
        string directory,
        int maxLoadedServers,
        int? ownPid = null,
        DateTimeOffset? ownStart = null,
        Func<int, DateTimeOffset, bool>? isAlive = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLoadedServers, 1);

        _directory = directory;
        _maxLoadedServers = maxLoadedServers;
        _ownPid = ownPid ?? Environment.ProcessId;
        _ownStart = ownStart ?? CurrentProcessStart();
        _isAlive = isAlive ?? IsSameProcessAlive;
    }

    /// <summary>The shared lease directory.</summary>
    public string Directory => _directory;

    /// <summary>
    /// Called before this server loads a workspace: asks the least recently used live holders to unload so that,
    /// counting this server, no more than the cap hold a workspace; then records this server's lease.
    /// </summary>
    /// <param name="solutionPath">Solution or project about to be loaded.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The process ids asked to unload.</returns>
    public IReadOnlyList<int> BeforeLoad(string solutionPath, DateTimeOffset now)
    {
        var asked = new List<int>();
        try
        {
            System.IO.Directory.CreateDirectory(_directory);
            var others = ReadLiveLeases().Where(l => l.Pid != _ownPid).OrderBy(l => l.LastUsedUtc).ToList();
            var excess = others.Count + 1 - _maxLoadedServers;
            foreach (var holder in others.Take(Math.Max(0, excess)))
            {
                File.WriteAllText(RequestPath(holder.Pid), now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                asked.Add(holder.Pid);
            }

            WriteOwnLease(solutionPath, now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cap is best effort: a lease directory we cannot use never stops a tool call.
        }

        return asked;
    }

    /// <summary>
    /// Records that this server used its workspace at <paramref name="now"/>.
    /// </summary>
    /// <param name="solutionPath">Solution or project last used.</param>
    /// <param name="now">Current time.</param>
    public void Touch(string solutionPath, DateTimeOffset now)
    {
        try
        {
            System.IO.Directory.CreateDirectory(_directory);
            WriteOwnLease(solutionPath, now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Takes (removes) an unload request addressed to this server.
    /// </summary>
    /// <param name="lastActivity">When this server last ran a tool call; a request written before that is stale and dropped.</param>
    /// <returns><c>true</c> when a current request was waiting; otherwise <c>false</c>.</returns>
    public bool TakeUnloadRequest(DateTimeOffset lastActivity)
    {
        var path = RequestPath(_ownPid);
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var text = File.ReadAllText(path).Trim();
            File.Delete(path);
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var requestedAt) &&
                requestedAt < lastActivity)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Removes this server's lease and any request addressed to it (called after it unloads and on shutdown).
    /// </summary>
    public void Release()
    {
        TryDelete(LeasePath(_ownPid));
        TryDelete(RequestPath(_ownPid));
    }

    /// <summary>
    /// Live leases in the directory, removing the files of processes that are gone.
    /// </summary>
    /// <returns>Each live holder's lease.</returns>
    public IReadOnlyList<WorkspaceLease> ReadLiveLeases()
    {
        var leases = new List<WorkspaceLease>();
        if (!System.IO.Directory.Exists(_directory))
        {
            return leases;
        }

        foreach (var file in System.IO.Directory.EnumerateFiles(_directory, "*" + LeaseExtension))
        {
            WorkspaceLease? lease;
            try
            {
                lease = JsonSerializer.Deserialize<WorkspaceLease>(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                continue;
            }

            if (lease is null)
            {
                continue;
            }

            if (lease.Pid != _ownPid && !_isAlive(lease.Pid, lease.StartedUtc))
            {
                TryDelete(file);
                TryDelete(RequestPath(lease.Pid));
                continue;
            }

            leases.Add(lease);
        }

        return leases;
    }

    private void WriteOwnLease(string solutionPath, DateTimeOffset now)
    {
        var lease = new WorkspaceLease(_ownPid, _ownStart, solutionPath, now);
        var path = LeasePath(_ownPid);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(lease));
        File.Move(temp, path, overwrite: true);
    }

    private string LeasePath(int pid) => Path.Combine(_directory, pid.ToString(CultureInfo.InvariantCulture) + LeaseExtension);

    private string RequestPath(int pid) => Path.Combine(_directory, pid.ToString(CultureInfo.InvariantCulture) + RequestExtension);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static DateTimeOffset CurrentProcessStart()
    {
        using var process = Process.GetCurrentProcess();
        return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
    }

    private static bool IsSameProcessAlive(int pid, DateTimeOffset startedUtc)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return false;
            }

            var start = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
            return (start - startedUtc).Duration() < TimeSpan.FromSeconds(2);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// One server's claim to a loaded workspace.
/// </summary>
/// <param name="Pid">Process id of the holder.</param>
/// <param name="StartedUtc">Start time of the holder process, to tell a reused process id from the holder.</param>
/// <param name="Solution">Solution or project the holder last used.</param>
/// <param name="LastUsedUtc">When the holder last ran a tool call.</param>
public sealed record WorkspaceLease(int Pid, DateTimeOffset StartedUtc, string Solution, DateTimeOffset LastUsedUtc);
