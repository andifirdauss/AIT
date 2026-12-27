using AIThread.Common.DTOs;

namespace AIThread.Tests;

public sealed class KnowledgeInboxTests
{
    [Fact]
    public void CountsLastScansButOnlyListsUndecidedFindingsInOpenDrafts()
    {
        static RepoMemoryFindingDto Finding(string module, string state, string text) =>
            new RepoMemoryFindingDto(Guid.NewGuid(), text, "src/file.cs", 42, "commit", "model", "high", state)
            { Module = module, Reason = "Review the access rule" };
        static RepoMemoryStatusDto Project(string name) => new(Guid.NewGuid(), name, "commit", "commit", false, false, null);

        var result = KnowledgeInboxDto.From([
            Project("Accounts") with
            {
                HasDraft = true, PendingCount = 2, AutomaticCount = 1,
                Findings = [Finding("Roles", "approve", "Accepted"), Finding("Roles", "pending", "New access rule"),
                    Finding("roles", "edit", "Edited access rule"), Finding("Groups", "reject", "Rejected")]
            },
            Project("Billing") with { HasDraft = true, PendingCount = 1, Findings = [Finding("Roles", "edit", "Check billing")] },
            Project("Reports") with { HasDraft = true, Findings = [Finding("Sales", "approve", "Ready to finish")] },
            Project("Archive") with { UnchangedCount = 1, Findings = [Finding("Legacy", "pending", "No open draft")] }
        ]);

        Assert.Equal(new KnowledgeSummaryDto(4, 3, 7, 1, 1, 3), result.Summary);
        var roles = Assert.Single(result.Projects[0].Modules);
        Assert.Equal(new KnowledgeInboxModuleDto("Roles", 2, "New access rule", "Review the access rule"), roles);
        Assert.Equal("Check billing", Assert.Single(result.Projects[1].Modules).Example);
        Assert.True(result.Projects[2].HasDraft);
        Assert.Empty(result.Projects[2].Modules);
        Assert.False(result.Projects[3].HasDraft);
        Assert.Empty(result.Projects[3].Modules);
    }
}
