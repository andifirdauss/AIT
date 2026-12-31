using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Orchestration;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AIThread.UI.Hosting.Chat;

public sealed partial class ChatRenderer
{
    private readonly record struct Line(string Text, string? Color = "grey", bool Active = false);

    public IRenderable Progress(ChatThreadState state, DateTime now, int width, int height)
    {
        var rows = new List<IRenderable>();
        foreach (var line in Frame(state, now, width, height))
        {
            var text = Markup.Escape(line.Text);
            if (line.Active && text.Length > 0) text = $"[cyan]{text[0]}[/]" + text[1..];
            else if (line.Color is { } color) text = $"[{color}]{text}[/]";
            rows.Add(new Markup(text));
        }
        return rows.Count == 0 ? new Text(string.Empty) : new Rows(rows);
    }

    // Without ANSI, only the explicit overlay takes ownership of cursor rows. Ordinary progress stays append-only.
    internal IEnumerable<string> HistoryLines(ChatThreadState state, DateTime now, int width, int height) =>
        Frame(state, now, width, height).Select(row => row.Text);

    private static List<Line> Frame(ChatThreadState state, DateTime now, int width, int height)
    {
        width = Math.Max(1, width);
        var rows = new List<Line>();
        var spinner = Spinner[(int)(now.Ticks / TimeSpan.TicksPerMillisecond / 500 % Spinner.Length)];
        var p = state.Progress;
        if (state.Disconnected) now = state.AsOf;
        if (p is not null && !state.History && state.IsFinal && !state.Overlay) return rows;
        if (p is not null && state.ShowStage(now))
        {
            if (state.History) rows.Add(new(Identity(p.Project, p.ThreadId), null));
            var stages = Stages(p);
            var performance = state.Overlay && state.IsFinal ? p.Performance : null;
            foreach (var stage in stages)
            {
                if (stage == p.Status)
                {
                    var urgent = p.Activity is { Urgent: true };
                    var indicator = state.Disconnected ? "?" : urgent ? "!" : spinner;
                    var title = Label(stage);
                    var text = p.Activity?.Text;
                    if (stage == ThreadStatus.Executing && !urgent && p.Tasks.Count > 0) text = TaskCount(p);
                    if (stage == ThreadStatus.Wrapping && !urgent) text ??= Lang.T("Menyusun jawaban", "Preparing the answer");
                    var active = StageLine(title, text, state.StageTime(now), width - 3);
                    rows.Add(new($"{indicator}  {active}", urgent ? "yellow" : null, !urgent && !state.Disconnected));
                    if (state.Detail(now) is { Length: > 0 } detail) rows.Add(new("   " + detail));
                }
                else
                {
                    var marker = stage == ThreadStatus.Executing && p.Tasks.Any(t => !t.Fix && t.Status == ThreadTaskStatus.Failed) ? "✗"
                        : stage == stages[^1] && state.IsFinal && p.Status != ThreadStatus.Completed && stage != ThreadStatus.Wrapping ? "!"
                        : stage is ThreadStatus.Verifying or ThreadStatus.Testing ? "·" : "✓";
                    var completed = CompletedStage(p, stage, width - 3);
                    rows.Add(new($"{marker}  {completed}"));
                    if (state.Overlay && stage == ThreadStatus.Verifying && p.Verification is { Length: > 0 } checks
                        && !completed.Contains(checks, StringComparison.Ordinal))
                        foreach (var check in checks.Split(" · ", StringSplitOptions.RemoveEmptyEntries)) rows.Add(new("   " + check));
                }
                if (performance is not null)
                    foreach (var metric in performance.Metrics)
                    {
                        if (metric.Stage != stage) continue;
                        var timing = metric.Ms is { } ms ? ms < 1000 ? $"{ms}ms" : ThreadProgress.Duration(ms) : null;
                        AddDetail(rows, timing is null ? metric.Label : $"{metric.Label} · {timing}", width);
                    }
                if (stage == ThreadStatus.Executing || stage == ThreadStatus.Planning && p.Status == ThreadStatus.Planning
                    || stage == ThreadStatus.Verifying && !stages.Contains(ThreadStatus.Executing) && p.Status != ThreadStatus.Planning)
                    AddTimeline(rows, p, width, now);
            }
            if (state.Overlay)
            {
                if (performance is not null)
                    foreach (var note in performance.Notes) AddDetail(rows, note, width);
                if (state.History && state.IsFinal && p.RestoreWarnings is { Count: > 0 } warnings)
                {
                    AddDetail(rows, warnings[0], width, warning: true);
                    for (var i = 1; i < warnings.Count; i++) AddDetail(rows, warnings[i], width);
                }
                var elapsed = p.CompletedAt is { } end && p.CreatedAt != default && end >= p.CreatedAt ? ChatThreadState.Elapsed(p.CreatedAt, end)
                    : p.TotalMs is { } total ? ThreadProgress.Duration(total)
                    : !state.IsFinal && p.CreatedAt != default ? ChatThreadState.Elapsed(p.CreatedAt, now) : null;
                if (performance is not null && p.TotalMs is { } activeMs && elapsed != ThreadProgress.Duration(activeMs))
                    AddDetail(rows, Lang.T("Waktu aktif", "Active time") + " · " + ThreadProgress.Duration(activeMs), width);
                var label = state.IsFinal ? StatusLabel(p.Status) : Lang.T("Berjalan", "Running");
                rows.Add(new(elapsed is null ? label : $"{label} · {elapsed}", state.IsFinal ? StatusColor(p.Status) : "grey"));
            }
        }
        else if (!state.Disconnected && !state.IsFinal) rows.Add(new(spinner, "cyan"));

        if (state.Disconnected) rows.Add(new(DisconnectedMessage, "yellow"));
        if (state.Notice is { } notice) rows.Add(new(notice, "yellow"));
        else if (state.Input.Length > 0) rows.Add(new("› " + state.Input, null));
        else if (state.Overlay) rows.Add(new(Lang.T("Esc tutup · ↑/↓ gulir", "Esc close · ↑/↓ scroll")));
        else if (p is not null && state.ShowStage(now) && !state.IsFinal)
            rows.Add(new(Lang.T("/progress · Esc lepas · Ctrl+C dua kali batalkan", "/progress · Esc detach · Ctrl+C twice to cancel")));

        // Keep the hint and active work visible on small displays. /progress can scroll back over every task.
        if (rows.Count > height && height > 1)
        {
            state.ClampScroll(rows.Count - height);
            var start = rows.Count - height - state.Scroll;
            var activeRow = rows.FindIndex(r => r.Active || r.Color == "yellow");
            if (!state.Overlay && activeRow >= 0 && activeRow < start) start = activeRow;
            rows.RemoveRange(start + height - 1, rows.Count - start - height);
            rows.RemoveRange(0, start);
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var text = Clean(rows[i].Text).ReplaceLineEndings(" ").Replace('\t', ' ');
            rows[i] = rows[i] with { Text = Segment.Truncate(new Segment(text), width)?.Text ?? string.Empty };
        }
        return rows;
    }

