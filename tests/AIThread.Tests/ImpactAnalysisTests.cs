using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;
using AIThread.Service.Workspace.Structure;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public class ImpactAnalysisTests
{
    [Theory]
    [InlineData("Analisis dampak perubahan tarif", true, true)]
    [InlineData("Analisa dampak di UI", true, true)]
    [InlineData("Apa dampaknya jika tombol ini dihapus?", true, true)]
    [InlineData("Impact analysis for Checkout", true, true)]
    [InlineData("Analyze the impact of removing this field", true, true)]
    [InlineData("What is the impact on existing clients?", true, true)]
    [InlineData("Ubah perhitungan insentif SPG berdasarkan target bulanan", false, true)]
    [InlineData("Change payroll rounding", false, true)]
    [InlineData("Refactor PayrollService.cs", false, true)]
    [InlineData("Fix typo on the login screen", false, false)]
    [InlineData("Hapus data transaksi sebelum 2020", false, true)]
    [InlineData("Migrate old customer records", false, true)]
    [InlineData("Ubah hak akses admin", false, true)]
    [InlineData("Revoke permissions for guests", false, true)]
    [InlineData("Change the API response shape", false, true)]
    [InlineData("Refactor cross-module validation", false, true)]
    [InlineData("What are the current payroll rules?", false, false)]
    [InlineData("Ubah warna tombol Simpan", false, false)]
    [InlineData("Fix typo in README", false, false)]
    public void Routes_only_explicit_requests_or_risky_changes(string prompt, bool requested, bool needed)
    {
        var project = new ProjectContext(Guid.NewGuid(), "Demo", Path.GetTempPath(), [], []);
        Assert.Equal(requested, ImpactAnalysis.Requested(prompt));
        Assert.Equal(needed, ImpactAnalysis.Needed(Input(project, prompt)));
    }

    [Fact]
    public async Task Follows_only_resolved_calls_to_the_right_function_and_active_tests_in_this_project()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        var project = await UnitTestCatalogTests.PrepareAsync(h);
        h.Project.Write("src/Rules.cs", "class Rules { public int MonthlyBonus() => 10; public int Unrelated() => 20; }");
        h.Project.Write("src/Payroll.cs", "class Payroll { public int Total() => new Rules().MonthlyBonus(); }");
        h.Project.Write("src/Report.cs", "class Report { public int Preview() => new Payroll().Total(); }");
        h.Project.Write("src/Elsewhere.cs", "class Elsewhere { public int Read() => new Rules().Unrelated(); }");
        h.Project.Write("src/Foreign.cs", "class Foreign { public int Show() => 0; }");
        var other = new Project { Name = "Other", RootPath = Path.Combine(h.Project.Root, "Other"), ProjectKey = "other" };
        await using (var db = await h.CreateDbAsync())
        {
            db.Projects.Add(other);
            db.CodeFunctionScans.AddRange(
                Scan(project.ProjectId, "Payroll.Total", "Rules.MonthlyBonus"),
                Scan(project.ProjectId, "Report.Preview", "Payroll.Total"),
                Scan(project.ProjectId, "Elsewhere.Read", "Rules.Unrelated"),
                Scan(project.ProjectId, "Missing.Old", "Rules.MonthlyBonus"),
                Scan(other.Id, "Foreign.Show", "Rules.MonthlyBonus"));
            await db.SaveChangesAsync();
        }
        var input = Input(project, "Analyze the impact of changing MonthlyBonus in src/Rules.cs");
        var session = new UnitTestSession
        {
            Project = project, Settings = new UnitTestSettings { ProjectKey = project.Key }, Developer = "dev", Timeout = TimeSpan.FromSeconds(10), Suites = [],
            Tests = [
                new() { ProjectKey = project.Key, Number = 8, TargetFiles = "src/Rules.cs" },
                new() { ProjectKey = project.Key, Number = 9, TargetFiles = "src\\Report.cs" },
                new() { ProjectKey = project.Key, Number = 10, TargetSymbols = "Payroll.Total" },
                new() { ProjectKey = project.Key, Number = 11, State = UnitTestState.Quarantined, TargetFiles = "src/Rules.cs" },
                new() { ProjectKey = other.ProjectKey, Number = 12, TargetFiles = "src/Rules.cs" },
                new() { ProjectKey = project.Key, Number = 13, TargetFiles = "src/Elsewhere.cs" }
            ]
        };
        var report = await Build(h, input with { UnitTests = session, CodeMap = [new("src/Rules.cs", "Compensation", MemoryLayer.Logic, null, CodeMapSource.Manual)] });
        Assert.Contains("Rules.MonthlyBonus", report);
        Assert.Contains("Direct (recorded call): `src/Payroll.cs:1 · Payroll.Total`", report);
        Assert.Contains("Indirect (recorded call): `src/Report.cs:1 · Report.Preview`", report);
        Assert.Contains("Compensation", report);
        Assert.Contains("UT-0008, UT-0009, UT-0010", report);
        Assert.DoesNotContain("UT-0011", report);
        Assert.DoesNotContain("UT-0012", report);
        Assert.DoesNotContain("UT-0013", report);
        Assert.DoesNotContain("Elsewhere", report);
        Assert.DoesNotContain("Missing", report);
        Assert.DoesNotContain("Foreign", report);
    }

    [Fact]
    public async Task Without_scans_uses_declarations_and_syntax_not_comments_protected_or_third_party_files()
    {
        using var _ = Lang.Use("id");
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write(".aithread/project.json", """{"secrets":{"deny":["private/**"]}}""");
        h.Project.Write("thirdpartylibs.xml", "<libraries><library><location>vendor</location></library></libraries>");
        h.Project.Write("Policy.cs", "class Policy { public int CalculateSpgIncentive() => 120; }");
        h.Project.Write("Batch.cs", "class Batch { public int RunMonthly() => new Policy().CalculateSpgIncentive(); }");
        h.Project.Write("Portal.cs", "class Portal { public int Show() => new Batch().RunMonthly(); }");
        h.Project.Write("Notes.cs", "// CalculateSpgIncentive()\nclass Notes { string sample = \"CalculateSpgIncentive()\"; }");
        h.Project.Write("private/Hidden.cs", "class Hidden { public int Read() => new Policy().CalculateSpgIncentive(); }");
        h.Project.Write("vendor/External.cs", "class External { public int Read() => new Policy().CalculateSpgIncentive(); }");
        var project = (await h.Service<IProjectService>().GetContextAsync(h.ProjectId))!;
        var report = await Build(h, Input(project, "Ubah perhitungan insentif SPG berdasarkan target bulanan"));
        Assert.Contains("Policy.CalculateSpgIncentive", report);
        Assert.Contains("Langsung (kandidat referensi): `Batch.cs:1 · Batch.RunMonthly`", report);
        Assert.Contains("Tidak langsung (kandidat referensi): `Portal.cs:1 · Portal.Show`", report);
        Assert.Contains("periode yang sudah ditutup", report);
        Assert.DoesNotContain("panggilan tercatat", report);
        Assert.DoesNotContain("Notes", report);
        Assert.DoesNotContain("Hidden", report);
        Assert.DoesNotContain("External", report);
        Assert.DoesNotContain("120", report);
    }

    [Fact]
    public async Task Module_only_match_is_a_candidate_and_an_unknown_target_gets_a_question_not_a_clean_bill_of_health()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("Engine.cs", "class Engine { public int Compute() => 1; }");
        var project = (await h.Service<IProjectService>().GetContextAsync(h.ProjectId))!;
        var input = Input(project, "Impact analysis for payroll") with { CodeMap = [new("Engine.cs", "Payroll", MemoryLayer.Logic, null, CodeMapSource.Manual)] };
        var report = await Build(h, input);
        Assert.Contains("Target candidate: `Engine.cs`", report);
        Assert.Contains("Engine.Compute", report);
        Assert.Contains("does not rule out impact", report);
        var unknown = await Build(h, Input(project, "What is the impact of deleting Unavailable.cs from payroll?"));
        Assert.Contains("No matching target", unknown);
        Assert.Contains("Which file", unknown);
        Assert.Contains("closed periods", unknown);
        Assert.DoesNotContain("Engine.cs", unknown);
    }

    [Fact]
    public async Task Bounds_fan_out_and_keeps_the_risk_question_when_results_are_omitted()
    {
        using var _ = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("Rules.cs", "class Rules { public int Commission() => 1; }");
        for (var i = 0; i < 15; i++)
            h.Project.Write($"Client{i:00}.cs", $"class Client{i:00} {{ public int GetValue{i:00}() => new Rules().Commission(); }}");
        var project = (await h.Service<IProjectService>().GetContextAsync(h.ProjectId))!;
        var report = await Build(h, Input(project, "Impact analysis for Commission in Rules.cs"));
        Assert.Contains("Client00.cs", report);
        Assert.DoesNotContain("Client14.cs", report);
        Assert.Contains("omitted", report);
        Assert.Contains("closed periods", report);
        Assert.InRange(report.Length, 1, 3500);
    }

    private static PlannerInput Input(ProjectContext project, string prompt) => new(
        new ThreadRequest(ThreadSource.Dashboard, prompt, null, null, project.RootPath, project.ProjectId, null),
        project, [], new WorkspaceScope(project.RootPath), new RuntimeSettings("http://router.test", null, null, null, true, true, 24, 1, 8, 60));

    private static Task<string> Build(OrchestrationHarness h, PlannerInput input) => ImpactAnalysis.BuildAsync(input,
        h.Service<ICodeStructureService>(), h.Service<IDbContextFactory<AIThreadDbContext>>(), CancellationToken.None);

    private static CodeFunctionScan Scan(Guid projectId, string caller, string callee)
    {
        var path = $"src/{caller.Split('.')[0]}.cs";
        return new CodeFunctionScan
        {
            ProjectId = projectId, Path = path, Symbol = caller, Key = FunctionSpans.Key(path, caller, null),
            Status = FunctionScanStatus.Done, StartLine = 1, EndLine = 1,
            Calls = [new() { Kind = CodeCallKind.Method, Target = callee, Line = 1, ResolvedPath = $"src/{callee.Split('.')[0]}.cs", ResolvedSymbol = callee }]
        };
    }
}
