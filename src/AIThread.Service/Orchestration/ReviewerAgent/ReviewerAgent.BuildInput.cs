using System.Text;
using AIThread.Common.Enums;

namespace AIThread.Service.Orchestration;

public sealed partial class ReviewerAgent
{
    public static string BuildInput(string userRequest, ThreadPlan plan, IReadOnlyList<PlanTask> tasks, IReadOnlyList<TaskResult> results, string? buildReport)
    {
        var builder = new StringBuilder("# Developer request\n");
        AppendLimited(userRequest.Trim(), 10_000);
        builder.Append("\n\n# Plan summary\n");
        AppendLimited(plan.Summary, 2_000);
        builder.Append("\n\n# Contract\n");
        if (plan.Contract.Count == 0) builder.Append("(none)\n");
        var contractEnd = builder.Length + 4_000;
        foreach (var item in plan.Contract)
        {
            if (builder.Length >= contractEnd)
            {
                builder.Append("(Additional contract entries omitted.)\n");
                break;
            }
            builder.Append("- ");
            AppendLimited(item.Name, 120);
            builder.Append(": ");
            AppendLimited(item.Value, 500);
            if (!string.IsNullOrWhiteSpace(item.Note))
            {
                builder.Append(" (");
                AppendLimited(item.Note, 300);
                builder.Append(')');
            }
            builder.Append('\n');
        }

        builder.Append("\n# Build\n");
        if (string.IsNullOrWhiteSpace(buildReport)) builder.Append("No build result supplied for this review.\n");
        else AppendLimited(buildReport, 6_000);

        var byId = tasks.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        builder.Append("\n# Task outcomes (not current file contents)\n");
        var taskEnd = builder.Length + 7_000;
        var latest = results.GroupBy(r => r.TaskKey, StringComparer.OrdinalIgnoreCase).Select(g => g.Last());
        foreach (var result in latest.OrderBy(r => r.Status == ThreadTaskStatus.Succeeded))
        {
            if (builder.Length >= taskEnd)
            {
                builder.Append("(Additional task outcomes omitted.)\n");
                break;
            }
            byId.TryGetValue(result.TaskKey, out var task);
            builder.Append("\n## ");
            AppendLimited(result.TaskKey, 24);
            builder.Append(" · ");
            AppendLimited(task?.Title ?? result.File, 300);
            builder.Append(" — ").Append(result.Status).Append("\nFile: ");
            AppendLimited(task?.Target ?? result.File, 800);
            builder.Append('\n');
            // Only the plan's original instructions describe intent. Fix instructions and success summaries describe
            // intermediate states and can contradict the net change after later edits or reversions.
            if (task is not null && !FinalReport.IsFixTask(result.TaskKey))
            {
                builder.Append("Planned instruction: ");
                AppendLimited(task.Instruction.Trim(), 400);
                builder.Append('\n');
            }
            if (result.Error is not null)
            {
                builder.Append("Error: ");
                AppendLimited(result.Error, 600);
                builder.Append('\n');
            }
        }
        return builder.ToString();

        void AppendLimited(string value, int limit)
        {
            builder.Append(value.AsSpan(0, Math.Min(value.Length, limit)));
            if (value.Length > limit) builder.Append(" … (truncated)\n");
        }
    }
}
