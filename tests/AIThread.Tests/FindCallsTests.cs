using System.Text.Json.Nodes;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Options;
using AIThread.Data.Messaging;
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

        using var activity = harness.Service<IEventBus>().Subscribe(e => e.Type == AppEventTypes.Log);
        var (thread, _) = await harness.RunAsync("Please find all callers of Save in this project.");

        var calls = router.CallsTo(ScriptedAgent.Planner);
        var result = LastToolOutput(calls[1]);
        Assert.StartsWith("C# semantic binding unavailable", result);
        Assert.Contains("Syntax candidates", result);
        Assert.Equal(["  src/Use.cs:5", "  web/use.js:6", "  web/use.js:7", "  web/use.js:8", "  web/use.ts:2"], ResultLines(result));
        Assert.Equal(["  web/use.ts:2"], ResultLines(LastToolOutput(calls[2])));
        Assert.StartsWith("Error:", LastToolOutput(calls[3]));

        var timings = TimingMessages(activity, thread.ThreadId);
        Assert.Collection(timings,
            log =>
            {
                Assert.Contains("binding unavailable, used non-semantic search", log);
                Assert.Contains("Roslyn queue –", log);
                Assert.Contains("solution load – (0 attempts, 0 switches)", log);
                Assert.Matches(@"non-semantic search \d+\.\d ms$", log);
            },
            log =>
            {
                Assert.Contains("· non-semantic search ·", log);
                Assert.Matches(@"non-semantic search \d+\.\d ms$", log);
            },
            log =>
            {
                Assert.Contains("· rejected ·", log);
                Assert.EndsWith("non-semantic search –", log);
            });
        Assert.All(timings, log =>
        {
            Assert.DoesNotContain("Save", log);
            Assert.DoesNotContain("web/use.ts", log);
        });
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
        router.On(ScriptedAgent.Planner, router.Tool(PlannerTools.FindReferences, new { name = "Save", declarationPath = "Lib/Store.cs", line = 3, column = 17 }));
        router.On(ScriptedAgent.Planner, router.SubmitPlan(new ThreadPlan { Summary = "Inspection only.", Answer = "Done." }));
        using var activity = harness.Service<IEventBus>().Subscribe(e => e.Type == AppEventTypes.Log);
        var (thread, _) = await harness.RunAsync("Please find the callers of Store.Save(int) in this project.");

        var result = LastToolOutput(router.CallsTo(ScriptedAgent.Planner)[1]);
        Assert.StartsWith("Semantic call sites", result);
        Assert.Equal(["  App/Use.cs:4", "  App/Use.cs:9"], ResultLines(result));

        var timings = TimingMessages(activity, thread.ThreadId);
        Assert.Collection(timings,
            cold =>
            {
                Assert.StartsWith("find_calls · code lookup · semantic", cold);
                Assert.Matches(@"Roslyn queue \d+\.\d ms", cold);
                Assert.Matches(@"solution load \d+\.\d ms \(1 attempts, 0 switches\)", cold);
                Assert.Contains("snapshot refresh – (0 cache hits)", cold);
                Assert.Matches(@"symbol search \d+\.\d ms", cold);
                Assert.EndsWith("non-semantic search –", cold);
            },
            warm =>
            {
                Assert.StartsWith("find_references · code lookup · semantic", warm);
                Assert.Contains("solution load – (0 attempts, 0 switches)", warm);
                Assert.Matches(@"snapshot refresh \d+\.\d ms \(1 cache hits\)", warm);
                Assert.Matches(@"symbol search \d+\.\d ms", warm);
                Assert.EndsWith("non-semantic search –", warm);
            });
    }

    private static List<string> TimingMessages(IEventSubscription activity, Guid threadId)
    {
        var messages = new List<string>();
        while (activity.Reader.TryRead(out var evt))
            if (evt.Data is ActivityLogDto { Level: ActivityLevel.Info, Category: "thread" } log
                && evt.ThreadId == threadId && log.Message.Contains(" · code lookup · ", StringComparison.Ordinal))
                messages.Add(log.Message);
        return messages;
    }

    private static string LastToolOutput(RouterCall call) => call.Messages.OfType<JsonObject>()
        .Last(message => message["role"]?.GetValue<string>() == "tool")["content"]!.GetValue<string>();

    private static IEnumerable<string> ResultLines(string text) => text.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal));
}
