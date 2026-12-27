using AIThread.Common.DTOs;
using AIThread.Service.Implementations;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReusesApprovedTeamEvidenceOnlyWithConsentAndMatchingGitObjects(bool deep)
    {
        using var writerState = new TempWorkspace();
        using var readerState = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var id = h.ProjectId;
        var writerRules = new LearningPolicyStore(writerState.Root);
        writerRules.Save(id, new(Share: true));
        var writer = Create(h, writerState, new EvidenceModel(), new Clock(), writerRules);
        Task<RepoMemoryStatusDto> Scan(RepoMemoryService service) => deep ? service.DeepScanAsync(id, Ct) : service.ScanAsync(id, Ct);
        await Scan(writer);
        var readerRules = new LearningPolicyStore(readerState.Root);
        var readerModel = new EvidenceModel { Available = false };
        var reader = Create(h, readerState, readerModel, new Clock(), readerRules);
        readerRules.Save(id, new("balanced", UseShared: true));
        Assert.Empty((await reader.TeamKnowledgeAsync(id, Ct)).Findings);
        await PublishAllAsync(writer, id);
        Assert.False((await writer.TeamKnowledgeAsync(id, Ct)).Enabled);
        var view = await reader.TeamKnowledgeAsync(id, Ct);
        Assert.True(view.CheckoutAvailable);
        Assert.Equal("Order class exists", Assert.Single(view.Findings).Text);
        var reused = await Scan(reader);
        Assert.False(reused.HasDraft);
        Assert.Equal(1, reused.UnchangedCount);
        Assert.Equal("team", Assert.Single(reused.Findings).Model);
        Assert.Empty(readerModel.Inputs);
        readerRules.Reset(id);
        Assert.False((await reader.TeamKnowledgeAsync(id, Ct)).Enabled);
        Assert.Empty(Assert.Single(await reader.InboxStatusesAsync(Ct)).Findings);
        h.Project.Write("OrderService.cs", "class ChangedOrder {}\n");
        await CommitDeepChangesAsync(h);
        readerModel.Available = true;
        readerRules.Save(id, new("balanced", UseShared: true));
        var changed = await Scan(reader);
        Assert.Equal(1, changed.PendingCount);
        Assert.Contains("ChangedOrder", Assert.Single(readerModel.Inputs));
    }

    [Fact]
    public async Task TeamViewDoesNotPretendToInspectAMissingCheckout()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var rules = new LearningPolicyStore(state.Root);
        var id = h.ProjectId;
        rules.Save(id, new(Share: true, UseShared: true));
        var scan = Create(h, state, new EvidenceModel(), new Clock(), rules);
        await scan.ScanAsync(id, Ct);
        await PublishAllAsync(scan, id);
        var marker = Path.Combine(h.Project.Root, ".git");
        Directory.Move(marker, marker + "-disconnected");
        try
        {
            var offline = await scan.TeamKnowledgeAsync(id, Ct);
            Assert.False(offline.CheckoutAvailable);
            Assert.Single(offline.Findings);
            Assert.False(Assert.Single(await scan.InboxStatusesAsync(Ct)).IsScanning);
        }
        finally { Directory.Move(marker + "-disconnected", marker); }
        h.Project.Write(".aithread/project.json", """{"secrets":{"deny":["OrderService.cs"]}}""");
        Assert.Empty((await scan.TeamKnowledgeAsync(id, Ct)).Findings);
    }

    [Fact]
    public async Task RevokingReusePreventsPublishingMixedTeamAndLocalDraft()
    {
        using var writerState = new TempWorkspace();
        using var readerState = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var id = h.ProjectId;
        var rules = new LearningPolicyStore(writerState.Root);
        rules.Save(id, new("balanced", Share: true, UseShared: true));
        var writer = Create(h, writerState, new EvidenceModel(), new Clock(), rules);
        await writer.DeepScanAsync(id, Ct);
        await PublishAllAsync(writer, id);
        h.Project.Write("Invoice.cs", "class Invoice {}\n");
        await CommitDeepChangesAsync(h);
        var reader = Create(h, readerState, new DeepModel(), new Clock(), rules);
        var mixed = await reader.DeepScanAsync(id, Ct);
        Assert.Equal(2, mixed.PendingCount);
        var draft = (await reader.DraftAsync(id, Ct))!;
        var approved = await reader.ReviewAsync(id, new(draft.Version, mixed.Findings.Select(f => f.Id).ToArray(), "approve"), Ct);
        rules.Reset(id);
        await Assert.ThrowsAsync<AIThread.Service.Models.AppValidationException>(() => reader.PublishAsync(id, new(approved.Version), Ct));
        var updated = (await reader.DraftAsync(id, Ct))!;
        Assert.True(updated.Stale);
        Assert.Equal("Invoice", Assert.Single(updated.Modules).Module);
        var remaining = updated.Modules.SelectMany(m => m.Findings).Select(f => f.Id).ToArray();
        var discarded = await reader.ReviewAsync(id, new(updated.Version, remaining, "reject"), Ct);
        Assert.True((await reader.PublishAsync(id, new(discarded.Version), Ct)).IsStale);
    }

    [Fact]
    public async Task DifferentBranchOnlyAnalyzesFilesMissingFromTeamResults()
    {
        using var writerState = new TempWorkspace();
        using var readerState = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("Invoice.cs", "class Invoice {}\n");
        await PrepareAsync(h);
        var id = h.ProjectId;
        var rules = new LearningPolicyStore(writerState.Root);
        rules.Save(id, new("balanced", Share: true, UseShared: true));
        var writer = Create(h, writerState, new DeepModel(), new Clock(), rules);
        await writer.DeepScanAsync(id, Ct);
        await PublishAllAsync(writer, id);
        await GitAsync(h, "switch", "-c", "feature/order");
        h.Project.Write("OrderService.cs", "class NewOrder {}\n");
        await CommitDeepChangesAsync(h);
        var model = new DeepModel();
        var reader = Create(h, readerState, model, new Clock(), rules);
        var result = await reader.DeepScanAsync(id, Ct);
        Assert.Equal("OrderService.cs", Assert.Single(Assert.Single(model.Batches)));
        Assert.Equal("pending", Assert.Single(result.Findings, f => f.Model == "team").State);
        Assert.Equal(1, result.DeepScanReused);
    }
}
