using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    [Fact]
    public async Task PublishRequiresReviewAndUsesOnlyApprovedEditsForBothStores()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("Dispatch.cs", "class Dispatch {}\n");
        await PrepareAsync(h);
        var scan = Create(h, state, new DeepModel(), new Clock());
        var id = h.ProjectId;
        var first = await scan.DeepScanAsync(id, Ct);
        var draft = (await scan.DraftAsync(id, Ct))!;
        Assert.Equal(2, first.PendingCount);
        Assert.Empty(Assert.Single(draft.Modules).Proposed);
        await Assert.ThrowsAsync<AppValidationException>(() => scan.ScanAsync(id, Ct));
        var order = first.Findings.Single(f => f.File == "OrderService.cs");
        var other = first.Findings.Single(f => f.Id != order.Id);
        var edited = await scan.ReviewAsync(id, new(draft.Version, [order.Id], "edit", "Approval required"), Ct);
        await Assert.ThrowsAsync<AppValidationException>(() => scan.ReviewAsync(id, new(draft.Version, [order.Id], "approve"), Ct));
        var rejected = await scan.ReviewAsync(id, new(edited.Version, [other.Id], "reject"), Ct);
        await Assert.ThrowsAsync<AppValidationException>(() => scan.PublishAsync(id, new(rejected.Version), Ct));
        scan = Create(h, state, new DeepModel(), new Clock());
        var ready = await scan.ReviewAsync(id, new(rejected.Version, [order.Id], "approve"), Ct);
        var proposed = Assert.Single(ready.Modules).Proposed;
        Assert.Contains("Approval required", proposed);
        Assert.DoesNotContain("Dispatch", proposed);
        await using var db = await h.Service<LongMemoryStore>().CreateAsync(Ct);
        await using var wiki = await h.Service<BusinessMemoryStore>().CreateAsync(Ct);
        Assert.False(await db.LongMemories.AnyAsync(Ct));
        Assert.False(await wiki.BusinessPages.AnyAsync(Ct));
        Assert.False((await scan.PublishAsync(id, new(ready.Version), Ct)).HasDraft);
        Assert.Equal(proposed, (await db.LongMemories.SingleAsync(Ct)).Description);
        var page = await wiki.BusinessPages.SingleAsync(Ct);
        Assert.Equal(proposed, page.Content);
        Assert.Equal("Approval required", page.Summary);
        Assert.DoesNotContain("Dispatch", page.Labels);
        await Assert.ThrowsAsync<AppValidationException>(() => scan.PublishAsync(id, new(ready.Version), Ct));
    }

    [Fact]
    public async Task ObserveOnlyBlocksEvenPreviouslyApprovedDraftButAllowsDiscard()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var settings = new AIThread.Service.Implementations.LearningPolicyStore(state.Root);
        var scan = Create(h, state, new EvidenceModel(), new Clock(), settings);
        var id = h.ProjectId;
        var item = Assert.Single((await scan.ScanAsync(id, Ct)).Findings);
        var draft = (await scan.DraftAsync(id, Ct))!;
        var approved = await scan.ReviewAsync(id, new(draft.Version, [item.Id], "approve"), Ct);
        settings.Save(id, new("observe"));
        await Assert.ThrowsAsync<AppValidationException>(() => scan.PublishAsync(id, new(approved.Version), Ct));
        var observe = (await scan.DraftAsync(id, Ct))!;
        Assert.True(observe.ObserveOnly);
        await Assert.ThrowsAsync<AppValidationException>(() => scan.PublishAsync(id, new(observe.Version), Ct));
        var rejected = await scan.ReviewAsync(id, new(observe.Version, [item.Id], "reject"), Ct);
        await scan.PublishAsync(id, new(rejected.Version), Ct);
        await using var store = await h.Service<LongMemoryStore>().CreateAsync(Ct);
        Assert.False(await store.LongMemories.AnyAsync(Ct));
    }
    [Fact]
    public async Task StaleDraftCanBeDismissedButNotPublishedAndExistingBaselineSurvives()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var scan = Create(h, state, new EvidenceModel(), new Clock());
        var id = h.ProjectId;
        var initial = await scan.ScanAsync(id, Ct);
        await PublishAllAsync(scan, id);
        h.Project.Write("OrderService.cs", "class OrderTwo {}\n");
        await CommitDeepChangesAsync(h);
        var next = await scan.ScanAsync(id, Ct);
        var draft = (await scan.DraftAsync(id, Ct))!;
        var ids = next.Findings.Select(f => f.Id).ToArray();
        var ready = await scan.ReviewAsync(id, new(draft.Version, ids, "approve"), Ct);
        h.Project.Write("OrderService.cs", "class OrderThree {}\n");
        await CommitDeepChangesAsync(h);
        Assert.True((await scan.DraftAsync(id, Ct))!.Stale);
        await Assert.ThrowsAsync<AppValidationException>(() => scan.PublishAsync(id, new(ready.Version), Ct));
        var rejected = await scan.ReviewAsync(id, new(ready.Version, ids, "reject"), Ct);
        await scan.PublishAsync(id, new(rejected.Version), Ct);
        Assert.Null(await scan.DraftAsync(id, Ct));
        await using var db = await h.Service<LongMemoryStore>().CreateAsync(Ct);
        Assert.Equal(initial.CurrentCommit, (await db.LongMemories.SingleAsync(Ct)).GitCommit);
        await using var wiki = await h.Service<BusinessMemoryStore>().CreateAsync(Ct);
        Assert.Equal(1, (await wiki.BusinessPages.SingleAsync(Ct)).Version);
    }
}
