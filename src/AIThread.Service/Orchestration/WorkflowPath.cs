using AIThread.Service.Memory;

namespace AIThread.Service.Orchestration;

internal enum WorkflowPath { Direct, Fast, Standard, Deep }

internal static class WorkflowPaths
{
    public static WorkflowPath ForRequest(PlannerInput input)
    {
        var files = input.Files ?? [];
        if (input.Impact is not null || RequestText.HighRisk(input.Request.Prompt) || files.Count >= 5
            || input.CodeMap?.Select(hit => hit.Module).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any() == true
            || files.Any(IsHighImpact)) return WorkflowPath.Deep;
        return (files.Count == 1 || input.AnswerOnly && files.Count == 0) && input.LabelsFromSession is null
            && input.Request.Images is not { Count: > 0 } ? WorkflowPath.Fast : WorkflowPath.Standard;
    }

    public static WorkflowPath ForPlan(ThreadPlan plan, WorkflowPath provisional)
    {
        if (plan.Direct) return WorkflowPath.Direct;
        if (provisional == WorkflowPath.Deep || plan.Tasks.Count >= 5 || plan.OutsideFolders is { Count: > 0 }
            || HasHighImpactTarget(plan)
            || plan.Tasks.Select(task => CodeMapHeuristics.Layer(task.File)).Distinct().Skip(2).Any()) return WorkflowPath.Deep;
        if (plan.Tasks.Count == 0) return provisional;
        return plan.Tasks.Count == 1 && !plan.Tasks[0].IsFileOperation && plan.Publish is null
            && plan.Test is not { IsRunnable: true } ? WorkflowPath.Fast : WorkflowPath.Standard;
    }

    public static bool LocalReadFits(string tool, int? first, int? last, bool wide, bool regex)
    {
        if (tool == PlannerTools.ReadFile) return first is > 0 && last is int end && end >= first.Value && (long)end - first.Value < 80;
        return tool is PlannerTools.FindSymbol or PlannerTools.FindReferences || tool == PlannerTools.SearchText && !wide && !regex;
    }

    internal static bool HasHighImpactTarget(ThreadPlan plan) =>
        plan.Tasks.Any(task => IsHighImpact(task.File) || task.To is not null && IsHighImpact(task.To));

    internal static bool IsDirectFile(string path, bool copyOnly) => !IsHighImpact(path) && Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" or ".vb" or ".fs" or ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".py" or ".java" or ".kt" or ".go" or ".rb" or ".php" or ".rs" => true,
        ".vue" or ".svelte" or ".html" or ".cshtml" or ".razor" or ".md" or ".txt" => copyOnly,
        _ => false
    };

    private static bool IsHighImpact(string path) => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
        || path.Replace('\\', '/').Split('/').Any(segment => segment.Equals("migrations", StringComparison.OrdinalIgnoreCase));
}
