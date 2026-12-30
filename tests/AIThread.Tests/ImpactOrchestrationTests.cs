using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using static AIThread.Tests.ThreadOrchestratorTests;

namespace AIThread.Tests;

public class ImpactOrchestrationTests
{
    [Theory]
    [InlineData("Analisis dampak perubahan Payroll.cs tanpa edit")]
    [InlineData("What is the impact of changing Payroll.cs?")]
    [InlineData("Impact analysis only: delete Payroll.cs")]
    [InlineData("Apa dampaknya jika ubah Payroll.cs dan hapus hak akses lama?")]
    public async Task A_standalone_request_needs_no_nodes_and_cannot_commit_tasks_or_publish_to_the_wiki(string prompt)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await UnitTestCatalogTests.PrepareAsync(h);
        await h.AddNodeAsync(NodeRole.ToolsNode, "tools-not-needed");
        const string code = "class Payroll { public int Salary() => 42; }";
        h.Project.Write("Payroll.cs", code);
        h.Project.Write("Payslip.cs", "class Payslip { public int Preview() => new Payroll().Salary(); }");
        var (result, observer) = await h.RunAsync(prompt);
        var thread = await h.LoadThreadAsync(result.ThreadId);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("Payroll.cs", observer.Final);
        Assert.Contains("Payslip.cs", thread.FinalResponse);
        Assert.NotNull(thread.BusinessDigestedAt);
        Assert.Equal(code, h.ReadFile("Payroll.cs"));
        Assert.Empty(thread.Tasks);
        Assert.Empty(h.Router.Calls);
        Assert.Empty(h.Memory.Saved);
    }

    [Theory]
    [InlineData("Ubah perhitungan payroll di src/Greeter.cs", true, false)]
    [InlineData("Analisis dampak src/Greeter.cs lalu ubah sapaan", true, true)]
    [InlineData("Analyze the impact of src/Greeter.cs and implement the fix", true, true)]
    [InlineData("Ganti sapaan di src/Greeter.cs", false, false)]
    public async Task Only_requested_or_risky_changes_supply_impact_before_the_first_planner_turn(string prompt, bool expected, bool requested)
    {
        await using var h = await CreateAsync();
        var router = h.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
        {
            Summary = "Greeting", Tasks = [Step("T1", GreeterFile, "Change greeting")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Changed"))
          .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("OK"));
        var (result, observer) = await h.RunAsync(prompt);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        if (expected) Assert.Contains("# Pre-change impact analysis", Assert.Single(router.CallsTo(ScriptedAgent.Planner)).LastUser);
        else Assert.Empty(router.CallsTo(ScriptedAgent.Planner));
        Assert.Equal(requested, observer.Lines.Any(l => l.Contains("Analisis dampak") || l.Contains("Impact analysis")));
        Assert.Contains(HalloLine, h.ReadFile(GreeterFile));
    }
}
