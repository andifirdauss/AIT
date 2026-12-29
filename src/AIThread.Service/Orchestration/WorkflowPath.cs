using AIThread.Service.Memory;

namespace AIThread.Service.Orchestration;

internal enum WorkflowPath { Fast, Standard, Deep }

internal static class WorkflowPaths
{
    public static WorkflowPath ForRequest(PlannerInput input)
    {
        var files = input.Files ?? [];
        if (files.Count >= 5 || input.CodeMap?.Select(hit => hit.Module).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any() == true
            || files.Any(IsHighImpact)) return WorkflowPath.Deep;
        return files.Count == 1 && input.LabelsFromSession is null && input.Impact is null
            && input.Request.Images is not { Count: > 0 } ? WorkflowPath.Fast : WorkflowPath.Standard;
    }

    public static WorkflowPath ForPlan(ThreadPlan plan, WorkflowPath provisional)
    {
        if (provisional == WorkflowPath.Deep || plan.Tasks.Count >= 5 || plan.OutsideFolders is { Count: > 0 }
            || plan.Tasks.Any(task => IsHighImpact(task.File) || task.To is not null && IsHighImpact(task.To))
            || plan.Tasks.Select(task => CodeMapHeuristics.Layer(task.File)).Distinct().Skip(2).Any()) return WorkflowPath.Deep;
        return plan.Tasks.Count == 1 && !plan.Tasks[0].IsFileOperation && plan.Publish is null
            && plan.Test is not { IsRunnable: true } ? WorkflowPath.Fast : WorkflowPath.Standard;
    }

    public static bool LocalReadFits(string tool, int? first, int? last, bool wide, bool regex)
    {
        if (tool == PlannerTools.ReadFile) return first is > 0 && last is int end && end >= first.Value && (long)end - first.Value < 80;
        return tool is PlannerTools.FindSymbol or PlannerTools.FindReferences || tool == PlannerTools.SearchText && !wide && !regex;
    }

    private static bool IsHighImpact(string path) => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
        || path.Replace('\\', '/').Split('/').Any(segment => segment.Equals("migrations", StringComparison.OrdinalIgnoreCase));
}
