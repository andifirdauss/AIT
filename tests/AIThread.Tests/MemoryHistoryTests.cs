using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed class MemoryHistoryTests
{
    private static MemoryHistoryController Controller(OrchestrationHarness harness, LongMemoryStore store) =>
        new(store, harness.Service<IDbContextFactory<AIThreadDbContext>>(), harness.Service<IEventBus>());

    [Fact]
    public async Task Restore_checks_scope_revision_and_stale_preview_then_preserves_usage_and_is_itself_undoable()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var controller = Controller(harness, harness.Service<LongMemoryStore>());
        var owner = harness.ProjectId;
        var other = new Project { Name = "Other", RootPath = Path.Combine(harness.Project.Root, "other"), ProjectKey = "elsewhere" };
        var memory = new LongMemory { ProjectId = owner, ProjectKey = "billing", Type = MemoryType.Project,
            Label = "Original", Module = "Invoice", Description = "Initial", SourceThreadId = Guid.NewGuid() };
        var second = new LongMemory { ProjectId = owner, ProjectKey = "billing", Type = MemoryType.Project, Label = "Other", Description = "Other" };
        await using (var db = await harness.CreateDbAsync())
        {
            (await db.Projects.SingleAsync()).ProjectKey = memory.ProjectKey;
            db.AddRange(other, memory, second);
            await db.SaveChangesAsync();
            memory.HitCount++;
            memory.LastAccessedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            Assert.Empty(await db.LongMemoryHistories.ToListAsync());
            memory.Description = "Edited";
            memory.Module = "Receipts";
            second.Description = "Also edited";
            db.SaveChanges();
        }

        async Task<MemoryHistoryPage> ReadAsync(Guid id) => (await controller.Get(id, owner, false, null, default)).Value!.Data!;
        var first = await ReadAsync(memory.Id);
        var original = Assert.Single(first.Versions);
        Assert.Equal("Initial", original.Content.Description);
        Assert.IsType<NotFoundObjectResult>((await controller.Get(memory.Id, other.Id, false, null, default)).Result);
        Assert.IsType<NotFoundObjectResult>((await controller.Get(memory.Id, null, true, null, default)).Result);
        var request = new MemoryHistoryRestoreRequest(owner, false, first.CurrentHash);
        Assert.IsType<NotFoundObjectResult>((await controller.Restore(memory.Id, original.Id, request with { ProjectId = other.Id }, default)).Result);
        var foreign = Assert.Single((await ReadAsync(second.Id)).Versions);
        Assert.IsType<NotFoundObjectResult>((await controller.Restore(memory.Id, foreign.Id, request, default)).Result);
        await using (var db = await harness.CreateDbAsync())
        {
            var row = await db.LongMemories.SingleAsync(m => m.Id == memory.Id);
            row.Description = "Newer";
            await db.SaveChangesAsync();
        }
        Assert.IsType<ConflictObjectResult>((await controller.Restore(memory.Id, original.Id, request, default)).Result);
        var latest = await ReadAsync(memory.Id);
        Assert.Equal("Newer", latest.Current.Description);
        await using (var db = await harness.CreateDbAsync())
            await db.LongMemories.Where(x => x.Id == memory.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.HitCount, 19));
        Assert.True((await controller.Restore(memory.Id, original.Id, request with { ExpectedHash = latest.CurrentHash }, default)).Value!.Success);
        var result = await ReadAsync(memory.Id);
        Assert.Equal("Initial", result.Current.Description);
        Assert.Equal("Invoice", result.Current.Module);
        Assert.Equal("Newer", result.Versions[0].Content.Description);
        Assert.Equal(new[] { 3, 2, 1 }, result.Versions.Select(x => x.Version));
        await using var check = await harness.CreateDbAsync();
        var restored = await check.LongMemories.SingleAsync(m => m.Id == memory.Id);
        Assert.Equal(19, restored.HitCount);
        Assert.Equal(memory.SourceThreadId, restored.SourceThreadId);
    }

    [Fact]
    public async Task Existing_external_store_upgrades_and_masks_history_and_rejects_preview_from_another_binding()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var connection = new MemoryStoreConnection(MemoryStoreProvider.Sqlite,
            Database: Path.Combine(harness.Project.Root, "versions.db"), Options: "Pooling=False");
        var store = harness.Service<LongMemoryStore>();
        var memory = new LongMemory { Type = MemoryType.Knowledge, Label = "Config", Description = "Password=NotForHistory42;" };
        await using (var db = await store.OpenAsync(connection))
        {
            db.LongMemories.Add(memory);
            await db.SaveChangesAsync();
            await ((DbContext)db).Database.ExecuteSqlRawAsync("DROP TABLE LongMemoryHistories");
        }
        store.Configure(connection);
        await using (var db = await store.CreateAsync())
        {
            (await db.LongMemories.SingleAsync()).Description = "Updated";
            await db.SaveChangesAsync();
            Assert.DoesNotContain("NotForHistory42", (await db.LongMemoryHistories.SingleAsync()).SnapshotJson);
        }
        var controller = Controller(harness, store);
        var preview = (await controller.Get(memory.Id, null, true, null, default)).Value!.Data!;
        var revision = Assert.Single(preview.Versions);
        Assert.DoesNotContain("NotForHistory42", revision.Content.Description);
        store.Configure(MemoryStoreConnection.Default);
        store.Configure(connection);
        Assert.IsType<ConflictObjectResult>((await controller.Restore(memory.Id, revision.Id, new(null, true, preview.CurrentHash), default)).Result);
        await using var check = await store.CreateAsync();
        Assert.Equal("Updated", (await check.LongMemories.SingleAsync()).Description);
        await check.LongMemories.ExecuteDeleteAsync();
        Assert.Empty(await check.LongMemoryHistories.ToListAsync());
    }

    [Fact]
    public async Task Replica_download_versions_the_local_content_not_the_incoming_content()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var store = new LongMemoryStore(harness.Service<IDbContextFactory<AIThreadDbContext>>(), new MemoryReplicaPaths(harness.Project.Root));
        var connection = new MemoryStoreConnection(MemoryStoreProvider.Sqlite,
            Database: Path.Combine(harness.Project.Root, "team.db"), Options: "Pooling=False");
        await using (var remote = await store.OpenAsync(connection))
        {
            remote.LongMemories.Add(new LongMemory { Type = MemoryType.Knowledge, Label = "Library", Description = "Original" });
            await remote.SaveChangesAsync();
        }
        store.Configure(connection);
        await store.SyncAsync(default);
        await using (var remote = await store.OpenAsync(connection))
        {
            var row = await remote.LongMemories.SingleAsync();
            row.Description = "From team";
            await remote.SaveChangesAsync();
        }
        await store.SyncAsync(default);
        Assert.True(store.RemoteConnected);
        await using var db = await store.CreateAsync();
        var current = await db.LongMemories.SingleAsync();
        Assert.Equal("From team", current.Description);
        Assert.Equal("Original", MemoryHistoryCapture.Read(await db.LongMemoryHistories.SingleAsync(), current)!.Description);
    }

    [Fact]
    public async Task Reassigning_a_memory_does_not_expose_the_previous_projects_content()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        var controller = Controller(harness, harness.Service<LongMemoryStore>());
        await using var db = await harness.CreateDbAsync();
        (await db.Projects.SingleAsync()).ProjectKey = "original";
        var memory = new LongMemory { Type = MemoryType.Project, ProjectKey = "original", ProjectId = harness.ProjectId,
            Label = "Original", Description = "Private project content" };
        db.LongMemories.Add(memory);
        await db.SaveChangesAsync();
        memory.Type = MemoryType.Knowledge;
        memory.ProjectId = null;
        memory.ProjectKey = null;
        memory.Description = "Public instructions";
        await db.SaveChangesAsync();
        var old = await db.LongMemoryHistories.SingleAsync();
        var preview = (await controller.Get(memory.Id, null, true, null, default)).Value!.Data!;
        Assert.Empty(preview.Versions);
        Assert.IsType<NotFoundObjectResult>((await controller.Restore(memory.Id, old.Id, new(null, true, preview.CurrentHash), default)).Result);
        Assert.IsType<NotFoundObjectResult>((await controller.Get(memory.Id, harness.ProjectId, false, null, default)).Result);
        Assert.Equal("Public instructions", await db.LongMemories.Select(m => m.Description).SingleAsync());
    }
}
