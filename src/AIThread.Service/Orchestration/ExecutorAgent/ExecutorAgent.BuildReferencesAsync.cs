using System.Text;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorAgent
{
    private async Task<string> BuildReferencesAsync(ExecutorJob job, CancellationToken cancellationToken, bool expand)
    {
        var builder = new StringBuilder();
        var included = new HashSet<(string Path, int? First, int? Last, string? Note)>();
        foreach (var reference in job.Task.Context ?? [])
        {
            if (builder.Length >= MaxContextChars) break;
            // Read-only excerpts may come from outside the project root (e.g. a sibling project used as a model).
            if (!job.Scope.TryResolveForRead(reference.File, out var fullPath, out _) || !File.Exists(fullPath)) continue;

            if (!included.Add((fullPath, reference.StartLine, reference.EndLine, reference.Note))) continue;
            if (!expand && reference is { StartLine: int first, EndLine: int last } && (long)last - first < MaxContextLinesPerRef
                && job.Workflow?.ReuseFile(job.Scope, reference.File, first, last) is { } evidence
                && evidence.Length <= MaxContextChars - builder.Length)
            {
                if (!string.IsNullOrWhiteSpace(reference.Note)) builder.Append("Reference: ").AppendLine(reference.Note);
                builder.Append(evidence).Append('\n');
                ThreadBenchmark.Current?.ContextReused(evidence.Length);
                continue;
            }

            var state = await TextFileIo.ReadAsync(fullPath, cancellationToken);
            var lines = WorkspaceTools.SplitLines(secrets.RedactFile(fullPath, state.Content, job.Scope.Secrets.Keys));
            if (lines.Length == 0) continue;

            var start = Math.Clamp(reference.StartLine ?? 1, 1, lines.Length);
            var end = Math.Clamp(reference.EndLine ?? lines.Length, start, lines.Length);
            if (end - start + 1 > MaxContextLinesPerRef) end = start + MaxContextLinesPerRef - 1;
            if (expand)
            {
                // Stay within planner-authorized files, including their normal per-reference and total limits.
                var spare = MaxContextLinesPerRef - (end - start + 1);
                start = Math.Max(1, start - Math.Min(ExcerptMargin, spare / 2));
                end = Math.Min(lines.Length, Math.Min(start + MaxContextLinesPerRef - 1, end + ExcerptMargin));
            }

            builder.Append($"### {job.Scope.ToDisplay(fullPath)} (lines {start}-{end})");
            if (!string.IsNullOrWhiteSpace(reference.Note)) builder.Append($" — {reference.Note}");
            builder.Append($"\n```{LanguageOf(fullPath)}\n");
            for (var i = start; i <= end; i++) builder.Append(lines[i - 1]).Append('\n');
            builder.Append("```\n");
        }

        return builder.Length <= MaxContextChars ? builder.ToString() : builder.ToString()[..MaxContextChars] + "\n... (references truncated)\n";
    }
}
