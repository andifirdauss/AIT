using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

internal static class ProgressPatterns
{
    // Include this run. Require at least two affected threads among three or more with evidence for each signal.
    internal static IReadOnlyList<string> Describe(IReadOnlyList<ThreadBenchmarkDto> samples)
    {
        if (samples.Count < 3) return [];
        var current = samples[0];
        var notes = new List<string>();
        var models = current.Usage.Where(u => !string.IsNullOrWhiteSpace(u.Model)).Select(u => (u.Role, u.Model)).ToHashSet();
        // ThreadBenchmark stores one cumulative row per role/model pair per run, including fallback models.
        var usage = samples.SelectMany(s => s.Usage).Where(u => models.Contains((u.Role, u.Model))).ToLookup(u => (u.Role, u.Model));
        var planner = usage.Where(g => g.Key.Role == NodeRole.Planner && current.Workflow?.Path != "direct")
            .Select(g => Count(g.Where(u => u.Replies > 0 && u.AnswerMs > 0).Select(u => u.AnswerMs >= 60_000)))
            .DefaultIfEmpty().MaxBy(c => c.Hits);
        Frequent(planner, Lang.T("Respons model Planner yang sama ≥1 menit", "Same Planner model responses ≥1 min"));
        var queue = usage.Select(g => (g.Key.Role, Rate: Count(g.Where(u => u.QueueMs >= 0).Select(u => u.QueueMs >= 5_000))))
            .DefaultIfEmpty().MaxBy(c => c.Rate.Hits);
        Frequent(queue.Rate, Lang.T($"Antrean {queue.Role} ≥5 dtk (model sama, kumulatif)", $"{queue.Role} queue ≥5s (same model, cumulative)"));

        if (current.ExecutorEvidence is { Tasks: { Count: > 0 } tasks } evidence)
        {
            var executors = tasks.Where(Eligible).Select(t => (t.NodeId, t.Model)).ToHashSet();
            var corrections = samples.Where(s => s.ExecutorEvidence is { Tasks: not null } e && e.Scope == evidence.Scope && e.Tasks.Count <= s.Tasks)
                .SelectMany((s, i) => s.ExecutorEvidence!.Tasks.Where(t => Eligible(t) && executors.Contains((t.NodeId, t.Model)))
                    .Select(t => (Run: i, Task: t)))
                .GroupBy(r => (r.Task.NodeId, r.Task.Model))
                .Where(g => g.Select(r => r.Run).Distinct().Count() >= 3 && g.Where(r => r.Task.Corrected).Select(r => r.Run).Distinct().Count() >= 2)
                .Select(g => (g.Key.NodeId, Hits: g.Count(r => r.Task.Corrected), Total: g.Count()))
                .OrderByDescending(g => g.Hits).ThenBy(g => g.Total).FirstOrDefault();
            if (corrections.Total > 0)
            {
                var id = ThreadAnchor.ShortId(corrections.NodeId);
                var rate = $"{corrections.Hits}/{corrections.Total}";
                notes.Add(Lang.T($"Executor {id}: koreksi pada {rate} tugas", $"Executor {id}: corrections on {rate} tasks"));
            }
        }

        var counters = samples.Select(s => s.Workflow?.Performance).OfType<WorkflowPerformanceDto>().ToList();
        Frequent(Count(counters.Where(c => c.FileReads > 0).Select(c => c.RepeatedFileReads > 0)),
            Lang.T("Permintaan baca identik", "Repeated identical file requests"));
        Frequent(Count(counters.Where(c => c.Builds > 0).Select(c => c.RepeatedBuilds > 0)),
            Lang.T("Build ulang tanpa perubahan hasil tulis AIT", "Rebuilds with unchanged AIT writes"));
        if (notes.Count > 0) notes.Insert(0, Lang.T($"Pola proyek · {samples.Count} thread sejenis", $"Project patterns · {samples.Count} comparable threads"));
        return notes;

        static bool Eligible(ExecutorTaskSampleDto t) => t is { TaskKey.Length: > 0, Model.Length: > 0 } && t.NodeId != Guid.Empty
            && !FinalReport.IsFixTask(t.TaskKey);

        static (int Hits, int Total) Count(IEnumerable<bool> events)
        {
            int hits = 0, total = 0;
            foreach (var hit in events)
            {
                total++;
                if (hit) hits++;
            }
            return total >= 3 ? (hits, total) : default;
        }

        void Frequent((int Hits, int Total) rate, string label)
        {
            if (rate.Hits >= 2) notes.Add($"{label}: {rate.Hits}/{rate.Total} " + Lang.T("thread", "threads"));
        }
    }
}
