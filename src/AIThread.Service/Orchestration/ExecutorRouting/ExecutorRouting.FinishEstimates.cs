using AIThread.Common.DTOs;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    // Count a long batch just once, even for cost. Unreported token usage isn't a zero-token completion.
    private static ExecutorModelDto FinishEstimates(Guid id, string name, string model, IEnumerable<Sample> rows,
        string? unavailable, List<ExecutorFinishDto>? estimates)
    {
        int passed = 0, inspected = 0, unscored = 0, threads = 0, corrected = 0, rolledBack = 0;
        double weight = 0, correctionWeight = 0, rollbackWeight = 0;
        foreach (var thread in rows.GroupBy(s => s.Thread))
        {
            var first = thread.First();
            threads++;
            weight += first.Weight;
            if (first.Rollback)
            {
                rolledBack++;
                rollbackWeight += first.Weight;
                continue;
            }
            if (thread.Any(s => s.Task.Corrected))
            {
                corrected++;
                correctionWeight += first.Weight;
            }
            foreach (var row in thread)
            {
                if (row.Task.FirstPass == true) passed++;
                if (row.Task.FirstPass.HasValue) inspected++;
                else unscored++;
            }
        }

        int durations = 0, tokenSamples = 0;
        double elapsed = 0, timeWeight = 0, tokens = 0, tokenWeight = 0;
        foreach (var action in rows.Where(s => s.Task.DurationMs is > 0 && s.Task.Action is PlanTask.Edit or PlanTask.Create)
                     .GroupBy(s => s.Task.Action!))
        {
            int count = 0;
            double sum = 0, mass = 0;
            foreach (var thread in action.GroupBy(s => s.Thread))
            {
                var w = thread.First().Weight;
                count++;
                mass += w;
                sum += thread.Average(s => s.Task.DurationMs!.Value) * w;
                if (thread.Average(s => s.Tokens) is not { } cost) continue;
                tokenSamples++;
                tokenWeight += w;
                tokens += cost * w;
            }
            durations += count;
            elapsed += sum;
            timeWeight += mass;
            if (count >= MinimumSamples) estimates?.Add(new ExecutorFinishDto(id, action.Key, (long)Math.Round(sum / mass), count));
        }
        return new ExecutorModelDto(id, name, model, passed, inspected, unscored, 0, 0, unavailable)
        {
            Threads = threads, RolledBack = rolledBack, Corrected = corrected,
            CorrectionRate = threads > rolledBack ? correctionWeight / (weight - rollbackWeight) : null,
            RollbackRate = threads > 0 ? rollbackWeight / weight : null,
            DurationSamples = durations, MeanDurationMs = durations > 0 ? (long)Math.Round(elapsed / timeWeight) : null,
            TokenSamples = tokenSamples, MeanTokens = tokenSamples > 0 ? (long)Math.Round(tokens / tokenWeight) : null
        };
    }
}
