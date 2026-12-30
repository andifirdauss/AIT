using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Standard includes task targets and dependencies; Detailed adds the task titles.
    private static async Task ReportPlanAsync(ClientProgress progress, ThreadPlan plan, CancellationToken cancellationToken)
    {
        await progress.PhaseAsync("📋", Lang.T($"Rencana · {plan.Tasks.Count} tugas", $"Plan · {plan.Tasks.Count} tasks"), cancellationToken);
        if (progress.Compact) return;
        if (!string.IsNullOrWhiteSpace(plan.Summary)) await progress.TextAsync(plan.Summary, cancellationToken);
        for (var i = 0; i < plan.Tasks.Count; i++)
        {
            var task = plan.Tasks[i];
            var last = i == plan.Tasks.Count - 1;
            var dependencies = task.DependsOn is { Count: > 0 } deps
                ? (progress.Visual ? " ← " : Lang.T(" setelah ", " after ")) + string.Join(", ", deps) : string.Empty;
            var indent = task.Id.Length + 1;
            await progress.StepAsync($"{task.Id} {task.Target}{dependencies}", cancellationToken, last, indent);
            if (progress.Detailed) await progress.DetailAsync(task.Title, cancellationToken, indent, underLast: last);
        }
    }
}
