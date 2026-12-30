using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Orchestration;
using Spectre.Console;
using Spectre.Console.Rendering;
using static AIThread.Service.Orchestration.FinalReport;

namespace AIThread.UI.Hosting.Chat;

public sealed partial class ChatRenderer
{
    // One frame of the live display. Keep the final frame as the report before the wrapper answer.
    public IRenderable Progress(ChatThreadState state, bool interactive)
    {
        if (!Rich) return new Text(string.Join('\n', PlainReport(state)));
        var width = Math.Max(12, AnsiConsole.Profile.Width - 1);
        var rows = new List<IRenderable>();
        var clock = state.Clock.ElapsedMilliseconds;
        var spinner = Spinner[(int)(clock / 100 % Spinner.Length)];
        var phases = state.Phases();
        var longest = phases.Max(p => p.Ms) ?? 0;
        var detail = state.Detail;
        var headline = state.IsFinal ? Lang.T("Laporan eksekusi", "Execution report") : StatusLabel(state.Status);
        if (!state.IsFinal || phases.Count > 0 || detail is not null)
        {
            var time = state.IsFinal ? detail?.Summary.TotalMs : clock;
            var pending = state.Status == ThreadStatus.Pending ? $"[cyan]{spinner}[/] " : "";
            rows.Add(new Markup($"[bold]AIT[/]  {pending}{Markup.Escape(headline)}" + (time is { } ms ? $"  [grey]{Seconds(ms)}[/]" : "")));
        }

        foreach (var phase in phases)
        {
            var (icon, color) = phase.State switch
            {
                PhaseState.Running => (spinner, "cyan"),
                PhaseState.Waiting => ("○", "yellow"),
                PhaseState.Stopped => (Icon(state.Status), StatusColor(state.Status)),
                _ when Failed(phase.Phase, state) => ("✗", "red"),
                _ when Incomplete(phase.Phase, state) => ("!", "yellow"),
                _ => ("✓", "green")
            };
            var label = PhaseLabel(phase.Phase);
            var name = phase.State == PhaseState.Running ? $"[bold]{label}[/]" : phase.State == PhaseState.Waiting ? $"[grey]{label}[/]" : label;
            var line = $"[{color}]{icon}[/] [grey]{PhaseNumber(phase.Phase):00}[/] {name}" + new string(' ', Math.Max(1, 14 - label.Length));
            if (phase.Ms is { } elapsed)
            {
                if (longest > 0 && width >= 37)
                    line += $"[{color}]{CliGraphics.Bar(elapsed, longest, Math.Min(24, width - 29))}[/] ";
                line += $"[grey]{Seconds(elapsed),7}[/]";
            }
            else if (phase.State == PhaseState.Waiting) line += $"[grey]{Lang.T("menunggu", "waiting")}[/]";
            if (!Compact && PhaseModel(phase.Phase, detail) is { Length: > 0 } model)
                line += $"  [grey]{Markup.Escape(OneLine(model, 80))}[/]";
            rows.Add(new Markup(line));

            if (phase.State == PhaseState.Waiting) continue;
            if (phase.Phase == ChatPhase.Planning)
            {
                if (!Compact && state.PlanSummary is { Length: > 0 } plan)
                    rows.Add(new Markup($"   [grey]{Lang.T("Rencana", "Plan")}:[/] {Markup.Escape(OneLine(plan, state.IsFinal || Detailed ? 400 : width * 2))}"));
                if (!Compact && state.ToolCount > 0)
                    rows.Add(new Text("   " + Lang.T($"{state.ToolCount} panggilan tool", $"{state.ToolCount} tool calls")));
            }
            if (Detailed && phase.Phase is ChatPhase.Planning or ChatPhase.Testing)
            {
                // Events announce starts only, not durations.
                var calls = phase.Phase == ChatPhase.Planning ? state.Activity : state.TesterActivity;
                foreach (var (at, text) in calls.TakeLast(state.IsFinal ? calls.Count : 5))
                    rows.Add(new Markup($"   [grey]{at:HH:mm:ss}[/] {Markup.Escape(OneLine(text, 240))}"));
                if (phase.Phase == ChatPhase.Planning && detail is not null && PlanningStats(detail) is { Length: > 0 } timing)
                    rows.Add(new Text("   " + timing));
            }
            if (phase.Phase is ChatPhase.Executing or ChatPhase.Verifying)
            {
                var fixes = phase.Phase == ChatPhase.Verifying;
                var tasks = state.Tasks.Where(t => IsFixTask(t.TaskKey) == fixes).ToList();
                if (tasks.Count != 0) AddTasks(rows, tasks, width, state, fixes);
            }
            if (phase.Phase is ChatPhase.Verifying or ChatPhase.Testing)
            {
                foreach (var (nameOfCheck, outcome, text) in ChecksOf(phase.Phase, state))
                {
                    if (Compact && outcome == "passed") continue;
                    var note = text is null ? "" : $" [grey]· {Markup.Escape(OneLine(text, Detailed ? 400 : 180))}[/]";
                    rows.Add(new Markup($"   [{OutcomeColor(outcome)}]{OutcomeIcon(outcome)}[/] {Markup.Escape(nameOfCheck)}: [{OutcomeColor(outcome)}]{Markup.Escape(OutcomeLabel(outcome))}[/]{note}"));
                }
                if (!Compact && phase.State == PhaseState.Running)
                    foreach (var (_, message) in state.LogsOf(phase.Phase)) rows.Add(new Markup($"   [grey]{Markup.Escape(OneLine(message, 160))}[/]"));
            }
        }

        if (!Compact && detail is not null && Usage(detail) is { Length: > 0 } usage) rows.Add(new Markup($"[cyan]{Markup.Escape(usage)}[/]"));
        if (Verbose && !state.IsFinal)
            foreach (var task in state.Tasks.Where(t => t.Status == ThreadTaskStatus.Running))
            {
                var text = string.Join('\n', Clean(state.OutputOf(task.Id)).ReplaceLineEndings("\n").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(8));
                if (text.Length > 0) rows.Add(new Panel(new Text(text)).Header(Markup.Escape(task.TaskKey)).BorderColor(Spectre.Console.Color.Grey));
            }
        foreach (var (level, message) in state.Alerts.TakeLast(state.IsFinal ? state.Alerts.Count : 3))
            rows.Add(new Markup($"[{(level == ActivityLevel.Error ? "red" : "yellow")}]{LogLabel(level)}{Markup.Escape(OneLine(message, 300))}[/]"));
        if (state.Notice is { } notice) rows.Add(new Markup($"[yellow]{Markup.Escape(Clean(notice))}[/]"));
        else if (interactive && !state.IsFinal)
            rows.Add(new Markup($"[grey]{Lang.T("Ctrl+C batalkan · Esc lepas · v output tugas", "Ctrl+C cancel · Esc detach · v task output")}[/]"));
        return new Rows(rows);
    }

