using AIThread.Common.Entities;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // A crash can leave fix rows before their report is written. Number the next round after either source.
    private static int PreviousRounds(string? verificationJson, IReadOnlyList<ThreadTask> rows)
    {
        var round = VerificationReport.FromJson(verificationJson)?.Rounds.LastOrDefault()?.Round ?? 0;
        foreach (var row in rows)
            if (FinalReport.IsFixTask(row.TaskKey) && int.TryParse(row.TaskKey.AsSpan(1, row.TaskKey.IndexOf('-') - 1), out var n))
                round = Math.Max(round, n);
        return round;
    }
}
