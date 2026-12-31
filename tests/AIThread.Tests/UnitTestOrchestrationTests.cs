using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using AIThread.Common.DTOs;
using AIThread.Data.Cache;
using AIThread.Data.Memory;
using AIThread.Service.Implementations;
using Microsoft.Extensions.Logging.Abstractions;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Verification;
using AIThread.Service.Workspace;
using Microsoft.Extensions.DependencyInjection;
using static AIThread.Tests.ThreadOrchestratorTests;
using static AIThread.Tests.UnitTestCatalogTests;

namespace AIThread.Tests;

// Unit tests around a thread's change: the baseline before it, the run after the build, a regression fixed in the code,
// the tester's triage, new tests joining the catalog, obsolete decisions, a thread that only runs tests, and missing
// tests restored before planning. The runner is a fake that answers per test from a script.
public class UnitTestOrchestrationTests
{
    private const string Rejected = "Save_WithoutName_IsRejected";
    private const string Accepted = "Save_WithName_IsAccepted";
    private const string UserLine = "public static class User { public static bool IsValid(string name) => name.Length > 0; }";
    private const string BrokenLine = "public static class User { public static bool IsValid(string name) => true; }";

    [Fact]
    public async Task Unit_test_session_without_matching_tests_does_not_pass_verification()
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await PrepareAsync(harness);
        harness.Project.Write(GreeterFile, Greeter);
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
        {
            Summary = "Ubah sapaan.", Tasks = [Step("T1", GreeterFile, "Return Halo.")]
        })).OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Sapaan diubah."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Sapaan diubah."));

        var (result, _) = await harness.RunAsync("Tolong ubah sapaan menjadi Halo.");

        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Equal(ThreadStatus.Completed, thread.Status);
        Assert.Empty(runner.Calls);
        var report = JsonNode.Parse(thread.VerificationJson!)!;
        Assert.Equal(VerificationReport.Unverified, report["outcome"]!.GetValue<string>());
        Assert.Equal("Tidak ada pemeriksaan yang lulus.", report["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_regression_is_fixed_in_the_code_and_the_catalog_learns_the_results()
    {
        var runner = new FakeTestRunner()
            .Then(_ => UnitTestResult.Passed)                                               // baseline
            .Then(t => t.MethodName == Rejected ? UnitTestResult.Failed : UnitTestResult.Passed) // after the change
            .Then(_ => UnitTestResult.Failed)                                               // the retry of the failure
            .Then(_ => UnitTestResult.Passed);                                              // after the fix
        using var folder = new TempWorkspace();
        using var redis = new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance);
        using var shortStore = new SwitchableShortMemoryStore(redis, "127.0.0.1:1", NullLoggerFactory.Instance);
        shortStore.Configure(new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(folder.Root, "short.db"), Options: "Pooling=False"));
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: services =>
        {
            services.AddSingleton<ITestRunner>(runner);
            services.AddSingleton(shortStore);
            services.AddSingleton<IMemoryService, MemoryService>();
        });
        await harness.AddStandardNodesAsync();
        var project = await PrepareAsync(harness);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("Unit tests", call.System);
                Assert.Contains(PlannerTools.RunTests, call.ToolNames!);
                Assert.Contains("# Unit tests", call.LastUser);
                Assert.Contains($"UT-0001 · Save without name is rejected", call.LastUser);
                return router.SubmitPlan(new ThreadPlan
                {
                    Summary = "Validasi nama dihapus.",
                    Tasks = [Step("T1", UserFile, "Accept every name.")],
                    Tests = new PlanTests { Decisions = [new PlanTestDecision { Test = "UT-0002", Decision = "obsolete", Reason = "Fitur nama dihapus." }] }
                });
            })
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, BrokenLine, "Validasi dihapus."))
            .OnExecutor(UserFile, call =>
            {
                Assert.Contains("Unit tests that fail after the change", call.LastUser);
                Assert.Contains("UT-0001", call.LastUser);
                return ScriptedRouter.Edit(BrokenLine, UserLine, "Validasi dikembalikan.");
            })
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, observer) = await harness.RunAsync($"Ubah {UserFile}: terima semua nama dan tandai tes UT-0002 obsolete.");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(UserLine, harness.ReadFile(UserFile));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Contains(thread.Tasks, t => t.TaskKey == "V1-1" && t.Title == "Fix failing unit tests" && t.FilePath == UserFile);

        var report = UnitTestReport.FromJson(thread.UnitTestJson)!;
        Assert.Equal(UnitTestReport.Passed, report.Outcome);
        Assert.Equal(["UT-0001"], report.Rounds[0].Regressions);
        Assert.Empty(report.Rounds[1].Regressions);
        var first = report.Tests.Single(t => t.Number == "UT-0001");
        Assert.Equal(("passed", "passed", UnitTestReportItem.Ok), (first.Baseline, first.After, first.Verdict));
        var memory = harness.Service<IMemoryService>();
        var lookup = new MemorySearch(harness.ProjectId, Text: $"Ubah {UserFile}");
        var lesson = Assert.Single(await memory.GetLessonsAsync(lookup, default));
        Assert.Equal(result.ThreadId, lesson.SourceThreadId);
        Assert.Equal(MemoryKind.Lesson, lesson.Kind);
        Assert.Contains("UT-0001", lesson.Description);
        Assert.Contains("Validasi dikembalikan", lesson.Description);
        Assert.DoesNotContain("UT-0002", lesson.Description);
        Assert.DoesNotContain(BrokenLine, lesson.Description);
        Assert.Equal(UnitTestReportItem.Retired, report.Tests.Single(t => t.Number == "UT-0002").Verdict);
        // The retired test does not run after the change.
        Assert.DoesNotContain(runner.Calls.Skip(1), call => call.Contains(Accepted));

        var tests = await harness.Service<IUnitTestCatalog>().ListAsync(project.Key, CancellationToken.None);
        Assert.Equal((UnitTestResult.Passed, UnitTestState.Active), (tests[0].LastResult, tests[0].State));
        Assert.NotNull(tests[0].LastInputHash);
        Assert.Equal((UnitTestState.Obsolete, "Fitur nama dihapus.", result.ThreadId), (tests[1].State, tests[1].ObsoleteReason, tests[1].ObsoleteThreadId!.Value));
        Assert.Contains(await harness.Service<IUnitTestCatalog>().HistoryAsync(tests[0].Id, 10, CancellationToken.None), r => r.Phase == UnitTestRun.Baseline);

        Assert.Contains("unit test lolos", observer.Final);
        Assert.Contains("**Unit test**", observer.Final);
        Assert.Contains("ditandai obsolete", observer.Final);
        Assert.DoesNotContain(observer.Lines, l => l.Contains("baseline") || l.Contains("1 regresi"));
        Assert.Single(observer.Lines, l => l.Contains("Verifikasi"));
        Assert.Contains("Unit tests after the change", router.CallsTo(ScriptedAgent.Wrapper).Single().LastUser);
        await harness.Rollback.RollbackAsync(result.ThreadId);
        Assert.Empty(await memory.GetLessonsAsync(lookup, default));
        Assert.Null(await memory.GetAsync(MemoryLevel.Long, lesson.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tests_discovered_after_an_early_write_cannot_be_reported_as_preexisting(bool runDuringPlanning)
    {
        const string testTarget = "src/Order.cs";
        var runner = new FakeTestRunner().Then(_ => UnitTestResult.Failed);
        await using var harness = await OrchestrationHarness.CreateAsync(s =>
        {
            s.EarlyExecution = true;
            s.MaxFixRounds = 0;
            s.PlannerMaxSteps = 30;
        }, services => services.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        var project = await PrepareAsync(harness);
        harness.Project.Write(testTarget, "public class Order { }");
        var catalog = harness.Service<IUnitTestCatalog>();
        var test = Assert.Single(await catalog.AddAsync(project.Key,
        [
            new UnitTestCase
            {
                Title = "Order rejects missing name", Framework = TestSuite.XUnit, TestProject = TestProject,
                TestFile = TestFile, ClassName = "Shop.Tests.UserTests", MethodName = Rejected,
                Selector = $"Shop.Tests.UserTests.{Rejected}", TargetFiles = testTarget, LastResult = UnitTestResult.Failed
            }
        ], CancellationToken.None));

        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.CommitTasks, new
        {
            summary = "Change validation and update the order class.",
            tasks = new[] { Step("T1", UserFile, "Remove user name validation.") }
        }));
        var submitted = false;
        var ran = false;
        for (var i = 0; i < 25; i++) router.On(ScriptedAgent.Planner, call =>
        {
            if (!call.Messages.OfType<JsonObject>().Any(m => m["role"]?.GetValue<string>() == "user"
                && m["content"] is JsonValue value && value.GetValue<string>().StartsWith("# Committed task results", StringComparison.Ordinal)))
            {
                Thread.Sleep(40);
                return router.Tool(PlannerTools.ListDirectory, new { path = "src" });
            }
            if (runDuringPlanning && !ran)
            {
                ran = true;
                return router.Tool(PlannerTools.RunTests, new { tests = new[] { test.DisplayNumber } });
            }
            if (runDuringPlanning) Assert.Contains("not a before-change baseline", call.Messages.ToJsonString());
            submitted = true;
            return router.SubmitPlan(new ThreadPlan { Tasks = [Step("T2", testTarget, "Add the Id property.")] });
        });
        router.OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, BrokenLine, "Validation removed."))
            .OnExecutor(testTarget, ScriptedRouter.Edit("public class Order { }", "public class Order { public int Id { get; set; } }", "Order updated."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("The order test fails."));

        var (result, _) = await harness.RunAsync("Please change the validation and update the related order behavior.");

        Assert.True(submitted);
        Assert.Equal(BrokenLine, harness.ReadFile(UserFile));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        var report = Assert.IsType<UnitTestReport>(UnitTestReport.FromJson(thread.UnitTestJson));
        var item = Assert.Single(report.Tests);
        Assert.Equal((test.DisplayNumber, "failed", UnitTestReportItem.FailedWithoutBaseline), (item.Number, item.After, item.Verdict));
        Assert.True(item.BaselineUnavailable);
        Assert.Null(item.Baseline);
        Assert.Equal(0, report.BaselineRan);
        Assert.Empty(Assert.Single(report.Rounds).Preexisting);
        Assert.Equal(UnitTestReport.Failed, report.Outcome);
        Assert.DoesNotContain(await catalog.HistoryAsync(test.Id, 10, CancellationToken.None), r => r.Phase == UnitTestRun.Baseline);
    }

    [Fact]
    public async Task The_tester_triages_a_failing_new_test_which_then_joins_the_catalog()
    {
        const string newTest = "Save_WithSpaces_IsRejected";
        var runner = new FakeTestRunner()
            .Then(_ => UnitTestResult.Passed)
            .Then(t => t.MethodName == newTest ? UnitTestResult.Failed : UnitTestResult.Passed)
            .Then(_ => UnitTestResult.Failed)
            .Then(_ => UnitTestResult.Passed);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        var project = await PrepareAsync(harness);
        const string lastTest = "    [Fact]\n    public void Save_WithName_IsAccepted()\n    {\n        Assert.True(User.IsValid(\"Andi\"));\n    }";
        var withNew = lastTest + $"\n\n    [Fact]\n    public void {newTest}()\n    {{\n        Assert.False(User.IsValid(\"  \"));\n    }}";
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Nama berisi spasi ditolak.",
                Tasks = [Step("T1", UserFile, "Reject blank names."), Step("T2", TestFile, "Add the test.")],
                Tests = new PlanTests
                {
                    New = [new PlanNewTest { Title = "Nama berisi spasi ditolak", Scenario = "given \"  \", when validated, then false", File = TestFile, Name = newTest, Targets = [UserFile] }]
                }
            }))
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, UserLine.Replace("name.Length > 0", "name.Trim().Length > 0"), "Spasi ditolak."))
            .OnExecutor(TestFile, ScriptedRouter.Edit(lastTest, withNew, "Test ditambah."))
            .On(ScriptedAgent.TesterTriage, call =>
            {
                Assert.Contains("## NEW-1 · Nama berisi spasi ditolak", call.LastUser);
                Assert.Contains("Decision: new", call.LastUser);
                return ScriptedRouter.Text($$"""{"summary":"Assert test salah.","verdicts":[{"test":"NEW-1","verdict":"test_wrong","file":"{{TestFile}}","fix":"Use Assert.False on a blank name.","reason":"salah assert"}]}""", 7);
            })
            .OnExecutor(TestFile, call =>
            {
                Assert.Contains("Use Assert.False on a blank name.", call.LastUser);
                return ScriptedRouter.Edit("        Assert.False(User.IsValid(\"  \"));", "        Assert.False(User.IsValid(\"   \"));", "Assert diperbaiki.");
            })
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync("Tolak nama yang hanya spasi, buatkan unit test-nya");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Equal(14, thread.TesterTokens);
        Assert.Equal("tester-model", thread.TesterModel);
        Assert.Contains(thread.Tasks, t => t.TaskKey == "V1-1" && t.FilePath == TestFile);
        Assert.Empty(harness.Memory.Lessons(result.ThreadId));
        var report = UnitTestReport.FromJson(thread.UnitTestJson)!;
        var added = report.Tests.Single(t => t.Decision == "new");
        Assert.Equal(("UT-0003", UnitTestReportItem.Ok), (added.Number, added.Verdict));
        Assert.Equal(("Assert test salah.", "tester-model"), (report.Rounds[0].Triage, report.Rounds[0].TesterModel));
        Assert.Equal([TestFile], report.Rounds[0].FixTargets);

        var tests = await harness.Service<IUnitTestCatalog>().ListAsync(project.Key, CancellationToken.None);
        var registered = Assert.Single(tests, t => t.MethodName == newTest);
        Assert.Equal(("UT-0003", UnitTestOrigin.Ait, result.ThreadId, UnitTestResult.Passed), (registered.DisplayNumber, registered.Origin, registered.CreatedThreadId!.Value, registered.LastResult));
        Assert.Equal("given \"  \", when validated, then false", registered.Scenario);
        Assert.Contains(newTest, registered.SourceSnapshot);
    }

    [Fact]
    public async Task A_test_still_failing_after_the_testers_fix_is_triaged_by_the_reviewer_node_next()
    {
        const string newTest = "Save_WithSpaces_IsRejected";
        var runner = new FakeTestRunner()
            .Then(_ => UnitTestResult.Passed)
            .Then(t => t.MethodName == newTest ? UnitTestResult.Failed : UnitTestResult.Passed)
            .Then(_ => UnitTestResult.Failed)
            .Then(t => t.MethodName == newTest ? UnitTestResult.Failed : UnitTestResult.Passed)
            .Then(_ => UnitTestResult.Failed)
            .Then(_ => UnitTestResult.Passed);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        await harness.AddNodeAsync(NodeRole.Reviewer, "reviewer-model");
        await PrepareAsync(harness);
        const string lastTest = "    [Fact]\n    public void Save_WithName_IsAccepted()\n    {\n        Assert.True(User.IsValid(\"Andi\"));\n    }";
        var withNew = lastTest + $"\n\n    [Fact]\n    public void {newTest}()\n    {{\n        Assert.False(User.IsValid(\"  \"));\n    }}";
        string Verdict(string fix) => $$"""{"summary":"Test salah.","verdicts":[{"test":"NEW-1","verdict":"test_wrong","file":"{{TestFile}}","fix":"{{fix}}","reason":"salah"}]}""";
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Nama berisi spasi ditolak.",
                Tasks = [Step("T1", UserFile, "Reject blank names."), Step("T2", TestFile, "Add the test.")],
                Tests = new PlanTests
                {
                    New = [new PlanNewTest { Title = "Nama berisi spasi ditolak", Scenario = "given \"  \", when validated, then false", File = TestFile, Name = newTest, Targets = [UserFile] }]
                }
            }))
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, UserLine.Replace("name.Length > 0", "name.Trim().Length > 0"), "Spasi ditolak."))
            .OnExecutor(TestFile, ScriptedRouter.Edit(lastTest, withNew, "Test ditambah."))
            .On(ScriptedAgent.TesterTriage, call =>
            {
                Assert.Equal("tester-model", call.Model);
                return ScriptedRouter.Text(Verdict("Guess one."));
            })
            .OnExecutor(TestFile, ScriptedRouter.Edit("User.IsValid(\"  \")", "User.IsValid(\"   \")", "Tebakan pertama."))
            .On(ScriptedAgent.TesterTriage, call =>
            {
                Assert.Equal("reviewer-model", call.Model);
                return ScriptedRouter.Text(Verdict("The real cause."));
            })
            .OnExecutor(TestFile, call =>
            {
                Assert.Contains("The real cause.", call.LastUser);
                return ScriptedRouter.Edit("User.IsValid(\"   \")", "User.IsValid(\"    \")", "Diperbaiki.");
            })
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));
        for (var i = 0; i < 3; i++) router.On(ScriptedAgent.Reviewer, ScriptedRouter.Text("""{"approved": true, "summary": "ok", "issues": []}"""));

        var (result, _) = await harness.RunAsync("Tolak nama yang hanya spasi, buatkan unit test-nya");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(2, router.CallsTo(ScriptedAgent.TesterTriage).Count);
        var report = UnitTestReport.FromJson((await harness.LoadThreadAsync(result.ThreadId)).UnitTestJson)!;
        Assert.Equal(UnitTestReport.Passed, report.Outcome);
        Assert.Equal(["tester-model", "reviewer-model"], report.Rounds.Where(r => r.Triage is not null).Select(r => r.TesterModel));
    }

    [Theory]
    [InlineData("Bisa pull branchnya dulu?", "Pull")]
    [InlineData("Tolong ambil pembaruan terbaru dari branch ini.", "Pull")]
    [InlineData("Could you pull the current branch first?", "Pull")]
    [InlineData("Please pull the latest changes.", "Pull")]
    [InlineData("git pull --ff-only origin main", "Pull")]
    [InlineData("Bisa git fetch dulu?", "Fetch")]
    [InlineData("Please fetch from origin.", "Fetch")]
    [InlineData("git fetch --all --prune", "Fetch")]
    [InlineData("Cek status Git", "Status")]
    [InlineData("What's the Git status?", "Status")]
    [InlineData("git status -sb", "Status")]
    [InlineData("git pull && npm test", null)]
    [InlineData("Bisa pull branchnya dulu?\nLalu benahi login.", null)]
    [InlineData("git pull origin main and fix the build", null)]
    [InlineData("fetch the data", null)]
    [InlineData("pull request", null)]
    [InlineData("What does git pull do?", null)]
    [InlineData("What is git status?", null)]
    [InlineData("git status lalu jalankan tes", null)]
    [InlineData("status", null)]
    [InlineData("fetch", null)]
    [InlineData("pull", null)]
    public void Git_only_requires_an_unambiguous_whole_turn(string text, string? expected)
    {
        var request = new ThreadRequest(ThreadSource.ClaudeCode, text, null, "git pull", null, Guid.Empty, null);
        Assert.Equal(expected, RequestText.GitOnly(request)?.ToString());
        Assert.Null(RequestText.GitOnly(request with { Images = [new ImageAttachment("image/png", "AA==")] }));
        Assert.Null(RequestText.GitOnly(request with { ReplyFiles = "changes.cs" }));
    }

    [Theory]
    [InlineData("Bisa pull branchnya dulu?", "git pull --ff-only origin main", "1", true)]
    [InlineData("Please fetch from origin.", "git fetch origin", "3", false)]
    [InlineData("git pull --ff-only", "git pull --ff-only", "4", false)]
    public async Task Git_only_preserves_command_approval_without_restoring_or_running_tests(string prompt, string command, string decision, bool approved)
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(settings => settings.CommandToolEnabled = true,
            services => services.AddSingleton<ITestRunner>(runner));
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model", autoTesting: true);
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        using var origin = new TempWorkspace();
        static async Task Git(TempWorkspace repo, params string[] args)
        {
            var result = await GitProcess.RunAsync(repo.Root, args, default, localOnly: true);
            Assert.True(result.Ok, result.Error);
        }
        await Git(origin, "init", "-q", "-b", "main");
        origin.Write("upstream.txt", "from origin");
        await Git(origin, "add", "upstream.txt");
        await Git(origin, "-c", "user.name=QA", "-c", "user.email=qa@example.invalid", "-c", "commit.gpgsign=false", "commit", "-m", "initial");
        await Git(harness.Project, "init", "-q", "-b", "main");
        await Git(harness.Project, "remote", "add", "origin", origin.Root.Replace('\\', '/'));
        var project = await PrepareAsync(harness);
        await harness.Service<IUnitTestScanner>().ScanAsync(project, label: false, "andi", CancellationToken.None);
        var missing = Path.Combine(harness.Project.Root, TestFile);
        File.Delete(missing);
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tools(10,
                (PlannerTools.RunCommand, new { command = command + " && npm test" }),
                (PlannerTools.RunCommand, new { command = "git pull --upload-pack=other" }),
                (PlannerTools.RunCommand, new { command, cwd = origin.Root })))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new { command, reason = "Sync Git" }))
            .On(ScriptedAgent.Planner, call =>
            {
                var output = call.Messages.OfType<JsonObject>().Last(m => m["role"]?.ToString() == "tool")["content"]!.ToString();
                Assert.Contains(approved ? "Exit code 0" : "did not allow this command", output);
                return router.SubmitPlan(new ThreadPlan { Summary = "Git", Answer = approved ? "Updated." : "Denied." });
            });

        var (paused, observer) = await harness.RunAsync(prompt, ThreadSource.ClaudeCode, "git-only");
        Assert.Equal(ThreadStatus.AwaitingInput, paused.Status);
        Assert.Contains(command, observer.Final);
        Assert.False(File.Exists(missing));
        Assert.False(File.Exists(Path.Combine(harness.Project.Root, ".git", "FETCH_HEAD")));
        var (result, _) = await harness.RunAsync(decision, ThreadSource.ClaudeCode, "git-only");
        Assert.Equal(paused.ThreadId, result.ThreadId);
        Assert.True(result.Status == ThreadStatus.Completed, result.FinalText);
        Assert.Equal(approved, File.Exists(Path.Combine(harness.Project.Root, ".git", "FETCH_HEAD")));
        if (approved) Assert.Equal("from origin", harness.ReadFile("upstream.txt"));
        Assert.False(File.Exists(missing));
        Assert.Empty(runner.Calls);
        Assert.Empty(await harness.Service<IApprovalService>().ListAsync(harness.ProjectId));
        Assert.All(router.CallsTo(ScriptedAgent.Planner), call =>
        {
            Assert.DoesNotContain(PlannerTools.RunTests, call.ToolNames!);
            Assert.DoesNotContain(call.Tools!, tool => tool?["function"]?["parameters"]?["properties"]?["test"] is not null);
        });
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Null(thread.UnitTestJson);
        Assert.Null(thread.TestingJson);
        Assert.Empty(thread.Tasks);
        await Assert.ThrowsAsync<AppValidationException>(() => harness.RetryAsync(thread.Id));
    }

    [Fact]
    public async Task Git_only_status_cannot_escalate_after_clarification_or_via_early_or_text_plans()
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(settings => settings.EarlyExecution = true,
            services => services.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await PrepareAsync(harness);
        Assert.True((await GitProcess.RunAsync(harness.Project.Root, ["init", "-q"], default, localOnly: true)).Ok);
        harness.Project.Write("untracked.txt", "marker");
        var edit = new ThreadPlan { Summary = "Change validation", Tasks = [Step("T1", UserFile, "Accept all names.")], Publish = new PlanPublish { Push = true } };
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.AskUser, new { question = "Which repository?" }))
            .On(ScriptedAgent.Planner, router.Tools(10,
                (PlannerTools.RunCommand, new { command = "git pull --ff-only" }),
                (PlannerTools.RunCommand, new { command = "git status && npm test" }),
                (PlannerTools.RunTests, new { all = true }), (PlannerTools.CommitTasks, edit)))
            .On(ScriptedAgent.Planner, router.SubmitPlan(edit))
            .On(ScriptedAgent.Planner, ScriptedRouter.Text(edit.ToJson()))
            .On(ScriptedAgent.Planner, router.Tool(PlannerTools.GitStatus, new { }))
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("untracked.txt", call.Messages.Last()!["content"]!.ToString());
                return ScriptedRouter.Text("untracked.txt is untracked.");
            });
        var (ask, _) = await harness.RunAsync("Cek status Git", ThreadSource.ClaudeCode, "status");
        Assert.Equal(ThreadStatus.AwaitingInput, ask.Status);
        var (result, _) = await harness.RunAsync("This one", ThreadSource.ClaudeCode, "status");
        Assert.Equal(ask.ThreadId, result.ThreadId);
        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains("untracked.txt is untracked.", result.FinalText);
        Assert.Empty(router.CallsTo(ScriptedAgent.Executor));
        Assert.Empty(runner.Calls);
        Assert.Equal(UserLine, harness.ReadFile(UserFile));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Empty(thread.Tasks);
        Assert.Null(JsonNode.Parse(thread.PlanJson!)!["publish"]);
    }

    [Fact]
    public async Task Git_with_an_edit_and_tests_keeps_recovery_baseline_and_verification()
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: services => services.AddSingleton<ITestRunner>(runner));
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model", autoTesting: true);
        await harness.AddNodeAsync(NodeRole.Executor, "executor-model");
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        var project = await PrepareAsync(harness);
        await harness.Service<IUnitTestScanner>().ScanAsync(project, label: false, "andi", CancellationToken.None);
        var missing = Path.Combine(harness.Project.Root, TestFile);
        File.Delete(missing);
        var router = harness.Router;
        const string replacement = "public static class User { public static bool IsValid(string name) => !string.IsNullOrEmpty(name); }";
        router.On(ScriptedAgent.Planner, call =>
        {
            Assert.True(File.Exists(missing));
            Assert.Contains(PlannerTools.RunTests, call.ToolNames!);
            return router.SubmitPlan(new ThreadPlan { Summary = "Handle null names.", Tasks = [Step("T1", UserFile, "Reject null names.")],
                Test = new TestPlan { Notes = "No HTTP surface." } });
        }).OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, replacement, "Handled null."));
        var (result, _) = await harness.RunAsync($"Bisa pull branchnya dulu? Lalu ubah {UserFile} agar menolak null dan jalankan unit test.");
        Assert.True(result.Status == ThreadStatus.Completed, result.FinalText);
        Assert.Equal(replacement, harness.ReadFile(UserFile));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        var report = UnitTestReport.FromJson(thread.UnitTestJson)!;
        Assert.Equal(UnitTestReport.Passed, report.Outcome);
        Assert.NotEmpty(report.Restored);
        Assert.True(report.BaselineRan > 0);
        Assert.Contains(report.Tests, test => test.Baseline == "passed" && test.After == "passed");
        Assert.NotNull(thread.TestingJson);
    }

    [Fact]
    public async Task Unrestored_tests_are_announced_once_and_only_explicit_history_lists_them_before_and_after_permission()
    {
        await using var harness = await OrchestrationHarness.CreateAsync(settings =>
        {
            settings.CommandToolEnabled = true;
            settings.StreamProgressToClient = false;
        }, services => services.AddSingleton<ITestRunner>(new FakeTestRunner()));
        await harness.AddStandardNodesAsync();
        var project = await PrepareAsync(harness);
        var init = await GitProcess.RunAsync(harness.Project.Root, ["init", "-q", "-b", "main"], default, localOnly: true);
        Assert.True(init.Ok, init.Error);
        var catalog = harness.Service<IUnitTestCatalog>();
        await harness.Service<IUnitTestScanner>().ScanAsync(project, false, "andi", default);
        var missing = await catalog.AddAsync(project.Key, Enumerable.Range(1, 12).Select(i => new UnitTestCase
        {
            Title = $"Private test {i}", TestProject = TestProject, TestFile = "tests/Shop.Tests/PrivateTests.cs",
            MethodName = $"Case{i}", Selector = $"PrivateTests.Case{i}", Framework = TestSuite.XUnit,
            SourceSnapshot = "private snapshot", Scenario = "private scenario"
        }).ToList(), default);
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new { command = "npm install", reason = "private reason" }))
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Jalankan semua test.", Answer = "Test dijalankan.", Tests = new PlanTests { Run = ["all"] }
            }))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (first, before) = await harness.RunAsync("Pasang paket lalu jalankan semua unit test", ThreadSource.ClaudeCode, "restore");
        Assert.Equal(ThreadStatus.AwaitingInput, first.Status);
        var output = string.Concat(before.Lines) + before.Final;
        Assert.Single(output.Split('\n'), line => line.Contains("12 unit test tidak dipulihkan · /progress"));
        Assert.DoesNotContain("UT-", output);
        Assert.Contains("npm install", before.Final);
        var service = harness.Service<IThreadService>();
        using var language = AIThread.Common.Localization.Lang.Use("en");
        var waiting = (await service.GetProgressAsync(first.ThreadId, history: true))!;
        Assert.Null(waiting.Performance);
        Assert.Null(waiting.Verification);
        Assert.Null((await service.GetProgressAsync(first.ThreadId))!.RestoreWarnings);
        var warning = string.Join("\n", waiting.RestoreWarnings!);
        Assert.Contains("12 unit tests not restored", warning);
        Assert.Contains("No locally known commit", warning);
        Assert.Contains("Check the original working copy", warning);
        foreach (var test in missing) Assert.Contains(test.DisplayNumber, warning);
        Assert.DoesNotContain("private", warning, StringComparison.OrdinalIgnoreCase);

        var (last, after) = await harness.RunAsync("tolak", ThreadSource.ClaudeCode, "restore");
        Assert.Equal(first.ThreadId, last.ThreadId);
        Assert.Equal(ThreadStatus.Completed, last.Status);
        Assert.DoesNotContain("dipulihkan", string.Concat(after.Lines) + after.Final);
        Assert.DoesNotContain(missing[0].DisplayNumber, after.Final);
        Assert.Null((await service.GetProgressAsync(last.ThreadId))!.RestoreWarnings);
        var completed = (await service.GetProgressAsync(last.ThreadId, history: true))!;
        Assert.Equal(waiting.RestoreWarnings, completed.RestoreWarnings);
        var report = UnitTestReport.FromJson((await harness.LoadThreadAsync(last.ThreadId)).UnitTestJson)!;
        Assert.Equal(UnitTestReport.Passed, report.Outcome);
        Assert.Equal(2, report.Tests.Count);
        Assert.DoesNotContain(report.Tests, item => missing.Any(m => m.Id == item.Id));
    }

    [Fact]
    public async Task A_thread_that_only_runs_tests_restores_missing_ones_first_and_changes_no_code()
    {
        var runner = new FakeTestRunner().Then(t => t.MethodName == Rejected ? UnitTestResult.Failed : UnitTestResult.Passed).Then(_ => UnitTestResult.Failed);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        var project = await PrepareAsync(harness);
        await harness.Service<IUnitTestScanner>().ScanAsync(project, label: false, "andi", CancellationToken.None);
        File.Delete(Path.Combine(harness.Project.Root, TestFile));
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, call =>
            {
                // Restored before the planner looks.
                Assert.True(File.Exists(Path.Combine(harness.Project.Root, TestFile)));
                return router.SubmitPlan(new ThreadPlan { Summary = "Menjalankan semua unit test.", Answer = "Semua unit test dijalankan.", Tests = new PlanTests { Run = ["all"] } });
            })
            .On(ScriptedAgent.Wrapper, call =>
            {
                Assert.Contains("No file was changed", call.LastUser);
                return ScriptedRouter.Text("Satu test gagal.");
            });

        var (result, observer) = await harness.RunAsync("Jalankan semua unit test");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(UnitTestCatalogTests.Tests.ReplaceLineEndings("\n"), harness.ReadFile(TestFile));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Empty(thread.Tasks);
        Assert.Equal("Unit test: 1 gagal (UT-0001).", thread.Error);
        var report = UnitTestReport.FromJson(thread.UnitTestJson)!;
        Assert.True(report.TestOnly);
        Assert.Equal(UnitTestReport.Failed, report.Outcome);
        Assert.Equal(2, report.Restored.Count);
        Assert.Equal(UnitTestReportItem.Failing, report.Tests.Single(t => t.Number == "UT-0001").Verdict);
        Assert.Equal(UnitTestResult.Failed, (await harness.Service<IUnitTestCatalog>().ListAsync(project.Key, CancellationToken.None))[0].LastResult);

        Assert.Contains("1 gagal", observer.Final);
        Assert.Contains(TestFile, observer.Final);
        Assert.Contains("**UT-0001**", observer.Final);
        Assert.Empty(router.CallsTo(ScriptedAgent.Executor));
    }

    [Fact]
    public async Task Tests_the_planner_ran_are_not_run_again_and_the_brief_says_what_the_catalog_covers()
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await PrepareAsync(harness);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, call =>
            {
                // No file named: no related test, and the brief tells which tests the catalog has instead.
                Assert.Contains($"The catalog covers only: {TestFile} (2).", call.LastUser);
                return router.Tool(PlannerTools.RunTests, new { all = true });
            })
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("2 passed", call.Messages.ToJsonString());
                return router.SubmitPlan(new ThreadPlan { Summary = "Menjalankan semua unit test.", Tests = new PlanTests { Run = ["all"] } });
            })
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Semua lolos."));

        var (result, observer) = await harness.RunAsync("Jalankan semua unit test");

        Assert.True(result.Status == ThreadStatus.Completed, (await harness.LoadThreadAsync(result.ThreadId)).Error);
        Assert.Single(runner.Calls);
        Assert.Contains("unit test lolos (2)", observer.Final);
        Assert.DoesNotContain("run_tests", result.FinalText);
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Equal(UnitTestReport.Passed, UnitTestReport.FromJson(thread.UnitTestJson)!.Outcome);
        // One run per test in the history, recorded as a manual run.
        var catalog = harness.Service<IUnitTestCatalog>();
        foreach (var test in await catalog.ListAsync((await harness.Service<IProjectService>().GetContextAsync(harness.ProjectId))!.Key, CancellationToken.None))
            Assert.Equal([UnitTestRun.Manual], (await catalog.HistoryAsync(test.Id, 10, CancellationToken.None)).Select(r => r.Phase));
    }

    [Fact]
    public async Task Without_a_test_project_the_planner_may_create_one_but_a_plan_without_tests_runs_none()
    {
        var runner = new FakeTestRunner();
        await using var harness = await CreateAsync();
        await harness.Service<IProjectService>().SetKeyAsync(harness.ProjectId, "github.com/org/greeter");
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("No test project yet", call.LastUser);
                Assert.Contains("create the test project in the same plan", call.System);
                Assert.DoesNotContain(PlannerTools.RunTests, call.ToolNames!);
                return router.SubmitPlan(new ThreadPlan { Summary = "Sapaan.", Tasks = [Step("T1", GreeterFile, "Return \"Halo\".")] });
            })
            .OnExecutor(GreeterFile, ScriptedRouter.Edit(HelloLine, HalloLine, "Sapaan diganti."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync("Sapaan jadi Halo");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Null((await harness.LoadThreadAsync(result.ThreadId)).UnitTestJson);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task A_new_dry_run_test_that_reaches_the_database_is_fixed_not_skipped_as_the_environment()
    {
        const string newTest = "Save_WithSpaces_IsRejected";
        // The runner's own classification (a missing database) would skip it; the thread fixes it instead.
        var runner = new FakeTestRunner { FailureMessage = t => $"System.Data.SqlClient.SqlException: Cannot open database requested by the login ({t.MethodName})" }
            .Then(_ => UnitTestResult.Passed)
            .Then(t => t.MethodName == newTest ? UnitTestResult.Failed : UnitTestResult.Passed) // after the change: skipped by the runner, so not retried
            .Then(_ => UnitTestResult.Passed);                                                  // after the fix
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        await PrepareAsync(harness);
        const string lastTest = "    [Fact]\n    public void Save_WithName_IsAccepted()\n    {\n        Assert.True(User.IsValid(\"Andi\"));\n    }";
        var withNew = lastTest + $"\n\n    [Fact]\n    public void {newTest}()\n    {{\n        Assert.False(User.IsValid(\"  \"));\n    }}";
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Nama berisi spasi ditolak.",
                Tasks = [Step("T1", UserFile, "Reject blank names."), Step("T2", TestFile, "Add the test.")],
                Tests = new PlanTests
                {
                    New = [new PlanNewTest { Title = "Nama berisi spasi ditolak", Scenario = "given \"  \", when validated, then false", File = TestFile, Name = newTest, Targets = [UserFile] }]
                }
            }))
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, UserLine.Replace("name.Length > 0", "name.Trim().Length > 0"), "Spasi ditolak."))
            .OnExecutor(TestFile, ScriptedRouter.Edit(lastTest, withNew, "Test ditambah."))
            // The tester calls it the environment; for a new test that verdict becomes "the test is not isolated".
            .On(ScriptedAgent.TesterTriage, ScriptedRouter.Text($$"""{"summary":"Database tidak ada.","verdicts":[{"test":"NEW-1","verdict":"environment","reason":"database tidak tersedia"}]}""", 7))
            .OnExecutor(TestFile, call =>
            {
                Assert.Contains("The test is not isolated", call.LastUser);
                Assert.Contains("fake or inject", call.LastUser);
                return ScriptedRouter.Edit("        Assert.False(User.IsValid(\"  \"));", "        Assert.False(User.IsValid(\"   \"));", "Test dibuat dry-run.");
            })
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync("Tolak nama yang hanya spasi, buatkan unit test-nya");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.Contains(thread.Tasks, t => t.TaskKey == "V1-1" && t.FilePath == TestFile);
        var added = UnitTestReport.FromJson(thread.UnitTestJson)!.Tests.Single(t => t.Decision == "new");
        Assert.Equal(UnitTestReportItem.Ok, added.Verdict);
    }

    [Fact]
    public async Task Asked_only_to_test_a_function_the_planner_writes_a_dry_run_test_and_no_code_under_test_changes()
    {
        const string newTest = "IsValid_RejectsEmptyName";
        var runner = new FakeTestRunner().Then(_ => UnitTestResult.Passed);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await PrepareAsync(harness);
        const string lastTest = "    [Fact]\n    public void Save_WithName_IsAccepted()\n    {\n        Assert.True(User.IsValid(\"Andi\"));\n    }";
        var withNew = lastTest + $"\n\n    [Fact]\n    public void {newTest}()\n    {{\n        Assert.False(User.IsValid(\"\"));\n    }}";
        var newTests = new PlanTests
        {
            New = [new PlanNewTest { Title = "Nama kosong ditolak", Scenario = "given \"\", when validated, then false", File = TestFile, Name = newTest, Targets = [UserFile] }]
        };
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("never the code under test", call.System);
                // First a plan with new tests but no task to write them: refused.
                return router.SubmitPlan(new ThreadPlan { Summary = "Test IsValid.", Answer = "Dites.", Tests = newTests });
            })
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("tests.new needs tasks that write the tests", call.Messages.ToJsonString());
                return router.SubmitPlan(new ThreadPlan { Summary = "Test IsValid.", Tasks = [Step("T1", TestFile, "Add the dry-run test.")], Tests = newTests });
            })
            .OnExecutor(TestFile, ScriptedRouter.Edit(lastTest, withNew, "Test ditambah."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync($"Tolong test fungsi IsValid di {UserFile}, jangan ubah kodenya");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Equal(UserLine, harness.ReadFile(UserFile));
        Assert.Contains(runner.Calls, call => call.Contains(newTest));
        var added = UnitTestReport.FromJson((await harness.LoadThreadAsync(result.ThreadId)).UnitTestJson)!.Tests.Single(t => t.Decision == "new");
        Assert.Equal(UnitTestReportItem.Ok, added.Verdict);
    }

    [Fact]
    public async Task A_new_test_that_cannot_run_because_the_restore_fails_stays_skipped()
    {
        const string newTest = "Save_WithSpaces_IsRejected";
        // The restore of the test project fails on a feed that needs credentials: no test code can fix that.
        var runner = new FakeTestRunner { FailureMessage = _ => "error NU1301: Failed to retrieve information from remote source; response status code 401 (Unauthorized)" }
            .Then(_ => UnitTestResult.Passed)
            .Then(t => t.MethodName == newTest ? UnitTestResult.Error : UnitTestResult.Passed);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        await PrepareAsync(harness);
        const string lastTest = "    [Fact]\n    public void Save_WithName_IsAccepted()\n    {\n        Assert.True(User.IsValid(\"Andi\"));\n    }";
        var withNew = lastTest + $"\n\n    [Fact]\n    public void {newTest}()\n    {{\n        Assert.False(User.IsValid(\"  \"));\n    }}";
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan
            {
                Summary = "Nama berisi spasi ditolak.",
                Tasks = [Step("T1", UserFile, "Reject blank names."), Step("T2", TestFile, "Add the test.")],
                Tests = new PlanTests
                {
                    New = [new PlanNewTest { Title = "Nama berisi spasi ditolak", Scenario = "given \"  \", when validated, then false", File = TestFile, Name = newTest, Targets = [UserFile] }]
                }
            }))
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, UserLine.Replace("name.Length > 0", "name.Trim().Length > 0"), "Spasi ditolak."))
            .OnExecutor(TestFile, ScriptedRouter.Edit(lastTest, withNew, "Test ditambah."))
            .On(ScriptedAgent.TesterTriage, ScriptedRouter.Text($$"""{"summary":"Feed NuGet butuh kredensial.","verdicts":[{"test":"NEW-1","verdict":"environment","reason":"NU1301 401 dari feed NuGet"}]}""", 7))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync("Tolak nama yang hanya spasi, buatkan unit test-nya");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        Assert.DoesNotContain(thread.Tasks, t => t.TaskKey.StartsWith("V"));
        var added = UnitTestReport.FromJson(thread.UnitTestJson)!.Tests.Single(t => t.Decision == "new");
        Assert.Equal(UnitTestReportItem.SkippedVerdict, added.Verdict);
        Assert.Contains("Lingkungan (menurut Tester)", added.SkipReason);
    }

    [Fact]
    public async Task A_test_project_the_plan_creates_is_found_and_its_new_test_runs_and_joins_the_catalog()
    {
        const string newTest = "Sync_WithoutEmail_SavesEmptyString";
        var runner = new FakeTestRunner().Then(_ => UnitTestResult.Passed);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        await harness.AddStandardNodesAsync();
        harness.Project.Write("Shop.slnx", """<Solution><Project Path="src/Shop.csproj" /></Solution>""");
        harness.Project.Write("src/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk"></Project>""");
        harness.Project.Write(UserFile, UserLine);
        await harness.Service<IProjectService>().SetKeyAsync(harness.ProjectId, "github.com/org/shop");
        var testCode = $"public class UserTests\n{{\n    [Fact]\n    public void {newTest}()\n    {{\n        Assert.True(User.IsValid(\"Andi\"));\n    }}\n}}\n";
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains("No test project yet", call.LastUser);
                return router.SubmitPlan(new ThreadPlan
                {
                    Summary = "Sync tanpa email + test dry-run.",
                    Tasks =
                    [
                        Step("T1", UserFile, "Keep the rule."),
                        Step("T2", TestProject, "Create the xUnit test project.", "create"),
                        Step("T3", TestFile, "Add the dry-run test.", "create", "T2")
                    ],
                    Tests = new PlanTests
                    {
                        New = [new PlanNewTest { Title = "Sync tanpa email", Scenario = "given no email, when synced, then saved empty", File = TestFile, Name = newTest, Targets = [UserFile] }]
                    }
                });
            })
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, UserLine.Replace("name.Length > 0", "name.Length >= 1"), "Aturan tetap."))
            .OnExecutor(TestProject, ScriptedRouter.Create("""<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="xunit" Version="2.9.3" /></ItemGroup></Project>""", "Test project dibuat."))
            .OnExecutor(TestFile, ScriptedRouter.Create(testCode, "Test dibuat."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync("Sync karyawan tanpa email jangan error");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        Assert.Contains(runner.Calls, call => call.Contains(newTest));
        var report = UnitTestReport.FromJson((await harness.LoadThreadAsync(result.ThreadId)).UnitTestJson)!;
        Assert.Contains(report.Suites, s => s.Contains("Shop.Tests.csproj"));
        var added = report.Tests.Single(t => t.Decision == "new");
        Assert.Equal(("UT-0001", UnitTestReportItem.Ok), (added.Number, added.Verdict));
        var registered = Assert.Single(await harness.Service<IUnitTestCatalog>().ListAsync("github.com/org/shop", CancellationToken.None));
        Assert.Equal((newTest, UnitTestOrigin.Ait), (registered.MethodName, registered.Origin));
    }

    [Fact]
    public async Task Tests_after_a_successful_build_of_their_project_do_not_build_it_again()
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(s => s.BuildEnabled = true, configureServices: s =>
        {
            s.AddSingleton<ITestRunner>(runner);
            s.AddSingleton<IBuildRunner>(new PassingBuildRunner());
        });
        await harness.AddStandardNodesAsync();
        harness.Project.Write("Shop.slnx", $"""<Solution><Project Path="{TestProject}" /></Solution>""");
        await PrepareAsync(harness);
        var router = harness.Router;
        router
            .On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Aturan tetap.", Tasks = [Step("T1", UserFile, "Keep the rule.")] }))
            .OnExecutor(UserFile, ScriptedRouter.Edit(UserLine, UserLine.Replace("name.Length > 0", "name.Length >= 1"), "Aturan tetap."))
            .On(ScriptedAgent.Wrapper, ScriptedRouter.Text("Selesai."));

        var (result, _) = await harness.RunAsync($"Ubah {UserFile}: rapikan aturan nama");

        Assert.Equal(ThreadStatus.Completed, result.Status);
        // The baseline runs before the change, with nothing built yet; the check after the change reuses the build.
        Assert.False(runner.AlreadyBuilt.First());
        Assert.True(runner.AlreadyBuilt.Last());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Npm_test_uses_managed_verification_or_respects_request_local_skip(bool skip)
    {
        var runner = new FakeTestRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(s => s.CommandToolEnabled = true,
            services => services.AddSingleton<ITestRunner>(runner));
        await harness.AddNodeAsync(NodeRole.Planner, "planner-model", autoTesting: true);
        await harness.AddNodeAsync(NodeRole.Executor, "executor-model");
        await harness.AddNodeAsync(NodeRole.Tester, "tester-model");
        const string source = "value.cjs";
        harness.Project.Write("package.json", """{"name":"fixture","scripts":{"test":"node --test"}}""");
        harness.Project.Write(source, "module.exports = 1;");
        harness.Project.Write("value.test.cjs", """
            const { test } = require('node:test');
            test('reads value', () => { require('./value.cjs'); });
            """);
        await harness.Service<IProjectService>().SetKeyAsync(harness.ProjectId, "github.com/org/npm-policy");
        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.RunCommand, new { command = "npm test", reason = "Check the project suite" }))
            .On(ScriptedAgent.Planner, call =>
            {
                Assert.Contains(call.Messages.OfType<JsonObject>(), m => m["role"]?.GetValue<string>() == "tool"
                    && m["content"]?.ToString().Contains(skip ? "explicitly skipped" : "scheduled this package", StringComparison.Ordinal) == true);
                return router.SubmitPlan(new ThreadPlan { Summary = "Updated value", Tasks = [Step("T1", source, "Export 2")],
                    Test = skip ? null : new TestPlan { Notes = "Not an HTTP app" } });
            }).OnExecutor(source, ScriptedRouter.Edit("module.exports = 1;", "module.exports = 2;", "Value updated"));

        var (result, observer) = await harness.RunAsync(skip ? "Ubah nilai. Jangan jalankan tes." : "Ubah nilai lalu jalankan npm test.",
            ThreadSource.ClaudeCode, "npm-policy");
        Assert.True(result.Status == ThreadStatus.Completed, observer.Final);
        Assert.Equal("module.exports = 2;", harness.ReadFile(source));
        var thread = await harness.LoadThreadAsync(result.ThreadId);
        if (skip)
        {
            Assert.Empty(runner.Calls);
            Assert.Null(thread.UnitTestJson);
        }
        else
        {
            Assert.InRange(runner.Calls.Count, 1, 2);
            Assert.Equal(UnitTestReport.Passed, UnitTestReport.FromJson(thread.UnitTestJson)?.Outcome);
        }
    }

    private sealed class PassingBuildRunner : IBuildRunner
    {
        public Task<BuildResult> RunAsync(BuildCommand command, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(new BuildResult(command.Display, true, false, 0, [], 0, string.Empty, 1));
    }

    // Answers each test of a run from the next script step (the last step repeats); records the methods per run.
    private sealed class FakeTestRunner : ITestRunner
    {
        private readonly List<Func<TestTarget, UnitTestResult>> _steps = [];
        private readonly ConcurrentQueue<IReadOnlyList<string>> _calls = new();
        private int _next;

        // The message of a failed test; the default reads like a failed assertion.
        public Func<TestTarget, string>? FailureMessage { get; set; }

        public IReadOnlyList<IReadOnlyList<string>> Calls => _calls.ToList();

        // One entry per run: whether its suite was marked as already built.
        public ConcurrentQueue<bool> AlreadyBuilt { get; } = new();

        public FakeTestRunner Then(Func<TestTarget, UnitTestResult> step)
        {
            _steps.Add(step);
            return this;
        }

        public Task<TestRunResult> RunAsync(TestSuite suite, IReadOnlyList<TestTarget>? targets, TimeSpan timeout, CancellationToken cancellationToken)
        {
            AlreadyBuilt.Enqueue(suite.AlreadyBuilt);
            var wanted = targets ?? [];
            _calls.Enqueue(wanted.Select(t => t.MethodName).ToList());
            var step = _steps.Count == 0 ? _ => UnitTestResult.Passed : _steps[Math.Min(Interlocked.Increment(ref _next) - 1, _steps.Count - 1)];
            var outcomes = wanted.Select(t =>
            {
                var result = step(t);
                return new TestCaseOutcome(t.ClassName, t.MethodName, null, result, 4, result == UnitTestResult.Failed ? FailureMessage?.Invoke(t) ?? $"Assert failed in {t.MethodName}" : null);
            }).ToList();
            var command = TestCommandResolver.Command(suite, targets, Path.Combine(Path.GetTempPath(), "fake-report.json"));
            return Task.FromResult(new TestRunResult(command, false, outcomes.Any(o => o.Result == UnitTestResult.Failed) ? 1 : 0, outcomes, string.Empty, 10));
        }
    }
}
