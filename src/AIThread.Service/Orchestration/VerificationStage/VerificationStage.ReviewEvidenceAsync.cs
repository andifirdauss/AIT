using System.Data.Common;
using System.Text;
using AIThread.Common.Enums;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class VerificationStage
{
    private async Task<string> ReviewEvidenceAsync(WorkspaceScope scope, ThreadRecorder recorder, IReadOnlyList<PlanTask> tasks,
        IReadOnlyList<TaskResult> results, CancellationToken cancellationToken)
    {
        const int maxChars = 24_000;
        const int maxFiles = 64;
        const string truncated = "\n(Additional file evidence omitted from this review.)\n";
        var changes = new StringBuilder("\n# Current net changes by file\n");
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var limited = false;
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var snapshots = db.ThreadFileSnapshots.AsNoTracking().Where(s => s.ThreadRunId == recorder.Thread.Id)
                .OrderByDescending(s => s.UpdatedAt).ThenBy(s => s.FilePath).Take(maxFiles + 1)
                .Select(s => new ReviewFileSnapshot(s.FilePath, s.Existed,
                    s.OriginalContent != null && s.OriginalContent.Length <= ReviewFileDiff.MaxFileBytes && s.OriginalHash != s.AfterHash
                        ? s.OriginalContent : null, s.OriginalHash, s.AfterHash, s.Removed));
            await foreach (var snapshot in snapshots.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                if (!seen.Add(snapshot.Path)) continue;
                if (seen.Count > maxFiles || !Add(snapshot.Path, await ReviewFileDiff.ReadAsync(snapshot, scope, secrets, cancellationToken)))
                {
                    limited = true;
                    break;
                }
            }
        }
        catch (DbException)
        {
            changes.Append("The journal could not provide all current file evidence.\n");
        }

        if (!limited)
        {
            var byId = tasks.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            foreach (var result in results)
            {
                if (result.Status != ThreadTaskStatus.Succeeded) continue;
                byId.TryGetValue(result.TaskKey, out var task);
                if (!AddMissing(result.File) || (task?.To is { } destination && !AddMissing(destination)))
                {
                    limited = true;
                    break;
                }
            }
        }
        if (limited) changes.Append(truncated);
        if (seen.Count == 0) changes.Append("(No journaled file changes.)\n");

        changes.Append(recorder.Workflow.EvidenceBrief(scope, tasks, recorder.Workflow.Path == WorkflowPath.Deep ? 8_000 : 4_000));
        // Later snapshots may have taught the guard a value that also occurs in an earlier file's excerpt.
        return secrets.Redact(changes.ToString());

        bool Add(string path, string diff)
        {
            var display = secrets.Redact(path).Replace('\r', ' ').Replace('\n', ' ');
            if (changes.Length + display.Length + diff.Length + truncated.Length + 7 > maxChars) return false;
            changes.Append("\n## ").Append(display).Append('\n').Append(diff);
            if (!diff.EndsWith('\n')) changes.Append('\n');
            return true;
        }

        bool AddMissing(string path)
        {
            if (!scope.TryNormalize(path, out var fullPath, out _)) return true;
            var display = scope.ToDisplay(fullPath);
            return !seen.Add(display) || (seen.Count <= maxFiles && Add(display, ReviewFileDiff.Unavailable + " (no journal snapshot)"));
        }
    }
}
