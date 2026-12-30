using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

// AiNode.FallbackNodeId: an unavailable node hands the same call to the fallback chosen for it, and only to that one.
public class NodeFallbackTests
{
    [Fact]
    public async Task Without_a_fallback_a_rate_limited_planner_fails_the_thread_even_with_other_planners_active()
    {
        await using var harness = await CreateAsync(addNodes: false);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-main", priority: 1);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-other", priority: 2);
        harness.Router.On(ScriptedAgent.Planner, _ => throw new NineRouterException("Too many requests", 429));

        var (result, _) = await harness.RunAsync("Halo?");

        Assert.Equal(ThreadStatus.Failed, result.Status);
        Assert.Equal(["planner-main"], harness.Router.CallsTo(ScriptedAgent.Planner).Select(c => c.Model));
        Assert.Contains("Too many requests", (await harness.LoadThreadAsync(result.ThreadId)).Error);
    }

    [Fact]
    public async Task Fallback_chain_is_followed_until_a_node_answers()
    {
        await using var harness = await CreateAsync(addNodes: false);
        var third = await harness.AddNodeAsync(NodeRole.Planner, "planner-3", isActive: false);
        var second = await harness.AddNodeAsync(NodeRole.Planner, "planner-2", isActive: false, fallbackNodeId: third.Id);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-1", fallbackNodeId: second.Id);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, _ => throw new NineRouterException("Overloaded", 529))
            .On(ScriptedAgent.Planner, _ => throw new NineRouterException("Timeout", 408))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Jawab.", Answer = "Dijawab node ketiga." }));

        var (result, observer) = await harness.RunAsync("Halo?");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(["planner-1", "planner-2", "planner-3"], router.CallsTo(ScriptedAgent.Planner).Select(c => c.Model));
        Assert.Equal(2, observer.Lines.Count(l => l.Contains("Beralih ke model cadangan")));
        Assert.DoesNotContain(observer.Lines, l => l.Contains("planner-2") || l.Contains("planner-3"));
        Assert.Equal("planner-3", (await harness.LoadThreadAsync(result.ThreadId)).PlannerModel);
    }

    [Fact]
    public async Task An_available_executor_takes_precedence_over_a_paused_high_priority_model()
    {
        await using var harness = await CreateAsync(addNodes: false);
        await harness.AddNodeAsync(NodeRole.Planner, "planner");
        await harness.AddNodeAsync(NodeRole.Executor, "limited", priority: 1);
        await harness.AddNodeAsync(NodeRole.Executor, "available", priority: 100);
        await Assert.ThrowsAsync<NineRouterException>(() => harness.Service<IModelHealth>().ExecuteAsync("limited", false,
            () => throw new NineRouterException("limited", 429), default));
        harness.Router.On(ScriptedAgent.Planner, harness.Router.SubmitPlan(new ThreadPlan
        {
            Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Return Halo")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"));
        var (result, _) = await harness.RunAsync("Change the greeting");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal("available", Assert.Single(harness.Router.Calls, c => c.Model is "limited" or "available").Model);
    }

    [Fact]
    public async Task Executor_hands_its_task_to_an_inactive_backup_node()
    {
        await using var harness = await CreateAsync(addNodes: false);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model");
        var backup = await harness.AddNodeAsync(NodeRole.Executor, "executor-backup", isActive: false);
        await harness.AddNodeAsync(NodeRole.Executor, "executor-main", fallbackNodeId: backup.Id);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Sapaan jadi Halo.",
                Tasks = [Step("T1", GreeterFile, "Return \"Halo\".")]
            }))
            .OnExecutor(GreeterFile, _ => throw new NineRouterException("Too many requests", 429))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Sapaan diganti."));

        var (result, observer) = await harness.RunAsync("Sapaan jadi Halo");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains(HalloLine, harness.ReadFile(GreeterFile));
        Assert.Equal(["executor-main", "executor-backup"], router.CallsTo(ScriptedAgent.Executor).Select(c => c.Model));
        Assert.Contains(observer.Lines, l => l.Contains("Beralih ke model cadangan") && l.Contains("Batas penggunaan"));
        Assert.DoesNotContain(observer.Lines, l => l.Contains("429") || l.Contains("executor-backup"));

        var task = Assert.Single((await harness.LoadThreadAsync(result.ThreadId)).Tasks);
        Assert.Equal(ThreadTaskStatus.Succeeded, task.Status);
        Assert.Equal("executor-backup", task.Model);
        Assert.Equal(backup.Id, task.NodeId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saturated_backup_frees_the_original_executor_and_limits_corrections(bool cancelWhileQueued)
    {
        var slots = new NodeConcurrencyLimiter();
        var observed = new ObservedLimiter(slots);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: services =>
            services.AddSingleton<INodeConcurrencyLimiter>(observed));
        harness.Project.Write(GreeterFile, Greeter);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model");
        var backup = await AddExecutorAsync("Backup");
        var main = await AddExecutorAsync("Main", backup.Id);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = cancellation.Token;
        using var busy = await slots.AcquireAsync(backup, token);
        Task<NodeSlot>? otherTask = null;
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Sapaan jadi Halo.",
                Tasks = [Step("T1", GreeterFile, "Return Halo.")]
            }))
            .OnExecutor(GreeterFile, _ => throw new NineRouterException("Too many requests", 429))
            .OnExecutor(GreeterFile, _ =>
            {
                // Another task is already waiting when the invalid answer gives back the backup slot.
                otherTask = slots.AcquireAsync(backup, token);
                return ScriptedRouter.Text("Not an edit.");
            })
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Sapaan diganti."));

        var run = harness.RunAsync("Sapaan jadi Halo", cancellationToken: token);
        Assert.Equal(backup.Id, await observed.Waiting.Task.WaitAsync(token));
        Assert.Equal([main.Model], router.CallsTo(ScriptedAgent.Executor).Select(c => c.Model));
        Assert.Equal(1, slots.Available(main));
        using var reused = await slots.AcquireAsync(main, token);
        Assert.Equal(0, slots.Available(backup));

        if (cancelWhileQueued)
        {
            cancellation.Cancel();
            Assert.Equal(ThreadStatus.Cancelled, (await run).Result.Status);
            Assert.Single(router.CallsTo(ScriptedAgent.Executor));
            Assert.Equal(0, slots.Available(backup));
            busy.Dispose();
        }
        else
        {
            observed.Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            busy.Dispose();
            Assert.Equal(backup.Id, await observed.Waiting.Task.WaitAsync(token));
            Assert.Equal([main.Model, backup.Model], router.CallsTo(ScriptedAgent.Executor).Select(c => c.Model));
            using (await otherTask!.WaitAsync(token)) Assert.Equal(0, slots.Available(backup));

            var (result, _) = await run;
            Assert.Equal(ThreadStatus.Completed, result.Status);
            Assert.Equal([main.Model, backup.Model, backup.Model], router.CallsTo(ScriptedAgent.Executor).Select(c => c.Model));
            var task = Assert.Single((await harness.LoadThreadAsync(result.ThreadId)).Tasks);
            Assert.Equal(2, task.Attempts);
            Assert.Equal(backup.Id, task.NodeId);
            Assert.Contains(HalloLine, harness.ReadFile(GreeterFile));
        }

        Assert.Equal(0, slots.Available(main)); // The original task must not release the new holder's slot.
        reused.Dispose();
        Assert.Equal(1, slots.Available(main));
        Assert.Equal(1, slots.Available(backup));

        var sample = Assert.Single(await harness.Benchmark.GetPlannerThreadsAsync()).Measurement!;
        var source = Assert.Single(sample.Usage, row => row.Role == NodeRole.Executor && row.Model == main.Model);
        var target = Assert.Single(sample.Usage, row => row.Role == NodeRole.Executor && row.Model == backup.Model);
        Assert.Equal((0, 0L, 1, 0), (source.Replies, source.Tokens, source.Fallbacks, source.Corrections));
        Assert.Equal(cancelWhileQueued ? (0, 0L, 0, 0) : (2, 40L, 0, 1),
            (target.Replies, target.Tokens, target.Fallbacks, target.Corrections));

        async Task<AiNode> AddExecutorAsync(string name, Guid? fallback = null)
        {
            var saved = await harness.Nodes.CreateAsync(Save(name, NodeRole.Executor, fallback) with { MaxConcurrency = 1 });
            return (await harness.Nodes.GetNodeAsync(saved.Id))!;
        }
    }

    [Fact]
    public async Task Rate_limit_after_a_delta_releases_the_reservation_without_switching()
    {
        await using var harness = await CreateAsync(addNodes: false);
        var backup = await harness.AddNodeAsync(NodeRole.Executor, "backup");
        var main = await harness.AddNodeAsync(NodeRole.Executor, "main", fallbackNodeId: backup.Id);
        var slots = harness.Service<INodeConcurrencyLimiter>();
        using var reserved = await slots.AcquireAsync(main, CancellationToken.None);
        harness.Router.On(ScriptedAgent.Other, ScriptedRouter.Text("Partial answer"));
        var caller = harness.Service<INodeCaller>();
        var error = await Assert.ThrowsAsync<NineRouterException>(() => caller.ChatAsync(main,
            node => Task.FromResult(new ChatCompletionRequest { Model = node.Model, Messages = [ChatMessages.User("Hello")] }),
            CancellationToken.None, onDelta: _ => throw new NineRouterException("Too many requests", 429), initialSlot: reserved));

        Assert.Equal(429, error.StatusCode);
        Assert.Equal(main.Model, Assert.Single(harness.Router.Calls).Model);
        Assert.Equal(main.MaxConcurrency, slots.Available(main));
        Assert.Equal(backup.MaxConcurrency, slots.Available(backup));
    }

    [Fact]
    public async Task Request_failure_returns_the_reserved_slot_before_the_engine_disposes_it()
    {
        await using var harness = await CreateAsync(addNodes: false);
        var main = await harness.AddNodeAsync(NodeRole.Executor, "main");
        var slots = harness.Service<INodeConcurrencyLimiter>();
        using var reserved = await slots.AcquireAsync(main, CancellationToken.None);
        var caller = harness.Service<INodeCaller>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => caller.ChatAsync(main,
            _ => throw new InvalidOperationException("Cannot build request"), CancellationToken.None, initialSlot: reserved));

        Assert.Empty(harness.Router.Calls);
        Assert.Equal(main.MaxConcurrency, slots.Available(main));
    }

    [Fact]
    public async Task Wrapper_and_reviewer_fall_back_too()
    {
        await using var harness = await CreateAsync(addNodes: false);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model");
        await harness.AddNodeAsync(NodeRole.Executor, "executor-model");
        var wrapperBackup = await harness.AddNodeAsync(NodeRole.Wrapper, "wrapper-backup", isActive: false);
        await harness.AddNodeAsync(NodeRole.Wrapper, "wrapper-main", fallbackNodeId: wrapperBackup.Id);
        var reviewerBackup = await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer-backup", isActive: false);
        await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer-main", fallbackNodeId: reviewerBackup.Id);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Sapaan jadi Halo.",
                Tasks = [Step("T1", GreeterFile, "Return \"Halo\".")]
            }))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Sapaan diganti."))
            .On(ScriptedAgent.Reviewer, _ => throw new NineRouterException("Service unavailable", 503))
            .On(ScriptedAgent.Reviewer, ScriptedRouter.Text("""{"approved": true, "summary": "Oke.", "issues": []}"""))
            .On(ScriptedAgent.Wrapper, _ => throw new NineRouterException("Bad gateway", 502))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Ringkasan dari wrapper cadangan."));

        var (result, observer) = await harness.RunAsync("Sapaan jadi Halo");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("Ringkasan dari wrapper cadangan.", observer.Final);
        Assert.Equal(["reviewer-main", "reviewer-backup"], router.CallsTo(ScriptedAgent.Reviewer).Select(c => c.Model));

        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Equal("wrapper-backup", thread.WrapperModel);
        Assert.Equal("Ringkasan dari wrapper cadangan.", thread.FinalResponse);
        Assert.Contains("\"outcome\": \"passed\"", thread.VerificationJson);
    }

    [Fact]
    public async Task Errors_that_are_not_about_availability_do_not_switch_nodes()
    {
        await using var harness = await CreateAsync(addNodes: false);
        var backup = await harness.AddNodeAsync(NodeRole.Planner, "planner-backup", isActive: false);
        await harness.AddNodeAsync(NodeRole.Planner, "planner-main", fallbackNodeId: backup.Id);
        harness.Router.On(ScriptedAgent.Planner, _ => throw new NineRouterException("Invalid request", 400));

        var (result, _) = await harness.RunAsync("Halo?");

        Assert.Equal(ThreadStatus.Failed, result.Status);
        Assert.Single(harness.Router.CallsTo(ScriptedAgent.Planner));
    }

    [Fact]
    public async Task Saving_a_node_rejects_cycles_other_roles_and_itself()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var a = await nodes.CreateAsync(Save("A", NodeRole.Executor));
        var b = await nodes.CreateAsync(Save("B", NodeRole.Executor, a.Id));
        var c = await nodes.CreateAsync(Save("C", NodeRole.Executor, b.Id));
        var wrapper = await nodes.CreateAsync(Save("W", NodeRole.Wrapper));

        Assert.Equal("A", b.FallbackNodeName);

        var cycle = await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateAsync(a.Id, Save("A", NodeRole.Executor, c.Id)));
        Assert.Contains("berputar", cycle.Message);
        var role = await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateAsync(a.Id, Save("A", NodeRole.Executor, wrapper.Id)));
        Assert.Contains("role", role.Message);
        await Assert.ThrowsAsync<AppValidationException>(() => nodes.UpdateAsync(a.Id, Save("A", NodeRole.Executor, a.Id)));
    }

    [Fact]
    public async Task Deleting_or_moving_a_backup_clears_the_references_to_it()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var a = await nodes.CreateAsync(Save("A", NodeRole.Executor));
        var b = await nodes.CreateAsync(Save("B", NodeRole.Executor, a.Id));
        var c = await nodes.CreateAsync(Save("C", NodeRole.Executor));
        var d = await nodes.CreateAsync(Save("D", NodeRole.Executor, c.Id));

        Assert.True(await nodes.DeleteAsync(a.Id));
        Assert.Null((await nodes.GetAsync(b.Id))!.FallbackNodeId);

        await nodes.UpdateAsync(c.Id, Save("C", NodeRole.Reviewer));
        Assert.Null((await nodes.GetAsync(d.Id))!.FallbackNodeId);
    }

    [Fact]
    public async Task One_node_becomes_the_fallback_of_every_node_with_its_role()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var a = await nodes.CreateAsync(Save("A", NodeRole.Executor));
        var b = await nodes.CreateAsync(Save("B", NodeRole.Executor));
        var c = await nodes.CreateAsync(Save("C", NodeRole.Executor));
        var wrapper = await nodes.CreateAsync(Save("W", NodeRole.Wrapper));
        // A already falls back to B; widening B's choice to the role keeps that link.
        await nodes.UpdateAsync(a.Id, Save("A", NodeRole.Executor, b.Id));

        Assert.Equal(1, await nodes.SetFallbackForRoleAsync(a.Id, b.Id));

        Assert.Equal(b.Id, (await nodes.GetAsync(a.Id))!.FallbackNodeId);
        Assert.Equal(b.Id, (await nodes.GetAsync(c.Id))!.FallbackNodeId);
        // The fallback node itself is left alone, so its own chain keeps working.
        Assert.Null((await nodes.GetAsync(b.Id))!.FallbackNodeId);
        Assert.Null((await nodes.GetAsync(wrapper.Id))!.FallbackNodeId);
        Assert.Equal(0, await nodes.SetFallbackForRoleAsync(a.Id, b.Id));
    }

    [Fact]
    public async Task Bulk_fallback_refuses_a_chain_that_loops_back()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var a = await nodes.CreateAsync(Save("A", NodeRole.Reviewer));
        var b = await nodes.CreateAsync(Save("B", NodeRole.Reviewer));
        var c = await nodes.CreateAsync(Save("C", NodeRole.Reviewer));
        // A → B already exists; making A the fallback of the whole role would close the loop A → B → A.
        await nodes.UpdateAsync(a.Id, Save("A", NodeRole.Reviewer, b.Id));

        var loop = await Assert.ThrowsAsync<AppValidationException>(() => nodes.SetFallbackForRoleAsync(c.Id, a.Id));
        Assert.Contains("berputar", loop.Message);
        // Nothing was written: A keeps B, B and C stay without a fallback.
        Assert.Equal(b.Id, (await nodes.GetAsync(a.Id))!.FallbackNodeId);
        Assert.Null((await nodes.GetAsync(b.Id))!.FallbackNodeId);
        Assert.Null((await nodes.GetAsync(c.Id))!.FallbackNodeId);
    }

    [Fact]
    public async Task Bulk_fallback_rejects_another_role_and_clears_the_role_when_empty()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var nodes = harness.Nodes;
        var a = await nodes.CreateAsync(Save("A", NodeRole.Reviewer));
        var b = await nodes.CreateAsync(Save("B", NodeRole.Reviewer, a.Id));
        var executor = await nodes.CreateAsync(Save("E", NodeRole.Executor));

        var mismatch = await Assert.ThrowsAsync<AppValidationException>(() => nodes.SetFallbackForRoleAsync(a.Id, executor.Id));
        Assert.Contains("role", mismatch.Message);
        var itself = await Assert.ThrowsAsync<AppValidationException>(() => nodes.SetFallbackForRoleAsync(a.Id, a.Id));
        Assert.Contains("dirinya sendiri", itself.Message);
        Assert.Null(await nodes.SetFallbackForRoleAsync(Guid.NewGuid(), a.Id));

        Assert.Equal(1, await nodes.SetFallbackForRoleAsync(a.Id, null));
        Assert.Null((await nodes.GetAsync(b.Id))!.FallbackNodeId);
    }

    // Observe actual, pending waits rather than guessing when another task reached the semaphore.
    private sealed class ObservedLimiter(INodeConcurrencyLimiter slots) : INodeConcurrencyLimiter
    {
        public TaskCompletionSource<Guid> Waiting { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Available(AiNode node) => slots.Available(node);

        public Task<NodeSlot> AcquireAsync(AiNode node, CancellationToken cancellationToken)
        {
            var pending = slots.AcquireAsync(node, cancellationToken);
            if (!pending.IsCompleted) Waiting.TrySetResult(node.Id);
            return pending;
        }
    }

    private static SaveNodeRequest Save(string name, NodeRole role, Guid? fallbackNodeId = null) =>
        new(name, role, $"{name.ToLowerInvariant()}-model", null, 4096, 2, 100, null, true, null, fallbackNodeId);
}