    // The pipeline is fixed, so a stage keeps its number whether or not an earlier one ran: Rangkuman stays 05.
    private static int PhaseNumber(ChatPhase phase) => (int)phase + 1;

    private static string PhaseLabel(ChatPhase phase) => phase switch
    {
        ChatPhase.Planning => "Planner",
        ChatPhase.Executing => Lang.T("Eksekusi", "Execution"),
        ChatPhase.Verifying => Lang.T("Verifikasi", "Verification"),
        ChatPhase.Testing => "Testing",
        _ => Lang.T("Rangkuman", "Summary")
    };

    private static string? PhaseModel(ChatPhase phase, ThreadDetailDto? detail) => phase switch
    {
        ChatPhase.Planning => detail?.PlannerModel,
        ChatPhase.Verifying => detail?.ReviewerModel,
        ChatPhase.Testing => detail?.TesterModel,
        ChatPhase.Wrapping => detail?.WrapperModel,
        _ => null
    };

    private static IEnumerable<(string Name, string Outcome, string? Text)> ChecksOf(ChatPhase phase, ChatThreadState state) =>
        phase is ChatPhase.Verifying or ChatPhase.Testing ? state.Checks.Where(c => (c.Name == "Testing") == (phase == ChatPhase.Testing)) : [];

    private static bool Failed(ChatPhase phase, ChatThreadState state) =>
        phase is ChatPhase.Executing or ChatPhase.Verifying && state.Tasks.Any(t => t.Status == ThreadTaskStatus.Failed && IsFixTask(t.TaskKey) == (phase == ChatPhase.Verifying))
        || ChecksOf(phase, state).Any(c => c.Outcome == "failed");

