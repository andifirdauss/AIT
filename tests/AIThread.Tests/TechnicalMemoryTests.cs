using System.Net;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Cache;
using AIThread.Data.Memory;
using AIThread.Service.Desktop;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Security;
using AIThread.Service.Workspace;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class TechnicalMemoryTests
{
    private const string Source = "public class OrderService { public int Search(int page) => page; }";
    private const string Key = "git:demo/orders";
    private const string FileName = "src/OrderService.cs";
    private const string Branch = "refs/heads/main";

    [Fact]
    public void Parser_reports_only_declarations_and_literal_routes_with_real_source_positions()
    {
        var facts = TechnicalMemory.Extract("Orders.cs", """
            [Route("api/[controller]")]
            public class OrdersController {
                // [HttpGet("fake")] public void Imaginary() {}
                [HttpGet("{id:int}")]
                public string Read(int id, string label = "private-default") => "internal detail";
                [HttpPost(Prefix + "save")] public void Save() {}
                [NonAction, HttpGet("invalid")] public void Hidden() {}
                public void Index() {}
            }
            """, 20);
        Assert.Contains(new TechnicalFact("GET /api/Orders/{id:int}", "Orders.cs", 24), facts);
        Assert.Contains(new TechnicalFact("OrdersController.Read(int id, string label)", "Orders.cs", 24), facts);
        Assert.Single(facts.Where(f => f.Text.Contains('/')));
        Assert.DoesNotContain(facts, f => f.Text.Contains("private-default") || f.Text.Contains("internal detail") || f.Text.Contains("Imaginary"));
    }

    [Fact]
    public void Maps_only_literal_names_and_ignores_text_in_comments_and_strings()
    {
        var facts = TechnicalMemory.Extract("Catalog.cs", """
            app.MapGet("/catalog", () => "body");
            app.MapGet(prefix + "/dynamic", () => "ignored");
            app.MapGet("/path?raw=hidden", () => true);
            modelBuilder.Entity<Item>().ToTable("Inventory");
            [Table("Items")] public class Item {
                [Column("ItemId")] public int Id { get; set; }
                public string Name => "class Pretend {}";
            }
            """, 1);
        Assert.Contains(new TechnicalFact("GET /catalog", "Catalog.cs", 1), facts);
        Assert.Contains(new TechnicalFact("Item · Table Inventory", "Catalog.cs", 4), facts);
        Assert.Contains(new TechnicalFact("Item · Table Items", "Catalog.cs", 5), facts);
        Assert.Contains(new TechnicalFact("Item.Id · Column ItemId", "Catalog.cs", 6), facts);
        Assert.DoesNotContain(facts, f => f.Text.Contains("dynamic") || f.Text.Contains("hidden") || f.Text.Contains("Pretend"));
    }

    [Theory]
    [InlineData("catalog.js", "export function listItems() { return 'private-value'; }")]
    [InlineData("catalog.ts", "export function listItems(): string { return 'private-value'; }")]
    public void Script_declarations_do_not_capture_comments_or_values(string file, string code)
    {
        var facts = TechnicalMemory.Extract(file, "// function hidden() {}\n" + code, 3);
        Assert.Equal(new TechnicalFact("function listItems", file, 4), Assert.Single(facts));
    }

    [Theory]
    [InlineData("../Orders.cs", Source)]
    [InlineData("Auth/Orders.cs", Source)]
    [InlineData("Payroll.cs", Source)]
    [InlineData("Notes.md", Source)]
    [InlineData("src/Foo.cs", "#if FEATURE\npublic class Catalog {}\n#else\npublic class Other {}\n#endif")]
    [InlineData("src/Foo.cs", "public class Catalog { public void Search(")]
    [InlineData("src/Foo.cs", "[Authorize] public class Catalog {}")]
    [InlineData("src/Foo.cs", "public class InvoiceController {}")]
    [InlineData("src/Foo.cs", "public class FinanceReport {}")]
    [InlineData("src/Foo.cs", "public class VerifyOtp {}")]
    [InlineData("src/Foo.cs", "public class AccountPII {}")]
    [InlineData("src/Foo.cs", "public class ApprovalFlow {}")]
    [InlineData("src/Foo.cs", "public class PersetujuanPembayaran {}")]
    [InlineData("src/Foo.cs", "public class Catalog { string Password => \"x\"; }")]
    [InlineData("src/Foo.cs", "// {{AIT_SECRET:key:1}}\npublic class Catalog {}")]
    public void Sensitive_or_non_source_excerpts_never_enter_the_index(string file, string code) =>
        Assert.Empty(TechnicalMemory.Extract(file, code, 1));

    [Fact]
    public async Task Index_requires_matching_registration_key_checkout_policy_and_security_on_every_read()
    {
        using var state = new TempWorkspace();
        using var repo = new TempWorkspace();
        var id = Guid.NewGuid();
        var head = await Init(repo);
        ILearningPolicyStore policies = new LearningPolicyStore(state.Root);
        var facts = TechnicalMemory.Extract(FileName, Source, 1);
        TechnicalMemory.Replace(id, Key, repo.Root, Branch, head, [.. facts, .. facts,
            new("Arbitrary model claim", FileName, 1), new("class Login", FileName, 1), new("class Item", "../other.cs", 1)], state.Root);
        Task<IReadOnlyList<TechnicalFact>> Read() => TechnicalMemory.ReadAsync(id, Key, repo.Root, policies, default, state.Root);
        Assert.Empty(await Read());
        policies.Save(id, new LearningPolicy("balanced"));
        Assert.Equal(facts, await Read());
        Assert.Contains("src/OrderService.cs:1 · OrderService.Search(int page)", await TechnicalMemory.ContextAsync(id, Key, repo.Root, policies, "Search", default, state.Root));
        Assert.Empty(await TechnicalMemory.ContextAsync(id, Key, repo.Root, policies, "warehouse", default, state.Root));
        Assert.Empty(await TechnicalMemory.ReadAsync(id, "other", repo.Root, policies, default, state.Root));
        var other = Guid.NewGuid();
        policies.Save(other, new LearningPolicy("balanced"));
        Assert.Empty(await TechnicalMemory.ReadAsync(other, Key, repo.Root, policies, default, state.Root));
        policies.Save(id, new LearningPolicy("observe"));
        Assert.Empty(await Read());
        policies.Save(id, new LearningPolicy("automatic"), confirmPublishing: true);
        Assert.Equal(facts, await Read());
        await Git(repo, "branch", "-m", "another");
        Assert.Empty(await Read());
        await Git(repo, "branch", "-m", "main");
        Assert.Equal(facts, await Read());
        await Git(repo, "commit", "--allow-empty", "-qm", "New revision");
        Assert.Empty(await Read());
        head = await Git(repo, "rev-parse", "HEAD");
        TechnicalMemory.Replace(id, Key, repo.Root, Branch, head, facts, state.Root);
        Assert.Equal(facts, await Read());
        repo.Write(".aithread/project.json", """{"secrets":{"keys":["ProjectKeyName"]}}""");
        Assert.Empty(await Read());
        TechnicalMemory.Replace(id, Key, repo.Root, Branch, head, facts, state.Root, SecretPolicy.Empty);
        Assert.Empty(await Read());
        repo.Write(".aithread/project.json", """{"secrets":{"deny":["src/**"]}}""");
        TechnicalMemory.Replace(id, Key, repo.Root, Branch, head, facts, state.Root);
        Assert.Empty(await Read());
    }

    [Fact]
    public async Task Cached_hub_context_reads_the_live_index_but_never_exports_it_or_serves_it_after_revocation()
    {
        using var lang = Lang.Use("en");
        using var state = new TempWorkspace();
        ILearningPolicyStore policies = new LearningPolicyStore(state.Root);
        await using var h = await OrchestrationHarness.CreateAsync(configureServices: services =>
        {
            services.AddSingleton(policies);
            services.AddSingleton(_ => new RedisConnectionProvider("127.0.0.1:1", NullLogger<RedisConnectionProvider>.Instance));
            services.AddSingleton(sp =>
            {
                var store = new SwitchableShortMemoryStore(sp.GetRequiredService<RedisConnectionProvider>(), "127.0.0.1:1", NullLoggerFactory.Instance);
                store.Configure(new MemoryStoreConnection(MemoryStoreProvider.Sqlite, Database: Path.Combine(state.Root, "short.db"), Options: "Pooling=False"));
                return store;
            });
            services.AddSingleton<IMemoryService, MemoryService>();
            services.AddSingleton(new DesktopPaths(Environment.ProcessPath!, null, Path.Combine(state.Root, "links"), true, Path.Combine(state.Root, "claude.json"), true));
            services.AddSingleton<IKnowledgeHub>(sp => ActivatorUtilities.CreateInstance<KnowledgeHub>(sp, state.Root));
        });
        await using var db = await h.CreateDbAsync();
        (await db.Projects.SingleAsync()).ProjectKey = Key;
        await db.SaveChangesAsync();
        var head = await Init(h.Project);
        policies.Save(h.ProjectId, new LearningPolicy("balanced"));
        TechnicalMemory.Replace(h.ProjectId, Key, h.Project.Root, Branch, head, TechnicalMemory.Extract(FileName, Source, 1), state.Root);
        var hub = h.Service<IKnowledgeHub>();
        await hub.ConfigureAsync(new(true, new HubEnableRequest(Files: true, Notifications: false)), 5225, default);
        const string signature = "OrderService.Search(int page)";
        Assert.Contains(signature, await hub.ContextAsync(h.ProjectId, null, default));
        Assert.DoesNotContain(signature, await File.ReadAllTextAsync(Path.Combine(h.Project.Root, ".aithread/context/CONTEXT.md")));
        policies.Reset(h.ProjectId);
        Assert.DoesNotContain(signature, await hub.ContextAsync(h.ProjectId, null, default));
        Assert.Empty(h.Router.Calls);
    }

    [Theory]
    [InlineData("203.0.113.1", "localhost", "http://localhost")]
    [InlineData("127.0.0.1", "example.invalid", "http://example.invalid")]
    [InlineData("127.0.0.1", "localhost", "https://other.invalid")]
    public async Task Endpoint_rejects_remote_and_cross_origin_reads(string ip, string host, string origin)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        context.Request.Headers.Origin = origin;
        var controller = new TechnicalMemoryController(null!, null!) { ControllerContext = new ControllerContext { HttpContext = context } };
        var result = await controller.Get(Guid.NewGuid(), default);
        Assert.Equal(403, Assert.IsType<ObjectResult>(result.Result).StatusCode);
    }

    private static async Task<string> Init(TempWorkspace repo)
    {
        await Git(repo, "init", "-q", "-b", "main");
        repo.Write(FileName, Source);
        await Git(repo, "add", FileName);
        await Git(repo, "commit", "-qm", "Orders");
        return await Git(repo, "rev-parse", "HEAD");
    }

    private static async Task<string> Git(TempWorkspace repo, params string[] args)
    {
        var result = await GitProcess.RunAsync(repo.Root, ["-c", "user.name=Index", "-c", "user.email=index@example.invalid",
            "-c", "commit.gpgSign=false", .. args], default, localOnly: true);
        Assert.True(result.Ok, result.Error);
        return result.Output.Trim();
    }
}
