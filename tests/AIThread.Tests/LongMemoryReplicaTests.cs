using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed class LongMemoryReplicaTests
{
    [Fact]
    public async Task Bulk_changes_and_deletes_survive_restart_and_reconcile_both_ways()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        var upload = Memory("upload");
        var download = Memory("download");
        var removeHere = Memory("remove here");
        var removeThere = Memory("remove there");
        await using (var remote = await store.OpenAsync(store.Connection))
        {
            remote.LongMemories.AddRange(upload, download, removeHere, removeThere);
            await remote.SaveChangesAsync();
        }
        await SyncAsync(store);

        await using (var local = await store.CreateAsync())
        {
            Assert.Equal(1, await local.LongMemories.Where(m => m.Id == upload.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Description, "offline")));
            await local.LongMemories.Where(m => m.Id == removeHere.Id).ExecuteDeleteAsync();
            local.LongMemories.Add(Memory("created here"));
            await local.SaveChangesAsync();
        }
        await using (var remote = await store.OpenAsync(store.Connection))
        {
            await remote.LongMemories.Where(m => m.Id == download.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Description, "team"));
            await remote.LongMemories.Where(m => m.Id == removeThere.Id).ExecuteDeleteAsync();
            remote.LongMemories.Add(Memory("created there"));
            await remote.SaveChangesAsync();
        }

        store = await CreateStoreAsync(workspace);
        await SyncAsync(store);
        await SyncAsync(store);
        await using var here = await store.CreateAsync();
        await using var there = await store.OpenAsync(store.Connection);
        string[] expected = ["created here", "created there", "offline", "team"];
        Assert.Equal(expected, await here.LongMemories.OrderBy(m => m.Description).Select(m => m.Description).ToArrayAsync());
        Assert.Equal(expected, await there.LongMemories.OrderBy(m => m.Description).Select(m => m.Description).ToArrayAsync());
    }

    [Fact]
    public async Task Divergent_edits_and_delete_against_edit_remain_conflicts_until_resolved()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        var edited = Memory("edited");
        var removed = Memory("removed");
        await using var remote = await store.OpenAsync(store.Connection);
        remote.LongMemories.AddRange(edited, removed);
        await remote.SaveChangesAsync();
        await SyncAsync(store);

        await using var local = await store.CreateAsync();
        await local.LongMemories.Where(m => m.Id == edited.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Description, "local"));
        await local.LongMemories.Where(m => m.Id == removed.Id).ExecuteDeleteAsync();
        await remote.LongMemories.ExecuteUpdateAsync(s => s.SetProperty(m => m.Description, "remote"));
        local.LongMemories.Add(Memory("unrelated"));
        await local.SaveChangesAsync();

        await SyncAsync(store, conflicts: 2);
        await SyncAsync(store, conflicts: 2);
        Assert.Equal("local", await local.LongMemories.Where(m => m.Id == edited.Id).Select(m => m.Description).SingleAsync());
        Assert.False(await local.LongMemories.AnyAsync(m => m.Id == removed.Id));
        Assert.Equal(2, await remote.LongMemories.CountAsync(m => m.Description == "remote"));
        Assert.True(await remote.LongMemories.AnyAsync(m => m.Description == "unrelated"));

        await remote.LongMemories.Where(m => m.Id == removed.Id).ExecuteDeleteAsync();
        await local.LongMemories.Where(m => m.Id == edited.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Description, "remote"));
        await SyncAsync(store);
        await remote.LongMemories.Where(m => m.Id == edited.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Description, "resolved"));
        await SyncAsync(store);
        Assert.True(await local.LongMemories.AnyAsync(m => m.Description == "resolved"));
    }

    [Fact]
    public async Task Concurrent_hits_are_added_once_and_do_not_block_a_content_edit()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        var memory = Memory("original");
        memory.HitCount = 7;
        await using var remote = await store.OpenAsync(store.Connection);
        remote.LongMemories.Add(memory);
        await remote.SaveChangesAsync();
        await SyncAsync(store);

        var latest = new DateTime(2026, 3, 14, 10, 0, 0, DateTimeKind.Utc);
        var previous = latest.AddMinutes(-2);
        await using var local = await store.CreateAsync();
        await local.LongMemories.ExecuteUpdateAsync(s => s.SetProperty(m => m.HitCount, m => m.HitCount + 2)
            .SetProperty(m => m.LastAccessedAt, latest));
        await remote.LongMemories.ExecuteUpdateAsync(s => s.SetProperty(m => m.HitCount, m => m.HitCount + 1)
            .SetProperty(m => m.LastAccessedAt, previous).SetProperty(m => m.Description, "new content"));
        await SyncAsync(store);
        await SyncAsync(store);
        foreach (var db in new[] { local, remote })
        {
            var row = await db.LongMemories.AsNoTracking().SingleAsync();
            Assert.Equal(10, row.HitCount);
            Assert.Equal(latest, row.LastAccessedAt);
            Assert.Equal("new content", row.Description);
        }
    }

    [Fact]
    public async Task An_interrupted_upload_retries_without_losing_the_edit_or_counting_the_same_hits_twice()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        await using var remote = await store.OpenAsync(store.Connection);
        remote.LongMemories.Add(Memory("original"));
        await remote.SaveChangesAsync();
        await SyncAsync(store);
        await using var local = await store.CreateAsync();
        await local.LongMemories.ExecuteUpdateAsync(s => s.SetProperty(m => m.HitCount, 2).SetProperty(m => m.Description, "offline"));
        await remote.LongMemories.ExecuteUpdateAsync(s => s.SetProperty(m => m.HitCount, 3));
        await ((DbContext)remote).Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER DenyUpload BEFORE UPDATE ON LongMemories
            BEGIN SELECT RAISE(ABORT, 'read only'); END
            """);
        await store.SyncAsync(CancellationToken.None);
        Assert.False(store.RemoteConnected);
        Assert.Equal("offline", await local.LongMemories.Select(m => m.Description).SingleAsync());
        Assert.Equal("original", await remote.LongMemories.Select(m => m.Description).SingleAsync());
        await ((DbContext)remote).Database.ExecuteSqlRawAsync("DROP TRIGGER DenyUpload");

        store = await CreateStoreAsync(workspace);
        await SyncAsync(store);
        await SyncAsync(store);
        var row = await remote.LongMemories.AsNoTracking().SingleAsync();
        Assert.Equal("offline", row.Description);
        Assert.Equal(5, row.HitCount);
        Assert.Equal(5, await local.LongMemories.Select(m => m.HitCount).SingleAsync());
    }

    [Fact]
    public async Task Catalog_keeps_conflicting_natural_keys_and_syncs_independent_rows()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        await using var remote = await store.OpenCatalogAsync(store.Connection);
        var module = new ProjectModule { ProjectKey = "k", Name = "Users" };
        var mapping = Map("User.cs", "Users");
        remote.ProjectModules.Add(module);
        remote.CodeMapEntries.Add(mapping);
        remote.ModuleMergeLogs.Add(new ModuleMergeLog
        {
            ProjectKey = "k", FromModule = "User", IntoModule = "Users", Status = ModuleMergeStatus.Suggested
        });
        await remote.SaveChangesAsync();
        await SyncAsync(store);

        await using var local = await store.CreateCatalogAsync();
        await local.ProjectModules.ExecuteUpdateAsync(s => s.SetProperty(m => m.Aliases, "Person"));
        await local.CodeMapEntries.ExecuteDeleteAsync();
        await remote.ModuleMergeLogs.ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, ModuleMergeStatus.Rejected));
        local.ProjectModules.Add(new ProjectModule { ProjectKey = "k", Name = "Billing", Description = "local" });
        remote.ProjectModules.Add(new ProjectModule { ProjectKey = "k", Name = "Billing", Description = "remote" });
        local.CodeMapEntries.Add(Map("Invoice.cs", "Local"));
        remote.CodeMapEntries.Add(Map("Invoice.cs", "Remote"));
        await local.SaveChangesAsync();
        await remote.SaveChangesAsync();

        await SyncAsync(store, conflicts: 2);
        await SyncAsync(store, conflicts: 2);
        Assert.True(await remote.ProjectModules.AnyAsync(m => m.Id == module.Id && m.Aliases == "Person"));
        Assert.Equal(ModuleMergeStatus.Rejected, await local.ModuleMergeLogs.Select(m => m.Status).SingleAsync());
        Assert.Equal("local", await local.ProjectModules.Where(m => m.Name == "Billing").Select(m => m.Description).SingleAsync());
        Assert.Equal("remote", await remote.ProjectModules.Where(m => m.Name == "Billing").Select(m => m.Description).SingleAsync());
        Assert.Equal("Local", await local.CodeMapEntries.Select(m => m.Module).SingleAsync());
        Assert.Equal("Remote", await remote.CodeMapEntries.Select(m => m.Module).SingleAsync());
    }

    [Fact]
    public async Task Registry_upgrades_old_catalog_and_reconciles_offline_replacement_and_deletion()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        await using (var remote = await store.OpenCatalogAsync(store.Connection))
        {
            remote.ProjectModules.Add(new ProjectModule { ProjectKey = "git:shop", Name = "Checkout" });
            await remote.SaveChangesAsync();
            await ((DbContext)remote).Database.ExecuteSqlRawAsync("DROP TABLE RepositoryIntegrations");
        }

        store = await CreateStoreAsync(workspace);
        var registry = new RepositoryRegistry(store);
        var link = new TeamIntegration("git:shop", "example.org/team/orders", "Orders", "https://example.org/team/orders.git",
            ["GET /api/orders/{id:int}", "OrderDto", "grpc Orders", "topic orders.created"], ["Orders"], "confirmed");
        await registry.SaveAsync(link, default);
        await registry.SaveAsync(link with { SourceKey = "other" }, default);
        await SyncAsync(store);
        await using var team = await store.OpenCatalogAsync(store.Connection);
        Assert.Equal("Checkout", await team.ProjectModules.Select(x => x.Name).SingleAsync());
        var uploaded = await team.RepositoryIntegrations.AsNoTracking().SingleAsync(x => x.SourceKey == link.SourceKey);
        Assert.Equal(link.Remote, uploaded.Remote);

        await registry.SaveAsync(link with { Name = "orders", TargetKey = "new-orders", Remote = null }, default);
        store = await CreateStoreAsync(workspace);
        await SyncAsync(store);
        var replacement = await team.RepositoryIntegrations.AsNoTracking().SingleAsync(x => x.SourceKey == link.SourceKey);
        Assert.Equal(uploaded.Id, replacement.Id);
        Assert.Equal("new-orders", replacement.TargetKey);
        Assert.Null(replacement.Remote);
        await team.RepositoryIntegrations.Where(x => x.Id == uploaded.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Verification, "matched"));
        await SyncAsync(store);
        registry = new RepositoryRegistry(store);
        var result = Assert.Single(await registry.ReadAsync(link.SourceKey, default));
        Assert.Equal("matched", result.Verification);
        Assert.Equal(link.Contracts, result.Contracts);
        Assert.Equal(link.Modules, result.Modules);
        await registry.RemoveAsync(link.SourceKey, "ORDERS", default);
        await SyncAsync(store);
        Assert.Equal("other", await team.RepositoryIntegrations.Select(x => x.SourceKey).SingleAsync());
    }

    [Fact]
    public async Task Registry_keeps_unresolved_concurrent_targets_and_skips_invalid_team_metadata()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        var registry = new RepositoryRegistry(store);
        await registry.SaveAsync(new TeamIntegration("shop", "ours", "Orders", null, [], [], "confirmed"), default);
        await using var team = await store.OpenCatalogAsync(store.Connection);
        team.RepositoryIntegrations.AddRange(
            new RepositoryIntegration { SourceKey = "shop", TargetKey = "theirs", Name = "orders", Verification = "confirmed" },
            new RepositoryIntegration { SourceKey = "shop", TargetKey = "local:abc", Name = "Billing", Verification = "matched" },
            new RepositoryIntegration { SourceKey = "shop", TargetKey = "returns", Name = "Returns", Verification = "matched", ModulesJson = "{" });
        await team.SaveChangesAsync();
        await SyncAsync(store, conflicts: 1);
        Assert.Equal("ours", Assert.Single(await registry.ReadAsync("shop", default)).TargetKey);
        Assert.Equal("theirs", await team.RepositoryIntegrations.Where(x => x.Name == "orders").Select(x => x.TargetKey).SingleAsync());
    }

    [Fact]
    public async Task Registry_refuses_machine_identifiers_paths_and_credentials_before_writing_the_replica()
    {
        using var workspace = new TempWorkspace();
        var store = await CreateStoreAsync(workspace);
        var registry = new RepositoryRegistry(store);
        var link = new TeamIntegration("shop", "orders", "Orders", null, [], [], "confirmed");
        TeamIntegration[] rejected =
        [
            link with { SourceKey = "LOCAL:abc" }, link with { TargetKey = "local:def" },
            link with { TargetKey = "C:/dev/orders" }, link with { Name = "/home/developer" },
            link with { Remote = "https://token@example.org/team/orders" },
            link with { Remote = "https://example.org/team/orders?access_token=value" },
            link with { Contracts = ["GET /api/orders?password=value"] },
            link with { Modules = [@"C:\dev\orders"] }, link with { Verification = "file:///private" }
        ];
        foreach (var item in rejected)
            await Assert.ThrowsAsync<InvalidOperationException>(() => registry.SaveAsync(item, default));
        await using var local = await store.CreateCatalogAsync();
        Assert.False(await local.RepositoryIntegrations.AnyAsync());
    }

    private static LongMemory Memory(string text) => new() { Label = "test", Type = MemoryType.Knowledge, Description = text };

    private static CodeMapEntry Map(string path, string module) => new()
    {
        ProjectKey = "k", Path = path, Module = module, Layer = MemoryLayer.Logic, Source = CodeMapSource.Manual
    };

    private static async Task<LongMemoryStore> CreateStoreAsync(TempWorkspace workspace)
    {
        var store = new LongMemoryStore(new UnusedMainDatabase(), new MemoryReplicaPaths(workspace.Root));
        var target = new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(workspace.Root, "remote.db"), Options: "Pooling=False");
        await using var initialized = await store.OpenAsync(target);
        store.Configure(target);
        return store;
    }

    private static async Task SyncAsync(LongMemoryStore store, int conflicts = 0)
    {
        await store.SyncAsync(CancellationToken.None);
        Assert.True(store.RemoteConnected);
        Assert.Equal(conflicts, store.SyncConflicts);
    }

    private sealed class UnusedMainDatabase : IDbContextFactory<AIThreadDbContext>
    {
        public AIThreadDbContext CreateDbContext() => throw new InvalidOperationException("Unexpected main database access.");
    }
}
