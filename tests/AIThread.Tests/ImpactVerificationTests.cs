using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.UnitTests;
using AIThread.Service.Verification;
using AIThread.Service.Workspace.Structure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public class ImpactVerificationTests
{
    private const string Target = "src/Discount.cs";
    private const string Caller = "src/OrderService.cs";
    private const string Endpoint = "src/OrderController.cs";
    private const string Key = "org/shop";

    [Fact]
    public async Task Orders_runner_batches_across_suites_and_keeps_the_wider_failure_after_a_retry()
    {
        var runner = new RecordingRunner("Wider");
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        var project = await UnitTestCatalogTests.PrepareAsync(harness, Key);
        await using var db = await harness.CreateDbAsync();
        db.CodeFunctionScans.AddRange(
            Scan(project.ProjectId, Caller, "OrderService.Create", Target, "Discount.Total"),
            Scan(project.ProjectId, Endpoint, "OrderController.Post", Caller, "OrderService.Create"),
            Scan(project.ProjectId, "src/Client.ts", "submit", Endpoint, "OrderController.Post", CodeCallKind.Http));
        await db.SaveChangesAsync();
        var impact = new TestImpact(["./src\\Discount.cs", Target]);
        await impact.TraceAsync(db, project.ProjectId, default);
        var session = Session(project, UnitTestMode.All,
            Test(1, "Wider", "src/Unrelated.cs"), Test(2, "Api", Endpoint),
            Test(3, "CreatesOrder", null, "OrderService.Create"), Test(4, "Near", $"{Caller}\n{Target}"),
            Test(5, "Client", "src/Client.ts", suite: "client"));
        var selected = impact.Select(session, new ThreadPlan(), [], []);
        var result = await harness.Service<IUnitTestExecutor>().RunAsync(project.RootPath, session.Suites, selected.Tests,
            session.Timeout, true, default, selected.Priority);
        Assert.Equal(["Near", "CreatesOrder", "Api", "Client", "Wider", "Wider"], runner.Calls);
        Assert.Equal(UnitTestResult.Failed, result.Verdicts[session.Tests[0].Id].Result);
        Assert.Equal(5, result.Verdicts.Count);
    }

    [Fact]
    public async Task Incomplete_graph_expands_only_with_evidence_and_never_reintroduces_retired_or_absent_tests()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var project = await UnitTestCatalogTests.PrepareAsync(harness, Key);
        await using var db = await harness.CreateDbAsync();
        var other = new Project { Name = "Other", ProjectKey = "other", RootPath = Path.Combine(harness.Project.Root, "other") };
        db.Projects.Add(other);
        db.CodeFunctionScans.AddRange(Scan(project.ProjectId, Caller, "OrderService.Create", Target, "Discount.Total"),
            Scan(other.Id, "src/Foreign.cs", "Other.Apply", Target, "Discount.Total"));
        await db.SaveChangesAsync();
        var impact = new TestImpact([Target]);
        await impact.TraceAsync(db, project.ProjectId, default);
        var session = Session(project, UnitTestMode.Relevant, Test(1, "Unrelated", "src/Foreign.cs"));
        Assert.Empty(impact.Select(session, new ThreadPlan(), [], []).Tests);
        var caller = Test(2, "Affected", Caller);
        var absent = Test(3, "Absent", Target);
        var quarantined = Test(4, "Unstable", Target);
        quarantined.State = UnitTestState.Quarantined;
        var retired = Test(5, "Retired", Target);
        var foreign = Test(6, "Foreign", Target);
        foreign.ProjectKey = other.ProjectKey;
        session.Tests.AddRange([caller, absent, quarantined, retired, foreign, caller]);
        session.Absent.Add(absent.Id);
        session.Relevant.Add(retired.Id);
        var plan = new ThreadPlan { Tests = new PlanTests { Decisions = [new() { Test = retired.DisplayNumber, Decision = PlanTests.Obsolete }] } };
        Assert.Equal(["Affected", "Unrelated"], impact.Select(session, plan, [], []).Tests.Select(t => t.MethodName));
        Assert.DoesNotContain(retired.Id, session.Relevant);
    }

    [Fact]
    public async Task Resolved_path_to_endpoint_includes_its_checks_and_failed_scans_keep_wider_checks()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var project = await UnitTestCatalogTests.PrepareAsync(harness, Key);
        await using var db = await harness.CreateDbAsync();
        var root = Scan(project.ProjectId, Target, "Discount.Total", "src/Math.cs", "Math.Round");
        db.CodeFunctionScans.AddRange(root, Scan(project.ProjectId, Endpoint, "OrderController.Post", Target, "Discount.Total"));
        await db.SaveChangesAsync();
        var session = Session(project, UnitTestMode.Relevant, Test(1, "Other", "src/Analytics.cs"),
            Test(2, "Api", Endpoint), Test(3, "Direct", Target));
        var impact = new TestImpact([Target]);
        await impact.TraceAsync(db, project.ProjectId, default);
        Assert.Equal(["Direct", "Api"], impact.Select(session, new ThreadPlan(), [], []).Tests.Select(t => t.MethodName));
        root.Status = FunctionScanStatus.Failed;
        await db.SaveChangesAsync();
        impact = new TestImpact([Target]);
        await impact.TraceAsync(db, project.ProjectId, default);
        Assert.Equal(["Direct", "Api", "Other"], impact.Select(session, new ThreadPlan(), [], []).Tests.Select(t => t.MethodName));
    }

    [Fact]
    public async Task Early_failure_feedback_does_not_skip_the_remaining_checks_or_rerun_passed_tests()
    {
        var runner = new RecordingRunner("Direct");
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        var project = new ProjectContext(harness.ProjectId, "Shop", harness.Project.Root, [], [], Key);
        var session = Session(project, UnitTestMode.Relevant, Test(1, "Wider", Caller), Test(2, "Direct", Target));
        var selected = new TestImpact([Target]).Select(session, new ThreadPlan(), [], []);
        var result = await harness.Service<IUnitTestExecutor>().RunAsync(project.RootPath, session.Suites, selected.Tests,
            session.Timeout, true, default, selected.Priority, failed => runner.Calls.Add($"reported:{failed.MethodName}"));
        Assert.Equal(["Direct", "Direct", "reported:Direct", "Wider"], runner.Calls);
        Assert.Equal(UnitTestResult.Passed, result.Verdicts[session.Tests[0].Id].Result);
        Assert.Equal(UnitTestResult.Failed, result.Verdicts[session.Tests[1].Id].Result);
    }

    [Fact]
    public void Public_signature_changes_widen_but_unrelated_body_edits_do_not_create_false_evidence()
    {
        var session = Session(new ProjectContext(Guid.NewGuid(), "Shop", Path.GetTempPath(), [], [], Key), UnitTestMode.Relevant,
            Test(1, "Contract", "src/Client.cs"));
        var impact = new TestImpact([Target]);
        var edit = new TaskResult("T1", Target, ThreadTaskStatus.Succeeded, null,
            "@@ block 1 @@\n-public int Total() => 1;\n+public int Total() => 2;", null, 1, 1);
        Assert.Empty(impact.Select(session, new ThreadPlan(), [], [edit]).Tests);
        var changed = edit with { Diff = "@@ block 1 @@\n-public int Total() => 1;\n+public decimal Total() => 2;" };
        Assert.Equal("Contract", Assert.Single(impact.Select(session, new ThreadPlan(), [], [changed]).Tests).MethodName);
        session.Settings.Mode = UnitTestMode.Off;
        Assert.Empty(impact.Select(session, new ThreadPlan(), [], [changed]).Tests);
    }

    [Fact]
    public async Task Baseline_reuses_existing_results_and_fix_round_reprioritizes_without_losing_earlier_checks()
    {
        var runner = new RecordingRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        var project = await UnitTestCatalogTests.PrepareAsync(harness, Key);
        var stage = harness.Service<IUnitTestStage>();
        var thread = new ThreadRun { ProjectId = project.ProjectId };
        var recorder = new ThreadRecorder(harness.Service<IDbContextFactory<AIThreadDbContext>>(), harness.Service<IEventBus>(),
            harness.Service<IActivityLogService>(), thread);
        var progress = new ClientProgress(new RecordingObserver(), true);
        var session = Session(project, UnitTestMode.Relevant, Test(1, "Wider", Caller), Test(2, "Direct", Target));
        var plan = new ThreadPlan { Tasks = [new() { File = Target }] };
        stage.StartBaseline(session, [Target], [], recorder, default);
        await stage.CompleteBaselineAsync(session, plan, [], recorder, progress, default);
        await stage.CompleteBaselineAsync(session, plan, [], recorder, progress, default);
        Assert.Equal(["Direct", "Wider"], runner.Calls);
        Assert.Equal(2, session.Report.BaselineRan);

        var request = new ThreadRequest(ThreadSource.Dashboard, "edit", null, null, project.RootPath, project.ProjectId, null);
        var input = new UnitTestCheckInput(request, plan, plan.Tasks, [], [Target], 1, null, thread.Id);
        var first = await stage.CheckAsync(session, input, recorder, progress, default);
        Assert.Equal(2, first.Round.Passed);
        var second = await stage.CheckAsync(session, input with { ChangedFiles = [Target, Caller], Round = 2 }, recorder, progress, default);
        Assert.Equal(2, second.Round.Passed);
        Assert.Equal(["Direct", "Wider", "Direct", "Wider", "Wider,Direct"], runner.Calls);
        Assert.Empty(progress.Transcript); // Intermediate checks stay out of the append-only transcript.
    }

    [Fact]
    public async Task Too_large_for_an_exact_filter_runs_once_instead_of_repeating_a_whole_suite_per_tier()
    {
        var runner = new RecordingRunner();
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton<ITestRunner>(runner));
        var project = new ProjectContext(harness.ProjectId, "Shop", harness.Project.Root, [], [], Key);
        var session = Session(project, UnitTestMode.All, [.. Enumerable.Range(1, 125).Select(n => Test(n, $"Case{n}", n == 125 ? Target : Caller))]);
        var selected = new TestImpact([Target]).Select(session, new ThreadPlan(), [], []);
        var result = await harness.Service<IUnitTestExecutor>().RunAsync(project.RootPath, session.Suites, selected.Tests,
            session.Timeout, true, default, selected.Priority);
        Assert.Single(runner.Calls);
        Assert.Equal(125, result.Verdicts.Count);
        Assert.All(result.Verdicts.Values, v => Assert.Equal(UnitTestResult.Passed, v.Result));
    }

    private static CodeFunctionScan Scan(Guid projectId, string path, string symbol, string target, string callee, CodeCallKind kind = CodeCallKind.Method) => new()
    {
        ProjectId = projectId, Path = path, Symbol = symbol, Key = FunctionSpans.Key(path, symbol, null), Status = FunctionScanStatus.Done,
        Calls = [new() { Kind = kind, Target = callee, ResolvedPath = target, ResolvedSymbol = callee, Line = 1 }]
    };

    private static UnitTestCase Test(int number, string method, string? target, string? symbol = null, string suite = "shop") => new()
    {
        ProjectKey = Key, Number = number, TargetFiles = target, TargetSymbols = symbol, TestFile = $"{suite}/Tests.cs",
        TestProject = $"{suite}/Tests.csproj", ClassName = "Tests", MethodName = method, Selector = $"Tests.{method}"
    };

    private static UnitTestSession Session(ProjectContext project, UnitTestMode mode, params UnitTestCase[] tests) => new()
    {
        Project = project, Settings = new UnitTestSettings { ProjectKey = Key, Mode = mode }, Developer = "dev",
        Timeout = TimeSpan.FromSeconds(10), Tests = [.. tests],
        Suites = new[] { "shop", "client" }.Select(folder => new TestSuite(TestSuite.XUnit, ".NET", $"{folder}/Tests.csproj",
            Path.Combine(project.RootPath, folder), project.RootPath, TestReportFormat.Trx)).ToList()
    };

    private sealed class RecordingRunner(string? failure = null) : ITestRunner
    {
        public List<string> Calls { get; } = [];

        public Task<TestRunResult> RunAsync(TestSuite suite, IReadOnlyList<TestTarget>? targets, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var command = TestCommandResolver.Command(suite, targets, Path.Combine(suite.Root, "results.trx"));
            var selected = targets ?? [];
            Calls.Add(string.Join(",", selected.Select(t => t.MethodName)));
            var outcomes = selected.Select(t => new TestCaseOutcome(t.ClassName, t.MethodName, null,
                t.MethodName == failure ? UnitTestResult.Failed : UnitTestResult.Passed, 1, null)).ToList();
            return Task.FromResult(new TestRunResult(command, false, outcomes.Any(o => o.Result == UnitTestResult.Failed) ? 1 : 0, outcomes, "", 1));
        }
    }
}