    internal static string DisconnectedMessage => Lang.T("Pemantau terputus · status terakhir, menyambungkan ulang…",
        "Monitor disconnected · last known status, reconnecting…");

    private static void AddDetail(List<Line> rows, string text, int width, bool warning = false)
    {
        var space = Math.Max(1, width - 3);
        var prefix = warning ? "!  " : "   ";
        var color = warning ? "yellow" : "grey";
        while (text.Length > space)
        {
            var split = text.LastIndexOf(' ', space);
            if (split <= 0) break;
            rows.Add(new(prefix + text[..split], color));
            prefix = "   ";
            text = text[(split + 1)..];
        }
        rows.Add(new(prefix + text, color));
    }

    private static void AddTimeline(List<Line> rows, ThreadProgressDto p, int width, DateTime now)
    {
        var timeline = ThreadProgress.Timeline(p.Tasks, width - 3, p.CompletedAt ?? now);
        var index = 0;
        foreach (var task in p.Tasks)
        {
            if (task.Fix || task.StartedAt is null || index >= timeline.Count) continue;
            rows.Add(new("   " + timeline[index++], task.Status == ThreadTaskStatus.Running ? null : "grey"));
        }
    }

    private static List<ThreadStatus> Stages(ThreadProgressDto p)
    {
        var stages = new List<ThreadStatus>(5);
        if (p.Status == ThreadStatus.Pending) return [ThreadStatus.Pending];
        if (p.PlanningMs.HasValue || p.Status == ThreadStatus.Planning) stages.Add(ThreadStatus.Planning);
        if (p.Status == ThreadStatus.Planning) return stages;
        if (p.ExecutionMs.HasValue || p.Status == ThreadStatus.Executing || p.Tasks.Any(t => !t.Fix && t.StartedAt.HasValue))
            stages.Add(ThreadStatus.Executing);
        if (p.Status == ThreadStatus.Executing) return stages;
        if (p.VerificationMs.HasValue || p.Verification is not null || p.FixRounds > 0 || p.Status == ThreadStatus.Verifying) stages.Add(ThreadStatus.Verifying);
        if (p.Status == ThreadStatus.Verifying) return stages;
        if (p.TestingMs.HasValue || p.Testing is not null || p.Status == ThreadStatus.Testing) stages.Add(ThreadStatus.Testing);
        if (p.Status == ThreadStatus.Testing) return stages;
        if (p.WrappingMs.HasValue || p.Status == ThreadStatus.Wrapping) stages.Add(ThreadStatus.Wrapping);
        return stages;
    }

