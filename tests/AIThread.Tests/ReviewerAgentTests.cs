using AIThread.Common.Enums;
using AIThread.Service.Orchestration;
using AIThread.Service.Workspace;

namespace AIThread.Tests;

public class ReviewerAgentTests
{
    [Fact]
    public void Parses_issues_from_json_wrapped_in_prose()
    {
        var result = ReviewerAgent.Parse("""
            Here is my review:
            ```json
            {"approved": false, "summary": "Selector salah.", "issues": [
              {"file": "`wwwroot/js/user.js`", "anchor": "$('#txtDesc')", "problem": "Wrong id.", "fix": "Use #txtDescription."},
              {"file": "src/A.cs", "problem": "Missing using."},
              {"file": "", "problem": "no file"},
              {"file": "src/B.cs"}
            ]}
            ```
            """);

        Assert.False(result.Approved);
        Assert.Null(result.Error);
        Assert.Equal("Selector salah.", result.Summary);
        Assert.Equal(2, result.Issues.Count);
        Assert.Equal(new ReviewIssue("wwwroot/js/user.js", "$('#txtDesc')", "Wrong id.", "Use #txtDescription."), result.Issues[0]);
        Assert.Equal("Missing using.", result.Issues[1].Fix);
        Assert.Null(result.Issues[1].Anchor);
    }

    [Fact]
    public void Approval_follows_the_issue_list()
    {
        Assert.True(ReviewerAgent.Parse("""{"approved": false, "summary": "hmm", "issues": []}""").Approved);
        Assert.False(ReviewerAgent.Parse("""{"approved": true, "issues": [{"file": "a.cs", "problem": "p"}]}""").Approved);
    }

    [Theory]
    [InlineData("Looks good to me!")]
    [InlineData("{ not json at all }")]
    public void Unreadable_answers_count_as_no_review(string content)
    {
        var result = ReviewerAgent.Parse(content);

        Assert.NotNull(result.Error);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Input_keeps_current_failures_and_build_without_historical_patches()
    {
        var plan = new ThreadPlan
        {
            Summary = "Add description",
            Contract = [new ContractItem { Name = "UI input id", Value = "txtDescription" }],
            Tasks = [new PlanTask { Id = "T1", Title = "View", File = "Views/User/Index.cshtml", Instruction = "Add input." }]
        };
        TaskResult[] results =
        [
            new("T1", "Views/User/Index.cshtml", ThreadTaskStatus.Failed, null, null, "Superseded failure.", 100, 10),
            new("T1", "Views/User/Index.cshtml", ThreadTaskStatus.Succeeded, "Superseded summary.", "+<input id=\"txtDescription\" />\n", null, 100, 10),
            new("V1-1", "wwwroot/js/user.js", ThreadTaskStatus.Failed, null, null, "No valid SEARCH/REPLACE block.", 100, 10)
        ];

        var input = ReviewerAgent.BuildInput("Tambah deskripsi", plan, plan.Tasks, results, "Build `dotnet build App.slnx` succeeded in 3.0s.\n");

        Assert.Contains("- UI input id: txtDescription", input);
        Assert.Contains("## T1 · View — Succeeded", input);
        Assert.DoesNotContain("+<input id=\"txtDescription\" />", input);
        Assert.DoesNotContain("Superseded", input);
        Assert.Contains("## V1-1 · wwwroot/js/user.js — Failed", input);
        Assert.Contains("Error: No valid SEARCH/REPLACE block.", input);
        Assert.Contains("succeeded in 3.0s", input);
    }

    [Fact]
    public async Task File_evidence_masks_both_versions_before_selecting_changed_lines()
    {
        using var workspace = new TempWorkspace();
        const string file = "config/app.yml";
        const string before = "Jwt:\n  Key: ReviewerOld-912345\n";
        const string after = "Jwt:\n  Key: ReviewerNew-978014\n";
        var fullPath = workspace.Write(file, after);
        var original = System.Text.Encoding.UTF8.GetBytes(before);
        var snapshot = new ReviewFileSnapshot(file, true, original, FileJournal.Hash(original), FileJournal.Hash(await File.ReadAllBytesAsync(fullPath)), false);
        var guard = TestSecrets.Guard();
        guard.Configure(true, true);

        var evidence = await ReviewFileDiff.ReadAsync(snapshot, new WorkspaceScope(workspace.Root), guard, CancellationToken.None);

        Assert.Contains("-  Key: {{AIT_SECRET:", evidence);
        Assert.Contains("+  Key: {{AIT_SECRET:", evidence);
        Assert.DoesNotContain("ReviewerOld-912345", evidence);
        Assert.DoesNotContain("ReviewerNew-978014", evidence);
    }

    [Fact]
    public async Task Missing_current_file_is_not_presented_as_a_journaled_deletion()
    {
        using var workspace = new TempWorkspace();
        var original = "original content"u8.ToArray();
        var snapshot = new ReviewFileSnapshot("missing.cs", true, original, FileJournal.Hash(original), FileJournal.Hash("last write"u8.ToArray()), false);

        var evidence = await ReviewFileDiff.ReadAsync(snapshot, new WorkspaceScope(workspace.Root), TestSecrets.Guard(), CancellationToken.None);

        Assert.Contains("the workspace no longer matches the journal", evidence);
        Assert.DoesNotContain("original content", evidence);
        Assert.DoesNotContain("/dev/null", evidence);
    }
}
