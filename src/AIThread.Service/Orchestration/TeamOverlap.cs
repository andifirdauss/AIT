using AIThread.Common.Enums;
using AIThread.Service.Approvals;
using AIThread.Service.Workspace;

namespace AIThread.Service.Orchestration;

// The consent only covers the named peer threads and files in this plan. A new collision needs a new answer.
internal sealed record TeamOverlap(string ProjectKey, IReadOnlyList<TeamConflict> Conflicts)
{
    public static ApprovalDecision? Parse(string? text) => text?.Trim().TrimEnd('.', ')').ToLowerInvariant() switch
    {
        "7" or "wait" or "wait for team" or "tunggu" or "tunggu tim" => ApprovalDecision.WaitForTeam,
        "8" or "independent" or "other tasks" or "bagian lain" or "kerjakan bagian lain dulu" => ApprovalDecision.Independent,
        "9" or "branch" or "branch baru" or "separate branch" => ApprovalDecision.SeparateBranch,
        "lanjut" or "continue" => ApprovalDecision.Once,
        _ => ApprovalReply.Parse(text)
    };

    public bool Covers(TeamConflict conflict) => Conflicts.Any(c => c.Other.ThreadId == conflict.Other.ThreadId
        && string.Equals(c.File, conflict.File, StringComparison.OrdinalIgnoreCase));

    // Skip both endpoints of a move/extract, and the transitive closure of dependent tasks.
    public static List<PlanTask> Independent(WorkspaceScope scope, IReadOnlyList<PlanTask> tasks, IReadOnlyList<TeamConflict> overlaps)
    {
        var paths = overlaps.Select(x => x.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Busy(string? path) => path is not null && scope.TryResolve(path, out var full, out _) && paths.Contains(scope.ToRelative(full));
        var blocked = tasks.Where(t => Busy(t.File) || Busy(t.To)).Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int before;
        do
        {
            before = blocked.Count;
            foreach (var task in tasks)
                if (task.DependsOn?.Any(blocked.Contains) == true || task.After?.Any(blocked.Contains) == true) blocked.Add(task.Id);
        } while (blocked.Count != before);
        return tasks.Where(t => !blocked.Contains(t.Id)).ToList();
    }
}
