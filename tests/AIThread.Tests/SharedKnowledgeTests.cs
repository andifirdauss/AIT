using System.Text.Json;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Tests;

public sealed class SharedKnowledgeTests
{
    private const string Key = "git:team/shop";
    private const string Main = "refs/heads/main";
    private const string Feature = "refs/heads/feature/payments";
    private const string Policy = "security-v1";
    private const string Analyzer = "scan-v2";
    private static readonly string A = new('a', 40);
    private static readonly string B = new('b', 40);
    private static readonly string C = new('c', 40);
    private static readonly SharedFinding Order = new("Order", "Orders support pagination.", "src/Order.cs", 7, new string('d', 40), Main, A);

    private static Task Save(ISharedKnowledge cache, SharedFinding fact) =>
        cache.SaveAsync(Key, fact.Branch, fact.Commit, Policy, Analyzer, [fact], default);

    private static Task<IReadOnlyList<SharedFinding>> Read(ISharedKnowledge cache, string branch, string? commit = null) =>
        cache.ReadAsync(Key, branch, commit, Policy, Analyzer, default);

    [Fact]
    public async Task Exact_commit_precedes_branch_then_latest_compatible_base_and_retirement_stops_fallback()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var cache = h.Service<ISharedKnowledge>();
        var main = Order with { Commit = B, Text = "Orders are sorted by date." };
        var feature = Order with { Branch = Feature, Commit = C, File = "src/Payment.cs", Blob = A, Text = "Payments have a status." };
        await Save(cache, Order);
        await Save(cache, main);
        await Save(cache, feature);
        Assert.Equal(Order, Assert.Single(await Read(cache, Feature, A)));
        Assert.Equal(main, Assert.Single(await Read(cache, Main)));
        Assert.Equal(main, Assert.Single(await Read(cache, Main, new string('e', 40))));
        Assert.Equal(feature, Assert.Single(await Read(cache, "refs/heads/other", new string('f', 40))));
        Assert.Equal(feature, Assert.Single(await Read(cache, "")));
        Assert.Empty(await Read(cache, "refs/heads/Main"));
        Assert.Empty(await Read(cache, "refs/heads/other"));
        await cache.SaveAsync(Key, Main, B, Policy, Analyzer, [], default);
        Assert.Empty(await Read(cache, Main, B));
        Assert.Empty(await Read(cache, Main));
        Assert.Empty(await Read(cache, Main, new string('e', 40)));
        Assert.Empty(await Read(cache, ""));
        Assert.Equal(feature, Assert.Single(await Read(cache, Feature)));
    }

    [Fact]
    public async Task A_snapshot_is_never_reused_across_security_analyzer_or_project_scopes()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var cache = h.Service<ISharedKnowledge>();
        await Save(cache, Order);
        await Save(cache, Order);
        Assert.Empty(await cache.ReadAsync("git:team/billing", Main, A, Policy, Analyzer, default));
        Assert.Empty(await cache.ReadAsync(Key, Main, A, "security-v2", Analyzer, default));
        Assert.Empty(await cache.ReadAsync(Key, Main, A, Policy, "scan-V2", default));
        Assert.Empty(await cache.ReadAsync(Key, "", null, "", Analyzer, default));
        Assert.Empty(await Read(cache, Main, "not-a-commit"));
        await using var db = await h.CreateDbAsync();
        var row = await db.SharedKnowledgeSnapshots.SingleAsync();
        Assert.Equal(Order, Assert.Single(await Read(cache, Main, A)));
        row.FindingsJson = JsonSerializer.Serialize(new[] { Order with { File = "../outside.cs" } });
        await db.SaveChangesAsync();
        Assert.Empty(await Read(cache, Main, A));
        row.FindingsJson = "{";
        await db.SaveChangesAsync();
        Assert.Empty(await Read(cache, Main));
    }

    [Fact]
    public async Task Invalid_identifiers_secrets_machine_paths_source_and_mismatched_evidence_never_reach_storage()
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        var cache = h.Service<ISharedKnowledge>();
        foreach (var key in new[] { "local:machine", "LOCAL:abc", "C:/company", "/srv/repo", "https://credential@host/repo", "" })
        {
            await cache.SaveAsync(key, Main, A, Policy, Analyzer, [Order], default);
            Assert.Empty(await cache.ReadAsync(key, Main, A, Policy, Analyzer, default));
        }
        await Save(cache, Order with { Branch = "/home/team" });
        await Save(cache, Order with { Commit = "HEAD" });
        await using var db = await h.CreateDbAsync();
        Assert.False(await db.SharedKnowledgeSnapshots.AnyAsync());
        const string known = "sensitive-Order9!";
        h.Service<ISecretGuard>().Protect("api-key", known);
        await cache.SaveAsync(Key, Main, A, Policy, Analyzer,
        [
            Order, Order with { Line = 0 }, Order with { File = "src/../private.cs" }, Order with { File = ".ssh/key.cs" },
            Order with { File = "C:/secret.cs" }, Order with { File = @"\\server\share\secret.cs" }, Order with { File = ".env" },
            Order with { Blob = "not-a-blob" }, Order with { Commit = B }, Order with { Branch = Feature },
            Order with { Text = "Read D:/Users/dev/secret.cs" }, Order with { Text = "See /home/dev/private" },
            Order with { Text = "public void Send() { Call(); }" }, Order with { Text = "SELECT Id FROM Customers" },
            Order with { Text = "{{AIT_SECRET:token:aaaaaaaaaa}}" }, Order with { Text = "Bearer abc123" },
            Order with { Text = "Order uses " + known }, Order with { Module = "../Secret" }
        ], default);
        var row = await db.SharedKnowledgeSnapshots.SingleAsync();
        Assert.Equal(Order, Assert.Single(JsonSerializer.Deserialize<SharedFinding[]>(row.FindingsJson)!));
        h.Service<ISecretGuard>().Configure(false, false);
        await Save(cache, Order with { Text = "Password=really-private" });
        Assert.Equal(Order, Assert.Single(await Read(cache, Main)));
        Assert.Equal(1, await db.SharedKnowledgeSnapshots.CountAsync());
    }

    [Fact]
    public async Task Sql_server_upgrade_preserves_existing_modules_and_accepts_publications()
    {
        if (Environment.GetEnvironmentVariable("AIT_LIVE_SQLSERVER") != "1") return;
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = Environment.GetEnvironmentVariable("AIT_LIVE_SQLSERVER_HOST") ?? @"(localdb)\MSSQLLocalDB",
            InitialCatalog = $"AitKnowledge_{Guid.NewGuid():N}", IntegratedSecurity = true, TrustServerCertificate = true
        };
        var options = new DbContextOptionsBuilder<AIThreadDbContext>().UseSqlServer(connection.ConnectionString).Options;
        await using var db = new AIThreadDbContext(options);
        try
        {
            await db.Database.MigrateAsync("RepositoryIntegrations");
            db.ProjectModules.Add(new() { Name = "Order", ProjectKey = Key });
            await db.SaveChangesAsync();
            await db.Database.MigrateAsync("SharedKnowledgeSnapshots");
            db.SharedKnowledgeSnapshots.Add(new()
            {
                Scope = new string('A', 64), BranchKey = new string('B', 64), Branch = Main, Commit = A,
                FindingsJson = JsonSerializer.Serialize(new[] { Order })
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            Assert.Equal("Order", (await db.ProjectModules.SingleAsync(p => p.ProjectKey == Key)).Name);
            var snapshot = await db.SharedKnowledgeSnapshots.SingleAsync();
            Assert.Equal(Order, Assert.Single(JsonSerializer.Deserialize<SharedFinding[]>(snapshot.FindingsJson)!));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [Fact]
    public async Task Two_replicas_upgrade_the_old_catalog_and_isolate_offline_publications_across_targets()
    {
        using var workspace = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var remote = new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(workspace.Root, "team.db"), Options: "Pooling=False");
        var other = remote with { Database = Path.Combine(workspace.Root, "other.db") };
        var factory = h.Service<IDbContextFactory<AIThreadDbContext>>();
        var setup = new LongMemoryStore(factory);
        await using (var old = await setup.OpenCatalogAsync(remote))
        {
            old.ProjectModules.Add(new() { Name = "Order", ProjectKey = Key });
            await old.SaveChangesAsync();
            await ((DbContext)old).Database.ExecuteSqlRawAsync("DROP TABLE SharedKnowledgeSnapshots");
        }
        await using var initialized = await setup.OpenAsync(other);
        LongMemoryStore Open(string developer)
        {
            var store = new LongMemoryStore(factory, new MemoryReplicaPaths(Path.Combine(workspace.Root, developer)));
            store.Configure(remote);
            return store;
        }
        ISharedKnowledge Cache(LongMemoryStore store) => new SharedKnowledge(store, h.Service<ISecretGuard>(), TimeProvider.System);
        var writer = Open("writer");
        await Save(Cache(writer), Order);
        await writer.SyncAsync(default);
        Assert.True(writer.RemoteConnected);
        var reader = Open("reader");
        await reader.SyncAsync(default);
        Assert.True(reader.RemoteConnected);
        await using (var local = await reader.CreateCatalogAsync()) Assert.Equal("Order", (await local.ProjectModules.SingleAsync()).Name);
        File.Move(remote.Database!, remote.Database + ".offline");
        reader = Open("reader");
        await reader.SyncAsync(default);
        Assert.False(reader.RemoteConnected);
        var cache = Cache(reader);
        Assert.Equal(Order, Assert.Single(await Read(cache, "")));
        var change = Order with { Commit = B, Text = "Orders support search." };
        await Save(cache, change);
        reader.Configure(other);
        await reader.SyncAsync(default);
        Assert.True(reader.RemoteConnected);
        Assert.Empty(await Read(cache, Main));
        await using (var isolated = await reader.OpenCatalogAsync(other)) Assert.False(await isolated.SharedKnowledgeSnapshots.AnyAsync());
        File.Move(remote.Database + ".offline", remote.Database!);
        reader.Configure(remote);
        await reader.SyncAsync(default);
        await writer.SyncAsync(default);
        Assert.Equal(change, Assert.Single(await Read(Cache(writer), Main)));
        Assert.Equal(Order, Assert.Single(await Read(Cache(writer), Main, A)));
    }
}
