using System.Text.Json.Nodes;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Fact]
    public async Task CommittedEvidencePopulatesBothStoresAndFailedScanKeepsCheckpoint()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var harness = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(harness);
        harness.Project.Write("OrderService.cs", "public class OrderService {} // only in working tree\n");
        var ai = new EvidenceModel();
        var scan = Create(harness, state, ai, new Clock());
        var initial = Assert.Single(await scan.StatusesAsync(Ct));
        Assert.True(initial.IsStale);
        var fresh = await scan.ScanAsync(harness.ProjectId, Ct);
        Assert.False(fresh.IsStale);
        Assert.Equal(initial.CurrentCommit, fresh.ScannedCommit);
        var finding = Assert.Single(fresh.Findings);
        Assert.Equal("OrderService.cs", finding.File);
        Assert.Equal(1, finding.Line);
        Assert.Equal(fresh.ScannedCommit, finding.Commit);
        Assert.Equal("extractor", finding.Model);
        Assert.Equal("unknown", finding.Confidence);
        Assert.Equal("pending", finding.State);
        Assert.True(fresh.HasDraft);
        await using (var pending = await harness.Service<LongMemoryStore>().CreateAsync(Ct))
            Assert.Empty(await pending.LongMemories.ToListAsync(Ct));
        await using (var pendingWiki = await harness.Service<BusinessMemoryStore>().CreateAsync(Ct))
            Assert.Empty(await pendingWiki.BusinessPages.ToListAsync(Ct));
        await PublishAllAsync(scan, harness.ProjectId);
        Assert.Contains("CommittedOrder", Assert.Single(ai.Inputs));
        Assert.DoesNotContain("only in working tree", ai.Inputs[0]);
        Assert.DoesNotContain("privateFixture", ai.Inputs[0]);

        await using (var store = await harness.Service<LongMemoryStore>().CreateAsync(Ct))
        {
            var row = await store.LongMemories.SingleAsync(Ct);
            Assert.Equal(MemoryKind.RepoBaseline, row.Kind);
            Assert.Contains("OrderService.cs:1", row.Description);
        }

        await using (var store = await harness.Service<BusinessMemoryStore>().CreateAsync(Ct))
        {
            var page = await store.BusinessPages.SingleAsync(Ct);
            Assert.Contains("not deployment evidence", page.Content);
            Assert.Equal(BusinessEditKind.RepoScan, page.LastEditKind);
            Assert.Equal(1, await store.BusinessPageRevisions.CountAsync(Ct));
        }

        await GitAsync(harness, "add", "OrderService.cs");
        await GitAsync(harness, "-c", "user.email=scan@example.invalid", "-c", "user.name=Scan", "-c", "commit.gpgsign=false", "commit", "-m", "Change order");
        ai.BadCitation = true;
        var reopened = Create(harness, state, ai, new Clock());
        await Assert.ThrowsAsync<AppValidationException>(() => reopened.ScanAsync(harness.ProjectId, Ct));
        var stale = Assert.Single(await reopened.StatusesAsync(Ct));
        Assert.True(stale.IsStale);
        Assert.Equal(fresh.ScannedCommit, stale.ScannedCommit);
        Assert.NotEqual(stale.CurrentCommit, stale.ScannedCommit);

        ai.BadCitation = false;
        var renewed = await reopened.ScanAsync(harness.ProjectId, Ct);
        Assert.Equal(stale.CurrentCommit, renewed.ScannedCommit);
        await PublishAllAsync(reopened, harness.ProjectId);
        await using var wiki = await harness.Service<BusinessMemoryStore>().CreateAsync(Ct);
        Assert.Equal(1, await wiki.BusinessPages.CountAsync(Ct));
        Assert.Equal(2, await wiki.BusinessPageRevisions.CountAsync(Ct));
    }

    [Fact]
    public async Task DecisionsFollowUnambiguousMovesAndLineShiftsButNotChangedEvidence()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var model = new EvidenceModel();
        var scan = Create(h, state, model, new Clock());
        var id = h.ProjectId;
        var first = Assert.Single((await scan.ScanAsync(id, Ct)).Findings);
        var draft = await scan.DraftAsync(id, Ct);
        await scan.ReviewAsync(id, new(draft!.Version, [first.Id], "edit", "Reviewed by QA"), Ct);
        await PublishAllAsync(scan, id);
        await GitAsync(h, "mv", "OrderService.cs", "Renamed.cs");
        await CommitDeepChangesAsync(h);
        var moved = await scan.ScanAsync(id, Ct);
        Assert.False(moved.HasDraft);
        Assert.Equal(1, moved.UnchangedCount);
        var item = Assert.Single(moved.Findings);
        Assert.Equal("Renamed.cs", item.File);
        Assert.Equal("Reviewed by QA", item.Text);
        h.Project.Write("Renamed.cs", "\npublic class CommittedOrder {}\n");
        model.Line = 2;
        await CommitDeepChangesAsync(h);
        var shifted = await scan.ScanAsync(id, Ct);
        Assert.Equal(item.Id, Assert.Single(shifted.Findings).Id);
        Assert.False(shifted.HasDraft);
        h.Project.Write("Renamed.cs", "\npublic class DifferentOrder {}\n");
        await CommitDeepChangesAsync(h);
        var changed = await scan.ScanAsync(id, Ct);
        Assert.Equal("pending", Assert.Single(changed.Findings).State);
        Assert.True(changed.HasDraft);
    }

    [Fact]
    public async Task QuickScanSkipsUnaffectedFilesAndRetainsRejectedDecisionsAcrossRestart()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("Invoice.cs", "class Invoice {}\n");
        await PrepareAsync(h);
        var model = new DeepModel();
        var scan = Create(h, state, model, new Clock());
        var id = h.ProjectId;
        var first = await scan.ScanAsync(id, Ct);
        var draft = await scan.DraftAsync(id, Ct);
        var rejected = await scan.ReviewAsync(id, new(draft!.Version, first.Findings.Select(f => f.Id).ToArray(), "reject"), Ct);
        await scan.PublishAsync(id, new(rejected.Version), Ct);
        h.Project.Write("OrderService.cs", "class Changed {}\n");
        await CommitDeepChangesAsync(h);
        model.Batches.Clear();
        var updated = await Create(h, state, model, new Clock()).ScanAsync(id, Ct);
        Assert.Equal("OrderService.cs", Assert.Single(Assert.Single(model.Batches)));
        Assert.Equal("reject", Assert.Single(updated.Findings, f => f.File == "Invoice.cs").State);
        Assert.Equal(1, updated.PendingCount);
    }

    [Fact]
    public async Task OffersOnceForConcurrentCliCallsAndAfterEightHoursAcrossRestart()
    {
        using var language = Lang.Use("id");
        using var state = new TempWorkspace();
        await using var harness = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(harness);
        var clock = new Clock();
        var ai = new EvidenceModel();
        var service = Create(harness, state, ai, clock);
        var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => service.GetCliNoticeAsync(harness.ProjectId, Ct)));
        Assert.Contains("pindai repo", Assert.Single(replies.OfType<string>()));
        Assert.False(await new KnowledgeReminder(clock, state.Root).TryClaimAsync(Ct));
        clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        service = Create(harness, state, ai, clock);
        Assert.Null(await service.GetCliNoticeAsync(harness.ProjectId, Ct));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Contains("pindai repo", await service.GetCliNoticeAsync(harness.ProjectId, Ct));
        Assert.Empty(ai.Inputs);
    }

    [Fact]
    public async Task MissingCheckoutReportsVpnWithoutFetchingOrCallingModel()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var harness = await OrchestrationHarness.CreateAsync();
        await using (var db = await harness.CreateDbAsync())
        {
            var project = await db.Projects.SingleAsync(Ct);
            project.RootPath = Path.Combine(harness.Project.Root, "not-cloned");
            project.ProjectKeySource = ProjectKeySource.GitRemote;
            project.ProjectKey = "company:example";
            await db.SaveChangesAsync(Ct);
        }
        var ai = new EvidenceModel();
        var service = Create(harness, state, ai, new Clock());
        var blocked = Assert.Single(await service.StatusesAsync(Ct));
        Assert.Empty(blocked.CurrentCommit);
        Assert.Contains("company VPN", blocked.BlockedReason);
        Assert.Contains("company VPN", await service.GetCliNoticeAsync(harness.ProjectId, Ct));
        var failure = await Assert.ThrowsAsync<AppValidationException>(() => service.ScanAsync(harness.ProjectId, Ct));
        Assert.Contains("company VPN", failure.Message);
        Assert.Empty(ai.Inputs);
    }

    private static async Task<RepoMemoryStatusDto> PublishAllAsync(IRepoMemoryService scan, Guid projectId)
    {
        var draft = Assert.IsType<RepoDraftDto>(await scan.DraftAsync(projectId, Ct));
        var ids = draft.Modules.SelectMany(m => m.Findings).Select(f => f.Id).ToArray();
        var approved = await scan.ReviewAsync(projectId, new(draft.Version, ids, "approve"), Ct);
        return await scan.PublishAsync(projectId, new(approved.Version), Ct);
    }

    private static RepoMemoryService Create(OrchestrationHarness h, TempWorkspace state, IMemoryAi ai, TimeProvider clock,
        ILearningPolicyStore? policies = null, IKnowledgeReviewer? reviewer = null) =>
        new(h.Service<IDbContextFactory<AIThreadDbContext>>(), h.Service<LongMemoryStore>(), h.Service<BusinessMemoryStore>(),
            h.Service<IBusinessPageStore>(), h.Service<IModuleRegistry>(), ai, h.Service<ISecretGuard>(), clock,
            NullLogger<RepoMemoryService>.Instance, state.Root, policies: policies, reviewer: reviewer, reminder: new KnowledgeReminder(clock, state.Root),
            shared: h.Service<ISharedKnowledge>());

    private static async Task PrepareAsync(OrchestrationHarness h)
    {
        await using (var db = await h.CreateDbAsync())
        {
            (await db.Projects.SingleAsync(Ct)).ProjectKey = "git:scan-test";
            await db.SaveChangesAsync(Ct);
        }
        h.Project.Write("OrderService.cs", "public class CommittedOrder {}\n");
        h.Project.Write(".aithread/project.json", """{"secrets":{"deny":["Private.cs"]}}""");
        h.Project.Write("Private.cs", "public class privateFixture {}\n");
        await GitAsync(h, "init", "-q");
        await GitAsync(h, "add", ".");
        await GitAsync(h, "-c", "user.email=scan@example.invalid", "-c", "user.name=Scan", "-c", "commit.gpgsign=false", "commit", "-m", "Orders");
    }

    private static async Task GitAsync(OrchestrationHarness h, params string[] args)
    {
        var result = await GitProcess.RunAsync(h.Project.Root, args, Ct);
        Assert.True(result.Ok, result.Error);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2025, 4, 3, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan span) => _now += span;
    }

    private sealed class EvidenceModel : IMemoryAi
    {
        public List<string> Inputs { get; } = [];
        public bool BadCitation { get; set; }
        public int Line { get; set; } = 1;
        public string Claim { get; set; } = "Order class exists";
        public Task<AiNode?> PickNodeAsync(CancellationToken cancellationToken) => Task.FromResult<AiNode?>(null);
        public bool Available { get; set; } = true;
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(Available);
        public Task<(JsonNode? Json, int Tokens, string Model)> AskJsonAsync(string system, string input, int maxTokens, CancellationToken cancellationToken)
        {
            Inputs.Add(input);
            return Task.FromResult<(JsonNode?, int, string)>((JsonNode.Parse($$"""
                {"modules":[{"module":"Order","summary":"Order handling","findings":[{"text":"{{Claim}}","file":1,"line":{{(BadCitation ? 900 : Line)}}}]}]}
                """), 42, "extractor"));
        }
    }
}
