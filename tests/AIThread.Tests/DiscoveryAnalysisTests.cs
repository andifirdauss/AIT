using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Discovery;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class DiscoveryAnalysisTests
{
    private sealed class Observer : IIntegrationAdvisor
    {
        public List<(string Hint, string? Note)> Calls { get; } = [];
        public Task<IntegrationAdvice> AnalyzeAsync(DiscoveryInput input, string? note, CancellationToken ct)
        {
            Calls.Add((input.Hint.Name, note));
            var candidate = input.Candidates.SingleOrDefault();
            var high = candidate?.ProjectId is Guid id && IntegrationConfidence.CanConfirm(input, id);
            var proof = input.Hint.Sites!.Select(s => new DiscoveryEvidence(input.SourceId, s.Path, s.Line, s.Kind, s.Contract)).ToArray();
            return Task.FromResult(new IntegrationAdvice(high ? "link" : "review", high ? "high" : "low",
                candidate?.ProjectId, "Bukti", "Evidence", proof, input.Fingerprint, "tools"));
        }
    }

    [Fact]
    public async Task Opt_in_schedules_only_changed_edges_and_stale_batches_never_grant_access()
    {
        using var data = new TempWorkspace();
        using var provider = new TempWorkspace();
        await using var h = await OrchestrationHarness.CreateAsync();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = stop.Token;
        var source = h.ProjectId;
        var target = new Project { Name = "Payment.API", ProjectKey = "payment", RootPath = provider.Root };
        await using (var db = await h.CreateDbAsync())
        {
            (await db.Projects.SingleAsync(ct)).ProjectKey = "shop";
            db.Projects.Add(target);
            await db.SaveChangesAsync(ct);
        }
        const string route = "app.MapGet(\"/api/payment/process\", () => 42);";
        provider.Write("Api.cs", route);
        h.Project.Write("cart.js", "// cart\nfetch('http://payment/api/payment/process?key=secret-value');");
        h.Project.Write("pending.js", "fetch('http://stock/api/stock/list');");
        var observer = new Observer();
        var bus = h.Service<IEventBus>();
        var projects = h.Service<IProjectService>();
        RepositoryDiscovery Open() => new(h.Service<IDbContextFactory<AIThreadDbContext>>(), h.Service<RepositoryRegistry>(),
            h.Service<LongMemoryStore>(), bus, NullLogger<RepositoryDiscovery>.Instance, data.Root, advisor: observer);
        var discovery = Open();
        using var done = bus.Subscribe(evt => evt.Type == AppEventTypes.ProjectChanged);
        async Task<DiscoveryReport> Finish()
        {
            DiscoveryReport report;
            do
            {
                await done.Reader.ReadAsync(ct);
                report = await discovery.ReportAsync(source, ct);
            } while (report.Analyzing);
            Assert.Null(report.AnalysisError);
            return report;
        }
        var worker = discovery.RunAsync(ct);
        try
        {
            await discovery.ReportAsync(target.Id, ct);
            var initial = await discovery.ReportAsync(source, ct);
            Assert.False(initial.Preferences!.Enabled);
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.AnalyzeAsync(source, new(), ct));
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.ConfigureAsync(source, new(true), ct));
            Assert.Empty(observer.Calls);
            Assert.True((await discovery.ConfigureAsync(source, new(true, Confirm: true), ct)).Analyzing);
            var report = await Finish();
            Assert.Equal(2, observer.Calls.Count);
            var payment = Assert.Single(report.Links, l => l.Hint.Name == "payment");
            var advice = payment.Advice!;
            Assert.Equal("high", advice.Confidence);
            Assert.Equal(target.Id, advice.TargetId);
            Assert.Equal("pending", payment.Status);
            var excerpt = await discovery.EvidenceAsync(source, source, "payment", advice.Fingerprint, 0, ct);
            Assert.Equal(2, excerpt.Line);
            Assert.DoesNotContain("secret-value", Assert.Single(excerpt.Lines));
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.EvidenceAsync(source, source, "payment", advice.Fingerprint, 99, ct));
            var stock = Assert.Single(report.Links, l => l.Hint.Name == "stock");
            var reject = new DiscoveryAction("reject", source, "stock", Confirm: true, Fingerprint: stock.Advice!.Fingerprint);
            await discovery.ChangeAsync(source, reject, projects, ct);
            var reloaded = await Open().ReportAsync(source, ct);
            Assert.True(Assert.Single(reloaded.Links, l => l.Hint.Name == "stock").Rejected);
            h.Project.Write("cart.js", "// moved\n// cart\nfetch('http://payment/api/payment/process');");
            await discovery.ChangeAsync(source, new("scan", source, ""), projects, ct);
            var changed = await Finish();
            Assert.Equal(3, observer.Calls.Count);
            Assert.Equal("payment", observer.Calls.Last().Hint);
            var old = new DiscoverySelection(source, "payment", target.Id, advice.Fingerprint);
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.ConfirmAsync(source, new([old], true), projects, ct));
            var fresh = old with { Fingerprint = changed.Links.Single(l => l.Hint.Name == "payment").Advice!.Fingerprint };
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.ConfirmAsync(source, new([fresh], false), projects, ct));
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.ConfirmAsync(source, new([fresh, old], true), projects, ct));
            await discovery.AnalyzeAsync(source, new(source, "stock", "review stock service"), ct);
            await Finish();
            Assert.Equal(("stock", "review stock service"), observer.Calls.Last());
            Assert.DoesNotContain("review stock service", await File.ReadAllTextAsync(Path.Combine(data.Root, "links.json"), ct));
            provider.Write("Api.cs", "// removed");
            await Assert.ThrowsAsync<AppValidationException>(() => discovery.ConfirmAsync(source, new([fresh], true), projects, ct));
            Assert.Empty((await discovery.ImpactScopeAsync(source, ct))!.Linked);
            provider.Write("Api.cs", route);
            var linked = await discovery.ConfirmAsync(source, new([fresh], true), projects, ct);
            var row = Assert.Single(linked.Links, x => x.Hint.Name == "payment");
            Assert.Equal("linked", row.Status);
            Assert.False(row.ShareContext);
            Assert.False(row.Shared);
            Assert.Empty(await discovery.ContextAsync(source, "shop", "payment", h.Memory, ct));
            var disabled = await discovery.ConfigureAsync(source, new(false), ct);
            Assert.False(disabled.Analyzing);
            Assert.All(disabled.Links, x => Assert.Null(x.Advice));
            Assert.Equal(target.Id, Assert.Single((await Open().ReportAsync(source, ct)).Links, x => x.Status == "linked").TargetId);
        }
        finally
        {
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
        }
    }
}
