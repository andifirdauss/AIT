using System.Text.Json.Nodes;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class ChangeEvidenceTests
{
    [Fact]
    public async Task Partial_edits_remain_history_even_when_the_model_claims_a_complete_feature()
    {
        using var language = Lang.Use("en");
        await using var harness = await CreateAsync();
        var router = harness.Router;
        const string ui = "src/discount.js";
        const string claim = "The entire discount feature is verified and released.";
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
        {
            Summary = "Change the API and the UI for discounts.",
            Tasks = [Step("T1", GreeterFile, "Change the API."), Step("T2", ui, "Create the UI.", "create", "T1")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "API updated."))
          .OnExecutor(ui, _ => throw new NineRouterException("Unavailable", 503))
          .On(ScriptedAgent.Wrapper, ScriptedRouter.Text(claim))
          .On(ScriptedAgent.MemoryExtractor, ScriptedRouter.Text($$$"""
              {"entry":{"title":"{{{claim}}}","feature":"{{{claim}}}","module":"Discount","validation":["UI enforces 20%"],"keywords":["Customer"]}}
              """));

        var (result, _) = await harness.RunAsync("Change the discount in the API and the UI");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        var entry = Assert.Single(harness.Memory.Saved).Request;
        Assert.Contains("1/2", entry.Description);
        Assert.Contains(GreeterFile, entry.Description);
        Assert.Contains(ui, entry.Description);
        Assert.DoesNotContain(claim, entry.Description);
        Assert.DoesNotContain("UI enforces 20%", entry.Description);
        var evidence = Evidence(Assert.Single(router.CallsTo(ScriptedAgent.MemoryExtractor)).LastUser, "# AIT evidence\n");
        Assert.Equal(1, evidence["succeeded"]!.GetValue<int>());
        Assert.Equal("not_run", evidence["verification"]!.GetValue<string>());
        Assert.True(evidence["needsConfirmation"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("failed", "passed", false, true)]
    [InlineData("passed", "blocked", false, true)]
    [InlineData("passed", "passed", true, true)]
    [InlineData("passed", "passed", false, false)]
    public async Task Wiki_uses_saved_verdicts_not_just_the_label_or_reply(string unit, string app, bool emptyCheck, bool uncertain)
    {
        using var language = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model");
        const string key = "github.com/org/eep";
        await using var db = await harness.CreateDbAsync();
        await db.Projects.Where(p => p.Id == harness.ProjectId).ExecuteUpdateAsync(p => p.SetProperty(x => x.ProjectKey, key));
        var thread = new ThreadRun
        {
            ProjectId = harness.ProjectId, Status = ThreadStatus.Completed, Prompt = "Change the discount for customers.",
            FinalResponse = "All done.", VerificationJson = new VerificationReport
            {
                Outcome = VerificationReport.Passed,
                Rounds = emptyCheck ? [] : [new VerificationRound { Build = new BuildRoundReport { Status = "passed", Output = "private-output" } }]
            }.ToJson(),
            UnitTestJson = new UnitTestReport { Outcome = unit }.ToJson(),
            TestingJson = new TestingReport { Outcome = app, Level = TestPlan.Ui, LoginUser = "private-user" }.ToJson(),
            Tasks = [new ThreadTask { Order = 1, TaskKey = "T1", FilePath = "Discount.cs", Status = ThreadTaskStatus.Succeeded }]
        };
        db.Threads.Add(thread);
        await db.SaveChangesAsync();
        harness.Router.On(ScriptedAgent.BusinessRouter, ScriptedRouter.Text(
            """{"pages":[{"id":null,"module":"Discount","title":"Discounts","threads":["T1"]}]}"""))
            .On(ScriptedAgent.BusinessWriter, ScriptedRouter.Text(
                """{"content":"# Discounts\n\nThe discount is applied to customers.","summary":"Customer discounts"}"""));
        var run = await harness.Service<IBusinessDigestRunner>().RunProjectAsync(harness.ProjectId, default);
        Assert.Empty(run.Warnings);
        foreach (var agent in new[] { ScriptedAgent.BusinessRouter, ScriptedAgent.BusinessWriter })
        {
            var text = Assert.Single(harness.Router.CallsTo(agent)).LastUser;
            var evidence = Evidence(text, "AIT evidence: ");
            Assert.Equal(unit, evidence["unitTests"]!.GetValue<string>());
            Assert.Equal(app, evidence["testing"]!.GetValue<string>());
            Assert.Equal(uncertain, evidence["needsConfirmation"]!.GetValue<bool>());
            Assert.DoesNotContain("private-", text);
        }
        var page = await db.BusinessPages.SingleAsync();
        Assert.Equal(uncertain, page.Content.Contains("Needs confirmation"));
        Assert.Equal(uncertain, page.Summary!.Contains("Needs confirmation"));
    }

    private static JsonObject Evidence(string text, string heading) => JsonNode.Parse(text.Split(heading)[1].Split('\n')[0])!.AsObject();
}
