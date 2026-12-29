using System.Net;
using System.Text.Json;
using AIThread.API.Controllers;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Discovery;
using AIThread.Service.Interfaces;
using AIThread.Service.UnitTests;
using AIThread.Service.Workspace;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class ContractImpactTests
{
    private static RepoIntelligenceController Controller(string origin = "http://localhost")
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Headers.Origin = origin;
        return new(null!) { ControllerContext = new ControllerContext { HttpContext = context } };
    }

    private static async Task<string> Git(TempWorkspace project, params string[] args)
    {
        var result = await GitProcess.RunAsync(project.Root, ["-c", "user.name=Impact", "-c", "user.email=impact@example.invalid",
            "-c", "commit.gpgSign=false", .. args], default, localOnly: true);
        Assert.True(result.Ok, result.Error);
        return result.Output.Trim();
    }

    private static async Task<(IRepositoryDiscovery Discovery, Project Consumer)> Setup(OrchestrationHarness h, TempWorkspace state, TempWorkspace client)
    {
        var discovery = new RepositoryDiscovery(h.Service<IDbContextFactory<AIThreadDbContext>>(), h.Service<RepositoryRegistry>(),
            h.Service<LongMemoryStore>(), h.Service<IEventBus>(), NullLogger<RepositoryDiscovery>.Instance, state.Root);
        var consumer = new Project { Name = "Store", ProjectKey = "store", RootPath = client.Root };
        await using var db = await h.CreateDbAsync();
        (await db.Projects.SingleAsync()).ProjectKey = "orders";
        db.Projects.Add(consumer);
        await db.SaveChangesAsync();
        client.Write("checkout.js", "// fetch('/api/orders/0')\nfetch('http://orders/api/orders/42?search=private-value');\napi.post('/api/orders/42');");
        await Git(h.Project, "init", "-q");
        h.Project.Write("Orders.cs", """
            [Route("api/orders")]
            class OrdersController {
                [HttpGet("{id:int}")]
                public object Read(int id) => null;
            }
            """);
        h.Project.Write("Data.cs", "public record OrderDto(string Name);");
        h.Project.Write("Bus.cs", "bus.Publish(\"orders.created\", order);");
        await Git(h.Project, "add", ".");
        await Git(h.Project, "commit", "-qm", "Initial");
        var edge = Assert.Single((await discovery.ReportAsync(consumer.Id, default)).Links);
        await discovery.ChangeAsync(consumer.Id, new("link", consumer.Id, edge.Hint.Name, h.ProjectId, Confirm: true), h.Service<IProjectService>(), default);
        return (discovery, consumer);
    }

    private static async Task<ContractImpact.Report> Analyze(OrchestrationHarness h, IRepositoryDiscovery discovery, Guid id, string? commit = null)
    {
        var action = await Controller().Impact(h.ProjectId, new([id], commit), discovery, h.Service<LongMemoryStore>(), default);
        return Assert.IsType<ContractImpact.Report>(action.Value?.Data);
    }

    [Fact]
    public async Task Working_tree_matches_deleted_route_staged_DTO_and_renamed_topic_without_leaking_sources()
    {
        using var state = new TempWorkspace();
        using var client = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var (discovery, consumer) = await Setup(h, state, client);
        File.Delete(Path.Combine(h.Project.Root, "Orders.cs"));
        h.Project.Write("Data.cs", "public record OrderDto(int Name);");
        await Git(h.Project, "add", "Data.cs");
        h.Project.Write("Bus.cs", "bus.PublishAsync(\"orders.updated\", order);");
        h.Project.Write("new endpoint.ts", "router.get('/api/invoices/:id', show);");
        h.Project.Write(".aithread/project.json", """{"secrets":{"deny":["private/**"]}}""");
        h.Project.Write("private/hidden.cs", "record PrivateDto(int Id);");
        client.Write("bus.ts", "const unrelated: OrderDtoBackup = null;\nsubscribe('orders.created');\nlet item: OrderDto;");
        client.Write("tests/client.test.js", "api.get('/api/invoices/11');");
        client.Write("child/.git", "gitdir: elsewhere");
        client.Write("child/nested.js", "api.get('/api/invoices/11');");
        var result = await Analyze(h, discovery, consumer.Id);
        var target = Assert.Single(result.Repositories);
        Assert.Equal(3, target.Findings.Count);
        Assert.All(target.Findings, f => Assert.Equal("code", f.Status));
        var route = Assert.Single(target.Findings, f => result.Changes[f.Change].Kind == "api");
        Assert.Equal("removed", result.Changes[route.Change].Action);
        Assert.Equal(new ContractImpact.Reference("checkout.js", 2), Assert.Single(route.References));
        var dto = Assert.Single(target.Findings, f => result.Changes[f.Change].Name == "OrderDto");
        Assert.Equal("changed", result.Changes[dto.Change].Action);
        Assert.Equal(3, Assert.Single(dto.References).Line);
        Assert.Contains(target.Findings, f => result.Changes[f.Change].Name == "orders.created");
        Assert.Contains(result.Changes, c => c.Name == "orders.updated" && c.Action == "added");
        Assert.Contains(result.Changes, c => c.Name == "GET /api/invoices/:id");
        var json = JsonSerializer.Serialize(result);
        foreach (var hidden in new[] { "private-value", "PrivateDto", "OrderDtoBackup", "gitdir:", "string Name", h.Project.Root }) Assert.DoesNotContain(hidden, json);
    }

    [Fact]
    public async Task Commit_uses_its_own_parent_and_blobs_not_the_current_checkout_or_an_implementation_change()
    {
        using var state = new TempWorkspace();
        using var client = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var (discovery, consumer) = await Setup(h, state, client);
        var initial = await Analyze(h, discovery, consumer.Id, "HEAD");
        Assert.All(initial.Changes, c => Assert.Equal("added", c.Action));
        Assert.Single(Assert.Single(initial.Repositories).Findings);
        h.Project.Write("Orders.cs", """
            [Route("api/orders")]
            class OrdersController {
                [HttpGet("{id:int}")]
                public object Read(int id) { return id; }
            }
            """);
        h.Project.Write("Data.cs", "public record OrderDto(string Name, int Quantity);");
        await Git(h.Project, "commit", "-qam", "Extend DTO");
        var sha = await Git(h.Project, "rev-parse", "HEAD");
        h.Project.Write("Bus.cs", "bus.Publish(\"orders.cancelled\", order);");
        await Git(h.Project, "commit", "-qam", "Change topic");
        var changed = await Analyze(h, discovery, consumer.Id, sha[..10]);
        Assert.Equal(sha, changed.Commit);
        Assert.Equal("OrderDto", Assert.Single(changed.Changes).Name);
        Assert.Empty((await Analyze(h, discovery, consumer.Id)).Changes);
    }

    [Fact]
    public async Task Verification_requires_a_current_matching_pass_of_the_exact_test_not_a_neighbor_or_an_imported_summary()
    {
        using var state = new TempWorkspace();
        using var client = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var (discovery, consumer) = await Setup(h, state, client);
        File.SetLastWriteTimeUtc(h.Project.Write("Data.cs", "public record OrderDto(int Price);"), DateTime.UtcNow.AddMinutes(-1));
        client.Write("client.ts", "function submit(item: OrderDto) {}");
        const string file = "tests/OrderTests.cs";
        client.Write(file, """
            class OrderTests {
                [Fact] public void Unrelated() { Assert.True(true); }
                [Fact] public void ReadsOrder() {
                    var item = new OrderDto(50);
                    Assert.Equal(50, item.Price);
                }
            }
            """);
        var test = new UnitTestCase { ProjectKey = consumer.ProjectKey, Number = 7, TestFile = file, TargetFiles = "client.ts",
            Framework = "xunit", Selector = "OrderTests.Unrelated", LastResult = UnitTestResult.Passed, LastRunAt = DateTime.UtcNow };
        test.LastInputHash = UnitTestText.InputHash(client.Root, test);
        await using var db = await h.CreateDbAsync();
        db.UnitTestCases.Add(test);
        await db.SaveChangesAsync();
        async Task<ContractImpact.Finding> Hit() => Assert.Single(Assert.Single((await Analyze(h, discovery, consumer.Id)).Repositories).Findings);
        test.Selector = "OrderTests.ReadsOrder";
        await db.SaveChangesAsync();
        Assert.Equal("code", (await Hit()).Status);
        test.Selector = "OrderTests.Unrelated";
        var run = new UnitTestRun { ProjectKey = consumer.ProjectKey, UnitTestCaseId = test.Id, Result = UnitTestResult.Passed };
        db.UnitTestRuns.Add(run);
        await db.SaveChangesAsync();
        Assert.Equal("code", (await Hit()).Status);
        test.Selector = "OrderTests.ReadsOrder";
        await db.SaveChangesAsync();
        var match = await Hit();
        Assert.Equal("verified", match.Status);
        Assert.Equal("UT-0007", match.Test!.Number);
        Assert.Equal(4, match.Test.Line);
        run.Result = UnitTestResult.Failed;
        await db.SaveChangesAsync();
        Assert.Equal("code", (await Hit()).Status);
        run.Result = UnitTestResult.Passed;
        await db.SaveChangesAsync();
        var source = Path.Combine(h.Project.Root, "Data.cs");
        File.SetLastWriteTimeUtc(source, test.LastRunAt!.Value.AddMinutes(1));
        Assert.Equal("code", (await Hit()).Status);
        File.SetLastWriteTimeUtc(source, test.LastRunAt.Value.AddMinutes(-1));
        client.Write("client.ts", "function submit(item: OrderDto) { send(item); }");
        Assert.Equal("code", (await Hit()).Status);
    }

    [Fact]
    public async Task Missing_checkouts_do_not_look_clean_and_revoked_or_unrelated_links_cannot_be_forced()
    {
        using var state = new TempWorkspace();
        using var client = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var (discovery, consumer) = await Setup(h, state, client);
        var controller = Controller();
        Assert.Equal(consumer.Id, Assert.Single((await controller.ImpactChoices(h.ProjectId, discovery, default)).Value!.Data!).Id);
        var store = h.Service<LongMemoryStore>();
        await discovery.ChangeAsync(consumer.Id, new("unlink", consumer.Id, "orders", Confirm: true), h.Service<IProjectService>(), default);
        foreach (var id in new[] { consumer.Id, Guid.NewGuid() })
            Assert.Equal(403, Assert.IsType<ObjectResult>((await controller.Impact(h.ProjectId, new([id]), discovery, store, default)).Result).StatusCode);
        var link = new DiscoveryAction("link", consumer.Id, "orders", h.ProjectId, Confirm: true);
        await discovery.ChangeAsync(consumer.Id, link, h.Service<IProjectService>(), default);
        Directory.Delete(client.Root, true);
        var report = await Analyze(h, discovery, consumer.Id, "HEAD");
        Assert.Equal("unavailable", Assert.Single(report.Repositories).Status);
    }

    [Fact]
    public async Task OpenApi_and_schema_changes_have_line_evidence_without_copying_example_payloads()
    {
        using var state = new TempWorkspace();
        using var client = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var (discovery, consumer) = await Setup(h, state, client);
        h.Project.Write("openapi.json", """
            {"paths": {"/api/orders/{orderId}": {
              "get": {"description":"private example text"}
            }}}
            """);
        h.Project.Write("swagger.yaml", "components:\n  schemas:\n    AddressDto:\n      type: object");
        client.Write("Address.ts", "const address: AddressDto = getAddress();");
        var result = await Analyze(h, discovery, consumer.Id);
        Assert.Contains(result.Changes, c => c.Name == "GET /api/orders/{orderId}" && c.Line == 2);
        Assert.Contains(result.Changes, c => c.Name == "AddressDto" && c.Line == 3);
        Assert.Equal(2, Assert.Single(result.Repositories).Findings.Count);
        Assert.DoesNotContain("private example text", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task Direct_local_grants_do_not_propagate_or_follow_replaced_checkouts()
    {
        using var state = new TempWorkspace();
        using var client = new TempWorkspace();
        using var other = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        var (discovery, consumer) = await Setup(h, state, client);
        await using var db = await h.CreateDbAsync();
        var downstream = new Project { RootPath = other.Root, ProjectKey = "warehouse", Name = "Warehouse" };
        db.Projects.Add(downstream);
        await db.SaveChangesAsync();
        other.Write("sync.js", "fetch('http://store/api/store/status');");
        var edge = Assert.Single((await discovery.ReportAsync(downstream.Id, default)).Links);
        await discovery.ChangeAsync(downstream.Id, new("link", downstream.Id, edge.Hint.Name, consumer.Id, Confirm: true), h.Service<IProjectService>(), default);
        var scope = await discovery.ImpactScopeAsync(h.ProjectId, default);
        Assert.Equal(consumer.Id, Assert.Single(scope!.Linked).Id);
        (await db.Projects.SingleAsync(p => p.Id == consumer.Id)).ProjectKey = "different";
        await db.SaveChangesAsync();
        Assert.Empty((await discovery.ImpactScopeAsync(h.ProjectId, default))!.Linked);
    }

    [Fact]
    public async Task Invalid_revisions_and_cross_origin_requests_are_rejected_before_loading_discovery()
    {
        var id = Guid.NewGuid();
        foreach (var value in new[] { "", "--stat", "HEAD~1", "../other", "abc123", "abcdefg", "1234567\n" })
            Assert.IsType<BadRequestObjectResult>((await Controller().Impact(id, new([], value), null!, null!, default)).Result);
        var foreign = Controller("http://other.example");
        Assert.Equal(403, Assert.IsType<StatusCodeResult>((await foreign.Impact(id, new([]), null!, null!, default)).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>((await foreign.ImpactChoices(id, null!, default)).Result).StatusCode);
    }
}
