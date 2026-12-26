using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Data.Cache;
using AIThread.Data.Context;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Desktop;
using AIThread.Service.Implementations;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.Service.UnitTests;
using AIThread.Service.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public sealed class KnowledgeHubTests
{
    private const string Key = "git:demo/hub";

    private static async Task<OrchestrationHarness> CreateAsync(TempWorkspace state)
    {
        var harness = await OrchestrationHarness.CreateAsync(configureServices: services =>
        {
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
        await using var db = await harness.CreateDbAsync();
        (await db.Projects.SingleAsync()).ProjectKey = Key;
        db.LongMemories.Add(new LongMemory { ProjectKey = Key, Type = MemoryType.Project, Label = "Orders", Description = "Order limit DB_PASSWORD=HideMe123456" });
        db.LongMemories.Add(new LongMemory { ProjectKey = "another", Type = MemoryType.Project, Label = "Orders", Description = "other tenant" });
        await db.SaveChangesAsync();
        return harness;
    }

    [Fact]
    public async Task Hook_and_context_are_project_scoped_and_an_MCP_report_needs_review_before_it_can_be_read()
    {
        using var lang = Lang.Use("en");
        using var state = new TempWorkspace();
        await using var h = await CreateAsync(state);
        var hub = h.Service<IKnowledgeHub>();
        var id = h.ProjectId;
        var empty = JsonSerializer.SerializeToElement(new { });
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ContextAsync(id, null, default));
        var linked = await hub.EnableAsync(id, new HubEnableRequest(Files: false), 5225, default);
        Assert.True(linked.CursorLinked && linked.ClaudeLinked);
        Assert.False(linked.FilesReady || linked.Codex || linked.CodexLinked);
        await Assert.ThrowsAsync<AppValidationException>(() => hub.IdentityAsync(id, "codex", default));
        var setup = await h.Service<ISetupService>().GetStatusAsync("http://localhost:5225");
        Assert.True(setup.IsComplete);
        Assert.Equal(["system", "project"], setup.Steps.Where(x => x.Required).Select(x => x.Id));
        using var notifications = h.Service<IEventBus>().Subscribe(e => e.Type == AppEventTypes.HubNotice);
        await hub.ToolAsync(id, "cursor", "prompt_start", empty, default);
        Assert.True(notifications.Reader.TryRead(out var signal));
        Assert.Equal("prompt", Assert.IsType<HubNoticeDto>(signal.Data).Kind);
        await hub.ObserveAsync(id, ["Order.cs", ".env", "bin/output.cs"], null, default);
        var context = await hub.ToolAsync(id, "claude", "ait_get_context", empty, default);
        Assert.Contains("Order limit", context);
        Assert.DoesNotContain("HideMe123456", context);
        Assert.DoesNotContain("other tenant", context);
        Assert.False(notifications.Reader.TryRead(out _));
        var changed = Assert.Single((await hub.GetAsync(id, default)).Changes);
        Assert.Equal(["Order.cs"], changed.Files);
        var args = JsonSerializer.SerializeToElement(new { module = "Orders", summary = "No reversal after settlement", files = new[] { "Order.cs" }, tests = "all green" });
        await hub.ToolAsync(id, "claude", "ait_report_change", args, default);
        var report = Assert.Single((await hub.GetAsync(id, default)).Reports);
        Assert.Equal(changed.Id, report.ChangeId);
        Assert.False(report.TestVerified || report.CodeVerified);
        Assert.DoesNotContain(report.Summary, await hub.ContextAsync(id, null, default));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ToolAsync(id, "cursor", "approve", empty, default));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ToolAsync(id, "claude", "prompt_start", empty, default));
        await Task.WhenAll(hub.ReviewAsync(id, report.Id, true, default), hub.ReviewAsync(id, report.Id, true, default));
        Assert.Contains(report.Summary, await hub.ContextAsync(id, null, default));
        Assert.Single((await h.Service<IMemoryService>().QueryAsync(new MemoryQuery(MemoryLevel.Short, MemoryType.Project, id, null))).Items);
        await hub.DisableAsync(id, default);
        Assert.Empty(await hub.TargetsAsync(default));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.IdentityAsync(id, "cursor", default));
        Assert.Empty(h.Router.Calls);
    }

    [Fact]
    public async Task Preview_test_and_disable_require_explicit_safe_actions()
    {
        using var state = new TempWorkspace();
        await using var h = await CreateAsync(state);
        var hub = h.Service<IKnowledgeHub>();
        var id = h.ProjectId;
        var options = new HubEnableRequest(Cursor: true, Claude: false, Files: true);
        var preview = await hub.PreviewAsync(id, options, default);
        Assert.Contains(".aithread/context/CONTEXT.md", preview.Files);
        Assert.Contains(".cursor/mcp.json", preview.Settings);
        Assert.False(preview.BackupAvailable);
        var test = await hub.TestAsync(id, options, default);
        Assert.False(test.Success);
        await hub.EnableAsync(id, options, 5225, default);
        await Assert.ThrowsAsync<AppValidationException>(() => hub.DisableAsync(id, default, false));
        Assert.True((await hub.GetAsync(id, default)).Enabled);
        var disabled = await hub.DisableAsync(id, default, true);
        Assert.False(disabled.Enabled);
    }

    [Fact]
    public async Task Codex_opt_in_keeps_config_local_and_revokes_access_on_unlink_or_conflict()
    {
        using var state = new TempWorkspace();
        await using var h = await CreateAsync(state);
        var hub = h.Service<IKnowledgeHub>();
        var id = h.ProjectId;
        var config = Path.Combine(h.Project.Root, ".codex", "config.toml");
        var options = new HubEnableRequest(false, false, false, Codex: true);
        var empty = JsonSerializer.SerializeToElement(new { });
        Assert.True((await GitProcess.RunAsync(h.Project.Root, ["init", "-q"], default)).Ok);
        var linked = await hub.EnableAsync(id, options, 5225, default);
        Assert.True(linked.Codex && linked.CodexLinked);
        Assert.False(linked.CursorLinked || linked.ClaudeLinked || linked.FilesReady);
        Assert.True((await GitProcess.RunAsync(h.Project.Root, ["check-ignore", ".codex/config.toml"], default)).Ok);
        Assert.Contains("Order limit", await hub.ToolAsync(id, "codex", "ait_get_context", empty, default));
        Assert.Contains("Codex Desktop", (await hub.GetAsync(id, default)).LastActivity);
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ToolAsync(id, "codex", "prompt_start", empty, default));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.IdentityAsync(id, "claude", default));
        var args = JsonSerializer.SerializeToElement(new { module = "Orders", summary = "Limit orders" });
        await hub.ToolAsync(id, "codex", "ait_report_change", args, default);
        Assert.Equal("codex", Assert.Single((await hub.GetAsync(id, default)).Reports).Source);
        var originalConfig = File.ReadAllText(config);
        File.WriteAllText(config, originalConfig.Replace("5225", "5100"));
        Assert.False((await hub.GetAsync(id, default)).CodexLinked);
        await Assert.ThrowsAsync<AppValidationException>(() => hub.IdentityAsync(id, "codex", default));
        File.WriteAllText(config, originalConfig);
        Assert.True((await hub.GetAsync(id, default)).CodexLinked);
        var disabled = await hub.DisableAsync(id, default);
        Assert.False(disabled.CodexLinked);
        Assert.False(File.Exists(config));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.IdentityAsync(id, "codex", default));
        const string original = "model = 'custom'";
        File.WriteAllText(config, original);
        Assert.True((await GitProcess.RunAsync(h.Project.Root, ["add", "-f", ".codex/config.toml"], default)).Ok);
        var blocked = await hub.EnableAsync(id, options, 5225, default);
        Assert.True(blocked.Codex);
        Assert.False(blocked.CodexLinked);
        Assert.Equal(original, File.ReadAllText(config));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ToolAsync(id, "codex", "ait_get_context", empty, default));
    }

    [Fact]
    public async Task Git_ignored_file_bridge_queues_inbox_and_approved_business_rules_without_a_model()
    {
        using var state = new TempWorkspace();
        await using var h = await CreateAsync(state);
        var hub = h.Service<IKnowledgeHub>();
        var id = h.ProjectId;
        var root = h.Project.Root;
        var init = await GitProcess.RunAsync(root, ["init", "-q"], default);
        Assert.True(init.Ok, init.Error);
        var linked = await hub.EnableAsync(id, new HubEnableRequest(false, false, true, false), 5225, default);
        Assert.True(linked.FilesReady);
        var context = Path.Combine(root, ".aithread/context/CONTEXT.md");
        Assert.Contains("Order limit", File.ReadAllText(context));
        Assert.DoesNotContain("HideMe123456", File.ReadAllText(context));
        var valid = h.Project.Write(".aithread/inbox/ok.json", """{"module":"Sales","summary":"Limit orders by customer","business":true}""");
        var invalid = h.Project.Write(".aithread/inbox/bad.json", """{"module":"Sales","summary":"Unauthorised file","files":["../Secret.cs"]}""");
        var status = await GitProcess.RunAsync(root, ["status", "--porcelain"], default);
        Assert.True(status.Ok);
        Assert.DoesNotContain(".aithread", status.Output);
        await hub.RefreshAsync(id, default);
        Assert.False(File.Exists(valid));
        Assert.True(File.Exists(invalid));
        var blocked = await hub.GetAsync(id, default);
        Assert.True(blocked.Files);
        Assert.False(blocked.FilesReady);
        var proposal = Assert.Single(blocked.Reports);
        File.Delete(invalid);
        await hub.RefreshAsync(id, default);
        Assert.True((await hub.GetAsync(id, default)).FilesReady);
        var wiki = h.Service<IBusinessMemoryService>();
        Assert.Empty(await wiki.GetPagesAsync(id));
        await hub.ReviewAsync(id, proposal.Id, true, default);
        Assert.Equal(proposal.Summary, Assert.Single(await wiki.GetPagesAsync(id)).Summary);
        Assert.Contains(proposal.Summary, File.ReadAllText(context));
        File.WriteAllText(context, "my edits");
        Assert.False((await hub.GetAsync(id, default)).FilesReady);
        await hub.RefreshAsync(id, default);
        Assert.False((await hub.GetAsync(id, default)).FilesReady);
        Assert.Equal("my edits", File.ReadAllText(context));
        await hub.DisableAsync(id, default);
        Assert.Equal("my edits", File.ReadAllText(context));
        Assert.False(File.Exists(Path.Combine(root, ".aithread/context/report.schema.json")));
        Assert.Empty(h.Router.Calls);
    }

    [Fact]
    public async Task Evidence_must_match_local_files_the_actual_commit_and_current_test_inputs()
    {
        using var state = new TempWorkspace();
        await using var h = await CreateAsync(state);
        var hub = h.Service<IKnowledgeHub>();
        var id = h.ProjectId;
        h.Project.Write("Order.cs", "class Order {}");
        h.Project.Write("Test.cs", "class Test {}");
        h.Project.Write(".aithread/project.json", """{"secrets":{"deny":["private.cs"]}}""");
        async Task<string> Git(params string[] args)
        {
            var result = await GitProcess.RunAsync(h.Project.Root, args, default);
            Assert.True(result.Ok, result.Error);
            return result.Output.Trim();
        }
        await Git("init", "-q");
        await Git("add", "Order.cs", "Test.cs");
        await Git("-c", "user.email=qa@example.invalid", "-c", "user.name=QA", "-c", "commit.gpgsign=false", "commit", "-m", "Initial");
        var sha = await Git("rev-parse", "HEAD");
        await using (var db = await h.Service<LongMemoryStore>().CreateUnitTestsAsync())
        {
            var test = new UnitTestCase { Number = 1, ProjectKey = Key, TestFile = "Test.cs", TargetFiles = "Order.cs", LastResult = UnitTestResult.Passed, LastRunAt = DateTime.UtcNow };
            test.LastInputHash = UnitTestText.InputHash(h.Project.Root, test);
            db.UnitTestCases.Add(test);
            await db.SaveChangesAsync();
        }
        await hub.EnableAsync(id, new HubEnableRequest(false, false, false), 5225, default);
        var request = new HubReportRequest("Orders", "Verify commit", ["Order.cs"], Tests: "UT-0001", Commit: sha);
        var proposal = await hub.ProposeAsync(id, request, default);
        Assert.True(proposal.CodeVerified && proposal.Committed && proposal.TestVerified);
        h.Project.Write("Order.cs", "class Order { public int Total; }");
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ReviewAsync(id, proposal.Id, true, default));
        var reviewed = await hub.ReviewAsync(id, proposal.Id, false, default);
        Assert.Equal("Rejected", Assert.Single(reviewed.Reports).Status);
        Assert.DoesNotContain("Verify commit", await hub.ContextAsync(id, null, default));
        await Assert.ThrowsAsync<AppValidationException>(() => hub.ProposeAsync(id, request with { Files = ["private.cs"] }, default));
        var local = await hub.ProposeAsync(id, request with { Commit = null, Summary = "Changed amount" }, default);
        Assert.True(local.CodeVerified);
        Assert.False(local.TestVerified || local.Committed);
    }
}
