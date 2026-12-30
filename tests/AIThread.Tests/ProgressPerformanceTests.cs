using System.Diagnostics;
using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using AIThread.UI.Hosting.Chat;
using Spectre.Console;

namespace AIThread.Tests;

public sealed class ProgressPerformanceTests
{
    private static readonly DateTime Start = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Node = Guid.Parse("12345678-0000-4000-8000-112233445566");

    [Fact]
    public void Active_time_excludes_pauses_baseline_retests_duplicate_rounds_and_overlapping_tasks()
    {
        using var language = Lang.Use("en");
        var p = Completed() with
        {
            PlanningMs = 174_000, ExecutionMs = 190_000, VerificationMs = 280_000, TestingMs = 600_000,
            WrappingMs = 20_000, TotalMs = 522_000, CompletedAt = Start.AddDays(1),
            Tasks = [Task("T1", 5, 35), Task("T2", 25, 45), Task("T3", 70, 78), Task("V1-1", 80, 330, true)]
        };
        var round = new UnitTestRoundReport { Round = 1, Ran = 10, DurationMs = 228_000 };
        var checks = new VerificationReport { Rounds = [new() { Build = new() { DurationMs = 32_000 }, UnitTests = round }] };
        var tests = new UnitTestReport { BaselineMs = 300_000, Rounds = [round] };
        var sample = Sample(true) with { Workflow = new() { Performance = new(0, 0, 1, 0, 5_000, 15_000, null) } };
        var clocks = new ProgressMeasurements(132_000, 32_000, 10_000, 2, 0, sample, []);
        var result = clocks.Describe(p, checks, tests)!;
        Assert.Equal(48_000L, Assert.Single(result.Metrics, m => m.Label == "Tasks active").Ms);
        Assert.Equal(228_000L, Assert.Single(result.Metrics, m => m.Label == "Unit tests").Ms);
        Assert.Equal("Bottleneck: Unit tests · 44% of active time", Assert.Single(result.Notes));
        Assert.Contains(result.Metrics, m => m.Label == "Review wait" && m.Ms == 5_000);
        Assert.Contains(result.Metrics, m => m.Label == "Fixes" && m.Ms == 15_000);
        Assert.Contains(result.Metrics, m => m.Label == "Nodes used: 2");
    }

    [Fact]
    public void Invalid_or_partial_clocks_are_not_filled_with_residuals_or_false_percentages()
    {
        using var language = Lang.Use("en");
        var clocks = new ProgressMeasurements(null, null, null, 0, 0, null, []);
        Assert.Null(clocks.Describe(Completed() with { TotalMs = null }, null, new() { BaselineMs = 9_000 }));
        var p = Completed() with { TotalMs = 15_000, VerificationMs = 10_000, Tasks = [Task("T1", 5, 2)] };
        var tests = new UnitTestReport { Rounds = [new() { DurationMs = 8_000 }] };
        var checks = new VerificationReport { Rounds = [new() { Build = new() { DurationMs = 6_000 } }] };
        var invalid = clocks.Describe(p, checks, tests)!;
        Assert.DoesNotContain(invalid.Metrics, m => m.Stage == ThreadStatus.Executing || m.Label == "Review wait");
        Assert.DoesNotContain(invalid.Notes, n => n.Contains("Unit tests"));
        Assert.Contains("Unit tests · 53% of active time", Assert.Single(clocks.Describe(p, null, tests)!.Notes));
        Assert.Empty((clocks with { Retries = 1 }).Describe(p, checks, tests)!.Notes);
    }