    private static bool Incomplete(ChatPhase phase, ChatThreadState state) =>
        phase is ChatPhase.Executing or ChatPhase.Verifying && state.Tasks.Any(t => NeedsAttention(t) && IsFixTask(t.TaskKey) == (phase == ChatPhase.Verifying))
        || ChecksOf(phase, state).Any(c => c.Outcome != "passed");

    private static bool NeedsAttention(ThreadTaskDto task) =>
        task.Status is ThreadTaskStatus.Failed or ThreadTaskStatus.Cancelled or ThreadTaskStatus.Skipped || !string.IsNullOrEmpty(task.Error);

    private static string LogLabel(ActivityLevel level) => level switch
    {
        ActivityLevel.Warning => Lang.T("Peringatan: ", "Warning: "),
        ActivityLevel.Error => Lang.T("Kesalahan: ", "Error: "),
        _ => string.Empty
    };

    private static string PlanningStats(ThreadDetailDto detail)
    {
        var times = new List<string>();
        if (detail.PlanningModelMs is { } model) times.Add($"Model {Seconds(model)}");
        if (detail.PlanningToolMs is { } tools) times.Add(Lang.T($"Alat {Seconds(tools)}", $"Tools {Seconds(tools)}"));
        if (detail.PlanningQueueMs is { } queue) times.Add(Lang.T($"Antre {Seconds(queue)}", $"Queued {Seconds(queue)}"));
        if (detail.TimeToFirstTaskMs is { } first) times.Add(Lang.T($"Tugas pertama {Seconds(first)}", $"First task {Seconds(first)}"));
        return string.Join(" / ", times);
    }

    private string Usage(ThreadDetailDto detail)
    {
        if (detail.InputTokens is { } input && detail.OutputTokens is { } output && (input > 0 || output > 0))
            return CliGraphics.Usage(input, output, detail.CachedInputTokens ?? 0, Rich);
        var total = detail.Summary.TotalTokens;
        var tokens = total > 0 ? Lang.T($"{Tokens(total)} token", $"{Tokens(total)} tokens") : string.Empty;
        return detail.PlannerCachedTokens > 0 ? $"{tokens}  Cache planner: {Tokens(detail.PlannerCachedTokens)}".TrimStart() : tokens;
    }

    private string Parallelism(ThreadSummaryDto? summary)
    {
        if (summary?.ExecutionWallMs is not > 0 || summary.ExecutionSumMs is not > 0) return string.Empty;
        var wall = summary.ExecutionWallMs.Value;
        var sum = summary.ExecutionSumMs.Value;
        var ratio = FormattableString.Invariant($"{(double)sum / wall:0.0}") + (Rich ? "×" : "x");
        var label = Lang.T($"Paralelisme {ratio}", $"Parallelism {ratio}");
        return Detailed || Options.Style == CliOutputStyle.Dashboard
            ? label + Lang.T($"  (total tugas {Seconds(sum)} / waktu nyata {Seconds(wall)})", $"  (task sum {Seconds(sum)} / wall {Seconds(wall)})") : label;
    }

    private static long? TaskDuration(ThreadTaskDto task, DateTime now) => task.Status == ThreadTaskStatus.Running && task.StartedAt is { } start
        ? (long)Math.Max(0, (now - start).TotalMilliseconds)
        : task.DurationMs ?? (task.StartedAt is { } from && task.CompletedAt is { } end && end >= from ? (long)(end - from).TotalMilliseconds : null);

    private static string TaskState(ThreadTaskDto task) => task.Status == ThreadTaskStatus.Pending && task.DependsOn is { Length: > 0 } deps
        ? Lang.T($"menunggu {deps}", $"waiting for {deps}") : TaskLabel(task.Status);

    private static string Counts(IReadOnlyList<ThreadTaskDto> tasks, bool fixes, out int finished)
    {
        finished = tasks.Count(t => t.Status is not (ThreadTaskStatus.Pending or ThreadTaskStatus.Running));
        var active = tasks.Count(t => t.Status == ThreadTaskStatus.Running && (t.NodeName is not null || t.Model is not null));
        var label = fixes ? Lang.T("Perbaikan", "Fixes") : Lang.T("Tugas", "Tasks");
        return $"{label} {finished}/{tasks.Count}" + (finished == tasks.Count ? string.Empty : Lang.T($"  Executor aktif: {active}", $"  Active executors: {active}"));
    }

