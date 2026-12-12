using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using RoslynMcp.Core.Refactoring.Organize;
using RoslynMcp.Core.Refactoring.Organize.Utilities;

namespace RoslynMcp.Core.Workspace;

/// <summary>
/// Using and format hygiene applied to the C# files an edit commits, limited to what the edit itself changed.
/// While a scope from <see cref="Begin"/> is active on the current async flow, every successful
/// <see cref="WorkspaceContext.CommitChangesAsync"/> compares each modified or created <c>.cs</c> file with the
/// text it had before the edit, then:
/// <list type="bullet">
/// <item>adds the usings the edited file needs and lacks;</item>
/// <item>removes only the usings the edit made unused (one that was already unused before is left alone);</item>
/// <item>sorts the usings only when it added or removed one and the block was already sorted before the edit;</item>
/// <item>formats only the lines the edit changed, and keeps no formatting change outside them.</item>
/// </list>
/// A created file has no before, so all of it counts as changed. All in the same workspace context (no second
/// solution load).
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
    /// Runs the tidy steps on the committed files. Re-entrant commits made by the tidy itself are not tidied again.
    /// </summary>
    /// <param name="context">The workspace, already holding the edit.</param>
    /// <param name="before">The solution as it was before the edit's commit.</param>
    /// <param name="files">The files the edit wrote.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    internal async Task RunAsync(WorkspaceContext context, Solution before, IEnumerable<string> files, CancellationToken cancellationToken)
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
                if (context.GetDocumentByPath(file) is not { } edited)
                {
                    continue;
                }

                try
                {
                    var original = edited.Id is { } id ? before.GetDocument(id) : null;
                    var tidied = await TidyAsync(edited, original, cancellationToken);
                    var editedText = await edited.GetTextAsync(cancellationToken);
                    var tidiedText = await tidied.GetTextAsync(cancellationToken);
                    if (editedText.ContentEquals(tidiedText))
                    {
                        continue;
                    }

                    var commit = await context.CommitChangesAsync(tidied.Project.Solution, cancellationToken);
                    if (commit.Success)
                    {
                        _filesTidied.Add(file);
                    }
                    else
                    {
                        _warnings.Add($"tidy not written for {Path.GetFileName(file)}: {commit.Error}");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _warnings.Add($"tidy skipped for {Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }
        finally
        {
            _running = false;
        }
    }

    private async Task<Document> TidyAsync(Document edited, Document? original, CancellationToken cancellationToken)
    {
        var document = await TidyUsingsAsync(edited, original, cancellationToken);
        return await FormatChangedLinesAsync(document, original, cancellationToken);
    }

    private async Task<Document> TidyUsingsAsync(Document document, Document? original, CancellationToken cancellationToken)
    {
        if (await document.GetSyntaxRootAsync(cancellationToken) is not CompilationUnitSyntax root
            || await document.GetSemanticModelAsync(cancellationToken) is not { } semanticModel)
        {
            return document;
        }

        var existing = root.Usings.Select(u => u.Name?.ToString() ?? "").ToHashSet(StringComparer.Ordinal);
        var toAdd = AddMissingUsingsOperation.FindNamespacesToAdd(root, semanticModel, cancellationToken)
            .Where(n => !existing.Contains(n))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var unusedBefore = original is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : (await RemoveUnusedUsingsOperation.FindUnusedUsingsAsync(original, cancellationToken))
                .Select(UsingKey)
                .ToHashSet(StringComparer.Ordinal);
        var toRemove = (await RemoveUnusedUsingsOperation.FindUnusedUsingsAsync(document, cancellationToken))
            .Where(u => !unusedBefore.Contains(UsingKey(u)))
            .Select(u => u.Span)
            .ToHashSet();

        if (toAdd.Count == 0 && toRemove.Count == 0)
        {
            return document;
        }

        var endOfLine = AddMissingUsingsOperation.DetectEndOfLine(root);
        var usings = root.Usings
            .Where(u => !toRemove.Contains(u.Span))
            .Concat(toAdd.Select(n => SyntaxFactory.UsingDirective(
                    SyntaxFactory.ParseName(n).WithLeadingTrivia(SyntaxFactory.Space))
                .WithTrailingTrivia(endOfLine)))
            .ToList();

        var originalRoot = original is null ? null : await original.GetSyntaxRootAsync(cancellationToken) as CompilationUnitSyntax;
        if (originalRoot is null || IsSorted(originalRoot.Usings))
        {
            usings = UsingDirectiveSorter.Sort(usings);
        }

        UsingsAdded += toAdd.Count;
        UsingsRemoved += toRemove.Count;
        return document.WithSyntaxRoot(root.WithUsings(SyntaxFactory.List(usings)));
    }

    private static async Task<Document> FormatChangedLinesAsync(Document document, Document? original, CancellationToken cancellationToken)
    {
        var text = await document.GetTextAsync(cancellationToken);
        var lines = original is null
            ? [new TextSpan(0, text.Length)]
            : ChangedLineSpans(text, await document.GetTextChangesAsync(original, cancellationToken));
        if (lines.Count == 0)
        {
            return document;
        }

        var formatted = await Formatter.FormatAsync(document, lines, cancellationToken: cancellationToken);
        var kept = (await formatted.GetTextChangesAsync(document, cancellationToken))
            .Where(c => lines.Any(l => l.Contains(c.Span)))
            .ToList();

        return kept.Count == 0 ? document : document.WithText(text.WithChanges(kept));
    }

    /// <summary>
    /// The whole lines of <paramref name="text"/> that the changes (given against the text before them) wrote,
    /// merged where they touch.
    /// </summary>
    internal static List<TextSpan> ChangedLineSpans(SourceText text, IEnumerable<TextChange> changes)
    {
        var spans = new List<TextSpan>();
        var delta = 0;
        foreach (var change in changes.OrderBy(c => c.Span.Start))
        {
            var newLength = change.NewText?.Length ?? 0;
            var start = change.Span.Start + delta;
            var end = start + newLength;
            delta += newLength - change.Span.Length;

            var first = text.Lines.GetLineFromPosition(start);
            var last = text.Lines.GetLineFromPosition(end > start ? end - 1 : end);
            var span = TextSpan.FromBounds(first.Start, last.End);

            if (spans.Count > 0 && spans[^1].End >= span.Start - 2)
            {
                spans[^1] = TextSpan.FromBounds(spans[^1].Start, Math.Max(spans[^1].End, span.End));
            }
            else
            {
                spans.Add(span);
            }
        }

        return spans;
    }

    private static bool IsSorted(SyntaxList<UsingDirectiveSyntax> usings) =>
        UsingDirectiveSorter.Sort(usings).Select(UsingKey).SequenceEqual(usings.Select(UsingKey), StringComparer.Ordinal);

    private static string UsingKey(UsingDirectiveSyntax directive) =>
        directive.WithoutTrivia().NormalizeWhitespace().ToFullString();

    private sealed class Restore(CommitTidy? previous) : IDisposable
    {
        public void Dispose() => s_current.Value = previous;
    }
}
