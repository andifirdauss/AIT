using System.Text.Json.Nodes;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Data.Memory;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    [Fact]
    public async Task DeepScanResumesFailedBatchAfterRestartAndPublishesBeyondQuickLimit()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        for (var i = 0; i < 60; i++) h.Project.Write($"Feature{i:D2}.cs", $"class Feature{i:D2} {{}}\n");
        await PrepareAsync(h);
        var model = new DeepModel { FailAt = 2 };
        var scan = Create(h, state, model, new Clock());
        await Assert.ThrowsAsync<AppValidationException>(() => scan.DeepScanAsync(h.ProjectId, Ct));
        scan = Create(h, state, model, new Clock());
        var interrupted = Assert.Single(await scan.StatusesAsync(Ct));
        Assert.Equal(61, interrupted.DeepScanEligible);
        Assert.Equal(5, interrupted.DeepScanCompleted);
        Assert.Null(interrupted.ScannedCommit);
        Assert.False(interrupted.DeepScanPublished);
        Assert.False(interrupted.IsScanning);
        model.Batches.Clear();
        model.FailAt = null;
        var done = await scan.DeepScanAsync(h.ProjectId, Ct);
        Assert.Equal(61, done.DeepScanCompleted);
        Assert.True(done.DeepScanComplete);
        Assert.False(done.DeepScanPublished);
        Assert.True((await PublishAllAsync(scan, h.ProjectId)).DeepScanPublished);
        Assert.False(done.IsStale);
        Assert.Equal(done.CurrentCommit, done.ScannedCommit);
        Assert.Equal(61, done.Findings.Count);
        Assert.Equal(56, model.Batches.Sum(b => b.Length));
        Assert.DoesNotContain("Feature00.cs", model.Batches.SelectMany(b => b));
        Assert.DoesNotContain("Private.cs", model.Batches.SelectMany(b => b));
        model.Batches.Clear();
        var reopened = await Create(h, state, model, new Clock()).DeepScanAsync(h.ProjectId, Ct);
        Assert.True(reopened.DeepScanPublished);
        Assert.Empty(model.Batches);
    }

    [Fact]
    public async Task DeepScanReusesUnchangedModuleRechecksAffectedSiblingsAndRetiresDeletedEvidence()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        h.Project.Write("Invoice.cs", "class Invoice {}\n");
        h.Project.Write("Dispatch.cs", "class Dispatch {}\n");
        await PrepareAsync(h);
        var model = new DeepModel();
        var scan = Create(h, state, model, new Clock());
        var baseline = await scan.DeepScanAsync(h.ProjectId, Ct);
        var invoice = Assert.Single(baseline.Findings, f => f.File == "Invoice.cs");
        await PublishAllAsync(scan, h.ProjectId);
        model.Batches.Clear();
        h.Project.Write("OrderService.cs", "class RevisedOrder {}\n");
        await CommitDeepChangesAsync(h);
        var revised = await Create(h, state, model, new Clock()).DeepScanAsync(h.ProjectId, Ct);
        Assert.Equal(new[] { "Dispatch.cs", "OrderService.cs" }, Assert.Single(model.Batches));
        Assert.Equal(1, revised.DeepScanReused);
        Assert.Equal("approve", Assert.Single(revised.Findings, f => f.Id == invoice.Id).State);
        Assert.All(revised.Findings, f => Assert.Equal(revised.CurrentCommit, f.Commit));
        await PublishAllAsync(scan, h.ProjectId);
        model.Batches.Clear();
        await GitAsync(h, "rm", "OrderService.cs");
        await CommitDeepChangesAsync(h);
        var deleted = await scan.DeepScanAsync(h.ProjectId, Ct);
        Assert.Equal("Dispatch.cs", Assert.Single(Assert.Single(model.Batches)));
        Assert.DoesNotContain(deleted.Findings, f => f.File == "OrderService.cs");
        await PublishAllAsync(scan, h.ProjectId);
        await using (var wiki = await h.Service<BusinessMemoryStore>().CreateAsync(Ct))
        {
            var pages = await wiki.BusinessPages.ToListAsync(Ct);
            Assert.Equal(1, Assert.Single(pages, p => p.Module == "Invoice").Version);
            Assert.DoesNotContain("OrderService.cs", Assert.Single(pages, p => p.Module == "Order").Content);
        }
        model.Batches.Clear();
        await GitAsync(h, "rm", "Dispatch.cs", "Invoice.cs");
        await CommitDeepChangesAsync(h);
        var empty = await scan.DeepScanAsync(h.ProjectId, Ct);
        Assert.Empty(model.Batches);
        Assert.Equal(0, empty.DeepScanEligible);
        Assert.False(empty.DeepScanPublished);
        var removals = await scan.DraftAsync(h.ProjectId, Ct);
        Assert.Equal(2, removals!.Modules.Count);
        Assert.All(removals.Modules, m => Assert.True(m.Removal));
        await PublishAllAsync(scan, h.ProjectId);
        await using var store = await h.Service<LongMemoryStore>().CreateAsync(Ct);
        Assert.Empty(await store.LongMemories.ToListAsync(Ct));
    }

    [Fact]
    public async Task DeepScanExcludesQuickScanAndRejectsProjectChangesBeforePublishing()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var model = new DeepModel();
        var scan = Create(h, state, model, new Clock());
        bool active = false, busy = false;
        model.OnCall = async () =>
        {
            var status = Assert.Single(await scan.StatusesAsync(Ct));
            active = status.IsDeepScanning && status.IsScanning;
            try { await scan.ScanAsync(h.ProjectId, Ct); }
            catch (AppValidationException ex) { busy = ex.Message.Contains("already running"); }
            await using var db = await h.CreateDbAsync();
            (await db.Projects.SingleAsync(Ct)).ProjectKey = "git:different";
            await db.SaveChangesAsync(Ct);
        };
        var failure = await Assert.ThrowsAsync<AppValidationException>(() => scan.DeepScanAsync(h.ProjectId, Ct));
        Assert.Contains("project or storage changed", failure.Message);
        Assert.True(active && busy);
        var after = Assert.Single(await scan.StatusesAsync(Ct));
        Assert.False(after.IsScanning);
        Assert.Null(after.DeepScanEligible);
        await using var store = await h.Service<LongMemoryStore>().CreateAsync(Ct);
        Assert.Empty(await store.LongMemories.ToListAsync(Ct));
    }

    [Fact]
    public async Task CancelledDeepScanKeepsQuickBaselineAndAllowsResumeOnSameCommit()
    {
        using var language = Lang.Use("en");
        using var state = new TempWorkspace();
        using var stop = new CancellationTokenSource();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var model = new DeepModel();
        var scan = Create(h, state, model, new Clock());
        await scan.ScanAsync(h.ProjectId, Ct);
        var quick = await PublishAllAsync(scan, h.ProjectId);
        model.OnCall = () => stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan.DeepScanAsync(h.ProjectId, stop.Token));
        scan = Create(h, state, model, new Clock());
        var interrupted = Assert.Single(await scan.StatusesAsync(Ct));
        Assert.Equal(quick.ScannedCommit, interrupted.ScannedCommit);
        Assert.Equal(quick.Findings, interrupted.Findings);
        Assert.False(interrupted.IsStale);
        Assert.False(interrupted.DeepScanPublished);
        Assert.Equal(1, interrupted.DeepScanEligible);
        Assert.Equal(0, interrupted.DeepScanCompleted);
        var resumed = await scan.DeepScanAsync(h.ProjectId, Ct);
        Assert.True(resumed.HasDraft);
        Assert.False(resumed.DeepScanPublished);
        Assert.Equal(1, resumed.DeepScanCompleted);
    }

    private static async Task CommitDeepChangesAsync(OrchestrationHarness h)
    {
        await GitAsync(h, "add", "-A");
        await GitAsync(h, "-c", "user.email=scan@example.invalid", "-c", "user.name=Scan", "-c", "commit.gpgsign=false", "commit", "-m", "Deep scan changes");
    }

    private sealed class DeepModel : IMemoryAi
    {
        public List<string[]> Batches { get; } = [];
        public int? FailAt { get; set; }
        public Func<Task>? OnCall { get; set; }
        public Func<CancellationToken, Task>? OnFirstToken { get; init; }
        public Task<AiNode?> PickNodeAsync(CancellationToken cancellationToken) => Task.FromResult<AiNode?>(null);
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public async Task<(JsonNode? Json, int Tokens, string Model)> AskJsonAsync(string system, string input, int maxTokens, CancellationToken cancellationToken)
        {
            var files = JsonNode.Parse(input)!["Files"]!.AsArray().Select(f => f!["Path"]!.GetValue<string>()).ToArray();
            Batches.Add(files);
            if (Batches.Count == 1 && OnFirstToken != null) await OnFirstToken(cancellationToken);
            if (OnCall is { } action)
            {
                OnCall = null;
                await action();
            }
            if (Batches.Count == FailAt) return (null, 0, "extractor");
            var results = new JsonArray();
            for (var i = 0; i < files.Length; i++)
            {
                var module = files[i] == "Invoice.cs" ? "Invoice" : "Order";
                results.Add(new JsonObject
                {
                    ["module"] = module, ["summary"] = module,
                    ["findings"] = new JsonArray(new JsonObject { ["text"] = files[i], ["file"] = i + 1, ["line"] = 1 })
                });
            }
            return (new JsonObject { ["modules"] = results }, 10, "extractor");
        }
    }
}
