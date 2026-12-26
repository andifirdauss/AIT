using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Memory;
using AIThread.Common.Options;
using AIThread.Data.Cache;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AIThread.Tests;

public class OfflineMemoryTests
{
    [Fact]
    public async Task Both_stores_can_be_unreachable_across_a_restart_and_the_planner_still_sees_local_changes()
    {
        using var workspace = new TempWorkspace();
        var paths = new MemoryReplicaPaths(Path.Combine(workspace.Root, "local"));
        var file = Path.Combine(workspace.Root, "shared.db");
        var remote = new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: file, Options: "Pooling=False");
        using var redis = new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance);
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: s => s.AddSingleton(paths));
        var factory = harness.Service<IDbContextFactory<AIThreadDbContext>>();
        var project = harness.ProjectId;
        const string key = "git:offline/orders";
        await using (var db = await harness.CreateDbAsync())
            await db.Projects.Where(p => p.Id == project).ExecuteUpdateAsync(s => s.SetProperty(p => p.ProjectKey, key));

        var longStore = harness.Service<LongMemoryStore>();
        var permanent = new LongMemory
        {
            Type = MemoryType.Project, ProjectKey = key, Description = "Team approval", Module = "Order", Kind = MemoryKind.Rule,
            LabelVersion = MemoryLabels.CurrentVersion, Keywords = "Approval", Label = "Order approval"
        };
        await using (var original = await longStore.OpenAsync(remote))
        {
            original.LongMemories.Add(permanent);
            original.LongMemories.Add(new LongMemory { ProjectKey = "git:other", Type = MemoryType.Project, Description = "Unrelated" });
            await original.SaveChangesAsync();
        }
        await using (var catalog = await longStore.OpenCatalogAsync(remote))
        {
            catalog.ProjectModules.Add(new ProjectModule { ProjectKey = key, Name = "Order", Aliases = "Orders" });
            await catalog.SaveChangesAsync();
        }
        var recent = new ShortMemoryRecord(Guid.NewGuid(), project, MemoryType.Project, "Approval", "Temporary approval", null,
            DateTime.UtcNow.AddDays(-3), key, Module: "Order", Keywords: "Approval", LabelVersion: MemoryLabels.CurrentVersion, Kind: MemoryKind.Rule);
        var request = new SaveMemoryRequest(MemoryType.Project, project, "Orders", MemoryKind.Rule, ["Approval"], "Local approval");
        Guid added;
        using (var shortStore = ShortStore())
        {
            await shortStore.Open(remote).SaveAsync(recent);
            shortStore.Configure(remote);
            longStore.Configure(remote);
            await longStore.SyncAsync(default);
            await shortStore.SyncAsync(default);
            Assert.True(longStore.RemoteConnected && shortStore.RemoteConnected);
            File.Move(file, file + ".away");
            await longStore.SyncAsync(default);
            await shortStore.SyncAsync(default);
            var memory = Service(shortStore, longStore);
            var stats = await memory.GetStatsAsync();
            Assert.True(stats.ShortOffline && stats.LongOffline);
            Assert.False(stats.RedisConnected);
            Assert.Equal(0, await memory.ConsolidateAsync());
            var index = await memory.GetIndexAsync(project, "Approval", 20);
            Assert.Contains(index, x => x.Id == recent.Id && x.Level == MemoryLevel.Short);
            Assert.Contains(index, x => x.Id == permanent.Id && x.Level == MemoryLevel.Long);
            Assert.DoesNotContain(index, x => x.Id != recent.Id && x.Id != permanent.Id);
            var saved = await memory.AddShortAsync(request);
            Assert.Equal(MemoryLevel.Short, saved.Level);
            Assert.Equal("Order", saved.Module);
            added = saved.Id;
            await memory.UpdateAsync(MemoryLevel.Long, permanent.Id, request with { Description = "Edited offline" });
        }

        using var restartedShort = ShortStore();
        restartedShort.Configure(remote);
        var restartedLong = new LongMemoryStore(factory, paths);
        restartedLong.Configure(remote);
        await restartedLong.SyncAsync(default);
        await restartedShort.SyncAsync(default);
        Assert.False(restartedLong.RemoteConnected);
        Assert.False(File.Exists(file));
        var service = Service(restartedShort, restartedLong);
        var retrieved = await service.GetManyAsync([added, permanent.Id, recent.Id]);
        Assert.Equal(3, retrieved.Count);
        Assert.Contains(retrieved, x => x.Id == permanent.Id && x.Description == "Edited offline");
        Assert.Contains(retrieved, x => x.Id == added && x.Description == "Local approval");
        Assert.True(await service.DeleteAsync(MemoryLevel.Short, recent.Id));
        File.Move(file + ".away", file);
        await restartedLong.SyncAsync(default);
        await restartedShort.SyncAsync(default);
        var recovered = await service.GetStatsAsync();
        Assert.False(recovered.ShortOffline || recovered.LongOffline);
        Assert.Equal(0, recovered.SyncConflicts);
        Assert.Equal(added, Assert.Single(await restartedShort.Open(remote).GetAllAsync()).Id);
        await using var server = await restartedLong.OpenAsync(remote);
        Assert.True(await server.LongMemories.AnyAsync(m => m.Id == permanent.Id && m.Description == "Edited offline"));
        Assert.True(await service.PromoteAsync(added));
        Assert.True(await server.LongMemories.AnyAsync(m => m.Id == added));
        Assert.Empty(await restartedShort.Open(remote).GetAllAsync());
        Assert.Equal("Local approval", (await service.GetAsync(MemoryLevel.Long, added))?.Description);

        SwitchableShortMemoryStore ShortStore() => new(redis, "127.0.0.1:1", NullLoggerFactory.Instance, paths);
        MemoryService Service(SwitchableShortMemoryStore shorts, LongMemoryStore longs) => new(factory, shorts, longs,
            harness.Service<BusinessMemoryStore>(), new ModuleRegistry(longs, NullLogger<ModuleRegistry>.Instance), harness.Service<IGitChangeTracker>(),
            harness.Service<IEventBus>(), harness.Service<IActivityLogService>(), Options.Create(new AIThreadOptions()), NullLogger<MemoryService>.Instance);
    }

    [Fact]
    public async Task Unreachable_database_starts_empty_and_new_memory_never_leaks_to_another_account()
    {
        using var workspace = new TempWorkspace();
        await using var harness = await OrchestrationHarness.CreateAsync();
        var paths = new MemoryReplicaPaths(workspace.Root);
        var remote = new MemoryStoreConnection(MemoryStoreProvider.PostgreSql, "127.0.0.1", 1, "team", "alice", "first");
        var store = new LongMemoryStore(harness.Service<IDbContextFactory<AIThreadDbContext>>(), paths);
        store.Configure(remote);
        await store.SyncAsync(default);
        Assert.False(store.RemoteConnected);
        await using (var local = await store.CreateAsync())
        {
            local.LongMemories.Add(new LongMemory { Type = MemoryType.Knowledge, Label = "Rule", Description = "Private offline edit" });
            await local.SaveChangesAsync();
        }
        store.Configure(remote with { Username = "bob" });
        await using (var other = await store.CreateAsync()) Assert.False(await other.LongMemories.AnyAsync());
        store.Configure(remote with { Password = "rotated" });
        await using var rotated = await store.CreateAsync();
        Assert.Equal("Private offline edit", (await rotated.LongMemories.SingleAsync()).Description);
        await using var main = await harness.CreateDbAsync();
        Assert.False(await main.LongMemories.AnyAsync());
    }
}
