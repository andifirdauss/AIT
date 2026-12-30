using AIThread.Common.Enums;
using AIThread.Service.Orchestration;

namespace AIThread.Tests;

// What the client sees: the progress stepper (ClientProgress) and the parts of the final answer AIT writes itself
// (FinalReport).
public class ClientOutputTests
{
    private const string Anchor = "**AIT** · `Demo` · thread `abcd1234`";

    [Fact]
    public async Task Stepper_sits_in_a_text_block_that_closes_before_the_answer()
    {
        var progress = new ClientProgress(new RecordingObserver(), showProgress: true);

        await progress.AnchorAsync(Anchor, CancellationToken.None);
        await progress.PhaseAsync("🧠", "Planner · planner-model", CancellationToken.None);
        await progress.StepAsync(ClientProgress.Pad("read_file", 16) + "`src/A.cs`", CancellationToken.None, hang: 16);
        await progress.StepAsync("selesai dalam 1.0s", CancellationToken.None, last: true);
        await progress.PhaseAsync("📋", "Rencana · 1 tugas", CancellationToken.None);
        await progress.StepAsync("T1 src/A.cs", CancellationToken.None, last: true, hang: 3);
        await progress.DetailAsync("Ganti sapaan", CancellationToken.None, 3, underLast: true);
        await progress.FinalAsync("Jawaban.", CancellationToken.None);

        Assert.StartsWith(Anchor + "\n````text\n01 ━ 🧠 Planner · planner-model\n", progress.Transcript);
        Assert.Contains("02 ━ 📋 Rencana · 1 tugas", progress.Transcript);
        Assert.Contains("read_file       src/A.cs", progress.Transcript);
        Assert.EndsWith("Ganti sapaan\n````\n\n---\n\nJawaban.", progress.Transcript);
    }

    [Fact]
    public async Task Hidden_progress_keeps_the_anchor_without_a_block()
    {
        var progress = new ClientProgress(new RecordingObserver(), showProgress: false);

        await progress.AnchorAsync(Anchor, CancellationToken.None);
        await progress.PhaseAsync("🧠", "Planner · planner-model", CancellationToken.None);
        await progress.StepAsync("read_file", CancellationToken.None);
        await progress.FinalAsync("Jawaban.", CancellationToken.None);

        Assert.Equal(Anchor + "\n\n---\n\nJawaban.", progress.Transcript);
    }

    [Fact]
    public async Task Progress_after_the_answer_started_is_dropped_and_close_ends_an_open_block()
    {
        var observer = new RecordingObserver();
        var progress = new ClientProgress(observer, showProgress: true);
        await progress.PhaseAsync("🧠", "Planner · m", CancellationToken.None);
        await progress.FinalAsync("Jawaban.", CancellationToken.None);
        await progress.StepAsync("terlambat", CancellationToken.None);
        Assert.DoesNotContain("terlambat", progress.Transcript);

        var cancelled = new ClientProgress(new RecordingObserver(), showProgress: true);
        await cancelled.PhaseAsync("🧠", "Planner · m", CancellationToken.None);
        await cancelled.CloseAsync();
        Assert.EndsWith("🧠 Planner · m\n````\n", cancelled.Transcript);
    }

    [Fact]
    public void Label_line_names_the_module_layers_of_the_prompt_files_and_the_memories_found()
    {
        var codeMap = new[] { "Thread", "Thread", "Memory", "Node", "Skill", "Proxy" }
            .Select((module, i) => new AIThread.Service.Memory.CodeMapHit($"src/F{i}.cs", module, i == 2 ? MemoryLayer.Data : MemoryLayer.Logic, null, CodeMapSource.Heuristic))
            .ToList();

        Assert.Equal("🔖 Label · 6 file → Thread·Logic, Memory·Data, Node·Logic, Skill·Logic, +1 lainnya · 14 memory relevan",
            PlannerAgent.LabelLine(codeMap, 14));
        Assert.Equal("🔖 Label · belum ada memory relevan", PlannerAgent.LabelLine(null, 0));

        // A follow-up that names no file takes its labels from the session.
        var threadId = Guid.Parse("df448875-0000-0000-0000-000000000000");
        Assert.Equal("🔖 Label · dari sesi (thread df448875) · 1 file → Thread·Logic · 3 memory relevan",
            PlannerAgent.LabelLine(codeMap.Take(1).ToList(), 3, new SessionLabelSource(threadId, "Perbaiki clsKlaimDFBL")));
        Assert.Equal("🔖 Label · dari sesi · belum ada memory relevan", PlannerAgent.LabelLine([], 0, new SessionLabelSource(null, null)));
    }

