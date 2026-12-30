using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Data.Cache;
using AIThread.Data.Memory;
using AIThread.Service.Business;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class BusinessMemoryConflictTests
{
    [Fact]
    public async Task Conflicting_wiki_pages_wait_for_confirmation_before_committing_a_dependent_edit()
    {
        await using var harness = await OrchestrationHarness.CreateAsync(s => s.EarlyExecution = true, services =>
        {
            services.AddSingleton(_ => new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance));
            services.AddSingleton(sp => new SwitchableShortMemoryStore(sp.GetRequiredService<RedisConnectionProvider>(),
                "127.0.0.1:1", NullLoggerFactory.Instance));
            services.AddSingleton<IMemoryService, MemoryService>();
        });
        const string key = "github.com/org/demo";
        const string file = "src/OrderPolicy.cs";
        const string before = "public static class OrderPolicy { public const int HoldDays = 14; }";
        const string after = "public static class OrderPolicy { public const int HoldDays = 21; }";
        const string firstTitle = "Order hold policy";
        const string secondTitle = "Order operations policy";
        const string originalRule = "Hold all incoming orders for 7 calendar days.";
        const string firstRule = "Hold all incoming orders for 10 calendar days.";
        const string secondRule = "Hold all incoming orders for 21 calendar days.";
        const string session = "wiki-conflict";
        await harness.Service<IProjectService>().SetKeyAsync(harness.ProjectId, key);
        harness.Project.Write(file, before);
        await harness.AddStandardNodesAsync();

        var wiki = harness.Service<IBusinessPageStore>();
        var draft = new BusinessPageDraft(null, key, "Demo", "Order", firstTitle, null, "Order", originalRule,
            true, null, BusinessEditKind.Manual, "Editor", null, []);
        var first = await wiki.SaveAsync(draft, default);
        first = await wiki.SaveAsync(draft with { Id = first.Id, Content = firstRule, ExpectedVersion = first.Version }, default);
        var second = await wiki.SaveAsync(draft with { Title = secondTitle, Content = secondRule }, default);
        var firstCitation = $"{first.Id}, v2";
        var secondCitation = $"{second.Id}, v1";

        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.ReadMemory, new { ids = new[] { first.Id, second.Id } }))
            .On(ScriptedAgent.Planner, call =>
            {
                // The two page-local versions are evidence, not authority to pick v2 over v1.
                Assert.Contains("current revision of the same page", call.System);
                Assert.Contains("do not establish precedence", call.System);
                Assert.Contains("ask the developer which rule applies", call.System);
                Assert.Contains("commit dependent tasks early", call.System);
                Assert.Contains(PlannerTools.CommitTasks, call.ToolNames!);
                var evidence = LastToolResult(call);
                Assert.Contains($"({firstCitation})\n{firstRule}", evidence);
                Assert.Contains($"({secondCitation})\n{secondRule}", evidence);
                Assert.DoesNotContain(originalRule, evidence);
                return router.Tool(PlannerTools.AskUser, new
                {
                    question = $"Which order hold rule applies: {firstTitle} ({firstCitation}) or {secondTitle} ({secondCitation})?",
                    options = new[] { new { label = firstTitle }, new { label = secondTitle } }
                });
            })
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains($"option 2: {secondTitle}", LastToolResult(call));
                return router.Tool(PlannerTools.ReadFile, new { path = file });
            })
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.CommitTasks, new
            {
                summary = "Apply the confirmed order operations policy.",
                tasks = new[] { Step("T1", file, "Set HoldDays to 21 calendar days.") }
            }))
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("Batch 1 committed: T1", LastToolResult(call));
                return router.SubmitPlan(new ThreadPlan { Answer = "No additional changes are needed." });
            })
            .OnExecutor(file, ScriptedRouter.Edit(before, after, "Applied the confirmed hold duration."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Incoming orders are held for 21 calendar days."));

        var (pending, observer) = await harness.RunAsync("Update the order hold duration to match the wiki policy.", ThreadSource.Telegram, session);

        Assert.True(pending.Status == ThreadStatus.AwaitingInput, pending.FinalText);
        Assert.Contains(firstCitation, observer.Final);
        Assert.Contains(secondCitation, observer.Final);
        Assert.Empty((await harness.LoadThreadAsync(pending.ThreadId)).Tasks);
        Assert.Empty(router.CallsTo(ScriptedAgent.Executor));
        Assert.Equal(before, harness.ReadFile(file));

        var (completed, _) = await harness.RunAsync("2", ThreadSource.Telegram, session);

        Assert.Equal(pending.ThreadId, completed.ThreadId);
        Assert.True(completed.Status == ThreadStatus.Completed, completed.FinalText);
        Assert.Equal(after, harness.ReadFile(file));
        Assert.Equal(ThreadTaskStatus.Succeeded, Assert.Single((await harness.LoadThreadAsync(completed.ThreadId)).Tasks).Status);
    }

    private static string LastToolResult(RouterCall call) => call.Messages.OfType<JsonObject>()
        .Last(m => m["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();
}
