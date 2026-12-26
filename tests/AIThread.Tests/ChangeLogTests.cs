using System.Text.Json.Nodes;
using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Memory;
using AIThread.Data.Cache;
using AIThread.Data.Memory;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using AIThread.Service.Memory;
using AIThread.Service.Models;
using AIThread.Service.Orchestration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace AIThread.Tests;

public class ChangeLogTests
{
    [Fact]
    public void Entry_is_rendered_with_the_changed_files_and_the_models_notes()
    {
        var entry = ChangeLog.ParseEntry(JsonNode.Parse("""
            {"title": "Tambah kolom Deskripsi", "feature": "User bisa mengisi deskripsi.",
             "files": [{"path": "./Views\\User\\Index.cshtml", "change": "input `#txtDescription`"}, {"path": "src/Unrelated.cs", "change": "x"}],
             "validation": ["- `Description` maks 500 karakter"], "flow": ["1. `user.js` kirim `description`", "2. `UserService.Save` validasi"],
             "notes": []}
            """)!.AsObject())!;
        var changed = new List<ChangeLogFile>
        {
            new("Views/User/Index.cshtml", ChangeLog.Modified, null),
            new("Migrations/AddDescription.cs", ChangeLog.Created, null)
        };

        var text = ChangeLog.Render(entry with { Files = ChangeLog.MergeFiles(changed, entry.Files) });

        Assert.Equal("""
            ### Tambah kolom Deskripsi
            **Fitur:** User bisa mengisi deskripsi.

            **File berubah:**
            - `Views/User/Index.cshtml` (ubah) — input `#txtDescription`
            - `Migrations/AddDescription.cs` (baru)

            **Validasi:**
            - `Description` maks 500 karakter

            **Flow:**
            1. `user.js` kirim `description`
            2. `UserService.Save` validasi
            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Headings_follow_the_language_the_entry_is_written_in()
    {
        var entry = new ChangeLogEntry("Add a Description column", "Users can fill in a description.",
            [new ChangeLogFile("Views/User/Index.cshtml", ChangeLog.Modified, null), new ChangeLogFile("Old.cs", ChangeLog.Deleted, null)],
            ["`Description` max 500 characters"], [], ["Run the migration."]);

        Assert.Equal("""
            ### Add a Description column
            **Feature:** Users can fill in a description.

            **Changed files:**
            - `Views/User/Index.cshtml` (modified)
            - `Old.cs` (deleted)

            **Validation:**
            - `Description` max 500 characters

            **Notes:**
            - Run the migration.
            """.ReplaceLineEndings("\n"), ChangeLog.Render(entry, english: true));
        Assert.StartsWith("### User — current state\n\n**Features:**\n- Login",
            ChangeLog.Render("User", new ChangeLogState(["Login"], [], [], [], []), english: true));
    }

    [Fact]
    public void Entry_without_a_title_is_dropped()
    {
        Assert.Null(ChangeLog.ParseEntry(JsonNode.Parse("""{"title": " ", "files": []}""")!.AsObject()));
    }

    [Fact]
    public async Task A_login_failure_postpones_the_remaining_modules_without_discarding_their_changes()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await SetKeyAsync(harness, "k");
        await harness.AddNodeAsync(NodeRole.ToolsNode, "catalog");
        var first = await AddAsync(harness, "Order", MemoryKind.Change, "Tambah pesanan", DateTime.UtcNow.AddHours(-1));
        var second = await AddAsync(harness, "User", MemoryKind.Change, "Tambah pengguna", DateTime.UtcNow);
        harness.Router.On(ScriptedAgent.ModuleSummary, _ => throw new NineRouterException("login needed", 503) { IsProviderLoginRequired = true });
        var writer = harness.Service<IModuleSummaryWriter>();
        Assert.Equal(0, await writer.RunAsync(default));
        Assert.Single(harness.Router.CallsTo(ScriptedAgent.ModuleSummary));
        Assert.NotNull(await FindAsync(harness, first));
        Assert.NotNull(await FindAsync(harness, second));
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":["Kelola data pesanan"]}"""))
            .On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":["Kelola data pengguna"]}"""));
        Assert.Equal(2, await writer.RunAsync(default));
    }

    [Fact]
    public async Task Change_entries_and_older_facts_are_folded_into_the_module_summary()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await SetKeyAsync(harness, "k");
        await harness.AddNodeAsync(NodeRole.ToolsNode, "tools-model");
        using var backup = new TempWorkspace();
        MemoryRelabeler.BackupDirectory = backup.Root;
        var t0 = DateTime.UtcNow.AddHours(-2);
        await AddAsync(harness, "User", MemoryKind.Change, "### Tambah deskripsi", t0);
        await AddAsync(harness, "Order", MemoryKind.Change, "### Order lain", t0, extraModules: "User");
        var fact = await AddAsync(harness, "User", MemoryKind.Rule, "Aturan: `Email` wajib unik.", t0.AddMinutes(-5));
        var writer = harness.Service<IModuleSummaryWriter>();
        harness.Router.On(ScriptedAgent.ModuleSummary, call =>
        {
            Assert.Contains("# Module\nUser\n", call.LastUser);
            Assert.Contains("# Current state\n(none)", call.LastUser);
            Assert.Contains("### Tambah deskripsi", call.LastUser);
            Assert.Contains("### Order lain", call.LastUser);
            Assert.Contains("- [Rule] Aturan: `Email` wajib unik.", call.LastUser);
            return ScriptedRouter.Text("""
                {"features": ["Kelola user"], "files": [{"path": "Services/UserService.cs", "role": "validasi & simpan"}],
                 "validation": ["`Email` wajib unik", "`Description` maks 500"], "flow": [], "notes": [], "keywords": ["user", "pengguna"]}
                """);
        });
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features": ["Kelola order"], "keywords": ["order"]}"""));

        var before = await writer.GetStatusAsync(default);
        Assert.Equal((false, 1, 1, 0, true), (before.Running, before.PendingFacts, before.PendingModules, before.Summaries, before.AiAvailable));

        Assert.Equal(2, await writer.RunAsync(default));

        var after = await writer.GetStatusAsync(default);
        Assert.Equal((false, 0, 0, 2, 0), (after.Running, after.PendingFacts, after.PendingModules, after.Summaries, after.Total));
        Assert.Equal("1 memory lama dimigrasi ke ringkasan modul pada putaran terakhir.", after.LastMessage);
        Assert.StartsWith(Path.Combine(backup.Root, ModuleSummaryWriter.BackupPrefix), after.BackupPath);

        var summary = await SummaryAsync(harness, "User");
        Assert.Equal(t0, summary.PromotedAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal("""
            ### User — kondisi saat ini

            **Fitur:**
            - Kelola user

            **File utama:**
            - `Services/UserService.cs` — validasi & simpan

            **Validasi:**
            - `Email` wajib unik
            - `Description` maks 500
            """.ReplaceLineEndings("\n"), summary.Description);
        Assert.Equal("User · Summary | Pengguna", summary.Label);
        Assert.NotNull(await SummaryAsync(harness, "Order"));
        Assert.Null(await FindAsync(harness, fact));
        Assert.Single(Directory.GetFiles(backup.Root, $"{ModuleSummaryWriter.BackupPrefix}*.json"));

        // Nothing new: no model call. A newer entry is folded on top of the current state.
        Assert.Equal(0, await writer.RunAsync(default));
        await AddAsync(harness, "User", MemoryKind.Change, "### Hapus deskripsi", DateTime.UtcNow);
        harness.Router.On(ScriptedAgent.ModuleSummary, call =>
        {
            Assert.Contains("# Current state\n### User — kondisi saat ini", call.LastUser);
            Assert.Contains("### Hapus deskripsi", call.LastUser);
            Assert.DoesNotContain("### Tambah deskripsi", call.LastUser);
            return ScriptedRouter.Text("""{"features": ["Kelola user tanpa deskripsi"]}""");
        });

        Assert.Equal(1, await writer.RunAsync(default));
        Assert.Equal(3, harness.Router.CallsTo(ScriptedAgent.ModuleSummary).Count);
        Assert.Contains("Kelola user tanpa deskripsi", (await SummaryAsync(harness, "User")).Description);
    }

    [Theory]
    [InlineData(GitChangeState.Lost)]
    [InlineData(GitChangeState.Discarded)]
    public async Task Restoring_a_skipped_change_replays_it_before_later_changes_in_each_module(GitChangeState missing)
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await SetKeyAsync(harness, "k");
        await harness.AddNodeAsync(NodeRole.ToolsNode, "tools-model");
        using var backup = new TempWorkspace();
        MemoryRelabeler.BackupDirectory = backup.Root;
        var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var thread = Guid.NewGuid();
        await using (var db = await harness.CreateDbAsync())
        {
            db.ThreadChanges.Add(new ThreadChange { Id = thread, ProjectKey = "k", State = missing });
            await db.SaveChangesAsync();
        }
        var fact = await AddAsync(harness, "Order", MemoryKind.Rule, "Email wajib unik", t0);
        await AddAsync(harness, "Order", MemoryKind.Change, "### A batas 10", t0.AddMinutes(1), "User", thread);
        await AddAsync(harness, "User", MemoryKind.Change, "### B batas 20", t0.AddMinutes(2), "Order");
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"validation":["Email wajib unik","B saja"]}"""));
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"validation":["B saja"]}"""));

        Assert.Equal(2, await NewWriter(harness).RunAsync(default));
        Assert.Null(await FindAsync(harness, fact));
        Assert.Equal(0, await NewWriter(harness).RunAsync(default));
        var first = harness.Router.CallsTo(ScriptedAgent.ModuleSummary);
        Assert.Equal(2, first.Count);
        Assert.All(first, call =>
        {
            Assert.DoesNotContain("### A", call.LastUser);
            Assert.Contains("### B batas 20", call.LastUser);
        });

        await using (var db = await harness.CreateDbAsync())
            await db.ThreadChanges.Where(c => c.Id == thread).ExecuteUpdateAsync(u => u.SetProperty(c => c.State, GitChangeState.Committed));

        // No new promotion. An unusable answer must not consume the gap or replace the published summary.
        for (var i = 0; i < 2; i++) harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":[]}"""));
        Assert.Equal(0, await NewWriter(harness).RunAsync(default));
        Assert.Contains("B saja", (await SummaryAsync(harness, "Order")).Description);
        for (var i = 0; i < 2; i++)
            harness.Router.On(ScriptedAgent.ModuleSummary, call =>
            {
                var order = call.LastUser.Contains("# Module\nOrder\n", StringComparison.Ordinal);
                if (order) Assert.Contains("Email wajib unik", call.LastUser);
                return ScriptedRouter.Text(order
                    ? """{"validation":["Email wajib unik","A dan B batas 20"]}"""
                    : """{"validation":["A dan B batas 20"]}""");
            });
        Assert.Equal(2, await NewWriter(harness).RunAsync(default));
        foreach (var module in new[] { "Order", "User" })
        {
            var summary = await SummaryAsync(harness, module);
            Assert.Equal(t0.AddMinutes(2), summary.PromotedAt);
            Assert.Contains("A dan B batas 20", summary.Description);
            Assert.Null(summary.SummaryReplayJson);
        }
        Assert.Equal(0, await NewWriter(harness).RunAsync(default));
        var calls = harness.Router.CallsTo(ScriptedAgent.ModuleSummary);
        Assert.Equal(6, calls.Count);
        Assert.All(calls.Skip(2), call =>
        {
            Assert.Contains("# Replay", call.LastUser);
            Assert.Contains("### A batas 10\n\n## 2026-11-01\n### B batas 20", call.LastUser);
        });
    }

    [Fact]
    public async Task A_long_replay_resumes_in_bounded_batches_without_publishing_an_older_state()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await SetKeyAsync(harness, "k");
        await harness.AddNodeAsync(NodeRole.ToolsNode, "tools-model");
        var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var thread = Guid.NewGuid();
        await using (var db = await harness.CreateDbAsync())
        {
            db.ThreadChanges.Add(new ThreadChange { Id = thread, ProjectKey = "k", State = GitChangeState.Lost });
            await db.SaveChangesAsync();
        }
        await AddAsync(harness, "User", MemoryKind.Change, "### A", t0, sourceThreadId: thread);
        for (var i = 1; i <= 15; i++)
            await AddAsync(harness, "User", MemoryKind.Change, $"### B{i}", t0.AddMinutes(i));
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":["Published"]}"""));
        Assert.Equal(1, await NewWriter(harness).RunAsync(default));
        await using (var db = await harness.CreateDbAsync())
            await db.ThreadChanges.Where(c => c.Id == thread).ExecuteUpdateAsync(u => u.SetProperty(c => c.State, GitChangeState.Pushed));

        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":["Private draft"]}"""));
        Assert.Equal(0, await NewWriter(harness).RunAsync(default));
        var draftInput = harness.Router.CallsTo(ScriptedAgent.ModuleSummary)[1].LastUser;
        Assert.Contains("### A\n", draftInput);
        Assert.Contains("### B14\n", draftInput);
        Assert.DoesNotContain("### B15\n", draftInput);
        Assert.Contains("Published", (await SummaryAsync(harness, "User")).Description);

        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":[]}"""));
        Assert.Equal(0, await NewWriter(harness).RunAsync(default));
        Assert.Contains("Published", (await SummaryAsync(harness, "User")).Description);
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features":["Complete"]}"""));
        Assert.Equal(1, await NewWriter(harness).RunAsync(default));
        Assert.Equal(0, await NewWriter(harness).RunAsync(default));
        var calls = harness.Router.CallsTo(ScriptedAgent.ModuleSummary);
        Assert.Equal(4, calls.Count);
        Assert.All(calls.Skip(2), call =>
        {
            Assert.Contains("Private draft", call.LastUser);
            Assert.Contains("### B15\n", call.LastUser);
            Assert.DoesNotContain("### A\n", call.LastUser);
        });
        var summary = await SummaryAsync(harness, "User");
        Assert.Equal(t0.AddMinutes(15), summary.PromotedAt);
        Assert.Contains("Complete", summary.Description);
        Assert.Null(summary.SummaryReplayJson);
    }

    [Fact]
    public async Task An_existing_external_long_store_gets_the_replay_column()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        using var workspace = new TempWorkspace();
        var connection = new MemoryStoreConnection(MemoryStoreProvider.Sqlite,
            Database: Path.Combine(workspace.Root, "long.db"), Options: "Pooling=False");
        var store = harness.Service<LongMemoryStore>();
        await using (var db = await store.OpenAsync(connection))
            await ((DbContext)db).Database.ExecuteSqlRawAsync("ALTER TABLE \"LongMemories\" DROP COLUMN \"SummaryReplayJson\"");

        store.Configure(connection);
        await using var upgraded = await store.CreateAsync();
        Assert.Empty(await upgraded.LongMemories.Select(m => m.SummaryReplayJson).ToListAsync());
    }

    [Fact]
    public async Task Migration_progress_survives_a_restart_and_the_rest_continues()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await SetKeyAsync(harness, "k");
        await harness.AddNodeAsync(NodeRole.ToolsNode, "tools-model");
        using var backup = new TempWorkspace();
        MemoryRelabeler.BackupDirectory = backup.Root;
        var t0 = DateTime.UtcNow.AddHours(-1);
        await AddAsync(harness, "User", MemoryKind.Rule, "Aturan: `Email` wajib unik.", t0);
        await AddAsync(harness, "User", MemoryKind.Flow, "Pemicu: simpan user.", t0);
        var orderFact = await AddAsync(harness, "Order", MemoryKind.Pitfall, "Masalah: total dobel.", t0);
        // The process "stops" after the first module: the second call gives nothing usable.
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"validation": ["`Email` wajib unik"], "flow": ["Simpan user"]}"""));
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"features": []}"""));

        Assert.Equal(1, await NewWriter(harness).RunAsync(default));

        // A new instance, as after a restart, sees what was done and only what is left waits.
        var restarted = NewWriter(harness);
        var status = await restarted.GetStatusAsync(default);
        Assert.Equal((false, 3, 2, 1, 1), (status.Running, status.TotalFacts, status.MigratedFacts, status.PendingFacts, status.PendingModules));
        Assert.True(File.Exists(ModuleSummaryWriter.ProgressFile));

        harness.Router.On(ScriptedAgent.ModuleSummary, call =>
        {
            Assert.Contains("# Module\nOrder\n", call.LastUser);
            return ScriptedRouter.Text("""{"notes": ["Total dobel: hitung sekali"]}""");
        });
        Assert.Equal(1, await restarted.RunAsync(default));

        Assert.Null(await FindAsync(harness, orderFact));
        Assert.False(File.Exists(ModuleSummaryWriter.ProgressFile));
        var done = await restarted.GetStatusAsync(default);
        Assert.Equal((0, 0, 0), (done.PendingFacts, done.TotalFacts, done.MigratedFacts));
        Assert.Single(Directory.GetFiles(backup.Root, $"{ModuleSummaryWriter.BackupPrefix}*.json"));
    }

    // A writer with nothing in memory, as a freshly started AIT has.
    private static ModuleSummaryWriter NewWriter(OrchestrationHarness harness) => new(
        harness.Service<LongMemoryStore>(),
        harness.Service<IShortMemoryStore>(),
        harness.Service<IMemoryAi>(),
        harness.Service<IMemoryTransferService>(),
        harness.Service<IEventBus>(),
        harness.Service<IActivityLogService>(),
        NullLogger<ModuleSummaryWriter>.Instance);

    private const string Vietnamese = """
        ### Request — kondisi saat ini

        **Validasi:**
        - `TrRequest` không được giữ trạng thái `APPROVED` sau khi faktur ở trạng thái `CLOSED`. Unlock yêu cầu backup `TrRequest`, cập nhật status thành `DONE` và requester approval.
        """;

    [Fact]
    public void Language_of_memory_text_is_told_apart()
    {
        Assert.True(TextLanguage.IsForeign(Vietnamese));
        Assert.False(TextLanguage.IsForeign("Aturan: `Email` wajib unik untuk user José Müller dan tidak boleh kosong."));
        Assert.Equal(TextLanguage.Indonesian, TextLanguage.Guess(["Outlet tidak bisa mengajukan TO bila `TrRequest` masih `APPROVED` setelah faktur `CLOSED`."]));
        Assert.Equal(TextLanguage.English, TextLanguage.Guess(["The outlet is locked when the request is still approved after the invoice is closed."]));
        Assert.Null(TextLanguage.Guess([Vietnamese]));
    }

    [Fact]
    public async Task Summary_in_another_language_is_written_again_and_a_foreign_answer_is_not_saved()
    {
        await using var harness = await OrchestrationHarness.CreateAsync();
        await SetKeyAsync(harness, "k");
        await harness.AddNodeAsync(NodeRole.ToolsNode, "tools-model");
        using var backup = new TempWorkspace();
        MemoryRelabeler.BackupDirectory = backup.Root;
        var t0 = DateTime.UtcNow.AddHours(-1);
        // The project writes Indonesian; the entry was folded already (the summary's watermark is after it).
        await AddAsync(harness, "Request", MemoryKind.Change, "### Unlock outlet\n**Fitur:** Outlet bisa mengajukan TO lagi setelah faktur ditutup dan request sudah selesai.", t0);
        var summary = await AddAsync(harness, "Request", MemoryKind.Summary, Vietnamese, t0.AddMinutes(1));
        var writer = harness.Service<IModuleSummaryWriter>();
        harness.Router.On(ScriptedAgent.ModuleSummary, call =>
        {
            Assert.Contains("# Language\nIndonesian\n", call.LastUser);
            Assert.Contains("# New change entries\n(none)", call.LastUser);
            return ScriptedRouter.Text("""{"validation": ["`TrRequest` tidak boleh tetap `APPROVED` setelah faktur `CLOSED`."]}""");
        });

        Assert.Equal(1, await writer.RunAsync(default));
        var rewritten = (await FindAsync(harness, summary))!;
        Assert.Contains("tidak boleh tetap", rewritten.Description);
        Assert.Equal(t0.AddMinutes(1), rewritten.PromotedAt, TimeSpan.FromMilliseconds(1));

        // Indonesian now: nothing to do. A foreign answer for a foreign summary is never stored.
        Assert.Equal(0, await writer.RunAsync(default));
        await using (var db = await harness.CreateDbAsync())
            await db.LongMemories.Where(m => m.Id == summary).ExecuteUpdateAsync(u => u.SetProperty(m => m.Description, Vietnamese));
        harness.Router.On(ScriptedAgent.ModuleSummary, ScriptedRouter.Text("""{"validation": ["`TrRequest` không được giữ trạng thái `APPROVED` sau khi faktur ở trạng thái `CLOSED`, cập nhật status thành `DONE`."]}"""));
        Assert.Equal(0, await writer.RunAsync(default));
        Assert.Equal(Vietnamese, (await FindAsync(harness, summary))!.Description);
    }

    [Fact]
    public async Task Planner_brief_writes_out_the_module_memory()
    {
        await using var harness = await ThreadOrchestratorTests.CreateAsync();
        var thread = Guid.NewGuid();
        harness.Memory.ModuleMemory.Add(new MemoryItemDto(Guid.NewGuid(), MemoryLevel.Short, MemoryType.Project, harness.ProjectId, null, "User · Change",
            "### Tambah deskripsi\n**Fitur:** User bisa mengisi deskripsi.", thread, new DateTime(2026, 10, 25, 0, 0, 0, DateTimeKind.Utc), null, 0,
            Module: "User", Kind: MemoryKind.Change, Labeled: true));
        harness.Router.On(ScriptedAgent.Planner, harness.Router.SubmitPlan(new ThreadPlan { Summary = "Jawab.", Answer = "Sudah ada." }));

        await harness.RunAsync("Apa saja yang berubah di user?");

        var brief = harness.Router.CallsTo(ScriptedAgent.Planner)[0].LastUser;
        Assert.Contains($"# Recent changes in this project (newest first)\n## User — change 2026-10-25 (thread {ThreadAnchor.ShortId(thread)})\n### Tambah deskripsi\n", brief);
        Assert.True(brief.IndexOf("# Recent changes", StringComparison.Ordinal) < brief.IndexOf("# Memory index", StringComparison.Ordinal));
    }

    private static async Task SetKeyAsync(OrchestrationHarness harness, string key)
    {
        await using var db = await harness.CreateDbAsync();
        await db.Projects.Where(p => p.Id == harness.ProjectId).ExecuteUpdateAsync(s => s.SetProperty(p => p.ProjectKey, key));
    }

    private static async Task<Guid> AddAsync(OrchestrationHarness harness, string module, MemoryKind kind, string description, DateTime promotedAt,
        string? extraModules = null, Guid? sourceThreadId = null)
    {
        await using var db = await harness.CreateDbAsync();
        var row = new LongMemory
        {
            Id = Guid.NewGuid(), ProjectId = harness.ProjectId, ProjectKey = "k", ProjectName = "demo", Type = MemoryType.Project, Description = description,
            SourceThreadId = sourceThreadId,
            Module = module, ExtraModules = extraModules, Kind = kind, Keywords = "Kw", LabelVersion = MemoryLabels.CurrentVersion,
            Label = MemoryLabels.Compose(MemoryLabels.Display(null, module, [], kind), ["Kw"]), CreatedAt = promotedAt, PromotedAt = promotedAt
        };
        db.LongMemories.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    private static async Task<LongMemory> SummaryAsync(OrchestrationHarness harness, string module)
    {
        await using var db = await harness.CreateDbAsync();
        return await db.LongMemories.AsNoTracking().SingleAsync(m => m.Kind == MemoryKind.Summary && m.Module == module);
    }

    private static async Task<LongMemory?> FindAsync(OrchestrationHarness harness, Guid id)
    {
        await using var db = await harness.CreateDbAsync();
        return await db.LongMemories.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id);
    }
}
