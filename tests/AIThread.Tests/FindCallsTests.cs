using System.Text.Json.Nodes;
using AIThread.Common.Options;
using AIThread.Service.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public class FindCallsTests
{
    [Fact]
    public async Task Planner_gets_live_syntax_candidates_not_declarations_strings_or_references()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await harness.AddStandardNodesAsync();
        harness.Project.Write("src/Service.cs", "class Service { public void Save<T>() {} }");
        harness.Project.Write("src/Use.cs", """
            class Use {
                void Run(Service service) {
                    var label = nameof(Service.Save);
                    System.Action action = service.Save<int>;
                    service?.Save<int>();
                }
            }
            """);
        harness.Project.Write("web/use.js", """
            function Save() {}
            const ref = Save;
            const text = 'Save()';
            // Save();
            service
              .Save();
            service?.Save?.();
            const glyph = '🧪'; service['Save']();
            """);
        harness.Project.Write("web/use.ts", """
            declare const service: { Save<T>(): void };
            service.Save<number>();
            """);
        harness.Project.Write("node_modules/vendor.js", "Save();");
        harness.Project.Write(".aithread/project.json", """{"secrets":{"deny":["private/**"]}}""");
        harness.Project.Write("private/Protected.js", "Save();");
        using var external = new TempWorkspace();
        var outside = external.Write("Outside.cs", "class Outside { void Run() { Save(); } }");

        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.FindCalls, new { name = "Service.Save", declarationPath = "src/Service.cs", line = 1, column = 29 }));
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.FindCalls, new { name = "Save", path = "web/use.ts" }));
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.FindCalls, new { name = "Save", path = outside }));
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Inspection only.", Answer = "Done." }));

        await harness.RunAsync("Find callers of Save.");

        var calls = router.CallsTo(ScriptedAgent.Planner);
        var result = LastToolOutput(calls[1]);
        Assert.StartsWith("C# semantic binding unavailable", result);
        Assert.Contains("Syntax candidates", result);
        Assert.Equal(["  src/Use.cs:5", "  web/use.js:6", "  web/use.js:7", "  web/use.js:8", "  web/use.ts:2"], ResultLines(result));
        Assert.Equal(["  web/use.ts:2"], ResultLines(LastToolOutput(calls[2])));
        Assert.StartsWith("Error:", LastToolOutput(calls[3]));
    }

    [Fact]
    public async Task Trusted_solution_binds_cross_project_calls_to_the_exact_overload()
    {
        string? solution = null;
        await using var harness = await OrchestrationHarness.CreateAsync(configureServices: services =>
            services.Configure<AIThreadOptions>(options => options.WorkspaceSearch.TrustedReferenceSolutions = [solution!]));
        await harness.AddStandardNodesAsync();
        solution = harness.Project.Write("Fixture.slnx", """
            <Solution>
              <Project Path="Lib/Lib.csproj" />
              <Project Path="App/App.csproj" />
            </Solution>
            """);
        harness.Project.Write("Lib/Lib.csproj", """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>
            """);
        harness.Project.Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup>
            </Project>
            """);
        harness.Project.Write("Lib/Store.cs", """
            namespace Lib;
            public class Store {
                public void Save(int value) { }
                public void Save(string value) { }
            }
            """);
        harness.Project.Write("App/Use.cs", """
            using Alias = Lib.Store;
            class Use {
                void Run(Alias store) {
                    store.Save(1);
                    store.Save("other overload");
                    new Other().Save(1);
                    System.Action<int> callback = store.Save;
                    var name = nameof(Alias.Save);
                    store?.Save(2);
                }
            }
            class Other { public void Save(int value) { } }
            """);

        var router = harness.Router;
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.FindCalls, new { name = "Save", declarationPath = "Lib/Store.cs", line = 3, column = 17 }));
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Inspection only.", Answer = "Done." }));
        await harness.RunAsync("Find callers of Store.Save(int).");

        var result = LastToolOutput(router.CallsTo(ScriptedAgent.Planner)[1]);
        Assert.StartsWith("Semantic call sites", result);
        Assert.Equal(["  App/Use.cs:4", "  App/Use.cs:9"], ResultLines(result));
    }

    private static string LastToolOutput(RouterCall call) => call.Messages.OfType<JsonObject>()
        .Last(message => message["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();

    private static IEnumerable<string> ResultLines(string text) => text.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal));
}
