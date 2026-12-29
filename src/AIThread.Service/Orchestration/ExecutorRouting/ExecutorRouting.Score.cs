namespace AIThread.Service.Orchestration;

public sealed partial class ExecutorRouting
{
    // One independent trial per thread. Old observations count fractionally both in the rate and in
    // the 90% Wilson interval: old evidence alone should not be as persuasive as eight fresh trials.
    private static Verdict Score(IEnumerable<(bool Passed, double Weight)> trials)
    {
        int passed = 0, total = 0;
        double wins = 0, weight = 0;
        foreach (var trial in trials)
        {
            total++;
            weight += trial.Weight;
            if (!trial.Passed) continue;
            passed++;
            wins += trial.Weight;
        }
        const double z = 1.6448536269514722;
        var rate = wins / weight;
        var center = wins + z * z / 2;
        var margin = z * Math.Sqrt(wins * (1 - rate) + z * z / 4);
        var divisor = weight + z * z;
        return new(passed, total, rate, (center - margin) / divisor, (center + margin) / divisor);
    }
}
