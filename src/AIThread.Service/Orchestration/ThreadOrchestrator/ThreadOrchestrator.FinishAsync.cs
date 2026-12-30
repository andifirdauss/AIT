using System.Diagnostics;
using AIThread.Common.Enums;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private static Task FinishAsync(ThreadRecorder recorder, ThreadStatus status, string? finalText, Stopwatch total, int wrapTokens, long? wrappingMs, string? error = null) =>
        recorder.UpdateThreadAsync(t =>
        {
            t.Status = status;
            var sources = FinalReport.BusinessMemory(recorder.Investigation);
            t.FinalResponse = sources.Length == 0 ? finalText : finalText + sources;
            t.InvestigationJson = recorder.Investigation.ToJson();
            t.WrapperTokens += wrapTokens;
            t.WrappingMs = wrappingMs;
            t.Error = error;
            // A thread resumed after a planner question already holds the time spent before it.
            t.TotalMs = (t.TotalMs ?? 0) + total.ElapsedMilliseconds;
            t.CompletedAt = DateTime.UtcNow;
            if (ThreadBenchmark.Current is { } benchmark) t.BenchmarkJson = benchmark.Save(t.TotalMs, t.TestingMs);
        });
}
