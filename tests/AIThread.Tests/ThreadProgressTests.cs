using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIThread.API;
using AIThread.API.Controllers;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using AIThread.Service.Proxy;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AIThread.Tests;

public sealed class ThreadProgressTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Proxy_uses_request_ids_not_the_most_recent_thread_of_the_project(bool header, bool stream)
    {
        await using var h = await OrchestrationHarness.CreateAsync();
        await h.AddNodeAsync(NodeRole.Planner, "planner");
        var registry = h.Service<IThreadRegistry>();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var session in new[] { "first-session", "second-session", "remote-session" })
            h.Router.On(ScriptedAgent.Planner, h.Router.SubmitPlan(new ThreadPlan { Summary = "Answer", Answer = session }));
        var firstResponse = await SendAsync(first, "first-session", true);
        var secondResponse = await SendAsync(second, "second-session", true);
        await SendAsync(other, "remote-session", false);
        await using var db = await h.CreateDbAsync();
        var ids = await db.Threads.ToDictionaryAsync(t => t.SessionId!, t => t.Id);
        Assert.Equal(ids["first-session"], registry.ResolveRequest(first));
        Assert.Equal(ids["second-session"], registry.ResolveRequest(second));
        Assert.Null(registry.ResolveRequest(other));
        Assert.Contains(ThreadAnchor.ShortId(ids["first-session"]), firstResponse);
        Assert.Contains("second-session", secondResponse);
        Assert.DoesNotContain("````text", firstResponse);
        Assert.DoesNotContain(h.Router.Calls, c => c.Messages.ToJsonString().Contains(first.ToString()));
        registry.BindRequest(first, ids["second-session"]);
        Assert.Equal(ids["first-session"], registry.ResolveRequest(first));

        async Task<string> SendAsync(Guid request, string session, bool local)
        {
            var http = new DefaultHttpContext { RequestServices = h.Services };
            http.Connection.RemoteIpAddress = local ? IPAddress.Loopback : IPAddress.Parse("192.0.2.10");
            http.Request.Scheme = "http";
            http.Request.Host = new HostString("127.0.0.1", 5225);
            http.Request.Method = "POST";
            http.Request.Headers[ClaudeRequestInspector.ProjectHeader] = h.Project.Root;
            http.Request.Headers[ClaudeRequestInspector.SessionHeader] = session;
            var body = JsonNode.Parse("""{"model":"AIThread","messages":[{"role":"user","content":"Explain this project"}],"tools":[{"name":"read_file","input_schema":{"type":"object"}}]}""")!.AsObject();
            body["stream"] = stream;
            if (header) http.Request.Headers["X-AIThread-Progress"] = request.ToString();
            else body["metadata"] = new JsonObject { ["aithread_progress"] = request.ToString() };
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(body.ToJsonString()));
            using var output = new MemoryStream();
            http.Request.Body = input;
            http.Response.Body = output;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await ActivatorUtilities.CreateInstance<AgentProxyHandler>(h.Services).HandleAsync(http, new(ClientProtocol.AnthropicMessages), timeout.Token);
            var wire = Encoding.UTF8.GetString(output.ToArray());
            Assert.True(http.Response.StatusCode == 200, wire);
            return wire;
        }
    }

    [Fact]
    public async Task Reconnecting_restores_the_real_stage_clock_and_closed_history_does_not_expose_tool_payloads()
    {
        using var scope = Lang.Use("en");
        await using var h = await OrchestrationHarness.CreateAsync(s => s.StreamProgressToClient = false);
        var thread = new ThreadRun { ProjectId = h.ProjectId, Prompt = "private prompt", SessionId = "test-session" };
        await using (var db = await h.CreateDbAsync())
        {
            db.Threads.Add(thread);
            await db.SaveChangesAsync();
        }
        var registry = h.Service<IThreadRegistry>();
        var threads = h.Service<IThreadService>();
        var bus = h.Service<IEventBus>();
        using var run = registry.Register(thread.Id, default);
        var recorder = new ThreadRecorder(h.Service<IDbContextFactory<AIThread.Data.Context.AIThreadDbContext>>(), bus,
            h.Service<IActivityLogService>(), thread, registry);
        await recorder.UpdateThreadAsync(t => t.Status = ThreadStatus.Planning);
        var first = (await threads.GetProgressAsync(thread.Id))!;
        Assert.Null(first.PlannedTasks);
        Assert.False(first.Enabled);
        Assert.NotNull(first.Activity);
        recorder.Activity("Waiting for the model", "2 files read");
        var active = (await threads.GetProgressAsync(thread.Id))!;
        Assert.Equal(first.Activity.StageStartedAt, active.Activity!.StageStartedAt);
        Assert.Equal("2 files read", active.Activity.Detail);
        Assert.Equal(DateTimeKind.Utc, active.CreatedAt.Kind);
        var at = thread.CreatedAt;
        await using (var db = await h.CreateDbAsync())
        {
            db.ThreadTasks.AddRange(new ThreadTask
            {
                ThreadRunId = thread.Id, TaskKey = "T1", Order = 1, FilePath = "src/A.cs", Instruction = "private instruction",
                StartedAt = at, CompletedAt = at.AddSeconds(3), Status = ThreadTaskStatus.Succeeded, Diff = "private diff"
            }, new ThreadTask
            {
                ThreadRunId = thread.Id, TaskKey = "V1-1", Order = 2, FilePath = "src/A.cs", Status = ThreadTaskStatus.Succeeded,
                StartedAt = at.AddSeconds(4), CompletedAt = at.AddSeconds(6)
            });
            db.ThreadFileSnapshots.Add(new ThreadFileSnapshot { ThreadRunId = thread.Id, FilePath = "src/A.cs", AfterHash = "edited" });
            await db.SaveChangesAsync();
        }
        await recorder.UpdateThreadAsync(t =>
        {
            t.Status = ThreadStatus.Completed;
            t.PlanningMs = 2500;
            t.ExecutionWallMs = 3000;
            t.VerificationMs = 4000;
            t.TotalMs = 7000;
            t.CompletedAt = at.AddSeconds(7);
            t.UnitTestJson = new UnitTestReport
            {
                RestoreWarning = new([3], [7]), Notes = ["private token"], Problems = ["private command"],
                Restored = [new("private number", "private file", "snapshot", "private note")]
            }.ToJson();
            t.VerificationJson = new VerificationReport
            {
                Outcome = VerificationReport.Passed,
                Rounds = [new() { Round = 1, FixTasks = ["V1-1"] }, new() { Round = 2, Build = new() { Status = "passed" } }]
            }.ToJson();
        });
        registry.Complete(thread.Id, run);
        var saved = (await threads.GetDetailAsync(thread.Id))!.Progress!;
        Assert.Equal(1, saved.PlannedTasks);
        Assert.Equal(1, saved.FixRounds);
        Assert.Null(saved.Activity);
        Assert.Contains("1 file changed", saved.Summary);
        Assert.Contains("7s", saved.Summary);
        Assert.Equal(DateTimeKind.Utc, saved.Tasks[0].StartedAt!.Value.Kind);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddApiControllers();
        using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        using var output = new MemoryStream();
        http.Response.Body = output;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var evidence = new AdapterEvidence(TimeProvider.System);
        var controller = new ThreadProgressController(threads, registry, bus, evidence);
        await controller.Stream(thread.Id, stop.Token, "omp").ExecuteAsync(http);
        var wire = Encoding.UTF8.GetString(output.ToArray());
        var eventId = Assert.Single(wire.Split('\n'), line => line.StartsWith("id:"));
        var receipt = Guid.Parse(eventId[3..]);
        Assert.Equal(AdapterObservation.Unknown, evidence.Snapshot()["omp"].Connected);
        var adapters = new AdapterEvidenceController(evidence, registry);
        Assert.True(adapters.Report(new("omp", ThreadId: thread.Id, Receipt: receipt)).Value!.Success);
        Assert.Equal(AdapterObservation.Recent, adapters.Get().Data!["omp"].Connected);
        Assert.DoesNotContain("private", wire);
        Assert.Contains("event: progress", wire);
        Assert.DoesNotContain("restoreWarnings", wire);
        Assert.DoesNotContain("UT-0003", wire);
        var history = (await threads.GetProgressAsync(thread.Id, history: true))!;
        Assert.DoesNotContain("private", JsonSerializer.Serialize(history));
        var warnings = string.Join("\n", history.RestoreWarnings!);
        Assert.Contains("UT-0003", warnings);
        Assert.Contains("UT-0007", warnings);
        Assert.Contains("No usable snapshot or scenario", warnings);
        Assert.Contains("unit test catalog", warnings);
        var frame = Assert.Single(wire.Split('\n'), l => l.StartsWith("data:"));
        using var json = JsonDocument.Parse(frame[5..]);
        Assert.Equal("Completed", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(saved.Summary, json.RootElement.GetProperty("summary").GetString());
    }

    [Fact]
    public void Parallel_tasks_keep_a_common_origin_and_only_started_tasks_take_space()
    {
        var t = DateTime.UtcNow;
        ProgressTaskDto[] tasks = [
            new("T1", "src/pages/Orders/Controller.cs", ThreadTaskStatus.Succeeded, t, t.AddSeconds(4), false),
            new("T2", "src/pages/Claims/Controller.cs", ThreadTaskStatus.Running, t.AddSeconds(2), null, false),
            new("T3", "src/unused.cs", ThreadTaskStatus.Pending, null, null, false)];
        var lines = ThreadProgress.Timeline(tasks, 43, t.AddSeconds(5));
        Assert.Collection(lines, a => Assert.EndsWith("Orders/Controller.cs", a), b => Assert.EndsWith("Claims/Controller.cs", b));
        Assert.InRange(lines[1].IndexOf('─'), lines[0].IndexOf('─') + 1, lines[0].LastIndexOf('─'));
        Assert.True(lines[1].LastIndexOf('─') > lines[0].LastIndexOf('─'));
        foreach (var width in new[] { 1, 10, 30, 40 })
            Assert.All(ThreadProgress.Timeline(tasks, width, t.AddSeconds(5)), line => Assert.InRange(line.Length, 1, width));
    }
}
