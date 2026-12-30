using System.Globalization;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Sum / wall measures overlap, not a benchmark against a separate sequential run.
    private static async Task ReportSpeedAsync(ClientProgress progress, ExecutionSummary execution, CancellationToken cancellationToken)
    {
        var succeeded = execution.Results.Count(r => r.Status == ThreadTaskStatus.Succeeded);
        var gain = string.Empty;
        if (execution.WallMs > 0 && execution.SumMs > 0 && !progress.Compact)
        {
            var ratio = ((double)execution.SumMs / execution.WallMs).ToString("0.0", CultureInfo.InvariantCulture);
            gain = Lang.T($" · paralelisme {ratio}x", $" · parallelism {ratio}x");
        }
        var count = execution.Results.Count;
        var bar = progress.Visual ? CliGraphics.Bar(succeeded, count) + " " : string.Empty;
        await progress.StepAsync(bar + Lang.T($"{succeeded}/{count} berhasil · {Seconds(execution.WallMs)}{gain}", $"{succeeded}/{count} succeeded · {Seconds(execution.WallMs)}{gain}"), cancellationToken, last: true);
    }
}
