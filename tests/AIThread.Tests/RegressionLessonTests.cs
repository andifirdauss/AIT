using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Orchestration;
using AIThread.Service.UnitTests;

namespace AIThread.Tests;

public class RegressionLessonTests
{
    private const string Target = "src/DiscountPolicy.cs";
    private const string TestFile = "tests/DiscountTests.cs";
    private const string Diff = "--- a/src/DiscountPolicy.cs\n+++ b/src/DiscountPolicy.cs\n@@ block 1 @@\n-return oldRate;\n+return newRate;";
    private readonly UnitTestCase _test = new()
    {
        ProjectKey = "shop", Number = 7, Title = "Discount respects the cap", Purpose = "Limit the discount for large orders.",
        Module = "Checkout", Keywords = "OrderTotal,DiscountCap", Layers = "Logic", TestFile = TestFile, TargetFiles = Target
    };
    private readonly UnitTestSession _session;
    private readonly List<TaskResult> _tasks =
    [
        new("T1", Target, ThreadTaskStatus.Succeeded, "Removed the cap.", Diff, null, 1, 1),
        new("V1-1", Target, ThreadTaskStatus.Succeeded, "Restored the cap before rounding.", Diff, null, 1, 1)
    ];
    private readonly VerificationReport _verification = new() { Outcome = VerificationReport.Passed };

    public RegressionLessonTests()
    {
        _session = new UnitTestSession
        {
            Project = new(Guid.NewGuid(), "Shop", ".", [], [], "shop"), Settings = new(), Suites = [], Tests = [_test],
            Timeout = TimeSpan.FromSeconds(10), Developer = "dev"
        };
        _session.Report.Outcome = UnitTestReport.Passed;
        _session.Baseline[_test.Id] = _session.After[_test.Id] = new TestVerdict(UnitTestResult.Passed, 1, null, null);
        _session.Items[_test.Id] = new UnitTestReportItem
        {
            Id = _test.Id, Number = _test.DisplayNumber, Decision = PlanTests.Keep, Verdict = UnitTestReportItem.Ok,
            Baseline = "passed", After = "passed", Message = "runner-output"
        };
        _session.Report.Tests.Add(_session.Items[_test.Id]);
        _session.Regressions[_test.Id] = new RegressionEvidence(1, Target, "The cap was checked too late.", 2);
        var failed = new UnitTestRoundReport { Round = 1, Ran = 1, Failed = 1, Regressions = [_test.DisplayNumber], FixTargets = [Target] };
        var passed = new UnitTestRoundReport { Round = 2, Ran = 1, Passed = 1 };
        _session.Report.Rounds.AddRange([failed, passed]);
        _verification.Rounds.Add(new VerificationRound { Round = 1, UnitTests = failed, FixTasks = ["V1-1"] });
        _verification.Rounds.Add(new VerificationRound { Round = 2, UnitTests = passed });
    }

    [Fact]
    public void Keeps_the_test_and_target_searchable_without_copying_logs_diffs_or_sensitive_labels()
    {
        using var _ = Lang.Use("en");
        var secrets = TestSecrets.Guard();
        const string sensitive = "UnlistedSensitiveValue928174";
        secrets.Protect("private", sensitive);
        _test.Module = sensitive;
        _test.Keywords = sensitive + "," + _test.Keywords + "," + string.Join(",", Enumerable.Range(1, 18).Select(i => $"Label{i}"));
        var lesson = Assert.Single(RegressionLessons.Build(_session, new(_tasks, 0, 0, 0), _verification, null, secrets));
        Assert.Equal(_session.Project.ProjectId, lesson.ProjectId);
        Assert.Equal(MemoryKind.Lesson, lesson.Kind);
        Assert.Contains("UT0007", lesson.Keywords);
        Assert.Contains("DiscountPolicy", lesson.Keywords);
        Assert.Contains("DiscountCap", lesson.Keywords);
        Assert.DoesNotContain(sensitive, lesson.Module);
        Assert.DoesNotContain(sensitive, lesson.Keywords);
        Assert.Contains("The cap was checked too late.", lesson.Description);
        Assert.Contains("Restored the cap before rounding.", lesson.Description);
        Assert.Contains("round 2", lesson.Description);
        Assert.DoesNotContain("runner-output", lesson.Description);
        Assert.DoesNotContain("newRate", lesson.Description);
    }

    [Theory]
    [InlineData("no-baseline")]
    [InlineData("failed-before")]
    [InlineData("skipped-after")]
    [InlineData("flaky")]
    [InlineData("quarantined")]
    [InlineData("updated")]
    [InlineData("test-file-edit")]
    [InlineData("other-project")]
    [InlineData("different-test")]
    [InlineData("different-file")]
    [InlineData("wrong-round")]
    [InlineData("no-op")]
    [InlineData("partial")]
    [InlineData("unverified")]
    [InlineData("blocked")]
    [InlineData("test-only")]
    [InlineData("unsafe-summary")]
    public void Rejects_unproven_or_unsafe_repairs(string gap)
    {
        TestingReport? testing = null;
        switch (gap)
        {
            case "no-baseline": _session.Baseline.Clear(); break;
            case "failed-before": _session.Baseline[_test.Id] = new(UnitTestResult.Failed, 1, null, null); break;
            case "skipped-after": _session.After[_test.Id] = new(UnitTestResult.Skipped, 1, null, "No runner"); break;
            case "flaky": _session.After[_test.Id] = _session.After[_test.Id] with { Flaky = true }; break;
            case "quarantined": _session.Quarantine[_test.Id] = "Unstable"; break;
            case "updated": _session.Items[_test.Id].Decision = PlanTests.Update; break;
            case "test-file-edit": _tasks.Add(_tasks[0] with { TaskKey = "T2", File = @".\tests\DiscountTests.cs" }); break;
            case "other-project": _test.ProjectKey = "another"; break;
            case "different-test": _verification.Rounds[0].UnitTests!.Regressions = ["UT-0008"]; break;
            case "different-file": _tasks[1] = _tasks[1] with { File = "src/Order.cs" }; break;
            case "wrong-round":
                _tasks[1] = _tasks[1] with { TaskKey = "V2-1" };
                _verification.Rounds[0].FixTasks = ["V2-1"];
                break;
            case "no-op": _tasks[1] = _tasks[1] with { Diff = "--- a/file\n+++ b/file\n@@ block 1 @@\n unchanged" }; break;
            case "partial": _tasks.Add(_tasks[0] with { TaskKey = "T2", File = "ui/cart.js", Status = ThreadTaskStatus.Failed }); break;
            case "unverified": _verification.Outcome = VerificationReport.Unverified; break;
            case "blocked": testing = new TestingReport { Outcome = TestingReport.Blocked }; break;
            case "test-only": _session.Report.TestOnly = true; break;
            case "unsafe-summary": _tasks[1] = _tasks[1] with { Summary = "Patched:\n```csharp\nreturn newRate;\n```" }; break;
        }
        Assert.Empty(RegressionLessons.Build(_session, new(_tasks, 0, 0, 0), _verification, testing, TestSecrets.Guard()));
    }
}
