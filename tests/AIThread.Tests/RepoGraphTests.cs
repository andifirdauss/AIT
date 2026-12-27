using System.Net;
using AIThread.API.Controllers;
using AIThread.API.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.Tests;

public sealed class RepoGraphTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ait-graph-");
    private readonly Dictionary<Guid, string> projects = [];

    private Guid Project(string directory)
    {
        var id = Guid.NewGuid();
        projects.Add(id, Directory.CreateDirectory(Path.Combine(root.FullName, directory)).FullName);
        return id;
    }

    private void Source(Guid id, string file, string text)
    {
        var path = Path.Combine(projects[id], file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Theory]
    [InlineData("192.0.2.1", "localhost", "http://localhost")]
    [InlineData("127.0.0.1", "remote.example", "http://remote.example")]
    [InlineData("127.0.0.1", "localhost", "http://other.example")]
    public async Task Nonlocal_requests_cannot_list_or_scan_projects(string address, string host, string origin)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Request.Scheme = "http";
        context.Request.Host = new HostString(host);
        context.Request.Headers.Origin = origin;
        var controller = new RepoIntelligenceController(null!) { ControllerContext = new ControllerContext { HttpContext = context } };
        var id = Guid.NewGuid();
        Assert.Equal(403, Assert.IsType<StatusCodeResult>((await controller.Projects(id, default)).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<StatusCodeResult>((await controller.Analyze(id, new([id]), default)).Result).StatusCode);
    }

    [Fact]
    public async Task Missing_duplicate_or_excess_selection_never_defaults_to_scanning_everything()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        var controller = new RepoIntelligenceController(null!) { ControllerContext = new ControllerContext { HttpContext = context } };
        var id = Guid.NewGuid();
        Guid[]?[] invalid = [null, [], [Guid.NewGuid()], [id, id], [id, .. Enumerable.Range(0, 5).Select(_ => Guid.NewGuid())]];
        foreach (var ids in invalid)
            Assert.IsType<BadRequestObjectResult>((await controller.Analyze(id, new(ids), default)).Result);
    }

    [Fact]
    public void Explicit_selection_connects_route_alias_to_injected_service_and_db_without_disclosing_client_data()
    {
        var ui = Project("shop");
        var api = Project("shop/backend");
        var data = Project("data");
        Source(ui, "checkout.ts", "api.get(`/api/orders/${id}?search=private-value`);");
        Source(api, "OrdersController.cs", """
            [Route("api/orders")]
            class OrdersController(IOrderService service) {
                [HttpGet("old/{id}")]
                [HttpGet("{id:int}")]
                public object Read(int id) => service.Load(id);
            }
            """);
        Source(data, "OrderService.cs", "class OrderService(ShopContext store) { public object Load(int id) => store.Orders.Find(id); }");
        Source(data, "Shop.cs", "class ShopContext { public DbSet<Order> Orders { get; set; } }");

        var alone = RepoGraph.Analyze(projects, [ui]);
        Assert.Equal("UI", Assert.Single(alone.Sites).Layer);
        Assert.Empty(alone.Edges);
        var graph = RepoGraph.Analyze(projects, [ui, api, data]);
        var flow = Assert.Single(graph.Flows, p => graph.Sites[p[0]].Layer == "UI");
        Assert.Equal(new[] { "UI", "API", "Service", "DB" }, flow.Select(i => graph.Sites[i].Layer));
        Assert.Equal(new[] { ui, api, data, data }, flow.Select(i => graph.Sites[i].ProjectId));
        Assert.Equal("Orders", graph.Sites[flow[^1]].Symbol);
        Assert.DoesNotContain(graph.Candidates, index => flow.Contains(index));
        Assert.DoesNotContain("private-value", System.Text.Json.JsonSerializer.Serialize(graph));
    }

    [Fact]
    public void Conflicting_routes_do_not_create_false_dependencies_or_unused_warnings()
    {
        var ui = Project("shop");
        var a = Project("first");
        var b = Project("second");
        Source(ui, "orders.js", "fetch('/api/orders');");
        foreach (var id in new[] { a, b })
            Source(id, "Api.cs", "class OrdersController { [HttpGet(\"/api/orders\")] public object List() => null; }");
        var graph = RepoGraph.Analyze(projects, [ui, a, b]);
        Assert.Equal(2, graph.Sites.Count(s => s.Layer == "API"));
        Assert.Empty(graph.Edges);
        Assert.Empty(graph.Candidates);
    }

    [Fact]
    public void Service_http_calls_reach_another_api_and_sql_table_and_cycles_terminate()
    {
        var shop = Project("shop");
        var pricing = Project("pricing");
        Source(shop, "checkout.js", "fetch('/cart?region=local', {\n  method: 'POST'\n});");
        Source(shop, "Cart.cs", """
            class CartController(ICartService cart) {
                [HttpPost("/cart")] public object Submit() => cart.Price();
            }
            class CartService(HttpClient http) {
                public object Price() => http.GetAsync("/rates");
                public object Legacy() => null;
            }
            """);
        Source(pricing, "Pricing.cs", """
            class RatesController(IRateService rates) {
                [HttpGet("/rates")] public object List() => rates.Load();
            }
            class RateService {
                public object Load() => Query();
                object Query() { if (retry) return Load(); return Read("SELECT * FROM [dbo].[Rates]"); }
            }
            """);
        Source(pricing, "schema.sql", "CREATE TABLE dbo.Rates (id int);");
        var graph = RepoGraph.Analyze(projects, [shop, pricing]);
        var flow = Assert.Single(graph.Flows);
        Assert.Equal(new[] { "UI", "API", "Service", "API", "Service", "Service", "DB" }, flow.Select(i => graph.Sites[i].Layer));
        Assert.Equal("CartService.Legacy", graph.Sites[Assert.Single(graph.Candidates)].Symbol);
        Assert.Equal("Rates", graph.Sites[flow[^1]].Symbol);
    }

    [Fact]
    public void Protected_and_nested_sources_are_excluded_and_oversized_files_report_partial_coverage()
    {
        var project = Project("shop");
        Source(project, ".aithread/project.json", """{"secrets":{"deny":["internal/**"]}}""");
        foreach (var file in new[] { "internal/api.cs", "node_modules/a.js", "wwwroot/lib/a.js", "Credentials.cs", "vendor/a.js", "child/api.cs" })
            Source(project, file, "class HiddenService { public void Run() {} } fetch('/hidden');");
        Source(project, "child/.git", "gitdir: elsewhere");
        Source(project, "huge.cs", new string(' ', 262145));
        Source(project, "service.cs", "class PublicService { public void Visible() {} }");
        var report = RepoGraph.Analyze(projects, [project]);
        Assert.Equal("PublicService.Visible", Assert.Single(report.Sites).Symbol);
        Assert.True(Assert.Single(report.Coverage).Partial);
    }

    public void Dispose() => root.Delete(true);
}
