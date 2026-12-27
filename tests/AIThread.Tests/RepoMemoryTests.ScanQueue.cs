using System.Text.Json;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Data.Context;
using AIThread.Service.Background;
using AIThread.Service.CliBackend;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed partial class RepoMemoryTests
{
    private static ScanQueue QueueFor(OrchestrationHarness h, TempWorkspace history, IRepoMemoryService scans) =>
        new(h.Service<IDbContextFactory<AIThreadDbContext>>(), scans, TimeProvider.System, NullLogger<ScanQueue>.Instance, history.Root);

    [Fact]
    public async Task ScanQueueDetachesFromHttpStopsRunningAndRequiresConsentAfterRestart()
    {
        using var language = Lang.Use("id");
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        using var request = new CancellationTokenSource();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var entered = new TaskCompletionSource<(string Language, bool Background)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new DeepModel
        {
            OnCall = () =>
            {
                entered.SetResult((Lang.Current, CliSlots.IsBackground));
                return release.Task;
            }
        };
        var scan = Create(h, state, model, new Clock());
        var queue = QueueFor(h, history, scan);
        var api = new ScanCenterController(queue);
        var first = (await api.Enqueue(h.ProjectId, "deep", "en", request.Token)).Data!;
        await request.CancelAsync(); // The client disappeared before the worker started.
        using var worker = new ScanWorker(queue);
        await worker.StartAsync(Ct);
        try
        {
            Assert.Equal(("en", true), await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("running", Assert.Single(api.List("en").Data!).State);
            var afterCrash = QueueFor(h, history, scan);
            Assert.Equal("stopped", Assert.Single(afterCrash.List()).State);
            Assert.Equal("stopping", api.Stop(first.Id, "en").Data!.State);
            await Assert.ThrowsAsync<AppValidationException>(() => queue.EnqueueAsync(h.ProjectId, "quick", Ct));
        }
        finally
        {
            release.TrySetResult();
            await worker.StopAsync(Ct);
        }
        Assert.Equal("stopped", Assert.Single(queue.List()).State);
        Assert.Null(Assert.Single(await scan.StatusesAsync(Ct)).ScannedCommit);
        var reopened = QueueFor(h, history, scan);
        var resumed = await reopened.EnqueueAsync(h.ProjectId, "deep", Ct);
        Assert.NotEqual(first.Id, resumed.Id);
        Assert.Throws<AppValidationException>(() => reopened.Stop(first.Id));
        await reopened.RunNextAsync(Ct);
        Assert.Equal("completed", Assert.Single(reopened.List()).State);
        Assert.Equal(1, Assert.Single(await scan.StatusesAsync(Ct)).DeepScanCompleted);
    }

    [Theory]
    [InlineData("quick")]
    [InlineData("deep")]
    public async Task ScanQueueResumesOnlyIncompleteBatchesAfterStoppingWithoutHostShutdown(string mode)
    {
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        for (var i = 0; i < 5; i++) h.Project.Write($"Feature{i}.cs", $"class Feature{i} {{}}\n");
        await PrepareAsync(h);
        var model = new DeepModel();
        var scan = Create(h, state, model, new Clock());
        var queue = QueueFor(h, history, scan);
        var first = await queue.EnqueueAsync(h.ProjectId, mode, Ct);
        model.OnCall = () =>
        {
            model.OnCall = () => Task.FromResult(queue.Stop(first.Id));
            return Task.CompletedTask;
        };
        await queue.RunNextAsync(Ct);
        Assert.Equal("stopped", Assert.Single(queue.List()).State);
        var progress = Assert.Single(await scan.StatusesAsync(Ct));
        Assert.Equal(5, mode == "quick" ? progress.QuickScanCompleted : progress.DeepScanCompleted);
        var completed = model.Batches[0];
        model.Batches.Clear();
        var reopened = QueueFor(h, history, Create(h, state, model, new Clock()));
        await reopened.EnqueueAsync(h.ProjectId, mode, Ct);
        await reopened.RunNextAsync(Ct);
        Assert.Equal("completed", Assert.Single(reopened.List()).State);
        Assert.DoesNotContain(Assert.Single(Assert.Single(model.Batches)), completed);
    }

    [Fact]
    public async Task ScanQueueDeduplicatesAndNeverExecutesAStoppedQueuedJob()
    {
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var model = new DeepModel();
        var queue = QueueFor(h, history, Create(h, state, model, new Clock()));
        await Assert.ThrowsAsync<AppValidationException>(() => queue.EnqueueAsync(h.ProjectId, "../deep", Ct));
        await Assert.ThrowsAsync<AppValidationException>(() => queue.EnqueueAsync(Guid.NewGuid(), "quick", Ct));
        var duplicates = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => queue.EnqueueAsync(h.ProjectId, "deep", Ct)));
        var original = Assert.Single(duplicates.Select(j => j.Id).Distinct());
        await Assert.ThrowsAsync<AppValidationException>(() => queue.EnqueueAsync(h.ProjectId, "quick", Ct));
        Assert.Equal("stopped", queue.Stop(original).State);
        var current = await queue.EnqueueAsync(h.ProjectId, "quick", Ct);
        await queue.RunNextAsync(Ct);
        Assert.Single(model.Batches);
        var status = Assert.Single(queue.List());
        Assert.Equal(current.Id, status.Id);
        Assert.Equal("completed", status.State);
        Assert.NotNull(status.FinishedAt);
    }

    [Fact]
    public async Task ScanQueueBatchRejectsUnknownTargetsWithoutPartiallyStartingAndKeepsSelectionOrder()
    {
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var queue = QueueFor(h, history, Create(h, state, new DeepModel(), new Clock()));
        var api = new ScanCenterController(queue);
        var other = new Project { Name = "Order", RootPath = Path.Combine(h.Project.Root, "Order") };
        await Assert.ThrowsAsync<AppValidationException>(() => api.EnqueueBatch(new([h.ProjectId, other.Id], "quick"), "id", Ct));
        Assert.Empty(queue.List());
        await using var db = await h.CreateDbAsync();
        db.Projects.Add(other);
        await db.SaveChangesAsync(Ct);
        await api.EnqueueBatch(new([other.Id, h.ProjectId, other.Id], "quick"), "id", Ct);
        Assert.Equal(new[] { other.Id, h.ProjectId }, queue.List().Select(x => x.ProjectId));
    }

    [Fact]
    public async Task ScanQueueRejectedAdmissionKeepsPreviousJobWhenStorageCannotBeReplaced()
    {
        using var language = Lang.Use("en");
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var queue = QueueFor(h, history, Create(h, state, new DeepModel(), new Clock()));
        var first = await queue.EnqueueAsync(h.ProjectId, "quick", Ct);
        queue.Stop(first.Id);
        var path = Path.Combine(history.Root, "jobs.json");
        File.Delete(path);
        Directory.CreateDirectory(path);
        var error = await Assert.ThrowsAsync<AppValidationException>(() => queue.EnqueueAsync(h.ProjectId, "deep", Ct));
        Assert.DoesNotContain(history.Root, error.Message);
        var kept = Assert.Single(queue.List());
        Assert.Equal(first.Id, kept.Id);
        Assert.Equal("stopped", kept.State);
        Directory.Delete(path);
        Assert.NotEqual(first.Id, (await queue.EnqueueAsync(h.ProjectId, "deep", Ct)).Id);
    }

    [Fact]
    public async Task ScanQueueRefusesRetargetingAndContinuesInOrderWithoutLeakingPaths()
    {
        using var language = Lang.Use("en");
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var model = new DeepModel();
        var queue = QueueFor(h, history, Create(h, state, model, new Clock()));
        await using var db = await h.CreateDbAsync();
        var other = new Project { Name = "PrivateRepoFixture", RootPath = Path.Combine(h.Project.Root, "never-emit-this-path") };
        db.Projects.Add(other);
        await db.SaveChangesAsync(Ct);
        var first = await queue.EnqueueAsync(other.Id, "deep", Ct);
        await queue.EnqueueAsync(h.ProjectId, "quick", Ct);
        other.RootPath = Path.Combine(h.Project.Root, "different-folder");
        await db.SaveChangesAsync(Ct);
        await queue.RunNextAsync(Ct);
        Assert.Empty(model.Batches);
        var failed = queue.List()[0];
        Assert.Equal(first.Id, failed.Id);
        Assert.Equal("failed", failed.State);
        Assert.Contains("Scan failed", failed.Message);
        Assert.Equal("queued", queue.List()[1].State);
        await queue.RunNextAsync(Ct);
        Assert.Equal("completed", queue.List()[1].State);
        Assert.Single(model.Batches);
        using var local = Lang.Use("id");
        Assert.Contains("Pemindaian gagal", queue.List()[0].Message);
        var payload = JsonSerializer.Serialize(queue.List()) + await File.ReadAllTextAsync(Path.Combine(history.Root, "jobs.json"));
        Assert.DoesNotContain("never-emit-this-path", payload);
        Assert.DoesNotContain("PrivateRepoFixture", payload);
    }

    [Fact]
    public async Task ScanQueueNeverRunsHistoryOrDisplaysUntrustedErrors()
    {
        using var language = Lang.Use("en");
        using var history = new TempWorkspace();
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await PrepareAsync(h);
        var model = new DeepModel();
        var scan = Create(h, state, model, new Clock());
        var other = new Project { Name = "Other", RootPath = Path.Combine(h.Project.Root, "other") };
        await using (var db = await h.CreateDbAsync())
        {
            db.Projects.Add(other);
            await db.SaveChangesAsync(Ct);
        }
        var queued = await QueueFor(h, history, scan).EnqueueAsync(other.Id, "quick", Ct);
        var failure = new ScanJobDto(Guid.NewGuid(), h.ProjectId, "deep", "failed", DateTime.UtcNow, Message: "PrivateErrorFixture");
        history.Write("jobs.json", JsonSerializer.Serialize(new[] { queued, failure }));
        var queue = QueueFor(h, history, scan);
        Assert.Equal("stopped", queue.List()[0].State);
        Assert.DoesNotContain("PrivateErrorFixture", queue.List()[1].Message);
        model.FailAt = 1;
        await queue.EnqueueAsync(h.ProjectId, "deep", Ct);
        await queue.RunNextAsync(Ct);
        Assert.Equal("stopped", queue.List()[0].State);
        Assert.Equal("failed", queue.List()[1].State);
        Assert.Contains("Scan failed", queue.List()[1].Message);
        model.FailAt = null;
        await queue.EnqueueAsync(h.ProjectId, "deep", Ct);
        await queue.RunNextAsync(Ct);
        Assert.Equal("completed", queue.List()[1].State);
        Assert.Null(queue.List()[1].Message);
    }
}
