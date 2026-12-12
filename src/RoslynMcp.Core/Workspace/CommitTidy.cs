using RoslynMcp.Contracts.Models;
using RoslynMcp.Core.Refactoring;
using RoslynMcp.Core.Refactoring.Format;
using RoslynMcp.Core.Refactoring.Organize;

namespace RoslynMcp.Core.Workspace;

/// <summary>
/// Using and format hygiene applied to the C# files an edit commits. While a scope from <see cref="Begin"/> is
/// active on the current async flow, every successful <see cref="WorkspaceContext.CommitChangesAsync"/> adds
/// missing usings, removes unused usings, sorts usings and formats each modified or created <c>.cs</c> file,
/// in the same workspace context (no second solution load).
/// </summary>
public sealed class CommitTidy
{
    private static readonly AsyncLocal<CommitTidy?> s_current = new();

    private readonly List<string> _filesTidied = [];
    private readonly List<string> _warnings = [];
    private bool _running;

    private CommitTidy()
    {
    }

    /// <summary>
    /// The tidy scope active on the current async flow, or null.
    /// </summary>
    public static CommitTidy? Current => s_current.Value;

    /// <summary>
    /// Files whose text the tidy pass changed.
    /// </summary>
    public IReadOnlyList<string> FilesTidied => _filesTidied;

    /// <summary>
    /// Steps that could not run on a file (the edit itself still stands).
    /// </summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// Using directives the tidy pass added.
    /// </summary>
    public int UsingsAdded { get; private set; }

    /// <summary>
    /// Using directives the tidy pass removed.
    /// </summary>
    public int UsingsRemoved { get; private set; }

    /// <summary>
    /// Starts a tidy scope on the current async flow. Dispose the returned handle to end it.
    /// </summary>
    /// <param name="tidy">The scope, read after the edit for what the tidy pass did.</param>
    /// <returns>A handle that restores the previous scope when disposed.</returns>
    public static IDisposable Begin(out CommitTidy tidy)
    {
        var previous = s_current.Value;
        tidy = new CommitTidy();
        s_current.Value = tidy;
        return new Restore(previous);
    }

    /// <summary>
    /// Runs the tidy steps on the committed files. Re-entrant commits made by the steps themselves are not tidied again.
    /// </summary>
    internal async Task RunAsync(WorkspaceContext context, IEnumerable<string> files, CancellationToken cancellationToken)
    {
        if (_running)
        {
            return;
        }

        _running = true;
        try
        {
            foreach (var file in files.Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal))
            {
                if (context.GetDocumentByPath(file) is null)
                {
                    continue;
                }

                var changed = false;
                changed |= await StepAsync(file, "add usings", async () =>
                {
                    var r = await new AddMissingUsingsOperation(context).ExecuteAsync(new AddMissingUsingsParams { SourceFile = file }, cancellationToken);
                    UsingsAdded += r.UsingDirectivesAdded;
                    return r;
                });
                changed |= await StepAsync(file, "remove unused usings", async () =>
                {
                    var r = await new RemoveUnusedUsingsOperation(context).ExecuteAsync(new RemoveUnusedUsingsParams { SourceFile = file }, cancellationToken);
                    UsingsRemoved += r.UsingDirectivesRemoved;
                    return r;
                });
                changed |= await StepAsync(file, "sort usings", () =>
                    new SortUsingsOperation(context).ExecuteAsync(new SortUsingsParams { SourceFile = file }, cancellationToken));
                changed |= await StepAsync(file, "format", () =>
                    new FormatDocumentOperation(context).ExecuteAsync(new FormatDocumentParams { SourceFile = file }, cancellationToken));

                if (changed)
                {
                    _filesTidied.Add(file);
                }
            }
        }
        finally
        {
            _running = false;
        }
    }

    private async Task<bool> StepAsync(string file, string step, Func<Task<RefactoringResult>> run)
    {
        try
        {
            var result = await run();
            return result.Success && result.Changes is { FilesModified.Count: > 0 };
        }
        catch (RefactoringException ex)
        {
            _warnings.Add($"{step} skipped for {Path.GetFileName(file)}: {ex.Message}");
            return false;
        }
    }

    private sealed class Restore(CommitTidy? previous) : IDisposable
    {
        public void Dispose() => s_current.Value = previous;
    }
}