    private void AddTasks(List<IRenderable> rows, IReadOnlyList<ThreadTaskDto> tasks, int width, ChatThreadState state, bool fixes)
    {
        var counts = Counts(tasks, fixes, out var finished);
        var barWidth = Math.Min(24, width - counts.Length - 5);
        var bar = barWidth >= 5 ? $"[cyan]{CliGraphics.Bar(finished, tasks.Count, barWidth)}[/]  " : "";
        rows.Add(new Markup($"   {bar}{counts}"));

        var now = DateTime.UtcNow;
        var show = Compact ? tasks.Where(NeedsAttention) : tasks;
        // A busy live view prioritizes work in flight and failures. The final report includes every row.
        if (!state.IsFinal && !Compact && tasks.Count > 8)
            show = tasks.OrderBy(t => t.Status == ThreadTaskStatus.Running || NeedsAttention(t) ? 0 : t.Status == ThreadTaskStatus.Pending ? 1 : 2).Take(8);
        var key = tasks.Max(t => t.TaskKey.Length);
        var modelWidth = Math.Min(24, tasks.Max(t => (t.Model ?? t.NodeName)?.Length ?? 0));
        var statusWidth = Math.Min(22, tasks.Max(t => TaskState(t).Length));
        var fileWidth = width - (key + modelWidth + statusWidth + 20);
        var inline = fileWidth >= 14;
        foreach (var task in show)
        {
            var status = OneLine(TaskState(task), 340);
            var color = TaskColor(task.Status);
            var duration = TaskDuration(task, now) is { } ms ? Seconds(ms) : "";
            var model = task.Model ?? task.NodeName ?? "";
            var path = Clean(FileOf(task));
            var lead = $"   [{color}]{TaskIcon(task.Status)}[/] {Markup.Escape(Clean(task.TaskKey).PadRight(key))} ";
            if (inline && status.Length <= statusWidth)
            {
                var file = ClientProgress.CompactPath(path, fileWidth);
                var modelCell = modelWidth > 0 ? OneLine(model, modelWidth).PadRight(modelWidth) : "";
                rows.Add(new Markup($"{lead}{Markup.Escape(file.PadRight(fileWidth))}  [grey]{Markup.Escape(modelCell)}[/]  [{color}]{Markup.Escape(status.PadRight(statusWidth))}[/] {duration,7}"));
            }
            else
            {
                var file = ClientProgress.CompactPath(path, Math.Max(8, width - key - 6));
                rows.Add(new Markup(lead + Markup.Escape(file)));
                rows.Add(new Markup($"     [{color}]{Markup.Escape(status)}[/]  {duration}  [grey]{Markup.Escape(Clean(model))}[/]"));
            }
            if (task.Error is { Length: > 0 } error) rows.Add(new Markup($"     [red]{Markup.Escape(OneLine(error, 300))}[/]"));
            if (Detailed) rows.Add(new Markup($"     [grey]{Markup.Escape(TaskDetail(task))}[/]"));
        }
        if (!state.IsFinal && !Compact && tasks.Count > 8) rows.Add(new Text(Lang.T($"   + {tasks.Count - 8} tugas lain", $"   + {tasks.Count - 8} more tasks")));
        if (!fixes && (!Compact || Options.Style == CliOutputStyle.Dashboard) && Parallelism(state.Detail?.Summary) is { Length: > 0 } speed)
            rows.Add(new Markup($"   [grey]{speed}[/]"));
        if (Options.Style == CliOutputStyle.Dashboard || Detailed && Rich)
            AddTimeline(rows, tasks, now, width, state.IsFinal);
    }

    private static string TaskDetail(ThreadTaskDto task)
    {
        var text = $"{task.Action}: {OneLine(task.Title, 140)}";
        if (task.Status != ThreadTaskStatus.Pending && task.DependsOn is { Length: > 0 } deps) text += Lang.T($" / setelah {deps}", $" / after {deps}");
        if (task.Attempts > 1) text += Lang.T($" / {task.Attempts} percobaan", $" / {task.Attempts} attempts");
        if (task.Tokens > 0) text += Lang.T($" / {Tokens(task.Tokens)} token", $" / {Tokens(task.Tokens)} tokens");
        if (task.Summary is { Length: > 0 } summary) text += " / " + OneLine(summary, 140);
        return Clean(text);
    }

