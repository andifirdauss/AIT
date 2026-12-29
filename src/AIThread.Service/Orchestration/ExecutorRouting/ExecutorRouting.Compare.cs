using AIThread.Common.DTOs;
using AIThread.Common.Entities;

namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    private static ExecutorKindDto Compare(string kind, IReadOnlyList<AiNode> pool, IEnumerable<Sample> history,
        Dictionary<Guid, string?>? unavailable, ExecutorProfileDto? profile = null, IReadOnlyList<ExecutorKindDto>? profiles = null)
    {
        var byNode = history.ToLookup(x => (x.Task.NodeId, x.Task.Model));
        var models = new List<ExecutorModelDto>(pool.Count);
        var estimates = new List<ExecutorFinishDto>();
        foreach (var node in pool)
            models.Add(FinishEstimates(node.Id, node.Name, node.Model, byNode[(node.Id, node.Model)], unavailable?[node.Id], estimates));
        // Keep the actual answering backup in the report but out of every comparison.
        if (unavailable is not null)
            foreach (var group in byNode.Where(g => !pool.Any(n => (n.Id, n.Model) == g.Key)))
                models.Add(FinishEstimates(group.Key.NodeId, "", group.Key.Model, group, "backup", null));

        if (profiles is not null) return new ExecutorKindDto(kind, null, models, null, "profile") { Profiles = profiles };
        string? check = null;
        ExecutorKindDto Result(string reason, Guid? winner = null) => new(kind, check, models, winner, reason, estimates) { Profile = profile };
        if (pool.Count < 2) return Result("single");
        if (kind == "other" || profile?.Language == "unknown") return Result("unknown");
        if (pool.Select(n => n.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pool.Count) return Result("duplicate");

        var trials = pool.SelectMany(n => byNode[(n.Id, n.Model)])
            .Where(x => x.Task.FirstPass.HasValue && x.Task.Check is not null && !x.Task.Check.StartsWith("issue:", StringComparison.Ordinal))
            .GroupBy(x => (x.Task.Check, x.Task.NodeId, x.Thread))
            .Select(g => (g.Key.Check, g.Key.NodeId, Passed: g.All(x => x.Task.FirstPass == true), g.First().Weight))
            .GroupBy(x => x.Check).Select(g => new
            {
                Check = g.Key!, Scores = g.GroupBy(t => t.NodeId).ToDictionary(m => m.Key, m => Score(m.Select(t => (t.Passed, t.Weight))))
            })
            .OrderByDescending(g => g.Scores.Count).ThenByDescending(g => g.Scores.Values.Min(x => x.Total))
            .ThenByDescending(g => g.Scores.Values.Sum(x => x.Total)).ThenBy(g => g.Check, StringComparer.Ordinal);
        Guid? winner = null;
        string? tiedCheck = null;
        foreach (var group in trials)
        {
            if (check is null)
            {
                check = group.Check.Split(':', 2)[0];
                for (var i = 0; i < pool.Count; i++)
                {
                    var score = group.Scores.GetValueOrDefault(pool[i].Id);
                    models[i] = models[i] with { ComparedPassed = score.Passed, Compared = score.Total,
                        WeightedPassRate = score.Total > 0 ? score.Rate : null };
                }
            }
            if (group.Scores.Count < pool.Count || group.Scores.Values.Any(x => x.Total < MinimumSamples)) break;
            var best = group.Scores.MaxBy(x => x.Value.Rate);
            // Cost is a tie-break only for a consistently clean check, never a substitute for weak quality evidence.
            if (group.Scores.Values.All(x => x.Passed == x.Total))
            {
                if (winner.HasValue || tiedCheck is not null) return Result("uncertain");
                tiedCheck = group.Check;
                continue;
            }
            if (tiedCheck is not null || group.Scores.Any(x => x.Key != best.Key && (best.Value.Rate - x.Value.Rate < AdvantagePoints / 100d
                    || best.Value.Low <= x.Value.High))) return Result("uncertain");
            if (winner.HasValue && winner != best.Key) return Result("conflict");
            winner = best.Key;
        }
        if (!winner.HasValue && tiedCheck is null) return Result("sparse");

        var candidates = models.Take(pool.Count).ToArray();
        var reason = "advantage";
        if (tiedCheck is not null)
        {
            // A correction itself has no first-pass check. Only break a clean quality tie when the
            // repair frequencies are independently distinguishable, not on one extra bad answer.
            var clean = pool.Select(node => (node.Id, Score: Score(byNode[(node.Id, node.Model)].Where(s => !s.Rollback)
                .GroupBy(s => s.Thread).Select(g => (!g.Any(s => s.Task.Corrected), g.First().Weight))))).ToArray();
            var fewest = clean.MaxBy(m => m.Score.Rate);
            if (clean.All(m => m.Id == fewest.Id || fewest.Score.Rate - m.Score.Rate >= AdvantagePoints / 100d
                    && fewest.Score.Low > m.Score.High))
            {
                winner = fewest.Id;
                reason = "fewerCorrections";
            }
        }
        if (!winner.HasValue)
        {
            // A change in the inspection regime or action can also explain a difference in cost.
            if (estimates.Count != pool.Count || estimates.Any(e => e.Action != estimates[0].Action)
                || candidates.Any(m => m.DurationSamples < MinimumSamples || m.DurationSamples != m.ComparedPassed)
                || pool.SelectMany(n => byNode[(n.Id, n.Model)]).Any(s => s.Task.DurationMs is > 0 && s.Task.Check != tiedCheck))
                return Result("uncertain");
            var fastest = candidates.MinBy(m => m.MeanDurationMs)!;
            if (candidates.All(m => m == fastest || fastest.MeanDurationMs <= m.MeanDurationMs * 0.85))
            {
                winner = fastest.NodeId;
                reason = "finishEstimate";
            }
            else if (candidates.All(m => m.TokenSamples == m.DurationSamples))
            {
                var cheapest = candidates.MinBy(m => m.MeanTokens)!;
                if (candidates.All(m => m == cheapest || cheapest.MeanTokens <= m.MeanTokens * 0.85)
                    && cheapest.MeanDurationMs <= fastest.MeanDurationMs * 1.15)
                {
                    winner = cheapest.NodeId;
                    reason = "tokens";
                }
            }
            if (!winner.HasValue) return Result("uncertain");
        }
        // Reversals and repair requests are warning signals, not independent reviewer failures.
        var leader = candidates.First(m => m.NodeId == winner);
        if (leader.RollbackRate - candidates.Min(m => m.RollbackRate) >= AdvantagePoints / 100d) return Result("rollback");
        if (leader.CorrectionRate - candidates.Min(m => m.CorrectionRate) >= AdvantagePoints / 100d) return Result("corrections");
        return Result(reason, winner);
    }
}