    [Fact]
    public void Only_identical_ranges_and_unchanged_journaled_outputs_repeat_and_only_counts_are_saved()
    {
        using var clock = new ThreadBenchmark(new Stopwatch(), null);
        clock.FileRead("private-path", "private-content", 1, 50);
        clock.FileRead("private-path", "private-content", 1, 49);
        clock.FileRead("private-path", "changed", 1, 50);
        clock.FileRead("private-path", "changed", 1, 50);
        var id = Guid.NewGuid();
        clock.Written(id, "private-result");
        clock.Built();
        clock.Written(id, "private-result");
        clock.Built();
        clock.Written(id, null);
        clock.Built();
        clock.ReviewWait(100);
        clock.ReviewWait(120);
        clock.FixTime(150);
        var saved = clock.Save(6000, 700);
        Assert.DoesNotContain("private", saved);
        Assert.DoesNotContain(id.ToString(), saved);
        Assert.Equal(new WorkflowPerformanceDto(4, 1, 3, 1, 220, 150, 700), ThreadBenchmark.Read(saved)!.Workflow!.Performance);
    }

    [Fact]
    public void Sparse_or_unmatched_samples_do_not_imply_a_pattern()
    {
        var empty = Sample(false) with { Usage = [], ExecutorEvidence = null, Workflow = new("standard") };
        Assert.Empty(ProgressPatterns.Describe([empty, empty, empty]));
        var slow = Sample(true);
        Assert.Empty(ProgressPatterns.Describe([slow, slow, empty]));
        var different = Sample(true) with
        {
            Usage = [new(NodeRole.Planner, "different", 1, 12, 0, 100_000, 7000, 0, 0)],
            ExecutorEvidence = new("other-pool", [new("T1", Node, "other-model", "backend", true)]),
            Workflow = new("standard")
        };
        Assert.Empty(ProgressPatterns.Describe([slow, slow, different]));
    }

    [Fact]
    public void Dispatch_intervals_include_reservations_but_not_the_idle_planner_gap_or_nested_fixes()
    {
        using var language = Lang.Use("en");
        WorkflowStepDto Step(string key, long start, long end) => new(key, [], start, start, end, "m", "chosen", "Succeeded", 0, 300, 50, 0, 0);
        var sample = Sample(true) with { Workflow = new(Steps: [Step("T1", 100, 1200), Step("T2", 3000, 4200), Step("T3", 4000, 5000)]) };
        var p = Completed() with { Tasks = [Task("T1", 0, 1), Task("T2", 3, 4), Task("T3", 4, 5), Task("V1-1", 6, 9, true)] };
        var metrics = new ProgressMeasurements(null, null, null, 0, 0, sample, []).Describe(p, null, null)!.Metrics;
        Assert.Contains(metrics, m => m.Label == "Tasks active" && m.Ms == 3100);
        Assert.Contains(metrics, m => m.Label == "Node queue (cumulative)" && m.Ms == 900);
        Assert.Contains(metrics, m => m.Label == "Backend queue (cumulative)" && m.Ms == 150);
    }

    [Fact]
    public async Task Comparable_samples_are_project_scoped_bounded_to_recent_completed_first_runs_and_history_only()
    {
        using var language = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var project = new Project { Name = "Other", RootPath = Path.Combine(h.Project.Root, "other") };
        var current = Run(0, true);
        var foreign = Run(-1, true);
        foreign.ProjectId = project.Id;
        var retry = Run(-2, true);
        retry.RetryCount = 1;
        var different = Run(-3, true);
        different.BenchmarkJson = JsonSerializer.Serialize(Sample(true) with { Kind = "answer", Tasks = 0 });
        await using (var db = await h.CreateDbAsync())
        {
            db.Projects.Add(project);
            db.Threads.AddRange(current, Run(-1, true), Run(-2, false), foreign, retry, different, Run(-31, true), Run(1, true));
            await db.SaveChangesAsync();
        }
        var service = h.Service<IThreadService>();
        var live = (await service.GetProgressAsync(current.Id))!;
        Assert.DoesNotContain("performance", JsonSerializer.Serialize(live, ChatApiClient.Json));
        var history = (await service.GetProgressAsync(current.Id, history: true))!;
        Assert.DoesNotContain("private", JsonSerializer.Serialize(history));
        var performance = Assert.IsType<ProgressPerformanceDto>(history.Performance);
        Assert.Contains("Project patterns · 3 comparable threads", performance.Notes);
        Assert.Contains("Executor 12345678: corrections on 2/3 tasks", performance.Notes);
        Assert.Contains(performance.Notes, n => n.Contains("Planner") && n.EndsWith("2/3 threads"));
        Assert.Contains(performance.Notes, n => n.Contains("queue") && n.EndsWith("2/3 threads"));
        Assert.Contains(performance.Notes, n => n.Contains("file requests") && n.EndsWith("2/3 threads"));
        Assert.Contains(performance.Notes, n => n.Contains("Rebuilds") && n.EndsWith("2/3 threads"));
        Assert.DoesNotContain((await service.GetProgressAsync(retry.Id, history: true))!.Performance!.Notes, n => n.Contains("patterns"));

        ThreadRun Run(int day, bool slow) => new()
        {
            ProjectId = h.ProjectId, Status = ThreadStatus.Completed, Prompt = "private prompt",
            CreatedAt = Start.AddDays(day), CompletedAt = Start.AddDays(day).AddSeconds(120),
            BenchmarkJson = JsonSerializer.Serialize(Sample(slow)), TotalMs = 120_000,
            PlanningMs = 85_000, PlanningModelMs = slow ? 61_000 : 10_000, PlanningQueueMs = slow ? 5_500 : 0,
            VerificationJson = new VerificationReport { Command = "private command", Rounds = [new() { Build = new() { Output = "private output", Status = "passed", DurationMs = 400 } }] }.ToJson()
        };
    }

