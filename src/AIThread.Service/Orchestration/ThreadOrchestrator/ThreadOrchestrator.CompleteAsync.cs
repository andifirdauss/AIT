using System.Diagnostics;
using AIThread.Common.Chat;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Stream the wrapper first. Its duration is then known, and a fallback notice can still be sent before
    // the first delta. The thread keeps the narration, not the CLI's presentation.
    private async Task<ThreadResult> CompleteAsync(Pipeline pipeline, ThreadPlan plan, ExecutionSummary execution, int nextTaskOrder, int firstRound, CancellationToken cancellationToken)
    {
        var (recorder, progress, request) = (pipeline.Recorder, pipeline.Progress, pipeline.Request);
        var thread = recorder.Thread;

        // 3. Verify: build and/or review, with fix rounds. From here on plan and execution include the fix tasks.
        var original = execution;
        var verification = await VerifyAsync(pipeline, plan, execution, nextTaskOrder, firstRound, cancellationToken);
        if (verification is not null)
        {
            plan = verification.Plan;
            execution = verification.Execution;
        }

        // 4. Test: the tester node uses the running app the way the plan's test section describes.
        var testing = await TestAsync(pipeline, plan, execution, verification, cancellationToken);

        // The unit test catalog learns the results, the new tests and the decisions of this change.
        var unitReport = pipeline.UnitTests is { } unitTests ? await FinishUnitTestsAsync(unitTests, plan, execution, recorder, cancellationToken) : null;
        ThreadBenchmark.Current?.Verified(original, verification?.Report, unitReport, testing?.Report, pipeline.UnitTests);

        // 5. Wrap. A small change that passed every check needs no model to explain it: the plan summary says what was done.
        var wrapper = recorder.Workflow.Path != WorkflowPath.Deep && WrapperAgent.CanSkip(options.Value.WrapperSkipMaxTasks,
            request.Prompt, execution, verification?.Report, testing?.Report, unitReport) ? null : pipeline.Wrapper;
        if (pipeline.Wrapper is not null && wrapper is null)
            recorder.Log(ActivityLevel.Info, Lang.T("Wrapper dilewati: perubahan kecil dan semua pemeriksaan lolos.", "Wrapper skipped: a small change and every check passed."));
        await recorder.UpdateThreadAsync(t =>
        {
            t.Status = ThreadStatus.Wrapping;
            t.WrapperModel = wrapper?.Model;
        });

        // Count final changes, not attempts: a file edited by several tasks or fixes still counts once.
        int changed;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
            changed = await db.ThreadFileSnapshots.CountAsync(s => s.ThreadRunId == thread.Id &&
                (s.Removed ? s.Existed : s.AfterHash != null && s.AfterHash != s.OriginalHash), cancellationToken);
        var wrapClock = Stopwatch.StartNew();
        string finalText;
        var wrapTokens = 0;
        var narrated = false;
        if (wrapper is null)
        {
            finalText = WrapperAgent.FallbackSummary(plan, execution, verification?.Report, testing?.Report, unitReport);
            await progress.FinalAsync(plan.Summary, cancellationToken);
        }
        else
        {
            try
            {
                AiNode answered;
                (finalText, wrapTokens, answered) = await wrapperAgent.WrapAsync(wrapper, request.Prompt, plan, execution, verification?.ForModels,
                    delta =>
                    {
                        narrated = true;
                        return progress.FinalAsync(delta, cancellationToken);
                    }, cancellationToken,
                    change => change.ReportAsync("Wrapper", recorder, progress, cancellationToken), testing?.ForModels);
                if (answered.Id != wrapper.Id) await recorder.UpdateThreadAsync(t => t.WrapperModel = answered.Model);
                if (string.IsNullOrWhiteSpace(finalText))
                {
                    finalText = WrapperAgent.FallbackSummary(plan, execution, verification?.Report, testing?.Report, unitReport);
                    if (!narrated) await progress.FinalAsync(plan.Summary, cancellationToken);
                }
            }
            catch (NineRouterException ex)
            {
                recorder.Log(ActivityLevel.Warning, Lang.T($"Wrapper gagal ({ex.Message}); memakai ringkasan otomatis.", $"Wrapper failed ({ex.Message}); using an automatic summary."));
                finalText = WrapperAgent.FallbackSummary(plan, execution, verification?.Report, testing?.Report, unitReport);
                if (!narrated) await progress.FinalAsync(plan.Summary, cancellationToken);
            }
        }
        wrapClock.Stop();
        var technical = FinalReport.Status(execution, verification?.Report, changed, (thread.TotalMs ?? 0) + pipeline.Total.ElapsedMilliseconds,
            testing?.Report, unitReport, retryHint: request.Source == ThreadSource.ClaudeCode && RecoveryCheckpoint.Available(thread.PlanJson), testsSkipped: pipeline.TestsSkipped);
        await progress.FinalAsync("\n\n" + technical, cancellationToken);
        if (pipeline.Journal.BackupWarning is { } warning)
        {
            finalText += "\n\n" + warning;
            await progress.FinalAsync("\n\n" + warning + "\n", cancellationToken);
        }
        if (unitReport is not null) await progress.FinalAsync(FinalReport.UnitTests(unitReport), cancellationToken);
        if (testing is not null) await progress.FinalAsync(FinalReport.Testing(testing.Report), cancellationToken);

        var succeeded = execution.Results.Count(r => r.Status == ThreadTaskStatus.Succeeded);
        var status = succeeded == 0 ? ThreadStatus.Failed : ThreadStatus.Completed;
        var notes = new List<string>();
        if (succeeded < execution.Results.Count) notes.Add(Lang.T($"{execution.Results.Count - succeeded} tugas tidak berhasil.", $"{execution.Results.Count - succeeded} task(s) did not succeed."));
        if (ChatSessionKey.IsValid(request.SessionId) && RecoveryCheckpoint.Available(thread.PlanJson))
        {
            var remaining = original.Results.Count(r => r.Status != ThreadTaskStatus.Succeeded && !FinalReport.IsFixTask(r.TaskKey));
            if (remaining > 0) notes.Add(RetryReply.Hint(remaining));
        }
        if (verification?.Report is { Outcome: not VerificationReport.Passed } report) notes.Add(report.Reason ?? VerificationNote(report));
        if (testing?.Report.Outcome == TestingReport.Failed) notes.Add(TestingNote(testing.Report));
        if (unitReport?.Outcome == UnitTestReport.Failed) notes.Add(UnitTestNote(unitReport));
        ThreadBenchmark.Current?.VerificationTime(thread.VerificationMs);
        await FinishAsync(recorder, status, finalText, pipeline.Total, wrapTokens, wrapClock.ElapsedMilliseconds, notes.Count > 0 ? string.Join(" ", notes) : null);
        if (ThreadBenchmark.Current is not null && ThreadBenchmark.Read(thread.BenchmarkJson) is { } sample)
            optimizer.Observe(sample, pipeline.Settings.MaxParallelTasks);
        if (succeeded > 0) CodeChanged(pipeline.Project.ProjectId, thread.Id);

        recorder.Log(status == ThreadStatus.Completed ? ActivityLevel.Success : ActivityLevel.Error,
            Lang.T($"Thread selesai: {succeeded}/{execution.Results.Count} tugas berhasil dalam {Seconds(pipeline.Total.ElapsedMilliseconds)}.", $"Thread finished: {succeeded}/{execution.Results.Count} tasks succeeded in {Seconds(pipeline.Total.ElapsedMilliseconds)}."));

        if (unitReport is not null) await LearnAsync(pipeline, execution, verification?.Report, testing?.Report);
        MemoryExtraction? memory = null;
        if (succeeded > 0 && pipeline.MemoryNode is { } memoryNode)
            memory = await ExtractMemoryAsync(memoryNode, thread, plan, execution, finalText, cancellationToken);
        await ReportNoticesAsync(progress, recorder, memory, cancellationToken);

        // Last, so the permission request is what the developer reads at the end.
        var publishChoice = await PublishAsync(request, pipeline.Project, thread, plan, pipeline.Settings, progress, cancellationToken);

        if (pipeline.KeepContext) ScheduleContextKeeping(thread, request);
        return new ThreadResult(thread.Id, status, progress.Transcript, TotalTokens(thread)) { NativeChoice = publishChoice };
    }
}
