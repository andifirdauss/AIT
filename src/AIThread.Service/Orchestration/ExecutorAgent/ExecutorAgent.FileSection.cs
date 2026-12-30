using System.Text;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorAgent
{
    // Secrets in the file are shown as placeholders.
    private string FileSection(PlanTask task, TextFileState file, WorkspaceScope scope, RecoveryContext context, bool direct)
    {
        var language = LanguageOf(task.File);
        if (!file.Exists)
            return $"## Current content of {task.File}\n(the file does not exist yet — create it with one block whose SEARCH section is empty)\n";

        var content = secrets.RedactFile(task.File, file.Content, scope.Secrets.Keys);
        var lines = WorkspaceTools.SplitLines(content);
        var fullMax = Math.Max(1, options.Value.ExecutorFullFileMaxLines);
        var margin = ExcerptMargin;
        if (context == RecoveryContext.Compact)
        {
            fullMax = Math.Min(fullMax, 80);
            margin = 8;
        }
        else if (context == RecoveryContext.Expanded)
        {
            fullMax += 2 * ExcerptMargin;
            margin *= 2;
        }
        if (lines.Length <= fullMax || direct && context != RecoveryContext.Compact && content.Length <= DirectEdit.MaxSourceBytes)
            return $"## Current content of {task.File}\n```{language}\n{content.TrimEnd('\n')}\n```\n";

        // Large file: show the planner's focus ranges with a margin, marking what is hidden.
        var ranges = (task.Focus ?? [])
            .Where(r => r.StartLine > 0 && r.StartLine <= lines.Length && r.EndLine >= r.StartLine)
            .Select(r => (Start: Math.Max(1, r.StartLine - margin), End: (int)Math.Min(lines.Length, (long)r.EndLine + margin)))
            .OrderBy(r => r.Start)
            .ToList();
        if (ranges.Count == 0) ranges.Add((1, fullMax));

        var merged = new List<(int Start, int End)>();
        foreach (var range in ranges)
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End + 1)
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
            else
                merged.Add(range);
        }

        var builder = new StringBuilder();
        builder.Append($"## Current content of {task.File} (excerpts — the file has {lines.Length} lines)\n");
        builder.Append("Only the excerpts below are shown. Copy SEARCH text from them; never include the \"lines ... not shown\" markers.\n");
        builder.Append($"```{language}\n");
        var cursor = 1;
        foreach (var (start, end) in merged)
        {
            if (start > cursor) builder.Append($"... (lines {cursor}-{start - 1} not shown) ...\n");
            for (var i = start; i <= end; i++) builder.Append(lines[i - 1]).Append('\n');
            cursor = end + 1;
        }
        if (cursor <= lines.Length) builder.Append($"... (lines {cursor}-{lines.Length} not shown) ...\n");
        builder.Append("```\n");
        return builder.ToString();
    }
}
