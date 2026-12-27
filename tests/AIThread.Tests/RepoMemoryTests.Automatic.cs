using AIThread.Common.DTOs;
using AIThread.Data.Memory;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    private sealed class EvidenceCheck : IKnowledgeReviewer
    {
        public List<KnowledgeReviewItem> Seen { get; } = [];
        public Task<KnowledgeReviewResult> ReviewAsync(IReadOnlyList<KnowledgeReviewItem> items, int maxTokens, CancellationToken cancellationToken)
        {
            Seen.AddRange(items);
            return Task.FromResult(new KnowledgeReviewResult(items.Select(i => i.Id).ToHashSet(), 17));
        }
    }

    [Theory]
    [InlineData("automatic", "Order supports search.", true, true)]
    [InlineData("automatic", "Order supports pagination.", true, false)]
    [InlineData("automatic", "Order supports search.", false, false)]
    [InlineData("automatic", "Order approval is not required.", true, false)]
    [InlineData("balanced", "Order supports search.", true, false)]
    [InlineData("manual", "Order supports search.", true, false)]
    public async Task AutomaticRequiresIndependentReviewAndMatchingDeclaredCapability(string mode, string claim, bool available, bool publish)
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        h.Project.Write("OrderService.cs", "public class OrderService { public int Search(int page) => page; }\n");
        await CommitDeepChangesAsync(h);
        var rules = new LearningPolicyStore(state.Root);
        rules.Save(h.ProjectId, new(mode, UseReviewer: true), true);
        var reviewer = new EvidenceCheck();
        var scan = Create(h, state, new EvidenceModel { Claim = claim }, new Clock(), rules, available ? reviewer : null);
        var result = await scan.ScanAsync(h.ProjectId, Ct);
        Assert.Equal(!publish, result.HasDraft);
        Assert.Equal(publish ? 1 : 0, result.AutomaticCount);
        await using var db = await h.Service<LongMemoryStore>().CreateAsync(Ct);
        await using var wiki = await h.Service<BusinessMemoryStore>().CreateAsync(Ct);
        Assert.Equal(publish, await db.LongMemories.AnyAsync(m => m.Description.Contains(claim), Ct));
        Assert.Equal(publish, await wiki.BusinessPages.AnyAsync(p => p.Content.Contains(claim), Ct));
        if (publish)
        {
            var item = Assert.Single(reviewer.Seen);
            Assert.StartsWith("1: public class OrderService", item.Evidence);
            Assert.Equal("extractor", item.ExtractorModel);
        }
        if (claim.Contains("approval")) Assert.Empty(reviewer.Seen);
    }
}
