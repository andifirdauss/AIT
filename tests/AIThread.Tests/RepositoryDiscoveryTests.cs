using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Cache;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Discovery;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class RepositoryDiscoveryTests
{
    private static RepositoryDiscovery Open(OrchestrationHarness h, TempWorkspace state, TimeProvider? clock = null) => new(
        h.Service<IDbContextFactory<AIThreadDbContext>>(), h.Service<RepositoryRegistry>(), h.Service<LongMemoryStore>(),
        h.Service<IEventBus>(), NullLogger<RepositoryDiscovery>.Instance, state.Root, clock: clock);

    private sealed class DiscoveryClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("Test UTC+7", TimeSpan.FromHours(7), "UTC+7", "UTC+7");
    }

    private static async Task Seed(OrchestrationHarness h)
    {
        h.Project.Write("checkout.js", "fetch('http://payment/api/payment/process');");
        await using var db = await h.CreateDbAsync();
        (await db.Projects.SingleAsync()).ProjectKey = "shop";
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Search_is_scoped_and_consent_does_not_propagate_through_cycles()
    {
        using var state = new TempWorkspace();
        using var siblings = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await Seed(h);
        var root = h.ProjectId;
        siblings.Write("Payment.API/package.json", "{}");
        siblings.Write("Payment.API/next.js", "fetch('http://shop/api/shop/purchase');");
        siblings.Write("PaymentService/package.json", "{}");
        var service = Open(h, state);
        var projects = h.Service<IProjectService>();
        Task<DiscoveryReport> Act(DiscoveryAction a) => service.ChangeAsync(root, a, projects, default);
        var first = Assert.Single((await service.ReportAsync(root, default)).Links);
        Assert.Empty(first.Candidates);
        Assert.Contains(root, await service.PendingAsync(default));
        var search = new DiscoveryAction("workspace", root, "", Path: siblings.Root);
        await Assert.ThrowsAsync<AppValidationException>(() => Act(search));
        var granted = await Act(search with { Confirm = true });
        Assert.Equal(2, Assert.Single(granted.Links).Candidates.Length);
        service = Open(h, state);
        var paths = Assert.Single((await service.ReportAsync(root, default)).Links).Candidates;
        var link = new DiscoveryAction("link", root, first.Hint.Name, Path: paths.Single(c => c.Name == "Payment.API").Path);
        await Assert.ThrowsAsync<AppValidationException>(() => Act(link));
        var linked = await Act(link with { Confirm = true });
        Assert.False(linked.Links[0].ShareContext);
        Assert.Equal("", await service.ContextAsync(root, "shop", null, h.Memory, default));
        var child = Assert.Single(linked.Links, l => l.Depth == 2);
        var graph = await Act(new("link", child.SourceId, child.Hint.Name, root, Confirm: true));
        Assert.Equal(2, graph.Links.Length);
        Assert.True(graph.Links[1].Cycle);
        await Act(new("forget", root, "", Path: granted.Workspaces.Single()));
        var unlinked = await Act(new("unlink", root, first.Hint.Name, Confirm: true));
        Assert.DoesNotContain(Assert.Single(unlinked.Links).Candidates, c => c.ProjectId == null);
        await Act(new("later", root, ""));
        Assert.DoesNotContain(root, await Open(h, state).PendingAsync(default));
        var denied = await Act(new("unavailable", root, first.Hint.Name));
        Assert.Equal("unavailable", Assert.Single(denied.Links).Status);
        Assert.Contains("GET /api/payment/process", await service.ContextAsync(root, "shop", null, h.Memory, default));
    }

    [Fact]
    public async Task Remind_later_hides_all_automatic_reminders_until_local_midnight()
    {
        using var state = new TempWorkspace();
        using var other = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await Seed(h);
        other.Write("client.ts", "fetch('http://orders/api/orders/list');");
        var project = new Project { ProjectKey = "portal", Name = "Portal", RootPath = other.Root };
        await using (var db = await h.CreateDbAsync())
        {
            db.Projects.Add(project);
            await db.SaveChangesAsync();
        }
        var clock = new DiscoveryClock(new DateTimeOffset(2026, 12, 31, 1, 0, 0, TimeSpan.Zero));
        var service = Open(h, state, clock);
        Assert.True((await service.ReportAsync(h.ProjectId, default)).Pending);
        Assert.True((await service.ReportAsync(project.Id, default)).Pending);
        Assert.Equal(2, (await service.PendingAsync(default)).Length);
        await service.ChangeAsync(h.ProjectId, new("later", h.ProjectId, ""), null, default);

        clock.Now = new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero).AddTicks(-1);
        service = Open(h, state, clock);
        Assert.Empty(await service.PendingAsync(default));
        Assert.True((await service.ReportAsync(project.Id, default)).Pending);

        clock.Now = clock.Now.AddTicks(1);
        Assert.Contains(h.ProjectId, await service.PendingAsync(default));
        Assert.Contains(project.Id, await service.PendingAsync(default));
    }

    [Fact]
    public async Task RescanDropsStaleThemeAndTestHintsWithoutDroppingRealIntegrations()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await Seed(h);
        h.Project.Write("Master-Data/wwwroot/js/theme-demo.js", "fetch('https://themes.example.com/search.php');");
        h.Project.Write("src/Fixtures/client.js", "fetch('http://demo/api/demo/items');");
        var service = Open(h, state);
        var id = h.ProjectId;
        var first = await service.ReportAsync(id, default);
        Assert.Contains(first.Links, l => l.Hint.Name == "search.php" && l.Status == "pending");
        Assert.Contains(first.Links, l => l.Hint.Name == "demo" && l.Status == "pending");

        h.Project.Write("Master-Data/wwwroot/theme/src/search.js", "fetch('https://themes.example.com/search.php');");
        h.Project.Write("MasterData.Tests/Fixtures/client.js", "fetch('http://demo/api/demo/items');");
        File.Delete(Path.Combine(h.Project.Root, "Master-Data/wwwroot/js/theme-demo.js"));
        File.Delete(Path.Combine(h.Project.Root, "src/Fixtures/client.js"));
        var updated = await service.ChangeAsync(id, new("scan", id, ""), null, default);
        Assert.Equal("payment", Assert.Single(updated.Links).Hint.Name);
        var stored = Assert.Single((await Open(h, state).ReportAsync(id, default)).Links);
        Assert.Equal("payment", stored.Hint.Name);
        Assert.Contains("GET /api/payment/process", stored.Hint.Contracts);
    }

    [Fact]
    public async Task OpeningAnOlderProfileRefreshesUnreviewedHintsAndRetainsDecisions()
    {
        using var state = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        await Seed(h);
        h.Project.Write("appsettings.json", """{"RedirectUrl":"/signed-in"}""");
        h.Project.Write("Sync.cs", """
            using System.Net.Http;
            public class Sync(HttpClient http) {
                public Task Run(string configuredUrl) => http.GetAsync(configuredUrl);
            }
            """);
        var id = h.ProjectId;
        const string evidence = "appsettings.json";
        var staleHint = new IntegrationHint("Redirect", "config", evidence, []);
        var decision = new IntegrationHint("legacy", "http", "legacy.js", ["GET /legacy"]);
        await File.WriteAllTextAsync(Path.Combine(state.Root, "links.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            Entries = new Dictionary<Guid, object>
            {
                [id] = new
                {
                    Owner = new { Id = id, Key = "shop", Name = "Shop", Root = h.Project.Root },
                    Profile = new IntegrationProfile([], [], [], [staleHint]),
                    Choices = new[] { new { Hint = decision, Status = "external" } }
                }
            }
        }));
        var report = await Open(h, state).ReportAsync(id, default);
        Assert.DoesNotContain(report.Links, row => row.Hint.Name == "Redirect");
        Assert.Contains(report.Links, row => row.Hint.Name == "legacy" && row.Status == "external");
        Assert.Contains(report.Links, row => row.Hint.Name == "payment" && row.Hint.Contracts.Contains("GET /api/payment/process"));
        Assert.True(Assert.Single(report.UnresolvedHttp!) is { Path: "Sync.cs", Line: 3, ProjectId: var sourceId } && sourceId == id);
    }

    [Fact]
    public async Task Registry_is_only_a_suggestion_and_context_is_bound_to_approved_identity()
    {
        using var state = new TempWorkspace();
        using var target = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: services =>
        {
            services.AddSingleton(_ => new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance));
            services.AddSingleton(sp => new SwitchableShortMemoryStore(sp.GetRequiredService<RedisConnectionProvider>(), "127.0.0.1:1", NullLoggerFactory.Instance));
            services.AddSingleton<IMemoryService, MemoryService>();
        });
        await Seed(h);
        var service = Open(h, state);
        var project = new Project { Name = "Ledger", ProjectKey = "billing", RootPath = target.Root };
        await using var db = await h.CreateDbAsync();
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        var store = h.Service<LongMemoryStore>();
        var connection = new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(state.Root, "memory.db"), Options: "Pooling=False");
        await using var external = await store.OpenAsync(connection);
        store.Configure(connection);
        external.LongMemories.Add(new LongMemory { ProjectKey = "billing", Type = MemoryType.Project, Label = "Billing", Description = "Payment settles after approval." });
        await external.SaveChangesAsync();
        await h.Service<RepositoryRegistry>().SaveAsync(new("shop", "billing", "payment", null, ["GET /api/payment/process"], ["Billing"], "confirmed"), default);
        var report = await service.ReportAsync(h.ProjectId, default);
        var row = Assert.Single(report.Links);
        Assert.True(row.Shared);
        Assert.Null(row.TargetId);
        Assert.Equal(project.Id, Assert.Single(row.Candidates).ProjectId);
        var memory = h.Service<IMemoryService>();
        Task<string> Context() => service.ContextAsync(h.ProjectId, "shop", "payment", memory, default);
        Assert.Empty(await Context());
        var request = new DiscoveryAction("link", h.ProjectId, row.Hint.Name, project.Id, ShareContext: true, Confirm: true);
        await service.ChangeAsync(h.ProjectId, request, h.Service<IProjectService>(), default);
        Assert.Contains("settles after approval", await Context());
        project.ProjectKey = "other";
        await db.SaveChangesAsync();
        Assert.Empty(await Context());
        Assert.Equal("missing", Assert.Single((await service.ReportAsync(h.ProjectId, default)).Links).Status);
    }
}
