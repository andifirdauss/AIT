using System.Net;
using System.Net.Sockets;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Options;
using AIThread.Data.Cache;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public class ShortMemoryReplicaTests
{
    [Fact]
    public async Task Cold_offline_changes_survive_restart_and_stay_with_their_target()
    {
        using var workspace = new TempWorkspace();
        using var redis = Redis();
        var target = Target(workspace, "one");
        var other = Target(workspace, "two");
        var saved = Record("saved");
        var removed = Record("removed");
        using (var store = Store(workspace, redis, target))
        {
            await store.SyncAsync(CancellationToken.None);
            Assert.True(store.IsConnected);
            Assert.False(store.RemoteConnected);
            await store.SaveAsync(saved);
            await store.SaveAsync(removed);
            Assert.True(await store.DeleteAsync(removed.Id));
            Assert.False(await store.DeleteAsync(removed.Id));
            store.Configure(other);
            Assert.Empty(await store.GetAllAsync());
            Assert.False(File.Exists(target.Database));
        }

        using var restarted = Store(workspace, redis, target);
        Assert.Equal(saved, Assert.Single(await restarted.GetAllAsync()));
        var remote = restarted.Open(target);
        Assert.Empty(await remote.GetAllAsync());
        await restarted.SyncAsync(CancellationToken.None);
        Assert.True(restarted.RemoteConnected);
        Assert.Equal(saved, Assert.Single(await remote.GetAllAsync()));
        restarted.Configure(other);
        var second = restarted.Open(other);
        Assert.Empty(await second.GetAllAsync());
        await restarted.SyncAsync(CancellationToken.None);
        Assert.Empty(await second.GetAllAsync());
    }

    [Fact]
    public async Task Lost_share_keeps_cached_reads_and_replays_edits_and_tombstones_after_restart()
    {
        using var workspace = new TempWorkspace();
        using var redis = Redis();
        var target = Target(workspace, "shared");
        var file = target.Database!;
        var old = Record("old") with { CreatedAt = DateTime.UtcNow.AddDays(-3), ExtraModules = "One,Two" };
        var changed = old with { Description = "offline edit" };
        var deleted = Record("delete me");
        var fresh = Record("new");
        using (var store = Store(workspace, redis, target))
        {
            var remote = store.Open(target);
            await remote.SaveAsync(old);
            await remote.SaveAsync(deleted);
            await store.SyncAsync(CancellationToken.None);
            File.Move(file, file + ".away");
            Assert.Equal(old, await store.GetAsync(old.Id));
            Assert.False(store.RemoteConnected);
            await store.SaveAsync(changed);
            await store.SaveAsync(fresh);
            Assert.True(await store.DeleteAsync(deleted.Id));
            Assert.Empty(await store.GetCreatedBeforeAsync(DateTime.UtcNow.AddDays(-1)));
            Assert.Equal(changed, await store.GetAsync(changed.Id));
        }

        using var restarted = Store(workspace, redis, target);
        await restarted.SyncAsync(CancellationToken.None);
        Assert.False(File.Exists(file));
        Assert.Equal(new[] { fresh, changed }, await restarted.GetAllAsync());
        File.Move(file + ".away", file);
        await restarted.SyncAsync(CancellationToken.None);
        var direct = restarted.Open(target);
        Assert.Equal(new[] { fresh, changed }, await direct.GetAllAsync());
        Assert.Equal(changed, Assert.Single(await restarted.GetCreatedBeforeAsync(DateTime.UtcNow.AddDays(-1))));
        Assert.Equal(0, restarted.SyncConflicts);
        await direct.SaveAsync(fresh with { Label = "from colleague" });
        Assert.Equal("from colleague", (await restarted.GetAsync(fresh.Id))?.Label);
        await direct.DeleteAsync(fresh.Id);
        await direct.DeleteAsync(old.Id);
        await restarted.SyncAsync(CancellationToken.None);
        File.Move(file, file + ".away");
        Assert.Empty(await restarted.GetAllAsync());
    }

    [Fact]
    public async Task Divergent_edits_and_deletes_stay_pending_without_overwriting_or_resurrecting_remote_data()
    {
        using var workspace = new TempWorkspace();
        using var redis = Redis();
        var target = Target(workspace, "shared");
        var file = target.Database!;
        var edited = Record("both edited");
        var removedHere = Record("removed here");
        var removedThere = Record("removed there");
        var mine = edited with { Label = "mine" };
        var theirs = edited with { Label = "theirs" };
        var kept = removedHere with { Label = "keep remote" };
        var local = removedThere with { Label = "keep local" };
        using (var store = Store(workspace, redis, target))
        {
            var direct = store.Open(target);
            await direct.SaveAsync(edited);
            await direct.SaveAsync(removedHere);
            await direct.SaveAsync(removedThere);
            await store.SyncAsync(CancellationToken.None);
            File.Move(file, file + ".away");
            await store.SaveAsync(mine);
            Assert.True(await store.DeleteAsync(removedHere.Id));
            await store.SaveAsync(local);
            File.Move(file + ".away", file);
            await direct.SaveAsync(theirs);
            await direct.SaveAsync(kept);
            await direct.DeleteAsync(removedThere.Id);
            await store.SyncAsync(CancellationToken.None);
            Assert.True(store.RemoteConnected);
            Assert.Equal(3, store.SyncConflicts);
        }

        using var restarted = Store(workspace, redis, target);
        var remote = restarted.Open(target);
        Assert.Equal(3, restarted.SyncConflicts);
        await restarted.SyncAsync(CancellationToken.None);
        Assert.Equal(mine, await restarted.GetAsync(mine.Id));
        Assert.Equal(local, await restarted.GetAsync(local.Id));
        Assert.Null(await restarted.GetAsync(removedHere.Id));
        Assert.Empty(await restarted.GetCreatedBeforeAsync(DateTime.UtcNow.AddDays(1)));
        Assert.Contains(mine, await restarted.GetAllAsync());
        Assert.Equal(theirs, await remote.GetAsync(edited.Id));
        Assert.Equal(kept, await remote.GetAsync(removedHere.Id));
        Assert.Null(await remote.GetAsync(removedThere.Id));
        await remote.SaveAsync(mine);
        await restarted.SyncAsync(CancellationToken.None);
        Assert.Equal(2, restarted.SyncConflicts);
    }

    [Fact]
    public async Task Api_compares_both_versions_masks_secrets_and_rejects_changed_SQL_or_local_content()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        using var redis = Redis();
        var target = Target(harness.Project, "shared");
        using var store = Store(harness.Project, redis, target);
        IMemoryStorageService storage = new MemoryStorageService(harness.Service<IDbContextFactory<AIThreadDbContext>>(),
            new EphemeralDataProtectionProvider(), store, harness.Service<LongMemoryStore>(), harness.Service<BusinessMemoryStore>(),
            harness.Service<ISecretGuard>(), NullLogger<MemoryStorageService>.Instance);
        var api = new MemoryStorageController(storage, harness.Service<IActivityLogService>(), harness.Service<IEventBus>());
        var direct = store.Open(target);
        var original = Record("original");
        await direct.SaveAsync(original);
        await store.SyncAsync(default);
        var server = original with { Label = "team", Description = "server notes\nPassword=LegacyServerKey42;" };
        var local = original with { Label = "mine", Description = "local notes" };
        await direct.SaveAsync(server);
        // An automatic retry may accept an already-applied value. A manual decision must still
        // reject a stale expected version even if a teammate happened to choose the same value.
        Assert.False((await ((SqlShortMemoryStore)direct).TryApplyAsync(original.Id, original, server, default, strict: true)).Accepted);
        await store.SaveAsync(local);
        var key = Assert.Single(store.ConflictDetails);
        async Task<MemoryConflictDto> Preview() => (await api.CompareConflict(MemoryLevel.Short, key, default)).Value!.Data!;
        var first = await Preview();
        Assert.Equal("local notes", Assert.Single(first.Local).Description);
        Assert.Contains("server notes", Assert.Single(first.Server).Description);
        Assert.DoesNotContain("LegacyServerKey42", System.Text.Json.JsonSerializer.Serialize(first));
        await Assert.ThrowsAsync<AppValidationException>(() => api.ResolveConflict(MemoryLevel.Short, key,
            new(first.Version, MemoryConflictChoice.Merge, "Password=NewCredential42;"), default));
        server = server with { Description = "server notes\nPassword=AnotherSecret42;" };
        await direct.SaveAsync(server);
        Assert.IsType<ConflictObjectResult>((await api.ResolveConflict(MemoryLevel.Short, key,
            new(first.Version, MemoryConflictChoice.Local), default)).Result);
        Assert.Equal(server, await direct.GetAsync(original.Id));
        var second = await Preview();
        local = local with { Description = "further local edits" };
        await store.SaveAsync(local);
        Assert.IsType<ConflictObjectResult>((await api.ResolveConflict(MemoryLevel.Short, key,
            new(second.Version, MemoryConflictChoice.Server), default)).Result);
        Assert.Equal(local, await store.GetAsync(original.Id));
        var fresh = await Preview();
        Assert.True(fresh.CanMerge);
        var choice = new ResolveMemoryConflictRequest(fresh.Version, MemoryConflictChoice.Merge, "reviewed together");
        Assert.True((await api.ResolveConflict(MemoryLevel.Short, key, choice, default)).Value!.Success);
        Assert.IsType<ConflictObjectResult>((await api.ResolveConflict(MemoryLevel.Short, key, choice, default)).Result);
        Assert.Empty(store.ConflictDetails);
        await store.SyncAsync(default);
        Assert.Equal(local with { Description = "reviewed together" }, await direct.GetAsync(original.Id));
        Assert.Equal(await direct.GetAsync(original.Id), await store.GetAsync(original.Id));
    }

    [Fact]
    public async Task SQL_server_deletion_is_not_a_network_failure_and_old_binding_cannot_restore_it()
    {
        using var workspace = new TempWorkspace();
        using var redis = Redis();
        var target = Target(workspace, "team");
        using var store = Store(workspace, redis, target);
        var direct = store.Open(target);
        var original = Record("initial");
        await direct.SaveAsync(original);
        await store.SyncAsync(default);
        await direct.DeleteAsync(original.Id);
        await store.SaveAsync(original with { Description = "offline" });
        var key = Assert.Single(store.ConflictDetails);
        var preview = (await store.ReviewConflictAsync(key, null, default))!;
        Assert.Empty(preview.Server);
        Assert.False(preview.CanMerge);
        store.Configure(Target(workspace, "other"));
        store.Configure(target);
        Assert.Null(await store.ReviewConflictAsync(key, new(preview.Version, MemoryConflictChoice.Local), default));
        var current = (await store.ReviewConflictAsync(key, null, default))!;
        File.Move(target.Database!, target.Database + ".away");
        await Assert.ThrowsAsync<MemoryConflictUnavailableException>(() => store.ReviewConflictAsync(key,
            new(current.Version, MemoryConflictChoice.Server), default));
        Assert.Equal("offline", (await store.GetAsync(original.Id))!.Description);
        File.Move(target.Database + ".away", target.Database!);
        await store.ReviewConflictAsync(key, new(current.Version, MemoryConflictChoice.Server), default);
        Assert.Empty(store.ConflictDetails);
        await store.SyncAsync(default);
        Assert.Empty(await store.GetAllAsync());
        Assert.Empty(await direct.GetAllAsync());
    }

    [Fact]
    public async Task Missing_write_permission_does_not_lose_local_edits_or_report_a_successful_sync()
    {
        using var workspace = new TempWorkspace();
        using var redis = Redis();
        var target = Target(workspace, "readonly");
        using var store = Store(workspace, redis, target);
        var initial = Record("original");
        var direct = store.Open(target);
        await direct.SaveAsync(initial);
        await store.SyncAsync(default);
        await using var remote = new ShortMemoryDbContext(target.BuildDbContextOptions<ShortMemoryDbContext>());
        await remote.Database.ExecuteSqlRawAsync("CREATE TRIGGER DenyWrite BEFORE UPDATE ON ShortMemories BEGIN SELECT RAISE(ABORT, 'permission denied'); END");
        var edited = initial with { Label = "local" };
        await store.SaveAsync(edited);
        await store.SyncAsync(default);
        Assert.False(store.RemoteConnected);
        Assert.Equal(initial, await direct.GetAsync(initial.Id));
        Assert.Equal(edited, await store.GetAsync(initial.Id));
        await remote.Database.ExecuteSqlRawAsync("DROP TRIGGER DenyWrite");
        await store.SyncAsync(default);
        Assert.True(store.RemoteConnected);
        Assert.Equal(edited, await direct.GetAsync(initial.Id));
    }

    [Fact]
    public async Task Default_and_explicit_Redis_compare_against_the_last_pull_and_keep_the_timeline_in_sync()
    {
        using var workspace = new TempWorkspace();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var endpoint = $"127.0.0.1:{port}";
        using var server = new EmbeddedRedisServer(endpoint, new EmbeddedRedisOptions { DataDirectory = Path.Combine(workspace.Root, "garnet") },
            NullLogger<EmbeddedRedisServer>.Instance);
        await server.StartAsync(CancellationToken.None);
        try
        {
            using var redis = Redis(endpoint);
            using var store = new SwitchableShortMemoryStore(redis, endpoint, NullLoggerFactory.Instance, new MemoryReplicaPaths(workspace.Root));
            var direct = store.Open(MemoryStoreConnection.Default);
            var item = Record("first");
            await store.SaveAsync(item);
            Assert.Equal(item, Assert.Single(await direct.GetAllAsync()));
            var changed = item with { Label = "second" };
            await store.SaveAsync(changed);
            Assert.Equal(changed, await direct.GetAsync(item.Id));
            store.Configure(new MemoryStoreConnection(MemoryStoreProvider.Redis, "127.0.0.1", port));
            await store.SyncAsync(CancellationToken.None);
            await direct.SaveAsync(item);
            Assert.True(await store.DeleteAsync(item.Id));
            Assert.Equal(1, store.SyncConflicts);
            Assert.Equal(item, await direct.GetAsync(item.Id));
            var key = Assert.Single(store.ConflictDetails);
            var preview = (await store.ReviewConflictAsync(key, null, default))!;
            Assert.Empty(preview.Local);
            Assert.False(preview.CanMerge);
            var latest = item with { Description = "edited during review" };
            await direct.SaveAsync(latest);
            Assert.False(await ((RedisShortMemoryStore)direct).TryApplyAsync(item.Id, item, latest, strict: true));
            Assert.Null(await store.ReviewConflictAsync(key, new(preview.Version, MemoryConflictChoice.Local), default));
            Assert.Equal(latest, Assert.Single(await direct.GetAllAsync()));
            var fresh = (await store.ReviewConflictAsync(key, null, default))!;
            await store.ReviewConflictAsync(key, new(fresh.Version, MemoryConflictChoice.Local), default);
            Assert.Empty(store.ConflictDetails);
            Assert.Null(await direct.GetAsync(item.Id));
            Assert.Empty(await direct.GetAllAsync());
            await direct.SaveAsync(item);
            store.Configure(MemoryStoreConnection.Default);
            Assert.Equal(item, await store.GetAsync(item.Id));
            Assert.True(await store.DeleteAsync(item.Id));
            Assert.Null(await direct.GetAsync(item.Id));
            Assert.Empty(await direct.GetAllAsync());
        }
        finally { await server.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Redis_outage_preserves_data_across_client_restart_and_replays_when_the_server_returns()
    {
        using var workspace = new TempWorkspace();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var endpoint = $"127.0.0.1:{port}";
        var options = new EmbeddedRedisOptions { DataDirectory = Path.Combine(workspace.Root, "garnet") };
        var paths = new MemoryReplicaPaths(workspace.Root);
        var saved = Record("online");
        var edit = saved with { Label = "edited offline" };
        var target = new MemoryStoreConnection(MemoryStoreProvider.Redis, "127.0.0.1", port);
        using (var server = new EmbeddedRedisServer(endpoint, options, NullLogger<EmbeddedRedisServer>.Instance))
        using (var redis = Redis(endpoint))
        using (var store = new SwitchableShortMemoryStore(redis, endpoint, NullLoggerFactory.Instance, paths))
        {
            await server.StartAsync(default);
            store.Configure(target);
            await store.Open(MemoryStoreConnection.Default).SaveAsync(saved);
            await store.SyncAsync(default);
            Assert.True(store.RemoteConnected);
            await server.StopAsync(default);
            Assert.Equal(saved, await store.GetAsync(saved.Id));
            Assert.False(store.RemoteConnected);
            await store.SaveAsync(edit);
            Assert.Equal(edit, Assert.Single(await store.GetAllAsync()));
        }
        using var recovered = new EmbeddedRedisServer(endpoint, options, NullLogger<EmbeddedRedisServer>.Instance);
        await recovered.StartAsync(default);
        try
        {
            using var redis = Redis(endpoint);
            using var restarted = new SwitchableShortMemoryStore(redis, endpoint, NullLoggerFactory.Instance, paths);
            restarted.Configure(target);
            await restarted.SyncAsync(default);
            Assert.True(restarted.RemoteConnected);
            Assert.Equal(edit, await restarted.Open(MemoryStoreConnection.Default).GetAsync(saved.Id));
        }
        finally { await recovered.StopAsync(default); }
    }

    private static ShortMemoryRecord Record(string label) =>
        new(Guid.NewGuid(), Guid.NewGuid(), MemoryType.Project, label, "details", Guid.NewGuid(), DateTime.UtcNow, "project");

    private static RedisConnectionProvider Redis(string endpoint = "127.0.0.1:1") =>
        new(endpoint, NullLogger<RedisConnectionProvider>.Instance);

    private static MemoryStoreConnection Target(TempWorkspace workspace, string name) =>
        new(MemoryStoreProvider.Sqlite, Database: Path.Combine(workspace.Root, name + ".db"), Options: "Pooling=False");

    private static SwitchableShortMemoryStore Store(TempWorkspace workspace, RedisConnectionProvider redis, MemoryStoreConnection target)
    {
        var store = new SwitchableShortMemoryStore(redis, "127.0.0.1:1", NullLoggerFactory.Instance, new MemoryReplicaPaths(workspace.Root));
        store.Configure(target);
        return store;
    }
}