    [Fact]
    public void Wrap_keeps_lines_within_the_width_with_the_tree_prefix()
    {
        var text = string.Join(' ', Enumerable.Repeat("kata", 40));

        var lines = ClientProgress.Wrap(text, "│  ├─ ", "│  │  ").TrimEnd('\n').Split('\n');

        Assert.True(lines.Length > 1);
        Assert.StartsWith("│  ├─ kata", lines[0]);
        Assert.All(lines.Skip(1), l => Assert.StartsWith("│  │  kata", l));
        Assert.All(lines, l => Assert.True(ClientProgress.DisplayWidth(l) <= ClientProgress.Width, l));
    }

    [Fact]
    public void Wrap_keeps_column_padding_and_cuts_words_longer_than_a_line()
    {
        Assert.Equal("│  ├─ ✅ T1    3.1s  exec  ok\n", ClientProgress.Wrap("✅ T1    3.1s  exec  ok", "│  ├─ ", "│  │  "));
        Assert.Equal(2, ClientProgress.DisplayWidth("✅"));
        Assert.Equal(2, ClientProgress.DisplayWidth("🚀"));

        var path = "src/" + new string('a', 120) + ".cs";
        var lines = ClientProgress.Wrap(path, "│  ├─ ", "│  │  ").TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.True(ClientProgress.DisplayWidth(l) <= ClientProgress.Width, l));
        Assert.Equal(path, lines[0][6..] + lines[1][6..]);
    }

    [Fact]
    public void Status_counts_planned_tasks_and_lists_what_needs_attention()
    {
        var execution = Summary(
            new TaskResult("T1", "src/A.cs", ThreadTaskStatus.Succeeded, "ok", Edit("src/A.cs"), null, 1, 1),
            new TaskResult("T2", "src/B.js", ThreadTaskStatus.Failed, null, null, "SEARCH block did not match", 1, 1),
            new TaskResult("V1-1", "src/A.cs", ThreadTaskStatus.Succeeded, "fixed", Edit("src/A.cs"), null, 1, 1));
        var verification = new VerificationReport
        {
            Outcome = VerificationReport.Passed,
            Rounds =
            [
                new VerificationRound { Round = 1, Build = new BuildRoundReport { Status = "failed", ErrorCount = 1 }, FixTasks = ["V1-1"] },
                new VerificationRound { Round = 2, Build = new BuildRoundReport { Status = "passed" }, Review = new ReviewRoundReport { Approved = true } }
            ]
        };

        var status = FinalReport.Status(execution, verification);

        Assert.StartsWith("🟡 **Selesai sebagian** · 1/2 tugas · build lolos · reviewer setuju\n\n**Perlu perhatian**\n", status);
        Assert.Contains("- ❌ **T2** `src/B.js`: SEARCH block did not match\n", status);
        Assert.DoesNotContain("V1-1", status);
        var plain = FinalReport.Status(execution, verification, retryHint: true, visual: false);
        Assert.Contains("Gagal: **T2** `src/B.js`: SEARCH block did not match", plain);
        Assert.Contains("Balas `ulangi`", plain);
        Assert.DoesNotContain("❌", plain);
        Assert.DoesNotContain("🔁", plain);
    }

    [Fact]
    public void Status_of_a_clean_run_has_no_attention_list()
    {
        var execution = Summary(new TaskResult("T1", "src/A.cs", ThreadTaskStatus.Succeeded, "ok", Edit("src/A.cs"), null, 1, 1));

        Assert.Equal("✅ **Selesai** · 1/1 tugas\n\n", FinalReport.Status(execution, null));
    }

    [Fact]
    public void Changed_files_merge_the_tasks_of_a_file_and_read_the_kind_of_change_from_the_diff()
    {
        var execution = Summary(
            new TaskResult("T1", "src/New.cs", ThreadTaskStatus.Succeeded, "ok", "--- /dev/null\n+++ b/src/New.cs\n@@ block 1 @@\n+a\n+b\n+c\n", null, 1, 1),
            new TaskResult("T2", "src/A.cs", ThreadTaskStatus.Succeeded, "ok", Edit("src/A.cs"), null, 1, 1),
            new TaskResult("T3", "src/Old.cs", ThreadTaskStatus.Succeeded, "ok", "--- a/src/Old.cs\n+++ b/src/Moved.cs\n@@ file moved, content unchanged @@\n", null, 1, 1),
            new TaskResult("T4", "src/Gone.cs", ThreadTaskStatus.Succeeded, "ok", "--- a/src/Gone.cs\n+++ /dev/null\n@@ file deleted @@\n", null, 1, 1),
            new TaskResult("T5", "src/Skip.cs", ThreadTaskStatus.Failed, null, null, "no", 1, 1),
            new TaskResult("V1-1", "src/New.cs", ThreadTaskStatus.Succeeded, "fix", "--- a/src/New.cs\n+++ b/src/New.cs\n@@ block 1 @@\n-b\n+B\n", null, 1, 1));

        var table = FinalReport.ChangedFiles(execution);

        Assert.Contains("| File | Aksi | Baris | Tugas |", table);
        Assert.Contains("| `src/New.cs` | baru | +4 −1 | T1, V1-1 |", table);
        Assert.Contains("| `src/A.cs` | ubah | +1 −1 | T2 |", table);
        Assert.Contains("| `src/Old.cs → src/Moved.cs` | pindah | — | T3 |", table);
        Assert.Contains("| `src/Gone.cs` | hapus | — | T4 |", table);
        Assert.DoesNotContain("Skip.cs", table);
        Assert.Equal(string.Empty, FinalReport.ChangedFiles(Summary(new TaskResult("T1", "a", ThreadTaskStatus.Failed, null, null, "x", 1, 1))));
    }

    [Fact]
    public void Footer_shows_time_tokens_memory_wiki_and_the_thread_link()
    {
        var id = Guid.Parse("3f2a1b9c-0000-0000-0000-000000000000");

        var footer = FinalReport.Footer(TimeSpan.FromSeconds(72), 48_200, 2, new MemoryExtraction(3, 100), 6, "http://localhost:5080/", id);

        Assert.Contains("⏱️  1m 12s · 🪙  48.2k token · 🧠 2 memory dipakai, +3 memory baru · 📚 Wiki masuk antrian rangkuman berikutnya (tiap 6 jam)\n", footer);
        Assert.Contains($"🔗 Detail & rollback: http://localhost:5080/Thread/Detail/{id}\n", footer);

        // The extraction goes on in the background: nothing to say about memory yet.
        var pending = FinalReport.Footer(TimeSpan.FromSeconds(9.5), 850, 0, null, null, null, id);
        Assert.Equal("\n\n⏱️  9.5s · 🪙  850 token\n", pending);
    }

    [Fact]
    public void Bars_preserve_incomplete_progress_and_actual_task_offsets()
    {
        Assert.Equal("░░░░", CliGraphics.Bar(0, 0, 4));
        Assert.Equal("██░░", CliGraphics.Bar(2, 4, 4));
        Assert.Equal("███░", CliGraphics.Bar(999, 1000, 4));
        Assert.Equal("████", CliGraphics.Bar(1000, 1000, 4));
        Assert.Equal("  ███   ", CliGraphics.Timeline(2, 5, 0, 8, 8));
        Assert.Equal("        ", CliGraphics.Timeline(2, 1, 0, 8, 8));
        Assert.Equal("↑ 100  ↓ 30  Cache ██████████ 100%", CliGraphics.Usage(100, 30, 100, true));
        Assert.DoesNotContain("%", CliGraphics.Usage(0, 30, 0, true));
        Assert.Contains("100%", ClientProgress.TokenBadge(80, 10, 80, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task Plain_output_preserves_failure_meaning_without_graphics_or_terminal_sequences()
    {
        using var language = AIThread.Common.Localization.Lang.Use("en");
        var progress = new ClientProgress(new RecordingObserver(), true, new(CliOutputDetail.Compact, CliOutputStyle.Plain));
        await progress.PhaseAsync("🔍", "Verification", default);
        await progress.StepAsync("❌ \u001b[31mBuild\u001b[0m failed", default);
        await progress.DetailAsync("a.cs:1: CS0103", default);
        await progress.FinalAsync("Please fix.", default);
        Assert.Contains("01. Verification", progress.Transcript);
        Assert.Contains("Failed: Build failed", progress.Transcript);
        Assert.Contains("a.cs:1: CS0103", progress.Transcript);
        Assert.DoesNotContain('\u001b', progress.Transcript);
        Assert.DoesNotContain('│', progress.Transcript);
        Assert.DoesNotContain("🔍", progress.Transcript);
    }

    private static string Edit(string file) => $"--- a/{file}\n+++ b/{file}\n@@ block 1 @@\n-old\n+new\n";

    private static ExecutionSummary Summary(params TaskResult[] results) => new(results, 1, results.Length, 0);
}
