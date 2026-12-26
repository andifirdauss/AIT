using AIThread.Common.Enums;
using AIThread.Common.Localization;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    private async Task<int> LearnAsync(Pipeline pipeline, ExecutionSummary execution, VerificationReport? verification, TestingReport? testing)
    {
        var recorder = pipeline.Recorder;
        if (pipeline.UnitTests is not { } tests || recorder.Thread.Status != ThreadStatus.Completed || recorder.Thread.UnitTestJson is null
            || (testing is null && recorder.Thread.TestingMs.HasValue)) return 0;
        try
        {
            var lessons = RegressionLessons.Build(tests, execution, verification, testing, secrets);
            if (lessons.Count == 0) return 0;
            // The answer is complete. A store outage must not change that outcome or block a client indefinitely.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            var saved = await memoryService.SaveLessonsAsync(recorder.Thread.Id, tests.Project.Key, lessons, limit.Token);
            if (saved > 0)
                recorder.Log(ActivityLevel.Info, Lang.T($"{saved} pelajaran regresi disimpan di Memori → Lesson.",
                    $"Saved {saved} regression lesson(s) in Memory → Lesson."));
            return saved;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not store regression lessons for {ThreadId}.", recorder.Thread.Id);
            recorder.Log(ActivityLevel.Warning, Lang.T("Pelajaran regresi tidak tersimpan. Hasil test tetap ada di thread.",
                "Regression lessons could not be saved. Test results remain in the thread."));
            return 0;
        }
    }
}
