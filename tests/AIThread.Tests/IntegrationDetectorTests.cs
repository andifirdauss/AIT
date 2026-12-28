using System.Text.Json;
using AIThread.Service.Discovery;

namespace AIThread.Tests;

public sealed class IntegrationDetectorTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private string Root => Path.Combine(folder.FullName, "Sales.Web");

    private void Put(string file, string contents)
    {
        var path = Path.Combine(Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    public void Dispose() => folder.Delete(true);

    [Fact]
    public void ClientAndConfigurationEvidenceUsesPhysicalLinesAndNoEndpointValues()
    {
        Put("appsettings.json", """
            {
              // contoh 中文
              "Stock": { "BaseUrl": "https://undisclosed.example.com/hideMe" },
              "Kios": {
                "BaseUrl": "http://localhost:5040/hideMe"
              }
            }
            """);
        Put("src/Startup.cs", "services.AddHttpClient(\"Stock\");\r\nservices.AddHttpClient<IKiosClient, KiosClient>();");
        Put("src/KiosClient.cs", """
            public class KiosClient(HttpClient http) {
                public Task Save() => http.PostAsJsonAsync(
                    "/api/items?key=hideMe",
                    new ItemRequest());
            }
            """);
        Put("src/ui.js", "// fetch('/api/demo');\naxios.get('https://undisclosed.example.com/api/stock?test=hideMe');");
        var profile = IntegrationDetector.Read(Root, default);
        var client = Assert.Single(profile.Hints, h => h.Name == "Kios");
        Assert.Contains(client.Sites!, s => s is { Path: "appsettings.json", Line: 5, Kind: "config" });
        Assert.DoesNotContain(client.Sites!, s => s.Kind is "internal" or "external");
        Assert.Contains(client.Sites!, s => s is { Path: "src/Startup.cs", Line: 2, Kind: "client" });
        Assert.Contains(client.Sites!, s => s is { Path: "src/KiosClient.cs", Line: 2, Kind: "call", Contract: "POST /api/items" });
        Assert.Contains(client.Sites!, s => s is { Line: 4, Kind: "dto", Contract: "ItemRequest" });
        var stock = Assert.Single(profile.Hints, h => h.Name == "Stock");
        Assert.Contains(stock.Sites!, s => s is { Line: 3, Kind: "external" });
        Assert.Contains(stock.Sites!, s => s is { Path: "src/ui.js", Line: 2, Kind: "external" });
        Assert.Contains(stock.Sites!, s => s is { Path: "src/ui.js", Line: 2, Kind: "call", Contract: "GET /api/stock" });
        var json = JsonSerializer.Serialize(profile);
        Assert.DoesNotContain("hideMe", json);
        Assert.DoesNotContain("undisclosed", json);
        Assert.DoesNotContain("demo", json);
        Assert.DoesNotContain("BaseUrl", json);
    }

    [Fact]
    public void OnlyExplicitLoopbackRedirectSettingsAreInternal()
    {
        Put("appsettings.json", """
            {
              "RedirectUrl": "http://localhost:4123/return",
              "CallbackUrl": "http://orders.local/return",
              "WarehouseBaseUrl": "http://127.0.0.1:1234/"
            }
            """);
        Put("client.js", "fetch('http://localhost/api/items');");
        var hints = IntegrationDetector.Read(Root, default).Hints;
        var redirect = Assert.Single(hints, h => h.Sites!.Any(s => s.Kind == "internal"));
        Assert.Equal("Redirect", redirect.Name);
        Assert.Contains(redirect.Sites!, s => s is { Line: 2, Kind: "internal", Path: "appsettings.json" });
    }
    [Fact]
    public void OnlyHandlersProvideRoutesAndSpecificationsStayDistinct()
    {
        Put("api/OrdersController.cs", """
            [Route("api/orders")]
            public class OrdersController : ControllerBase {
                [HttpPost]
                public Task<OrderResponse> Save(OrderRequest input) => Execute(input);
            }
            """);
        Put("app.js", """
            const docs = "router.post('/demo', callback)";
            /* router.get('/example', callback); */
            app.get('/setting');
            router.get('/api/items', list);
            """);
        Put("openapi.json", "{\n\"paths\": {\"/api/prices\": {\n\"get\": {} } } }");
        var providers = IntegrationDetector.Read(Root, default).Providers!;
        Assert.Contains(providers, s => s is { Path: "api/OrdersController.cs", Line: 4, Kind: "route", Contract: "POST /api/orders" });
        Assert.Contains(providers, s => s is { Line: 4, Kind: "dto", Contract: "OrderRequest" });
        Assert.Contains(providers, s => s is { Line: 4, Kind: "dto", Contract: "OrderResponse" });
        Assert.Contains(providers, s => s is { Path: "app.js", Line: 4, Kind: "route", Contract: "GET /api/items" });
        Assert.Contains(providers, s => s is { Path: "openapi.json", Line: 3, Kind: "spec", Contract: "GET /api/prices" });
        Assert.Equal(2, providers.Count(s => s.Kind == "route"));
    }

    [Fact]
    public void ConfigAndHttpMergeWithoutRetainingCredentialsOrUrlComponents()
    {
        Put(".env", "INVENTORY_API_URL=https://hidden:hideMe@private.example/path\nPAYMENT_API_KEY=hideMe\nAPI_URL=http://shipping-api:8080/hideMe\n");
        Put("appsettings.json", """{"PaymentService":{"BaseUrl":"https://hideMe.example/path"},"ConnectionStrings":{"Db":"hideMe"}}""");
        Put("src/index.ts", """
            axios.post('/api/payment/process?key=hideMe', data);
            fetch(`http://inventory-api:8080/api/items/${itemId}?key=hideMe`, { method: 'DELETE' });
            fetch('https://john:hideMe@bad-api/api/hideMe');
            """);
        Put(".gitmodules", "[submodule \"ops\"]\n url = https://john:hideMe@git.example.org/org/operations.git?sig=hideMe\n");
        var profile = IntegrationDetector.Read(Root, default);
        Assert.Contains(profile.Hints, h => h.Name == "PaymentService" && h.Contracts.Contains("POST /api/payment/process"));
        Assert.Contains(profile.Hints, h => h.Name == "INVENTORY_API" && h.Contracts.Contains("DELETE /api/items/{id}"));
        Assert.Contains(profile.Hints, h => h.Name == "shipping-api");
        Assert.Contains(profile.Hints, h => h.Remote == "https://git.example.org/org/operations.git");
        var json = JsonSerializer.Serialize(profile);
        Assert.DoesNotContain("hideMe", json);
        Assert.DoesNotContain("private.example", json);
        Assert.DoesNotContain(folder.FullName, json);
    }

    [Fact]
    public void ServedContractsAndLocalProjectsAreNotDependencies()
    {
        Put("src/Sales.csproj", """
            <Project><AssemblyName>Shop.Web</AssemblyName>
            <ProjectReference Include="../Local/Local.csproj" />
            <ProjectReference Include="../../Warehouse/Warehouse.csproj" />
            <PackageReference Include="Acme.Billing.Contracts" />
            <PackageReference Include="Microsoft.Extensions.Http" /></Project>
            """);
        Put("src/HomeController.cs", """
            namespace Acme.Store;
            [Route("api/orders")] public class HomeController : ControllerBase {
                [HttpGet] public IActionResult List() => Ok();
            }
            public record OrderResponse(string Reference);
            """);
        Put("src/app.js", "fetch('/api/orders');");
        Put("package.json", """{"name":"shop-web","dependencies":{"@acme/stock-client":"1","axios":"1"}}""");
        var profile = IntegrationDetector.Read(Root, default);
        Assert.Contains("Acme.Store", profile.Names);
        Assert.Contains("Shop.Web", profile.Names);
        Assert.Contains("OrderResponse", profile.Contracts);
        Assert.Contains("GET /api/orders", profile.Contracts);
        Assert.Contains("orders", profile.Modules);
        Assert.Equal(new[] { "Acme.Billing.Contracts", "stock-client", "Warehouse" }, profile.Hints.Select(h => h.Name));
    }

    [Fact]
    public void BundledThemesAndMigrationToolsAreNotIntegrationEvidence()
    {
        Put("Master-Data/WWWROOT/Theme/tools/package.json", """{"name":"@theme/build","dependencies":{"@ckeditor/ckeditor5-build-classic":"1","@theme/demo-client":"1"}}""");
        Put("Master-Data/WWWROOT/Theme/src/js/layout/search.js", "fetch('/demo/search.php');");
        Put("Master-Data/wwwroot/themes/example/openapi.json", """{"paths":{"/demo/orders":{"get":{}}}}""");
        Put("Master-Data/wwwroot/lib/demo.js", "fetch('/demo/library');");
        Put("MasterData.Migrations/appsettings.Development.json", """{"txtGlobalAPI_Url":"https://global.example.test/"}""");
        Put("Master-Data/wwwroot/js/app.js", "fetch('/api/catalog/items');");
        Put("Master-Data/features/theme/app.js", "fetch('/api/branding/theme');");
        Put("Master-Data/appsettings.Development.json", """{"OrdersService":{"BaseUrl":"https://orders.example.test/"}}""");
        var profile = IntegrationDetector.Read(Root, default);
        Assert.Equal(new[] { "branding", "catalog", "OrdersService" }, profile.Hints.Select(h => h.Name));
        Assert.DoesNotContain("build", profile.Names);
        Assert.Empty(profile.Contracts);
        Assert.False(profile.Partial);
    }

    [Fact]
    public void TestProjectDirectoriesDoNotProvideIntegrationEvidence()
    {
        const string testProject = "src/MasterData.TeStS";
        Put($"{testProject}/Client.cs", "namespace MasterData.Tests; record DemoResponse(string Value);");
        Put($"{testProject}/Fixtures/client.js", "fetch('/api/demo/items');");
        Put($"{testProject}/appsettings.json", """{"DemoService":{"BaseUrl":"https://demo.example.test/"}}""");
        Put("src/MasterData.TestsSupport/client.js", "fetch('/api/catalog/items');");

        var profile = IntegrationDetector.Read(Root, default);
        Assert.Equal("catalog", Assert.Single(profile.Hints).Name);
        Assert.DoesNotContain("MasterData.Tests", profile.Names);
        Assert.Empty(profile.Contracts);

        var standalone = IntegrationDetector.Read(Path.Combine(Root, testProject), default);
        Assert.Empty(standalone.Hints);
        Assert.Empty(standalone.Contracts);
        Assert.Empty(standalone.Names);
        Assert.False(standalone.Partial);
    }

    [Fact]
    public void NpmDiscoveryNeedsMoreThanARegistryScope()
    {
        Put("packages-app/package.json", """
            {"name":"@acme/sales-web","dependencies":{
              "@ckeditor/ckeditor5-alignment":"^40.0.0", "@shopify/draggable":"1", "@fortawesome/fontawesome-free":"1",
              "@yaireo/tagify":"1", "@eonasdan/tempus-dominus":"1", "@types/mock-client":"1",
              "@acme/warehouse":"^2.0.0", "@partner/stock-client":"1",
              "billing":"file:../../billing", "local-sdk":"file:../shared"
            }}
            """);
        var profile = IntegrationDetector.Read(Root, default);
        Assert.Equal(new[] { "billing", "stock-client", "warehouse" }, profile.Hints.Select(h => h.Name));
    }

    [Fact]
    public void DeniedNestedAndOversizeFilesAreNotEvidence()
    {
        Put(".aithread/project.json", """{"secrets":{"deny":["private/**",".env"]}}""");
        Put("private/app.ts", "axios.post('/api/hidden');");
        Put(".env", "PAYMENT_API_URL=https://example.org");
        Put("child/.git", "gitdir: anywhere");
        Put("child/index.ts", "fetch('/api/orders');");
        Put("big.js", "fetch('/api/huge');" + new string(' ', 512 * 1024));
        var profile = IntegrationDetector.Read(Root, default);
        Assert.True(profile.Partial);
        Assert.Empty(profile.Hints);
        Assert.Throws<OperationCanceledException>(() => IntegrationDetector.Read(Root, new CancellationToken(true)));
    }

    [Fact]
    public void SchemasClientsAndInfrastructureExposeOnlyDeclaredSignals()
    {
        Put("openapi.yaml", "paths:\n  /api/catalog:\n    get:\n      description: example\ncomponents:\n  schemas:\n    BookDto:\n      type: object");
        Put("billing.proto", "service BillingService { rpc Get (InvoiceRequest) returns (Invoice); }\nmessage InvoiceRequest {} ");
        Put("src/Proxy.cs", """
            var client = factory.CreateClient("Pricing");
            await client.GetFromJsonAsync<QuoteResponse>("/api/quotes");
            producer.ProduceAsync("orders.created", msg);
            """);
        Put("compose.yml", "services:\n  sales-web:\n    depends_on: [shipping, redis]\n  shipping:\n    image: local\n  redis:\n    image: redis");
        Put(".github/workflows/build.yml", "  uses: actions/checkout@v4\n    repository: org/pipelines\n");
        var profile = IntegrationDetector.Read(Root, default);
        Assert.Contains("BookDto", profile.Contracts);
        Assert.Contains("InvoiceRequest", profile.Contracts);
        Assert.Contains(profile.Hints, h => h.Kind == "openapi" && h.Contracts.Contains("GET /api/catalog"));
        Assert.Contains(profile.Hints, h => h.Kind == "grpc" && h.Contracts.Contains("grpc BillingService"));
        Assert.Contains(profile.Hints, h => h.Name == "Pricing" && h.Contracts.Contains("GET /api/quotes") && h.Contracts.Contains("QuoteResponse"));
        Assert.Contains(profile.Hints, h => h.Kind == "topic" && h.Contracts.Contains("topic orders.created"));
        Assert.Equal("shipping", Assert.Single(profile.Hints, h => h.Kind == "compose").Name);
        Assert.Equal("pipelines", Assert.Single(profile.Hints, h => h.Kind == "ci").Name);
    }
}
