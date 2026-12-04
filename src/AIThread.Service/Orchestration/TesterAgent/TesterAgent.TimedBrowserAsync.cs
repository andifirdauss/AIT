using System.Diagnostics;
using System.Text.Json.Nodes;

namespace AIThread.Service.Orchestration;

public sealed partial class TesterAgent
{
    private async Task<string> TimedBrowserAsync(string tool, JsonObject args, TestRun run, ClientProgress progress, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            return await BrowserAsync(tool, args, run, progress, cancellationToken);
        }
        finally
        {
            var timings = run.Report.Timings!;
            timings.BrowserMs = (timings.BrowserMs ?? 0) + (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }
}
