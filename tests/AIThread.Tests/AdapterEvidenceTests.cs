using System.Net;
using System.Text.Json;
using AIThread.API.Controllers;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Orchestration;
using AIThread.UI.Hosting.Agent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace AIThread.Tests;

public sealed class AdapterEvidenceTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("omp", "opencode")]
    [InlineData("opencode", "omp")]
    public void A_thread_requires_the_first_frame_from_the_same_adapter_and_thread(string cli, string other)
    {
        var clock = new Clock();
        using var evidence = new AdapterEvidence(clock);
        using var registry = new ThreadRegistry();
        var api = new AdapterEvidenceController(evidence, registry);
        var thread = Guid.NewGuid();
        var request = Guid.NewGuid();
        var conflicting = Guid.NewGuid();
        registry.BindRequest(request, thread);
        registry.BindRequest(conflicting, Guid.NewGuid());
        Assert.True(api.Report(new(cli)).Value!.Success);
        var loaded = api.Get().Data![cli];
        Assert.Equal(AdapterObservation.Recent, loaded.Loaded);
        Assert.Equal(AdapterObservation.Unknown, loaded.Connected);
        Assert.Null(loaded.LastConnectedAt);
        var key = Guid.Parse(evidence.Issue(cli, thread)!);
        var report = new AdapterReport(cli, ThreadId: thread, RequestId: request, Receipt: key);
        clock.Now += TimeSpan.FromSeconds(1);
        foreach (var invalid in new[]
        {
            report with { Cli = other }, report with { ThreadId = Guid.NewGuid(), RequestId = null },
            report with { RequestId = conflicting }, report with { Receipt = null },
            report with { Receipt = Guid.NewGuid() }, report with { ThreadId = null, RequestId = null }
        })
            Assert.IsType<BadRequestObjectResult>(api.Report(invalid).Result);
        Assert.Equal(loaded, api.Get().Data![cli]);
        Assert.Equal(AdapterRuntimeDto.Unknown, api.Get().Data![other]);
        Assert.True(api.Report(report).Value!.Success);
        var connected = api.Get().Data![cli];
        Assert.Equal(clock.Now, connected.LastConnectedAt);
        Assert.Equal(AdapterObservation.Recent, connected.Connected);
        Assert.Equal("sse", connected.Proof);
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.IsType<BadRequestObjectResult>(api.Report(report).Result);
        Assert.Equal(connected, api.Get().Data![cli]);
        var json = AgentOutput.Serialize(api.Get());
        Assert.DoesNotContain(key.ToString(), json);
        Assert.DoesNotContain(thread.ToString(), json);
        Assert.DoesNotContain(request.ToString(), json);
    }

    [Fact]
    public void A_new_load_does_not_refresh_a_stale_thread_and_a_restart_forgets_both()
    {
        var clock = new Clock();
        using var evidence = new AdapterEvidence(clock);
        using var registry = new ThreadRegistry();
        var api = new AdapterEvidenceController(evidence, registry);
        var thread = Guid.NewGuid();
        var report = new AdapterReport("opencode", ThreadId: thread, Receipt: Guid.Parse(evidence.Issue("opencode", thread)!));
        clock.Now += TimeSpan.FromMinutes(1);
        Assert.IsType<BadRequestObjectResult>(api.Report(report).Result);
        Assert.Equal(AdapterRuntimeDto.Unknown, api.Get().Data!["opencode"]);
        var connectedAt = clock.Now;
        // The proxy mapping is gone, but the adapter just acknowledged a fresh frame.
        Assert.True(api.Report(report with { RequestId = Guid.NewGuid(), Receipt = Guid.Parse(evidence.Issue("opencode", thread)!) }).Value!.Success);
        clock.Now += TimeSpan.FromMinutes(5);
        Assert.Equal(AdapterObservation.Stale, api.Get().Data!["opencode"].Loaded);
        Assert.True(api.Report(new("opencode")).Value!.Success);
        var observed = api.Get().Data!["opencode"];
        Assert.Equal(AdapterObservation.Recent, observed.Loaded);
        Assert.Equal(clock.Now, observed.LastLoadedAt);
        Assert.Equal(AdapterObservation.Stale, observed.Connected);
        Assert.Equal(connectedAt, observed.LastConnectedAt);
        using var restarted = new AdapterEvidence(clock);
        Assert.Equal(AdapterRuntimeDto.Unknown, restarted.Snapshot()["opencode"]);
    }

    [Fact]
    public void A_pid_now_owned_by_a_newer_process_does_not_confirm_a_live_adapter()
    {
        using var evidence = new AdapterEvidence(new Clock());
        var thread = Guid.NewGuid();
        var receipt = Guid.Parse(evidence.Issue("omp", thread)!);
        Assert.True(evidence.Record(new("omp", Environment.ProcessId, thread, receipt)));
        var last = evidence.Snapshot()["omp"];
        Assert.Equal(AdapterObservation.Stale, last.Loaded);
        Assert.Equal(AdapterObservation.Stale, last.Connected);
        Assert.DoesNotContain("pid", AgentOutput.Serialize(last), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("192.0.2.12", "localhost", null)]
    [InlineData("127.0.0.1", "external.example", null)]
    [InlineData("::1", "localhost", "https://external.example")]
    public void Runtime_evidence_rejects_remote_or_foreign_browser_access(string address, string host, string? origin)
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(address);
        http.Request.Scheme = "http";
        http.Request.Host = new HostString(host);
        if (origin is not null) http.Request.Headers.Origin = origin;
        var context = new ResourceExecutingContext(new ActionContext(http, new RouteData(), new()), [], []);
        foreach (var filter in typeof(AdapterEvidenceController).GetCustomAttributes(true).OfType<IResourceFilter>())
            filter.OnResourceExecuting(context);
        Assert.Equal(403, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    [Fact]
    public void Doctor_keeps_installation_independent_from_runtime_and_never_claims_offline_evidence()
    {
        using var language = Lang.Use("en");
        var installed = new AdapterStatus("omp", "current", "Up to date.", "1.0.0", "omp");
        var when = DateTimeOffset.UnixEpoch;
        var recent = new AdapterRuntimeDto(AdapterObservation.Recent, AdapterObservation.Recent, when, when);
        var offline = DoctorCommand.DescribeAdapter(installed, false, recent);
        Assert.Equal("current", offline.State);
        Assert.Equal(AdapterRuntimeDto.Unknown, offline.Runtime);
        Assert.Contains("server", offline.Check);
        var unavailable = DoctorCommand.DescribeAdapter(installed, true, null);
        Assert.Equal(AdapterRuntimeDto.Unknown, unavailable.Runtime);
        Assert.Contains("unavailable", unavailable.Check);
        var loaded = DoctorCommand.DescribeAdapter(installed, true, new(AdapterObservation.Recent, AdapterObservation.Unknown, when, null));
        Assert.Contains("start an AIT thread", loaded.Check);
        using var report = JsonDocument.Parse(AgentOutput.Serialize(loaded));
        var runtime = report.RootElement.GetProperty("runtime");
        Assert.Equal("recent", runtime.GetProperty("loaded").GetString());
        Assert.Equal("unknown", runtime.GetProperty("connected").GetString());
        Assert.False(runtime.TryGetProperty("proof", out _));
        var connected = DoctorCommand.DescribeAdapter(installed, true, recent);
        Assert.Null(connected.Check);
        Assert.Equal("sse", connected.Runtime.Proof);
    }
}
