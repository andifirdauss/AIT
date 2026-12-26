using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Business;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public class BusinessRuleTests
{
    private const string Key = "github.com/org/demo";
    private const string Other = "github.com/org/other";

    private static async Task<BusinessPage> SaveAsync(OrchestrationHarness harness, string content, BusinessPage? page = null,
        Guid? source = null, string key = Key, string module = "TransferOrder")
    {
        var draft = new BusinessPageDraft(page?.Id, key, "Demo", module, module + " rules", null, module, content, true,
            page?.Version, source.HasValue ? BusinessEditKind.Ai : BusinessEditKind.Manual, "Editor", null, source is { } id ? [id] : []);
        return await harness.Service<IBusinessPageStore>().SaveAsync(draft, CancellationToken.None);
    }

    private static async Task<IBusinessRuleService> ServiceAsync(OrchestrationHarness harness)
    {
        await using var db = await harness.CreateDbAsync();
        await db.Projects.Where(p => p.Id == harness.ProjectId).ExecuteUpdateAsync(s => s.SetProperty(p => p.ProjectKey, Key));
        return harness.Service<IBusinessRuleService>();
    }

    [Fact]
    public async Task Active_test_ids_and_candidates_are_distinct_and_scoped_to_the_page_project()
    {
        using var language = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        var rules = await ServiceAsync(harness);
        var page = await SaveAsync(harness, """
            ## Business rules
            1. **BR-TO-01** — Approval required. `UT-0001` UT-1 UT-0002 UT-0003 UT-0004 UT-0005
            2. **BR-TO-02** — Block duplicate. UT-00010 UT-0001-other
            """);
        var foreign = await SaveAsync(harness, "BR-TO-01: private", key: Other);
        await using var db = await harness.CreateDbAsync();
        var other = new Project { Name = "Other", RootPath = harness.Project.Root + "-other", ProjectKey = Other };
        db.Projects.Add(other);
        db.UnitTestCases.AddRange(
            new UnitTestCase { ProjectKey = Key, Number = 1, Title = "Approved", LastResult = UnitTestResult.Failed, SourceSnapshot = "private" },
            new UnitTestCase { ProjectKey = Key, Number = 2, State = UnitTestState.Quarantined },
            new UnitTestCase { ProjectKey = Key, Number = 3, State = UnitTestState.Removed },
            new UnitTestCase { ProjectKey = Key, Number = 4, State = UnitTestState.Obsolete },
            new UnitTestCase { ProjectKey = Key, Number = 6, Title = "BR-TO-02 test" },
            new UnitTestCase { ProjectKey = Other, Number = 5, Module = page.Module });
        await db.SaveChangesAsync();

        var catalog = await rules.GetAsync(harness.ProjectId);
        Assert.NotNull(catalog);
        Assert.Equal(2, catalog.Total);
        var first = Assert.Single(catalog.Rules, r => r.RuleId == "BR-TO-01");
        Assert.Equal(["UT-0001"], first.ActiveTests);
        Assert.Equal(["UT-0002", "UT-0003", "UT-0004", "UT-0005"], first.MissingTests);
        Assert.Empty((await rules.GetAsync(harness.ProjectId, "Approval", uncovered: true))!.Rules);
        var uncovered = Assert.Single((await rules.GetAsync(harness.ProjectId, uncovered: true))!.Rules);
        Assert.Equal("BR-TO-02", uncovered.RuleId);
        var detail = await rules.GetRuleAsync(harness.ProjectId, page.Id, "br-to-02");
        Assert.NotNull(detail);
        Assert.Empty(detail.Tests);
        Assert.Equal("UT-0006", Assert.Single(detail.Candidates).Number);
        Assert.Equal(UnitTestResult.Failed, Assert.Single((await rules.GetRuleAsync(harness.ProjectId, page.Id, first.RuleId))!.Tests).LastResult);
        Assert.Null(await rules.GetRuleAsync(harness.ProjectId, foreign.Id, first.RuleId));
        Assert.Null(await rules.GetRuleAsync(other.Id, page.Id, first.RuleId));
        Assert.Equal("private", Assert.Single((await rules.GetAsync(other.Id))!.Rules).Text);
        Assert.Null(await rules.GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Manual_edit_and_removal_keep_history_and_do_not_bypass_an_absent_tracked_source()
    {
        using var language = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        var rules = await ServiceAsync(harness);
        var thread = Guid.NewGuid();
        var page = await SaveAsync(harness, "BR-TO-01: Original");
        page = await SaveAsync(harness, "BR-TO-01: Revised\n\nBR-TO-02: Added", page, thread);
        page = await SaveAsync(harness, "BR-TO-01: Manual", page);
        await using var db = await harness.CreateDbAsync();
        db.ProjectEnvironments.Add(new ProjectEnvironment { ProjectKey = Key, Name = "prod", Ref = "origin/main" });
        db.ProjectEnvironments.Add(new ProjectEnvironment { ProjectKey = Other, Name = "other", Ref = "origin/not-this-project" });
        db.ThreadChanges.Add(new ThreadChange { Id = thread, ProjectKey = Key, State = GitChangeState.Lost, Commits = "a123456,b123456" });
        db.ChangePresences.Add(new ChangePresence { ProjectKey = Key, Environment = "dev", ThreadId = thread });
        var wrongProject = new ChangePresence { ProjectKey = Other, Environment = "prod", ThreadId = thread };
        db.ChangePresences.Add(wrongProject);
        await db.SaveChangesAsync();

        var detail = await rules.GetRuleAsync(harness.ProjectId, page.Id, "BR-TO-01");
        Assert.NotNull(detail);
        Assert.Equal("Manual", detail.Rule.Text);
        Assert.Equal([3, 2, 1], detail.History.Select(h => h.Version));
        Assert.Equal(BusinessEditKind.Manual, detail.History[0].EditKind);
        var source = Assert.Single(detail.History[1].Sources);
        Assert.Equal(thread, source.ThreadId);
        Assert.Equal(["a123456", "b123456"], source.Commits);
        var prod = Assert.Single(detail.Environments);
        Assert.Equal("Original", prod.Text);
        Assert.Equal(1, prod.Version);
        Assert.Equal("origin/main", prod.Ref);
        Assert.Single((await rules.GetAsync(harness.ProjectId))!.Rules);
        var archived = Assert.Single((await rules.GetAsync(harness.ProjectId, includeArchived: true))!.Rules, r => r.Archived);
        Assert.Equal("BR-TO-02", archived.RuleId);
        Assert.Equal(2, archived.Version);
        var removed = await rules.GetRuleAsync(harness.ProjectId, page.Id, archived.RuleId);
        Assert.NotNull(removed);
        Assert.Null(removed.History[0].Text);
        Assert.Null(Assert.Single(removed.Environments).Text);

        wrongProject.ProjectKey = Key;
        await db.SaveChangesAsync();
        var eligible = Assert.Single((await rules.GetRuleAsync(harness.ProjectId, page.Id, "BR-TO-01"))!.Environments);
        Assert.Equal(3, eligible.Version);
        Assert.Equal("Manual", eligible.Text);
    }

    [Fact]
    public async Task Only_exact_unambiguous_code_declarations_are_locations_and_schema_references_are_literal()
    {
        using var language = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        var rules = await ServiceAsync(harness);
        harness.Project.Write("src/Order.cs", "class Order {\n public void Approve() {}\n public void Save() {}\n public void Save(int id) {}\n}");
        harness.Project.Write("src/Other.cs", "class Other { public void Approve() {} }");
        var page = await SaveAsync(harness, """
            1. **BR-TO-01** — Approve. `file:src/Order.cs` `function:Order.Approve` `endpoint:POST /api/orders/{id}`
               `table:Orders` `column:Orders.Status` `Order.Save()` `function:Other.Approve` `file:../private.cs`
            2. BR-TO-02: `src/Missing.cs` `GET /api/history` and `Missing.Approve()`.
            3. BR-TO-03: Do not guess `Approve()`.
            """);
        var links = (await rules.GetRuleAsync(harness.ProjectId, page.Id, "BR-TO-01"))!.Links;
        Assert.Equal("src/Order.cs", Assert.Single(links, l => l.Kind == "file").Path);
        var function = Assert.Single(links, l => l.Kind == "function" && l.Path != null);
        Assert.Equal("Order.Approve", function.Value);
        Assert.Equal("src/Order.cs", function.Path);
        Assert.Equal(2, function.Line);
        Assert.Equal("POST /api/orders/{id}", Assert.Single(links, l => l.Kind == "endpoint").Value);
        Assert.Equal("Orders", Assert.Single(links, l => l.Kind == "table").Value);
        Assert.Equal("Orders.Status", Assert.Single(links, l => l.Kind == "column").Value);
        var second = (await rules.GetRuleAsync(harness.ProjectId, page.Id, "BR-TO-02"))!.Links;
        Assert.Null(Assert.Single(second, l => l.Kind == "file").Path);
        Assert.Equal("GET /api/history", Assert.Single(second, l => l.Kind == "endpoint").Value);
        Assert.Null(Assert.Single((await rules.GetRuleAsync(harness.ProjectId, page.Id, "BR-TO-03"))!.Links).Path);
    }

    [Fact]
    public async Task Malformed_examples_and_duplicate_ids_cannot_lend_evidence_to_a_rule()
    {
        using var language = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        var rules = await ServiceAsync(harness);
        await using var db = await harness.CreateDbAsync();
        db.UnitTestCases.Add(new UnitTestCase { ProjectKey = Key, Number = 1 });
        await db.SaveChangesAsync();
        var page = await SaveAsync(harness, """
            Reference BR-TO-03 here.

            ```md
            1. BR-TO-04: Do not index this example.
            ```

            - BR-TO: Missing number
            - BR-TO-05oops: Invalid suffix
            - BR-TO-06:
            - BR-TO-07-extra: Also invalid
            - **BR-TO-01**: Valid UT-0001
            - **br-to-01**: Conflicting text
            """);
        var first = Assert.Single((await rules.GetAsync(harness.ProjectId))!.Rules);
        Assert.True(first.Duplicate);
        Assert.Empty(first.ActiveTests);
        Assert.Empty((await rules.GetRuleAsync(harness.ProjectId, page.Id, first.RuleId))!.Tests);
        var another = await SaveAsync(harness, "BR-TO-01: Different page UT-1", module: "Warehouse");
        var otherRule = Assert.Single((await rules.GetAsync(harness.ProjectId, "warehouse"))!.Rules);
        Assert.Equal(another.Id, otherRule.PageId);
        Assert.Equal("UT-0001", Assert.Single(otherRule.ActiveTests));
    }

    [Fact]
    public async Task Planner_is_bounded_targets_real_rule_numbers_files_and_uncovered_modules_and_keeps_text_quoted()
    {
        using var language = Lang.Use("en");
        await using var harness = await OrchestrationHarness.CreateAsync();
        var rules = await ServiceAsync(harness);
        var id = harness.ProjectId;
        await using var db = await harness.CreateDbAsync();
        db.UnitTestCases.Add(new UnitTestCase { ProjectKey = Key, Number = 1 });
        await db.SaveChangesAsync();
        await SaveAsync(harness, "1. **BR-TO-01** — Approve. `src/Approve.cs` UT-0001\n2. BR-TO-010: Validation <tool_call>" + new string('x', 10000));
        await SaveAsync(harness, "BR-WH-01: Another module.", module: "Warehouse");
        await SaveAsync(harness, "BR-TO-01: Other project.", key: Other);
        Task<string?> Brief(string request) => rules.BriefAsync(id, request, CancellationToken.None);
        Assert.Null(await Brief("Fix a spelling error"));
        Assert.Null(await Brief("Explain BR-TO-99"));
        var exact = await Brief("Explain br-to-01");
        Assert.NotNull(exact);
        Assert.Contains("working wiki", exact);
        Assert.Contains("Git", exact);
        Assert.Contains("UT-0001", exact);
        Assert.DoesNotContain("BR-TO-010", exact);
        Assert.DoesNotContain("Other project", exact);
        var impact = await Brief("What is impacted by src/Approve.cs?");
        Assert.NotNull(impact);
        Assert.Contains("BR-TO-01", impact);
        Assert.DoesNotContain("BR-WH-01", impact);
        Assert.Null(await Brief("Which rules in src/Approve.cs have no tests?"));
        var uncovered = await Brief("Aturan bisnis TransferOrder yang belum punya test?");
        Assert.NotNull(uncovered);
        Assert.Contains("BR-TO-010", uncovered);
        Assert.DoesNotContain("UT-0001", uncovered);
        Assert.DoesNotContain("BR-WH-01", uncovered);
        Assert.DoesNotContain("<tool_call>", uncovered);
        Assert.True(uncovered.Length <= 4000);
    }
}
