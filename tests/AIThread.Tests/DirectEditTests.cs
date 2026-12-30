using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

public sealed class DirectEditTests
{
    [Fact]
    public async Task One_local_fix_uses_planning_model_without_planner_and_is_undoable()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.BuildEnabled = false);
        await h.AddNodeAsync(NodeRole.Planner, "planning-model");
        h.Project.Write("math.py", "def square(x):\n    return x + x\n");
        const string prompt = "Fix the square calculation in `math.py`. Keep the public signature.";
        const string previous = "The existing function should return the square of the same value.";
        h.Router.OnExecutor("math.py", call =>
        {
            Assert.Equal("planning-model", call.Model);
            Assert.Contains(prompt, call.LastUser);
            Assert.Contains(previous, call.LastUser);
            return ScriptedRouter.Edit("    return x + x", "    return x * x", "Corrected square");
        });

        var request = new ThreadRequest(ThreadSource.Dashboard, prompt, null, previous, h.Project.Root, h.ProjectId, null);
        var result = await h.Orchestrator.RunAsync(request, NullThreadObserver.Instance, default);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal("def square(x):\n    return x * x\n", h.ReadFile("math.py"));
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Executor));
        var thread = await h.LoadThreadAsync(result.ThreadId);
        Assert.Equal("direct", ThreadBenchmark.Read(thread.BenchmarkJson)!.Workflow!.Path);
        await h.Rollback.RollbackAsync(result.ThreadId);
        Assert.Equal("def square(x):\n    return x + x\n", h.ReadFile("math.py"));
    }

    [Fact]
    public async Task Documentation_files_share_a_call_and_bad_patch_is_rejected_before_write()
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => { s.BuildEnabled = false; s.ExecutorMaxRetries = 0; });
        await h.AddNodeAsync(NodeRole.Planner, "planning-model");
        await h.AddNodeAsync(NodeRole.Executor, "cheap-model");
        const string a = "class A { int Count() => 1; }\n";
        const string b = "class B { int Count() => 2; }\n";
        h.Project.Write("A.cs", a);
        h.Project.Write("B.cs", b);
        h.Router.OnExecutor("A.cs", call =>
        {
            Assert.Contains("Bayangkan gudang", call.LastUser);
            Assert.Contains("class A", call.LastUser);
            Assert.Contains("class B", call.LastUser);
            return ScriptedRouter.Text(JsonSerializer.Serialize(new
            {
                T1 = ScriptedRouter.Edit(a.TrimEnd(), "// Gudang A\n" + a.TrimEnd(), "Documented A").Content,
                T2 = ScriptedRouter.Edit(b.TrimEnd(), "class B { int Count() => 2; int Count() => 3; }", "Duplicate").Content
            }));
        }).OnExecutor("B.cs", call =>
        {
            Assert.Equal(b, h.ReadFile("B.cs"));
            Assert.Equal("planning-model", call.Model);
            return ScriptedRouter.Edit(b.TrimEnd(), "// Gudang B\n" + b.TrimEnd(), "Documented B");
        });
        var (result, _) = await h.RunAsync("Sederhanakan komentar di A.cs dan B.cs. Bayangkan gudang untuk kedua kelas.");
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal("// Gudang A\n" + a, h.ReadFile("A.cs"));
        Assert.Equal("// Gudang B\n" + b, h.ReadFile("B.cs"));
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
    }

    [Fact]
    public async Task A_documentation_follow_up_reads_current_files_only_from_its_own_session()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planning-model");
        const string file = "Sample.cs";
        const string before = "class Sample {}";
        h.Project.Write(file, before);
        var prompt = "Tambahkan komentar di Sample.cs.";
        ThreadRequest Request(string text, string session, SessionContext? context = null) =>
            new(ThreadSource.ClaudeCode, text, null, null, h.Project.Root, h.ProjectId, session, context);
        h.Router.OnExecutor(file, ScriptedRouter.Edit(before, "// First draft\n" + before, "Documented"));
        var initial = await h.Orchestrator.RunAsync(Request(prompt, "comments"), NullThreadObserver.Instance, default);
        Assert.Equal(ThreadStatus.Completed, initial.Status);

        // The checkout is back to its previous state, as after a stash; the next turn edits the current content.
        h.Project.Write(file, before);
        var history = new SessionContext(null, null, [initial.ThreadId]);
        const string followUp = "Aku stash yang tadi, bisa ulangi? Bikin informasi per blok lebih mudah dipahami.";
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "No target", Answer = "Please name the file." }));
        var unrelated = await h.Orchestrator.RunAsync(Request(followUp, "unrelated", history), NullThreadObserver.Instance, default);
        Assert.Equal(ThreadStatus.Completed, unrelated.Status);
        Assert.Equal(before, h.ReadFile(file));

        h.Router.OnExecutor(file, call =>
        {
            Assert.DoesNotContain("First draft", call.LastUser);
            return ScriptedRouter.Edit(before, "// Simpler description\n" + before, "Clarified");
        });
        var repeated = await h.Orchestrator.RunAsync(Request(followUp, "comments", history), NullThreadObserver.Instance, default);
        Assert.Equal(ThreadStatus.Completed, repeated.Status);
        Assert.Equal("// Simpler description\n" + before, h.ReadFile(file));
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Equal(2, h.Router.CallsTo(ScriptedAgent.Executor).Count);
    }

    [Theory]
    [InlineData("class C { int M() => 1; }", "#region Group\n// Note\nclass C { int M() => 1; }\n#endregion", true)]
    [InlineData("class C { int M() => 1; }", "class C { int M() => 1; int M() => 1; }", false)]
    [InlineData("class C { string M() => \"#region literal\"; }", "class C { string M() => \"#endregion literal\"; }", false)]
    [InlineData("#if FEATURE\nclass X {}\n#endif\nclass C {}", "#if FEATURE\nclass Y {}\n#endif\nclass C {}", false)]
    [InlineData("#if FEATURE\nclass X {}\n#endif\nclass C {}", "#if OTHER\nclass X {}\n#endif\nclass C {}", false)]
    [InlineData("class C {}", "#region Open\nclass C {}", false)]
    public void Documentation_guard_checks_tokens_directives_and_inactive_branches(string before, string after, bool allowed) =>
        Assert.Equal(allowed, DocumentationEdit.PreservesCode(before, after, default));

    [Theory]
    [InlineData("Fix `../other/math.py` and `math.py`.")]
    [InlineData("Fix `/other/math.py`.")]
    [InlineData("Fix `math.py` and call the database.")]
    [InlineData("Review `math.py`, do not edit.")]
    public async Task Ambiguous_or_broader_requests_still_use_planner(string prompt)
    {
        await using var h = await OrchestrationHarness.CreateAsync(s => s.BuildEnabled = false);
        await h.AddNodeAsync(NodeRole.Planner, "planning-model");
        h.Project.Write("math.py", "def square(x):\n    return x * x\n");
        h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Scope reviewed", Answer = "No edit" }));
        var (result, _) = await h.RunAsync(prompt);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Single(h.Router.CallsTo(ScriptedAgent.Planner));
        Assert.Empty(h.Router.CallsTo(ScriptedAgent.Executor));
        Assert.Equal("def square(x):\n    return x * x\n", h.ReadFile("math.py"));
    }
}
