using AIThread.Common.DTOs;
using AIThread.Common.Entities;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    private static ExecutorKindDto Compare(string kind, IReadOnlyList<AiNode> pool,
        List<(int Thread, ExecutorTaskSampleDto Task)> history, Dictionary<Guid, string?>? unavailable)
    {
        var byNode = history.Where(x => x.Task.Kind == kind).ToLookup(x => (x.Task.NodeId, x.Task.Model));
        var models = new List<ExecutorModelDto>();
        foreach (var node in pool)
        {
            var rows = byNode[(node.Id, node.Model)];
            var inspected = rows.Count(x => x.Task.FirstPass.HasValue);
            models.Add(new ExecutorModelDto(node.Id, node.Name, node.Model, rows.Count(x => x.Task.FirstPass == true),
                inspected, rows.Count() - inspected, 0, 0, unavailable?[node.Id]));
        }
        // An explicit fallback can be an inactive backup. Show the actual answering model but never route to it.
        if (unavailable is not null)
        {
            foreach (var group in byNode.Where(g => !pool.Any(n => (n.Id, n.Model) == g.Key)))
            {
                var inspected = group.Count(x => x.Task.FirstPass.HasValue);
                models.Add(new ExecutorModelDto(group.Key.NodeId, "", group.Key.Model, group.Count(x => x.Task.FirstPass == true),
                    inspected, group.Count() - inspected, 0, 0, "backup"));
            }
        }
        if (pool.Count < 2) return new(kind, null, models, null, "single");
        if (kind == "other") return new(kind, null, models, null, "unknown");
        if (pool.Select(n => n.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pool.Count)
            return new(kind, null, models, null, "duplicate");

        var trials = pool.SelectMany(n => byNode[(n.Id, n.Model)])
            .Where(x => x.Task.FirstPass.HasValue && x.Task.Check is not null && !x.Task.Check.StartsWith("issue:", StringComparison.Ordinal))
            .GroupBy(x => (x.Task.Check, x.Task.NodeId, x.Thread))
            .Select(g => (g.Key.Check, g.Key.NodeId, Passed: g.All(x => x.Task.FirstPass == true)))
            .GroupBy(x => x.Check).Select(g => new
            {
                Check = g.Key!, Counts = g.GroupBy(t => t.NodeId).ToDictionary(m => m.Key, m => (Passed: m.Count(t => t.Passed), Total: m.Count()))
            })
            .OrderByDescending(g => g.Counts.Count).ThenByDescending(g => g.Counts.Values.Min(x => x.Total))
            .ThenByDescending(g => g.Counts.Values.Sum(x => x.Total)).ThenBy(g => g.Check, StringComparer.Ordinal);
        string? check = null;
        Guid? winner = null;
        foreach (var group in trials)
        {
            if (check is null)
            {
                check = group.Check.Split(':', 2)[0];
                for (var i = 0; i < pool.Count; i++)
                {
                    var counts = group.Counts.GetValueOrDefault(pool[i].Id);
                    models[i] = models[i] with { ComparedPassed = counts.Passed, Compared = counts.Total };
                }
            }
            if (group.Counts.Count < pool.Count || group.Counts.Values.Any(x => x.Total < MinimumSamples)) break;
            var ranks = group.Counts.Select(pair => (Id: pair.Key, Score: Score(pair.Value.Passed, pair.Value.Total)))
                .OrderByDescending(x => x.Score.Rate).ToList();
            var best = ranks[0];
            if (ranks.Skip(1).Any(x => best.Score.Rate - x.Score.Rate < AdvantagePoints / 100m || best.Score.Low <= x.Score.High))
                return new(kind, check, models, null, "uncertain");
            if (winner.HasValue && winner != best.Id) return new(kind, check, models, null, "conflict");
            winner = best.Id;
        }
        return new(kind, check, models, winner, winner.HasValue ? "advantage" : "sparse");
    }
}