    private static void AddTimeline(List<IRenderable> rows, IReadOnlyList<ThreadTaskDto> tasks, DateTime now, int width, bool final)
    {
        var spans = new List<(ThreadTaskDto Task, DateTime Start, DateTime End)>();
        foreach (var task in tasks)
        {
            if (task.StartedAt is not { } start) continue;
            var end = task.Status == ThreadTaskStatus.Running && !final ? now : task.CompletedAt;
            if (end > start) spans.Add((task, start, end.Value));
        }
        if (spans.Count == 0) return;
        var first = spans.Min(s => s.Start);
        var last = spans.Max(s => s.End);
        var keyWidth = spans.Max(s => s.Task.TaskKey.Length);
        var columns = Math.Clamp(width - keyWidth - 16, 6, 56);
        rows.Add(new Markup($"   [grey]{Lang.T("Linimasa", "Timeline")}  0s – {Seconds((long)(last - first).TotalMilliseconds)}[/]"));
        foreach (var (task, start, end) in spans.Take(final ? spans.Count : 8))
        {
            var bar = CliGraphics.Timeline(start, end, first, last, columns);
            var key = Markup.Escape(Clean(task.TaskKey).PadRight(keyWidth));
            rows.Add(new Markup($"   {key}  [grey]│[/][{TaskColor(task.Status)}]{bar}[/][grey]│[/] {Seconds((long)(end - start).TotalMilliseconds),7}"));
        }
    }

    private string PlainTask(ThreadTaskDto task)
    {
        var text = $"  {task.TaskKey} {TaskState(task)}: {task.Action} {FileOf(task)}";
        if ((task.Model ?? task.NodeName) is { Length: > 0 } model) text += " / " + model;
        if (TaskDuration(task, DateTime.UtcNow) is { } ms) text += " / " + Seconds(ms);
        if (task.Error is { Length: > 0 } error) text += " / " + OneLine(error, 300);
        if (Detailed) text += " / " + TaskDetail(task);
        return Clean(text);
    }

    private IEnumerable<string> PlainReport(ChatThreadState state)
    {
        foreach (var phase in state.Phases())
        {
            var status = phase.State switch
            {
                PhaseState.Stopped => StatusLabel(state.Status),
                PhaseState.Waiting => Lang.T("menunggu", "waiting"),
                PhaseState.Running => Lang.T("berjalan", "running"),
                _ when Failed(phase.Phase, state) => Lang.T("gagal", "failed"),
                _ when Incomplete(phase.Phase, state) => Lang.T("perlu perhatian", "needs attention"),
                _ => Lang.T("selesai", "done")
            };
            var model = !Compact && PhaseModel(phase.Phase, state.Detail) is { Length: > 0 } name ? " / " + Clean(name) : "";
            yield return $"{PhaseLabel(phase.Phase)}: {status}" + (phase.Ms is { } ms ? " / " + Seconds(ms) : "") + model;
            if (Detailed && phase.Phase is ChatPhase.Planning or ChatPhase.Testing)
            {
                var calls = phase.Phase == ChatPhase.Planning ? state.Activity : state.TesterActivity;
                foreach (var (at, text) in calls) yield return $"  {at:HH:mm:ss} {OneLine(text, 240)}";
                if (phase.Phase == ChatPhase.Planning && state.Detail is { } detail && PlanningStats(detail) is { Length: > 0 } timing) yield return "  " + timing;
            }
            if (phase.Phase is ChatPhase.Executing or ChatPhase.Verifying)
            {
                var fixes = phase.Phase == ChatPhase.Verifying;
                var tasks = state.Tasks.Where(t => IsFixTask(t.TaskKey) == fixes).ToList();
                if (tasks.Count > 0) yield return "  " + Counts(tasks, fixes, out _);
                foreach (var task in tasks.Where(t => !Compact || NeedsAttention(t))) yield return PlainTask(task);
                if (!Compact && !fixes && Parallelism(state.Detail?.Summary) is { Length: > 0 } speed) yield return "  " + speed;
            }
            foreach (var (check, outcome, text) in ChecksOf(phase.Phase, state))
                if (!Compact || outcome != "passed") yield return $"  {check}: {OutcomeLabel(outcome)}" + (text is null ? "" : " - " + Clean(text));
        }
        if (!Compact && state.Detail is { } snapshot && Usage(snapshot) is { Length: > 0 } usage) yield return usage;
        foreach (var (level, message) in state.Alerts) yield return LogLabel(level) + Clean(message);
    }
}
