using System.Diagnostics;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public class ThreadBenchmarkTests
{
    [Fact]
    public void Resume_keeps_early_execution_and_adds_reuse_without_replacing_the_initial_schedule()
    {
        string paused;
        using (var benchmark = new ThreadBenchmark(new Stopwatch(), null))
        {
            benchmark.Path("standard");
            benchmark.ToolRead(false);
            benchmark.ToolRead(true);
            benchmark.ContextReused(40);
            benchmark.ExecutionStarted();
            benchmark.ExecutionSchedule(25, 70);
            paused = benchmark.Save(null);
        }

        using var resumed = new ThreadBenchmark(new Stopwatch(), paused);
        resumed.ToolRead(true);
        resumed.ContextReused(60);
        resumed.ExecutionStarted();
        resumed.ExecutionSchedule(100, 120);
        resumed.Path("deep");
        resumed.Path("not-a-workflow-key");
        var workflow = ThreadBenchmark.Read(resumed.Save(200))!.Workflow!;

        Assert.Equal("deep", workflow.Path);
        Assert.Equal(3L, workflow.ToolReads);
        Assert.Equal(2L, workflow.ReusedToolReads);
        Assert.Equal(100L, workflow.ReusedContextChars);
        Assert.Equal(0L, workflow.FirstExecutionMs);
        Assert.Equal(25L, workflow.CriticalPathMs);
        Assert.Equal(70L, workflow.IdleSlotMs);
        Assert.Null(workflow.PausedActiveMs);
    }

    [Fact]
    public void First_execution_after_resume_includes_work_before_pause_without_counting_the_pause()
    {
        const string paused = """{"Usage":[],"Workflow":{"PausedActiveMs":150}}""";
        using var resumed = new ThreadBenchmark(new Stopwatch(), paused);
        resumed.ExecutionStarted();

        Assert.Equal(150L, ThreadBenchmark.Read(resumed.Save(200))!.Workflow!.FirstExecutionMs);
    }

    [Fact]
    public void Executor_timing_belongs_only_to_the_node_that_supplied_the_first_usable_answer()
    {
        using var benchmark = new ThreadBenchmark(new Stopwatch(), null);
        var executor = new AiNode { Id = Guid.NewGuid(), Name = "Executor", Model = "executor", Role = NodeRole.Executor };
        benchmark.StartExecutors("test-scope");
        benchmark.Executing("T1", "edit");
        benchmark.Reply(executor, new("", [], "stop", 15, 5), TimeSpan.FromMilliseconds(5));
        benchmark.ExecutorFinished("T1", executor.Id, "edit", 15);
        benchmark.Executing("T2", "edit");
        benchmark.Reply(executor, new("", [], "stop", 15, 5), TimeSpan.FromMilliseconds(5));
        benchmark.ExecutorFinished("T2", Guid.NewGuid(), "edit", 30);

        var tasks = ThreadBenchmark.Read(benchmark.Save(200))!.ExecutorEvidence!.Tasks;
        Assert.Equal(15L, Assert.Single(tasks, task => task.TaskKey == "T1").DurationMs);
        Assert.Null(Assert.Single(tasks, task => task.TaskKey == "T2").DurationMs);
    }

    [Fact]
    public void Resumed_usage_counts_cached_input_once_and_excludes_calls_after_the_answer()
    {
        var node = new AiNode { Name = "Planner", Model = "model", Role = NodeRole.Planner };
        string paused;
        using (var initial = new ThreadBenchmark(new Stopwatch(), null))
        {
            initial.Reply(node, new("", [], "stop", 80, 5, 60), TimeSpan.Zero);
            paused = initial.Save(null);
        }
        using var resumed = new ThreadBenchmark(new Stopwatch(), paused);
        resumed.Reply(node, new("", [], "stop", 20, 10, 10), TimeSpan.Zero);
        var saved = ThreadBenchmark.Read(resumed.Save(200))!;
        resumed.Reply(node, new("", [], "stop", 1, 1), TimeSpan.Zero);
        Assert.Equal(new AIThread.Common.DTOs.ThreadTokenUsage(100, 15, 70), saved.TokenUsage);
        Assert.Equal(saved.TokenUsage, resumed.TokenUsage());
    }

    [Fact]
    public void Legacy_pause_cannot_supply_time_to_first_execution_but_new_work_is_recorded()
    {
        const string paused = """{"Usage":[],"BeforePlannerMs":120}""";
        Assert.Null(ThreadBenchmark.Read(paused)!.Workflow);
        using var resumed = new ThreadBenchmark(new Stopwatch(), paused);
        resumed.ExecutionStarted();
        resumed.ToolRead(false);
        var workflow = ThreadBenchmark.Read(resumed.Save(200))!.Workflow!;

        Assert.Null(workflow.FirstExecutionMs);
        Assert.Null(workflow.CriticalPathMs);
        Assert.Equal(1L, workflow.ToolReads);
    }
}
