using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

internal static class WorkflowReplay
{
    // A composite dispatch owns one slot until all its per-file commits finish. Preserve the recorded
    // dispatch order among ready jobs. Earlier completion may unlock successors but not an unreleased batch.
    public static WorkflowReplayDto Simulate(Guid id, IReadOnlyList<WorkflowStepDto> steps, int slots,
        int? originalSlots, bool legacy, long? verificationMs)
    {
        if (slots is < 1 or > 64) throw new AppValidationException(Lang.T("Gunakan 1–64 slot.", "Use 1–64 slots."));
        if (steps.Count == 0 || steps.Count > PlanValidator.MaxTasks || steps.Any(s => s.EndMs < s.StartMs || s.StartMs < 0)
            || steps.DistinctBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Count() != steps.Count) throw Missing();
        var origin = steps.Min(s => s.StartMs);
        var jobs = steps.OrderBy(s => s.StartMs).GroupBy(s => s.Group ?? s.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Members = g.ToArray(), Duration = g.Max(s => s.EndMs) - g.Min(s => s.StartMs),
                Release = g.Max(s => s.ReleasedMs ?? (s.Requires.Count == 0 ? s.ReadyMs : 0)) - origin,
                NeedsSlot = g.Any(s => s.Decision is not ("delete" or "move" or "extract" or "skipped")) })
            .ToList();
        var available = new long[slots];
        var ends = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        while (jobs.Count > 0)
        {
            var pick = -1;
            var earliest = long.MaxValue;
            var free = Array.IndexOf(available, available.Min());
            for (var i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                var ready = job.NeedsSlot ? available[free] : 0;
                foreach (var dependency in job.Members.SelectMany(s => s.Requires))
                {
                    if (!ends.TryGetValue(dependency, out var end)) { ready = long.MaxValue; break; }
                    ready = Math.Max(ready, end);
                }
                ready = Math.Max(job.Release, ready);
                if (ready >= earliest) continue;
                earliest = ready;
                pick = i;
            }
            if (pick < 0) throw Missing();
            var next = jobs[pick];
            jobs.RemoveAt(pick);
            var finish = earliest + next.Duration;
            foreach (var task in next.Members) ends.Add(task.Key, finish);
            if (next.NeedsSlot) available[free] = finish;
        }
        return new(id, steps, originalSlots, slots, steps.Max(s => s.EndMs) - origin, ends.Values.Max(), legacy, verificationMs);
    }

    public static AppValidationException Missing() => new(Lang.T("Rekaman tugas tidak lengkap untuk simulasi.", "Task recording incomplete for simulation."));
}
