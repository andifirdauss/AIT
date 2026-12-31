using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public class ClientOutputTests
{
    private static readonly Guid ThreadId = Guid.Parse("abcd1234-1111-2222-3333-444444444444");
    private const string Anchor = "**AIT** · `Demo` · thread `abcd1234`";

    [Fact]
    public async Task Static_timeline_keeps_relative_starts_and_disambiguates_files_without_inventing_skipped_work()
    {
        var start = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var progress = new ClientProgress(new RecordingObserver(), true);
        await progress.AnchorAsync("Demo", ThreadId, default);
        await progress.StageAsync("Planner", "3 tugas", 72_000, default);
        await progress.ExecutionAsync(new ExecutionSummary([
            new TaskResult("T1", "src/One/VeryLongName.cs", ThreadTaskStatus.Succeeded, null, null, null, 8000, 0)
                { StartedAt = start, CompletedAt = start.AddSeconds(8) },
            new TaskResult("T2", "src/Two/VeryLongName.cs", ThreadTaskStatus.Failed, null, null, "error", 3000, 0)
                { StartedAt = start.AddSeconds(2), CompletedAt = start.AddSeconds(5) },
            new TaskResult("T3", "omitted.cs", ThreadTaskStatus.Skipped, null, null, "T2", 0, 0)
        ], 8000, 11000, 0), default);
        await progress.FinalAsync("Jawaban.", default);

        Assert.StartsWith(Anchor + "\n````text\nPlanner", progress.Transcript);
        Assert.Contains("3 tugas · 1m12s", progress.Transcript);
        Assert.Contains("1/3 berhasil · 8s", progress.Transcript);
        var lines = progress.Transcript.Split('\n');
        var first = Assert.Single(lines, l => l.Contains("One/VeryLongName.cs"));
        var second = Assert.Single(lines, l => l.Contains("Two/VeryLongName.cs"));
        Assert.Contains("T1", first);
        Assert.Contains("T2", second);
        Assert.True(first.IndexOf('─') >= 0 && second.IndexOf('─') > first.IndexOf('─'));
        Assert.True(first.LastIndexOf('─') > second.LastIndexOf('─'));
        Assert.DoesNotContain("omitted.cs", progress.Transcript);
        Assert.EndsWith("````\n\nJawaban.", progress.Transcript);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Live_observer_binds_the_full_id_without_static_stages_but_keeps_important_notices(bool enabled)
    {
        var observer = new LiveObserver();
        var progress = new ClientProgress(observer, enabled);
        await progress.AnchorAsync("Demo", ThreadId, default);
        await progress.StageAsync("Planner", "1 task", 2000, default);
        await progress.TransientAsync("fallback", default);
        await progress.ExecutionAsync(new ExecutionSummary([], 0, 0, 0), default);
        await progress.NoticeAsync("Conflict in `A.cs`", default);
        await progress.FinalAsync("Permission needed.", default);

        Assert.Equal(ThreadId, observer.Id);
        Assert.Equal(Anchor + "\n````text\nConflict in A.cs\n````\n\nPermission needed.", progress.Transcript);
        Assert.Equal(progress.Transcript, string.Concat(observer.Received.Lines) + observer.Received.Final);
    }

    [Fact]
    public async Task Disabled_progress_preserves_anchor_and_answer_without_a_block()
    {
        var progress = new ClientProgress(new RecordingObserver(), false);
        await progress.AnchorAsync("Demo", ThreadId, default);
        await progress.StageAsync("Planner", "1 task", 1000, default);
        await progress.FinalAsync("Jawaban.", default);
        Assert.Equal(Anchor + "\n\nJawaban.", progress.Transcript);
    }

    [Fact]
    public async Task Progress_cannot_inject_a_fence_or_terminal_controls_or_interrupt_the_answer()
    {
        var progress = new ClientProgress(new RecordingObserver(), true);
        await progress.NoticeAsync("\u001b[31mBuild\u001b[0m ````failed", default);
        await progress.FinalAsync("Fix `", default);
        await progress.TransientAsync("late", default);
        await progress.FinalAsync("A.cs`.", default);
        Assert.Equal("````text\nBuild failed\n````\n\nFix `A.cs`.", progress.Transcript);

        var cancelled = new ClientProgress(new RecordingObserver(), true);
        await cancelled.NoticeAsync("Warning", default);
        await cancelled.CloseAsync();
        Assert.EndsWith("Warning\n````\n", cancelled.Transcript);
    }

    [Fact]
    public void Status_only_reports_unresolved_problems_and_retries_planned_tasks()
    {
        var execution = new ExecutionSummary([
            new TaskResult("T1", "src/A.cs", ThreadTaskStatus.Succeeded, "ok", null, null, 1, 1),
            new TaskResult("T2", "src/B.js", ThreadTaskStatus.Failed, null, null, "SEARCH block did not match", 1, 1),
            new TaskResult("T3", "src/C.js", ThreadTaskStatus.Skipped, null, null, "T2", 0, 0),
            new TaskResult("V1-1", "src/A.cs", ThreadTaskStatus.Succeeded, "fixed", null, null, 1, 1)
        ], 1, 3, 3);
        var verification = new VerificationReport
        {
            Outcome = VerificationReport.Passed,
            Rounds =
            [
                new() { Round = 1, Build = new() { Status = "failed", ErrorCount = 1, Errors = ["old error"] }, FixTasks = ["V1-1"] },
                new() { Round = 2, Build = new() { Status = "passed" }, Review = new() { Approved = true } }
            ]
        };

        var status = FinalReport.Status(execution, verification, 1, 81_000, retryHint: true);
        Assert.Contains("1 file berubah", status);
        Assert.Contains("build lolos", status);
        Assert.Contains("1m21s", status);
        Assert.Contains("Gagal: **T2** `src/B.js`: SEARCH block did not match", status);
        Assert.Contains("Dilewati: **T3** `src/C.js`: T2", status);
        Assert.DoesNotContain("old error", status);
        Assert.DoesNotContain("V1-1", status);
        Assert.Contains("Balas `ulangi`", status);
    }

    [Fact]
    public void Final_result_keeps_failed_and_skipped_checks_even_when_the_wrapper_says_nothing()
    {
        using var language = Lang.Use("en");
        var execution = new ExecutionSummary([new TaskResult("T1", "A.cs", ThreadTaskStatus.Succeeded, null, null, null, 100, 2)], 100, 100, 2);
        var verification = new VerificationReport
        {
            Outcome = VerificationReport.Failed,
            Rounds = [new()
            {
                Build = new() { Status = "failed", ErrorCount = 1, Errors = ["A.cs:1: CS0103"] },
                Review = new() { Issues = [new ReviewIssue("A.cs", null, "Missing null check", "Guard")] },
                UnitTests = new() { NotRunReason = "Build did not succeed." }
            }]
        };
        var status = FinalReport.Status(execution, verification, 1, 3400, retryHint: true);
        Assert.Contains("build failed", status);
        Assert.Contains("A.cs:1: CS0103", status);
        Assert.Contains("Missing null check", status);
        Assert.Contains("unit tests skipped", status);
        Assert.Contains("Build did not succeed.", status);
        Assert.DoesNotContain("`retry`", status);
        Assert.Contains("verification skipped", FinalReport.Status(execution, null, 1, 3400));
    }

    [Fact]
    public void Preexisting_failures_and_skipped_tests_are_not_counted_as_passes()
    {
        using var language = Lang.Use("en");
        var tests = new UnitTestReport
        {
            Outcome = UnitTestReport.Passed,
            Tests =
            [
                new() { After = "passed", Verdict = UnitTestReportItem.Ok },
                new() { After = "failed", Verdict = UnitTestReportItem.Preexisting },
                new() { After = "skipped", Verdict = UnitTestReportItem.SkippedVerdict, SkipReason = "No database" }
            ]
        };
        var status = FinalReport.UnitTestLabel(tests);
        Assert.Contains("1 passed", status);
        Assert.Contains("1 already failing", status);
        Assert.Contains("1 skipped", status);
        Assert.Contains("No database", FinalReport.UnitTests(tests));
    }

    [Fact]
    public void Restore_notices_do_not_repeat_in_the_answer_or_hide_later_warnings()
    {
        var report = new UnitTestReport { RestoreWarning = new([1], []), Notes = ["Already announced"], AnnouncedNotes = 1 };
        Assert.Empty(FinalReport.UnitTests(report));
        report.Notes.Add("New test was not found in its file.");
        report.Tests.Add(new() { Number = "UT-0042", Verdict = UnitTestReportItem.Regression, Message = "Check failed" });
        var answer = FinalReport.UnitTests(report);
        Assert.DoesNotContain("Already announced", answer);
        Assert.Contains("New test was not found", answer);
        Assert.Contains("Check failed", answer);
        Assert.DoesNotContain("Already announced", UnitTestStage.Describe(report));
    }

    private sealed class LiveObserver : ILiveProgressObserver
    {
        public Guid Id { get; private set; }
        public RecordingObserver Received { get; } = new();
        public void Bind(Guid threadId) => Id = threadId;
        public Task OnProgressAsync(string line, CancellationToken cancellationToken) => Received.OnProgressAsync(line, cancellationToken);
        public Task OnFinalDeltaAsync(string delta, CancellationToken cancellationToken) => Received.OnFinalDeltaAsync(delta, cancellationToken);
    }
}
