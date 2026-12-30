using System.Diagnostics;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class ThreadOrchestrator
{
    // Verification (build and/or reviewer, with fix rounds), testing (Auto Testing), then the final answer, then the
    // thread is finished. plan and execution cover every task the developer should hear about. The answer is the status
    // (FinalReport), the wrapper's text, the changed files, the test with its API output and, once the memory extraction
    // is done, the footer; the thread stores only the wrapper's text (or the automatic summary) as its final response.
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

        if (wrapper is not null) await progress.PhaseAsync("📦", Lang.T($"Rangkuman · {wrapper.Model}", $"Summary · {wrapper.Model}"), cancellationToken);
        await progress.FinalAsync(FinalReport.Status(execution, verification?.Report, testing?.Report, unitReport,
            retryHint: request.Source == ThreadSource.ClaudeCode, visual: progress.Visual), cancellationToken);

        // Without the wrapper's text the developer still gets the plan summary between the status and the files.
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
        await progress.FinalAsync(FinalReport.ChangedFiles(execution), cancellationToken);
        if (pipeline.Journal.BackupWarning is { } warning)
        {
            finalText += "\n\n" + warning;
            await progress.FinalAsync("\n\n" + warning + "\n", cancellationToken);
        }
        if (unitReport is not null) await progress.FinalAsync(FinalReport.UnitTests(unitReport, progress.Visual), cancellationToken);
        if (testing is not null) await progress.FinalAsync(FinalReport.Testing(testing.Report, progress.Visual), cancellationToken);

        var succeeded = execution.Results.Count(r => r.Status == ThreadTaskStatus.Succeeded);
        var status = succeeded == 0 ? ThreadStatus.Failed : ThreadStatus.Completed;
        var notes = new List<string>();
        if (succeeded < execution.Results.Count) notes.Add(Lang.T($"{execution.Results.Count - succeeded} tugas tidak berhasil.", $"{execution.Results.Count - succeeded} task(s) did not succeed."));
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

        var learned = unitReport is null ? 0 : await LearnAsync(pipeline, execution, verification?.Report, testing?.Report);
        MemoryExtraction? memory = null;
        if (succeeded > 0 && pipeline.MemoryNode is { } memoryNode)
            memory = await ExtractMemoryAsync(memoryNode, thread, plan, execution, finalText, cancellationToken);
        if (learned > 0)
        {
            if (memory is not null) memory = memory with { Saved = memory.Saved + learned };
            else if (!cancellationToken.IsCancellationRequested)
                await progress.FinalAsync(Lang.T($"\n{learned} pelajaran regresi disimpan.\n", $"\nSaved {learned} regression lesson(s).\n"), cancellationToken);
        }
        await FooterAsync(progress, request, pipeline.Settings, recorder, status, pipeline.Total, pipeline.MemoriesUsed, memory, cancellationToken);

        // Last, so the permission request is what the developer reads at the end.
        await PublishAsync(request, pipeline.Project, thread, plan, pipeline.Settings, progress, cancellationToken);

        if (pipeline.KeepContext) ScheduleContextKeeping(thread, request);
        return new ThreadResult(thread.Id, status, progress.Transcript, TotalTokens(thread));
    }
}