    private static string Label(ThreadStatus stage) => stage switch
    {
        ThreadStatus.Planning => "Planner",
        ThreadStatus.Executing => Lang.T("Eksekusi", "Execution"),
        ThreadStatus.Verifying => Lang.T("Verifikasi", "Verification"),
        ThreadStatus.Testing => Lang.T("Pengujian", "Testing"),
        ThreadStatus.Wrapping => Lang.T("Jawaban", "Answer"),
        _ => StatusLabel(stage)
    };

    private static string TaskCount(ThreadProgressDto p)
    {
        var done = p.Tasks.Count(t => !t.Fix && t.Status == ThreadTaskStatus.Succeeded);
        var count = p.PlannedTasks is { } total ? $"{done}/{total}" : done.ToString();
        return Lang.T($"{count} berhasil", $"{count} succeeded");
    }

    private static string CompletedStage(ThreadProgressDto p, ThreadStatus stage, int width)
    {
        var ms = stage switch
        {
            ThreadStatus.Planning => p.PlanningMs,
            ThreadStatus.Executing => p.ExecutionMs,
            ThreadStatus.Verifying => p.VerificationMs,
            ThreadStatus.Testing => p.TestingMs,
            _ => p.WrappingMs
        };
        var result = stage switch
        {
            ThreadStatus.Planning when p.PlannedTasks is > 0 and var n => Lang.T($"{n} tugas", n == 1 ? "1 task" : $"{n} tasks"),
            ThreadStatus.Executing => TaskCount(p),
            ThreadStatus.Verifying when p.FixRounds > 0 => Lang.T($"{p.FixRounds} putaran perbaikan", p.FixRounds == 1 ? "1 fix round" : $"{p.FixRounds} fix rounds")
                + (p.Verification is null ? "" : $" · {p.Verification}"),
            ThreadStatus.Verifying => p.Verification,
            ThreadStatus.Testing => p.Testing,
            _ => null
        };
        return StageLine(Label(stage), result, ms is { } time ? ThreadProgress.Duration(time) : null, width);
    }

    private static string StageLine(string title, string? result, string? time, int width)
    {
        var prefix = width >= 50 ? title.PadRight(14) : title + " ";
        var available = width - prefix.Length - (time is null ? 0 : time.Length + 3);
        if (string.IsNullOrWhiteSpace(result) || available < 3) return (prefix + time).TrimEnd();
        return prefix + OneLine(result, available) + (time is null ? "" : " · " + time);
    }

    // Append-only terminals receive the same summaries, never a timer or an in-place redraw.
    public static IEnumerable<string> StaticProgress(ThreadProgressDto p, ISet<ThreadStatus> printed, int width)
    {
        if (!p.Enabled) yield break;
        var stages = Stages(p);
        foreach (var stage in stages)
        {
            if (stage == p.Status || !printed.Add(stage)) continue;
            yield return CompletedStage(p, stage, width);
            if (stage == ThreadStatus.Executing || stage == ThreadStatus.Verifying && !stages.Contains(ThreadStatus.Executing))
                foreach (var line in ThreadProgress.Timeline(p.Tasks, width - 3, p.CompletedAt ?? p.CreatedAt)) yield return "   " + line;
        }
    }
}