    [Fact]
    public void Native_only_shows_metrics_in_explicit_history_even_if_live_progress_is_off()
    {
        using var language = Lang.Use("en");
        var p = Completed() with { PlanningMs = 1300, TotalMs = 1500, CompletedAt = Start.AddMinutes(1) };
        p = p with { Performance = new ProgressMeasurements(1100, 100, 0, 0, 0, null, []).Describe(p, null, null) };
        var history = new ChatThreadState(p.ThreadId, history: true);
        history.Apply(p with { Enabled = false }, Start);
        var text = Render(history);
        Assert.Contains("Model response · 1s", text);
        Assert.Contains("Planner tools · 100ms", text);
        Assert.Contains("Active time · 1s", text);
        Assert.Contains("Completed · 1m00s", text);
        Assert.Contains("Bottleneck: Model response", text);
        var live = new ChatThreadState(p.ThreadId);
        live.Apply(p with { Status = ThreadStatus.Executing, CompletedAt = null }, Start);
        Assert.DoesNotContain("Model response", Render(live));
        Assert.DoesNotContain(ChatRenderer.StaticProgress(p, new HashSet<ThreadStatus>(), 80), line => line.Contains("Model response"));

        static string Render(ChatThreadState state)
        {
            var writer = new StringWriter();
            var console = AnsiConsole.Create(new AnsiConsoleSettings { Ansi = AnsiSupport.No, Out = new AnsiConsoleOutput(writer) });
            console.Profile.Width = 80;
            console.Write(new ChatRenderer(true).Progress(state, Start.AddSeconds(10), 80, 24));
            return writer.ToString();
        }
    }

    private static ThreadBenchmarkDto Sample(bool slow) => new("singleEdit", "config", null, null, 0, 1, 1, 120_000, 10, 20, 0, 0,
        [new(NodeRole.Planner, "private-model", 1, 10, 0, slow ? 61_000 : 10_000, slow ? 5_500 : 0, 0, 0)],
        new("pool", [new("T1", Node, "private-executor", "backend", slow)]),
        new("standard") { Performance = new(3, slow ? 1 : 0, 2, slow ? 1 : 0, null, null, null) });

    private static ProgressTaskDto Task(string key, int from, int until, bool fix = false) =>
        new(key, "File.cs", ThreadTaskStatus.Succeeded, Start.AddSeconds(from), Start.AddSeconds(until), fix);

    private static ThreadProgressDto Completed() => new(Guid.NewGuid(), "Demo", ThreadStatus.Completed, Start, Start.AddSeconds(1),
        null, null, null, null, null, null, null, [], null, 0, null, null, true);
}
