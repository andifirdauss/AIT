using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public sealed class AdaptivePlanningTests
{
    [Fact]
    public async Task A_question_cannot_turn_into_a_write_after_a_clarification()
    {
        await using var h = await CreateAsync();
        var edit = new ThreadPlan { Summary = "Edit greeting", Tasks = [Step("T1", GreeterFile, "Change greeting")] };
        h.Router.On(ScriptedAgent.Planner, h.Router.Tool(PlannerTools.AskUser, new
            { question = "Which method?", options = new[] { new { label = "Hello" }, new { label = "Bye" } } }))
            .On(ScriptedAgent.Planner, h.Router.Tool(PlannerTools.CommitTasks, edit))
            .On(ScriptedAgent.Planner, h.Router.SubmitPlan(edit))
            .On(ScriptedAgent.Planner, ScriptedRouter.Text(edit.ToJson()))
            .On(ScriptedAgent.Planner, ScriptedRouter.Text("Hello returns Hi."));
        var (ask, _) = await h.RunAsync($"Explain the greeting in {GreeterFile}", ThreadSource.ClaudeCode, "explain");
        Assert.Equal(ThreadStatus.AwaitingInput, ask.Status);
        var (answer, _) = await h.RunAsync("1", ThreadSource.ClaudeCode, "explain");
        Assert.Equal(ask.ThreadId, answer.ThreadId);
        Assert.Contains("Hello returns Hi.", answer.FinalText);
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
        Assert.Empty((await h.LoadThreadAsync(ask.ThreadId)).Tasks);
        Assert.Equal(Greeter, File.ReadAllText(Path.Combine(h.Project.Root, GreeterFile)));
        Assert.All(h.Router.CallsTo(ScriptedAgent.Planner), c =>
        {
            Assert.DoesNotContain(PlannerTools.RunCommand, c.ToolNames!);
            Assert.DoesNotContain(PlannerTools.CommitTasks, c.ToolNames!);
            Assert.Contains(PlannerTools.ReadFile, c.ToolNames!);
        });
    }

    [Fact]
    public async Task A_named_method_in_a_large_file_is_available_for_a_compound_request()
    {
        await using var h = await CreateAsync();
        h.Project.Write(GreeterFile, string.Concat(Enumerable.Repeat("// unrelated padding\n", 350)) + Greeter);
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan
            { Summary = "Change greeting", Tasks = [Step("T1", GreeterFile, "Change greeting")] }))
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Updated"))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Updated."));
        var (answer, _) = await h.RunAsync($"Jelaskan lalu ubah method Hello di {GreeterFile} agar menyapa dalam bahasa Indonesia.");
        Assert.Equal(ThreadStatus.Completed, answer.Status);
        var call = Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Contains(HelloLine.Trim(), call.LastUser);
        Assert.DoesNotContain("unrelated padding", call.LastUser);
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
    }

    [Fact]
    public async Task A_label_edit_runs_directly_on_the_named_template()
    {
        await using var h = await CreateAsync();
        const string file = "src/Form.html";
        h.Project.Write(file, "<button>Svae</button>");
        h.Router.OnExecutor(file, ScriptedRouter.Edit("<button>Svae</button>", "<button>Save</button>", "Spelling"))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Corrected."));
        var (result, _) = await h.RunAsync($"Fix the typo in the label in {file}: Svae to Save.");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal("<button>Save</button>", h.ReadFile(file));
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Planner));
    }

    [Theory]
    [InlineData("Refactor across projects", GreeterFile)]
    [InlineData("Sesuaikan konfigurasi", "Migrations/Adjust.cs")]
    [InlineData("Sesuaikan konfigurasi", "db/adjust.sql")]
    public async Task High_impact_batch_never_runs_before_the_final_plan(string prompt, string path)
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.EarlyExecution = true);
        await h.AddStandardNodesAsync();
        h.Project.Write(path, "// before");
        h.Router.On(ScriptedAgent.Planner, h.Router.Tool(PlannerTools.CommitTasks, new
            { summary = "Update", tasks = new[] { Step("T1", path, "Correct wording") } }))
            .On(ScriptedAgent.Planner, h.Router.Tool(PlannerTools.AskUser, new
            { question = "Which environment?", options = new[] { new { label = "Dev" }, new { label = "Staging" } } }))
            .On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Update" }))
            .OnExecutor(path, ScriptedRouter.Edit("// before", "// after", "Updated"))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Done."));
        var (ask, _) = await h.RunAsync(prompt, ThreadSource.ClaudeCode, "defer");
        Assert.Equal(ThreadStatus.AwaitingInput, ask.Status);
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
        Assert.Equal("// before", h.ReadFile(path));
        var (done, _) = await h.RunAsync("1", ThreadSource.ClaudeCode, "defer");
        Assert.Equal(ThreadStatus.Completed, done.Status);
        Assert.Equal("// after", h.ReadFile(path));
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Executor));
    }
}
