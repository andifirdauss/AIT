using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Approvals;
using AIThread.Service.Orchestration;
using Spectre.Console;
using Spectre.Console.Rendering;
using static AIThread.Service.Orchestration.FinalReport;

namespace AIThread.UI.Hosting.Chat;

// One answer to a permission request: Key and Number pick it at once, Text is its inline Markdown label.
public sealed record ApprovalOption(char Key, char Number, ApprovalDecision Decision, string Text);

// The interactive terminal keeps a live phase report. Plain and redirected output stream changes without ANSI.
public sealed partial class ChatRenderer(bool rich)
{
    private static readonly string[] Spinner = ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    public CliOutputOptions Options { get; set; }
    public bool Rich => rich && Options.Style != CliOutputStyle.Plain;
    private bool Compact => Options.Detail == CliOutputDetail.Compact;
    private bool Detailed => Options.Detail == CliOutputDetail.Detailed;

    public bool Verbose { get; set; }

    // Stdout carries one JSON document: progress notes stay out of it. Errors still go to stderr.
    public bool Quiet { get; set; }

    public static ChatRenderer ForConsole(bool forcePlain) =>
        new(!forcePlain && !Console.IsOutputRedirected && AnsiConsole.Profile.Capabilities.Ansi)
        {
            Options = forcePlain ? new(CliOutputDetail.Detailed, CliOutputStyle.Plain) : default
        };

    public void Info(string text)
    {
        if (Quiet) return;
        if (Rich) AnsiConsole.MarkupLine($"[grey]{Markup.Escape(text)}[/]");
        else Console.Out.WriteLine(Clean(text));
    }

    public void Success(string text)
    {
        if (Rich) AnsiConsole.MarkupLine($"[green]{Markup.Escape(text)}[/]");
        else Console.Out.WriteLine(Clean(text));
    }

    public void Error(string text)
    {
        if (Rich) AnsiConsole.MarkupLine($"[red]{Markup.Escape(text)}[/]");
        else Console.Error.WriteLine(Clean(text));
    }

    public void Text(string text)
    {
        if (Rich) AnsiConsole.Write(new Text(text + "\n"));
        else Console.Out.WriteLine(Clean(text));
    }

    public void Banner(ProjectDto project, string baseUrl, string session)
    {
        var sessionLabel = Lang.T($"sesi {session}", $"session {session}");
        if (!Rich)
        {
            Console.Out.WriteLine($"AIT chat · {project.Name} ({project.RootPath}) · {baseUrl} · {sessionLabel}");
            return;
        }

        AnsiConsole.Write(new Rule($"[bold]AIT chat[/] [grey]·[/] {Markup.Escape(project.Name)}").LeftJustified().RuleStyle("grey"));
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(project.RootPath)} · {Markup.Escape(baseUrl)} · {Markup.Escape(sessionLabel)}[/]");
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(Lang.T("Ketik prompt lalu Enter. /help untuk perintah, /resume sesi lain, Ctrl+C keluar.", "Type a prompt and press Enter. /help for commands, /resume another session, Ctrl+C to quit."))}[/]");
        AnsiConsole.WriteLine();
    }

    // Where a resumed session stopped: its last turns (oldest first), each prompt with its result.
    public void Recap(ChatSessionDto session, IReadOnlyList<ThreadSummaryDto> turns, DateTime now)
    {
        var header = Lang.T($"Melanjutkan sesi {ChatSessions.Describe(session, now)}", $"Resuming session {ChatSessions.Describe(session, now)}");
        var hidden = session.Turns - turns.Count;
        if (!Rich)
        {
            Console.Out.WriteLine(header);
            foreach (var turn in turns) Console.Out.WriteLine($"  › {OneLine(turn.Prompt, 160)} [{StatusLabel(turn.Status)}]");
            return;
        }

        AnsiConsole.Write(new Rule($"[grey]{Markup.Escape(header)}[/]").LeftJustified().RuleStyle("grey"));
        if (hidden > 0)
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(Lang.T($"… {hidden} prompt sebelumnya", $"… {hidden} earlier prompt{(hidden == 1 ? "" : "s")}"))}[/]");
        foreach (var turn in turns)
        {
            AnsiConsole.MarkupLine($"[bold]›[/] {Markup.Escape(OneLine(turn.Prompt, 200))}");
            var result = turn.PlanSummary is { Length: > 0 } plan ? OneLine(plan, 200) : StatusLabel(turn.Status);
            AnsiConsole.MarkupLine($"  [{StatusColor(turn.Status)}]{Markup.Escape(Icon(turn.Status))}[/] [grey]{Markup.Escape(result)}[/]");
        }
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(Lang.T("Prompt berikutnya melanjutkan sesi ini; planner membaca giliran sebelumnya.", "The next prompt goes on with this session; the planner reads the earlier turns."))}[/]");
        AnsiConsole.WriteLine();
    }

    private static string OutcomeColor(string outcome) => outcome switch { "passed" => "green", "failed" => "red", _ => "yellow" };

    private static string OutcomeIcon(string outcome) => outcome switch { "passed" => "✓", "failed" => "✗", _ => "!" };

    public static string OutcomeLabel(string outcome) => outcome switch
    {
        "passed" => Lang.T("lolos", "passed"),
        "failed" => Lang.T("gagal", "failed"),
        "skipped" => Lang.T("dilewati", "skipped"),
        "unverified" => Lang.T("belum terverifikasi", "unverified"),
        "blocked" => Lang.T("terhambat", "blocked"),
        "fixed" => Lang.T("diperbaiki", "fixed"),
        "regression" => Lang.T("regresi", "regression"),
        "missing" => Lang.T("hilang", "missing"),
        "notfound" => Lang.T("tidak ditemukan", "not found"),
        "new-failing" => Lang.T("baru gagal", "new failure"),
        "failing" => Lang.T("gagal", "failing"),
        "failed-without-baseline" => Lang.T("gagal tanpa pembanding", "failed without baseline"),
        "preexisting" => Lang.T("gagal sebelumnya", "pre-existing failure"),
        "obsolete" => Lang.T("usang", "obsolete"),
        _ => outcome
    };

    // One change as a plain line. Keep -p line-oriented, including its tools and logs. Do not redraw via ANSI.
    public void Plain(ThreadChange change)
    {
        switch (change)
        {
            case ThreadChange.Status status:
                Console.Out.WriteLine($"[{StatusLabel(status.Value)}]{(!Compact && status.PlanSummary is { } summary ? " " + OneLine(summary, 300) : string.Empty)}");
                break;
            case ThreadChange.Tool tool when Detailed:
                Console.Out.WriteLine($"  {OneLine(tool.Name, 64)} {OneLine(tool.Detail, 200)}".TrimEnd());
                break;
            case ThreadChange.TaskChanged { Value: var task } when !Compact || NeedsAttention(task):
                Console.Out.WriteLine(PlainTask(task));
                break;
            case ThreadChange.Output output when Verbose:
                foreach (var line in Clean(output.Text).ReplaceLineEndings("\n").Split('\n').Where(l => l.Trim().Length > 0))
                    Console.Out.WriteLine($"    {Clean(output.Task?.TaskKey ?? "-")}: {line}");
                break;
            case ThreadChange.Git git when !Compact:
                Console.Out.WriteLine($"  git: {Clean(git.State)}");
                break;
            case ThreadChange.Log log when log.Level is ActivityLevel.Warning or ActivityLevel.Error || Detailed && log.Level != ActivityLevel.Debug:
                Console.Out.WriteLine($"  {LogLabel(log.Level)}{OneLine(log.Message, 300)}");
                break;
        }
    }

    // The rich report is left on screen by the follower before the wrapper answer. Plain output also needs a
    // snapshot here: the initial and final GET may be the only data available when SSE was disconnected.
    public void Summary(ThreadDetailDto detail, string url)
    {
        var status = detail.Summary.Status;
        var answer = Clean(detail.FinalResponse?.Trim() ?? string.Empty);
        var partial = status == ThreadStatus.Completed && (detail.Tasks.Any(NeedsAttention) || Checks(detail).Any(c => c.Outcome == "failed"));
        var label = partial ? Lang.T("Selesai sebagian", "Partly completed") : StatusLabel(status);
        var stats = new List<string>();
        if (detail.Summary.TotalMs is { } total) stats.Add(Seconds(total));
        if (detail.Tasks.Count > 0)
        {
            var count = detail.Tasks.Count(t => t.Status == ThreadTaskStatus.Succeeded);
            stats.Add(Lang.T($"{count}/{detail.Tasks.Count} tugas berhasil", $"{count}/{detail.Tasks.Count} tasks succeeded"));
        }
        if (detail.Summary.TotalTokens > 0) stats.Add(Lang.T($"{Tokens(detail.Summary.TotalTokens)} token", $"{Tokens(detail.Summary.TotalTokens)} tokens"));
        if (!Rich)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine($"== {label} ==");
            if (stats.Count > 0) Console.Out.WriteLine(string.Join(" / ", stats));
            var state = new ChatThreadState(detail.Summary.Id);
            state.Apply(detail);
            foreach (var line in PlainReport(state)) Console.Out.WriteLine(line);
            if (!string.IsNullOrWhiteSpace(detail.Error)) Error(detail.Error);
            if (answer.Length > 0) Console.Out.WriteLine(answer);
            Console.Out.WriteLine(url);
            return;
        }

        var color = partial ? "yellow" : StatusColor(status);
        var icon = partial ? "!" : Icon(status);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[{color} bold]{icon} {Markup.Escape(label)}[/]"
            + (stats.Count > 0 ? $" [grey]· {Markup.Escape(string.Join(" · ", stats))}[/]" : string.Empty));
        if (!string.IsNullOrWhiteSpace(detail.Error)) Error(Clean(detail.Error));
        if (answer.Length > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.Write(TerminalMarkdown.Render(answer));
        }
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[grey][link={url}]{Markup.Escape(url)}[/][/]");
        AnsiConsole.WriteLine();
    }

    // The permission card: what is asked, built from the request's parts. approval.Text is the reply written for a chat
    // (its own title, numbered options to reply with), which would repeat the card; the choices are the list of
    // ApprovalOptions the session draws below it.
    public void Approval(PendingApprovalDto approval, string url)
    {
        var title = Lang.T("AIT minta izin", "AIT asks for permission");

        if (!Rich)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine(title);
            if (!string.IsNullOrWhiteSpace(approval.Reason)) Console.Out.WriteLine(Clean(Inline(approval.Reason.Trim(), markup: false)));
            foreach (var item in approval.Items)
                Console.Out.WriteLine(Clean($"- {ApprovalRequest.KindLabel(item.Kind)}: {item.Target}{(item.Detail is { Length: > 0 } d ? " - " + d.Trim() : string.Empty)}"));
            Console.Out.WriteLine(url);
            return;
        }

        var body = new List<IRenderable>();
        if (!string.IsNullOrWhiteSpace(approval.Reason)) body.Add(new Markup(Inline(approval.Reason.Trim(), markup: true)));
        foreach (var item in approval.Items)
        {
            body.Add(new Text(string.Empty));
            body.Add(new Markup($"[bold]{Markup.Escape(ApprovalRequest.KindLabel(item.Kind))}[/]"));
            body.Add(new Padder(new Markup($"[cyan]{Markup.Escape(item.Target)}[/]"), new Padding(2, 0, 0, 0)));
            if (item.Detail is { Length: > 0 } detail) body.Add(new Padder(new Markup($"[grey]{Markup.Escape(detail.Trim())}[/]"), new Padding(2, 0, 0, 0)));
        }

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(new Rows(body)).Header(Markup.Escape(title)).BorderColor(Spectre.Console.Color.Yellow).Padding(1, 0));
    }

    // The choices of a permission request in the order of the chat card, each with its key and the number of that card
    // (1-5), which both answer it directly.
    public static IReadOnlyList<ApprovalOption> ApprovalOptions(PendingApprovalDto approval)
    {
        var options = new List<ApprovalOption> { new('y', '1', ApprovalDecision.Once, Lang.T("**Izinkan sekali** — hanya untuk aksi ini", "**Allow once** — for this action only")) };
        if (approval.Items.Any(i => i.Kind == ApprovalKind.TeamOverlap))
        {
            options[0] = new('y', '1', ApprovalDecision.Once, Lang.T("**Tetap lanjut** — hanya rencana ini", "**Continue anyway** — only this plan"));
            options.Insert(0, new('w', '7', ApprovalDecision.WaitForTeam, Lang.T("**Tunggu tim** — maksimal dua menit", "**Wait for team** — up to two minutes")));
            if (approval.AllowIndependent) options.Add(new('i', '8', ApprovalDecision.Independent, Lang.T("**Kerjakan bagian lain dulu**", "**Independent tasks first**")));
            if (approval.SeparateBranch is { } branch) options.Add(new('b', '9', ApprovalDecision.SeparateBranch,
                Lang.T($"**Buat dan pindah ke branch** `{branch}`", $"**Create and switch to branch** `{branch}`")));
        }
        if (approval.AllowRehearse)
            options.Insert(0, new('l', '6', ApprovalDecision.Rehearse, Lang.T("**Latihan lokal dulu** (disarankan) — coba perubahan di salinan SQLite lokal; AIT bertanya lagi sesudahnya",
                "**Rehearse locally first** (suggested) — try the change on a local SQLite copy; AIT asks again afterwards")));
        if (approval.AllowAlways)
            options.Add(new('a', '2', ApprovalDecision.Always, Lang.T("**Izinkan selalu** — disimpan di mesin ini untuk project ini (cabut di Project → Detail → Izin AIT)",
                "**Always allow** — saved on this machine for this project (revoke in Project → Detail → AIT permissions)")));
        if (approval.AllowPattern)
        {
            var patterns = string.Join(", ", approval.Items.Where(i => i.Pattern is not null).Select(i => $"`{i.Pattern}`").Distinct());
            options.Add(new('p', '4', ApprovalDecision.AlwaysPattern, Lang.T($"**Izinkan selalu untuk pola** {patterns} — perintah lain yang diawali kata yang sama juga diizinkan",
                $"**Always allow the pattern** {patterns} — other commands starting with the same words are allowed too")));
        }
        if (approval.AllowAll)
            options.Add(new('s', '5', ApprovalDecision.AlwaysAll, Lang.T("**Izinkan semua perintah di project ini** — termasuk hapus/push/publish (file kredensial tetap ditolak)",
                "**Allow all commands in this project** — deleting/pushing/publishing included (credential files stay refused)")));
        options.Add(new('n', '3', ApprovalDecision.Deny, Lang.T("**Tolak**", "**Deny**")));
        return options;
    }

    // Inline Markdown (**bold**, `code`, *italic*, [text](url)) as Spectre markup, or as plain text without the marks
    // (a link keeps its url in parentheses).
    public static string Inline(string markdown, bool markup)
    {
        var result = new System.Text.StringBuilder();
        var last = 0;
        foreach (System.Text.RegularExpressions.Match match in InlineMarks().Matches(markdown))
        {
            result.Append(markup ? Markup.Escape(markdown[last..match.Index]) : markdown[last..match.Index]);
            var groups = match.Groups;
            if (groups["bold"].Success) result.Append(markup ? $"[bold]{Markup.Escape(groups["bold"].Value)}[/]" : groups["bold"].Value);
            else if (groups["code"].Success) result.Append(markup ? $"[cyan]{Markup.Escape(groups["code"].Value)}[/]" : groups["code"].Value);
            else if (groups["italic"].Success) result.Append(markup ? $"[italic]{Markup.Escape(groups["italic"].Value)}[/]" : groups["italic"].Value);
            else
                result.Append(markup
                    ? $"[link={Markup.Escape(groups["url"].Value)}]{Markup.Escape(groups["text"].Value)}[/]"
                    : $"{groups["text"].Value} ({groups["url"].Value})");
            last = match.Index + match.Length;
        }
        result.Append(markup ? Markup.Escape(markdown[last..]) : markdown[last..]);
        return result.ToString();
    }

    // Italic needs a non-space right inside both stars and no word character outside them ("2 * 3 * 4" stays text).
    [System.Text.RegularExpressions.GeneratedRegex(@"\*\*(?<bold>[^*\n]+?)\*\*|`(?<code>[^`\n]+)`|\[(?<text>[^\]\n]+)\]\((?<url>[^)\s]+)\)|(?<![\w*])\*(?<italic>[^*\s](?:[^*\n]*[^*\s])?)\*(?![\w*])")]
    private static partial System.Text.RegularExpressions.Regex InlineMarks();

    // Build/review, unit tests and Auto Testing from the thread's reports (outcome, plus a short note).
    public static IEnumerable<(string Name, string Outcome, string? Text)> Checks(ThreadDetailDto detail) => ReadChecks(detail, expand: false);

    internal static IEnumerable<(string Name, string Outcome, string? Text)> DisplayChecks(ThreadDetailDto detail) => ReadChecks(detail, expand: true);

    // The JSON thread command keeps the original aggregate checks. Chat additionally shows the latest real
    // build and review, which may be in different rounds if a command could not run a second time.
    private static IEnumerable<(string Name, string Outcome, string? Text)> ReadChecks(ThreadDetailDto detail, bool expand)
    {
        if (Report(detail.VerificationJson) is { } verification && Outcome(verification) is { } verified)
        {
            var command = Field(verification, "command");
            yield return (Lang.T("Verifikasi", "Verification"), verified, expand ? Field(verification, "reason") ?? command : command);
            if (expand && verification.TryGetProperty("rounds", out var rounds) && rounds.ValueKind == JsonValueKind.Array)
            {
                JsonElement build = default, review = default;
                foreach (var round in rounds.EnumerateArray())
                {
                    if (round.ValueKind != JsonValueKind.Object) continue;
                    if (round.TryGetProperty("build", out var b) && b.ValueKind == JsonValueKind.Object) build = b;
                    if (round.TryGetProperty("review", out var r) && r.ValueKind == JsonValueKind.Object) review = r;
                }
                if (build.ValueKind == JsonValueKind.Object && Field(build, "status") is { } result)
                {
                    var note = Field(build, "headline");
                    if (result != "passed" && build.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
                        note = errors[0].ToString();
                    if (long.TryParse(Field(build, "durationMs"), out var ms)) note = $"{Seconds(ms)} {note}".TrimEnd();
                    yield return ("Build", result is "passed" or "failed" ? result : "unverified", note);
                }
                if (review.ValueKind == JsonValueKind.Object && bool.TryParse(Field(review, "approved"), out var approved))
                {
                    var error = Field(review, "error");
                    yield return (Lang.T("Tinjauan kode", "Code review"), error is not null ? "unverified" : approved ? "passed" : "failed", error ?? Field(review, "summary"));
                }
            }
        }

        if (Report(detail.UnitTestJson) is { } unit && Outcome(unit) is { } unitOutcome)
        {
            string? counts = null;
            if (unit.TryGetProperty("tests", out var tests) && tests.ValueKind == JsonValueKind.Array && tests.GetArrayLength() > 0)
                counts = string.Join(", ", tests.EnumerateArray()
                    .Where(t => t.ValueKind == JsonValueKind.Object)
                    .Select(t => ChatThreadState.Text(t, "verdict") ?? "?")
                    .GroupBy(v => v)
                    .Select(g => $"{g.Count()} {OutcomeLabel(g.Key)}"));
            var note = counts ?? Field(unit, "summary");
            if (expand && detail.UnitTestMs is { } duration) note = $"{Seconds(duration)} {note}".TrimEnd();
            yield return (Lang.T("Unit test", "Unit tests"), unitOutcome, note);
        }

        if (Report(detail.TestingJson) is { } testing && Outcome(testing) is { } tested)
            yield return ("Testing", tested, expand ? Field(testing, "error") ?? Field(testing, "summary") : Field(testing, "summary"));
    }

    private static JsonElement? Report(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Outcome(JsonElement report) => ChatThreadState.Text(report, "outcome");

    private static string? Field(JsonElement report, string name) =>
        ChatThreadState.Text(report, name) is { Length: > 0 } value ? OneLine(value, 160) : null;

    public static string StatusLabel(ThreadStatus status) => status switch
    {
        ThreadStatus.Pending => Lang.T("Menunggu giliran", "Pending"),
        ThreadStatus.Planning => Lang.T("Merencanakan", "Planning"),
        ThreadStatus.Executing => Lang.T("Mengerjakan tugas", "Running tasks"),
        ThreadStatus.Verifying => Lang.T("Verifikasi (build, review, unit test)", "Verifying (build, review, unit tests)"),
        ThreadStatus.Testing => Lang.T("Testing aplikasi", "Testing the app"),
        ThreadStatus.Wrapping => Lang.T("Menyusun jawaban", "Writing the answer"),
        ThreadStatus.Completed => Lang.T("Selesai", "Completed"),
        ThreadStatus.Failed => Lang.T("Gagal", "Failed"),
        ThreadStatus.Cancelled => Lang.T("Dibatalkan", "Cancelled"),
        ThreadStatus.AwaitingInput => Lang.T("Menunggu developer", "Waiting for the developer"),
        ThreadStatus.RolledBack => Lang.T("Perubahan dibatalkan (rollback)", "Rolled back"),
        _ => status.ToString()
    };

    private static string TaskLabel(ThreadTaskStatus status) => status switch
    {
        ThreadTaskStatus.Pending => Lang.T("menunggu", "pending"),
        ThreadTaskStatus.Running => Lang.T("berjalan", "running"),
        ThreadTaskStatus.Succeeded => Lang.T("berhasil", "succeeded"),
        ThreadTaskStatus.Failed => Lang.T("gagal", "failed"),
        ThreadTaskStatus.Skipped => Lang.T("dilewati", "skipped"),
        ThreadTaskStatus.Cancelled => Lang.T("dibatalkan", "cancelled"),
        _ => status.ToString()
    };

    private static string Icon(ThreadStatus status) => status switch
    {
        ThreadStatus.Completed => "✓",
        ThreadStatus.Failed => "✗",
        ThreadStatus.Cancelled or ThreadStatus.RolledBack => "⏹",
        ThreadStatus.AwaitingInput => "⏸",
        _ => "•"
    };

    private static string StatusColor(ThreadStatus status) => status switch
    {
        ThreadStatus.Completed => "green",
        ThreadStatus.Failed => "red",
        ThreadStatus.Cancelled or ThreadStatus.RolledBack or ThreadStatus.AwaitingInput => "yellow",
        _ => "cyan"
    };

    private static string TaskIcon(ThreadTaskStatus status) => status switch
    {
        ThreadTaskStatus.Pending => "○",
        ThreadTaskStatus.Running => "●",
        ThreadTaskStatus.Succeeded => "✓",
        ThreadTaskStatus.Failed => "✗",
        ThreadTaskStatus.Skipped => "↷",
        ThreadTaskStatus.Cancelled => "⏹",
        _ => "?"
    };

    private static string TaskColor(ThreadTaskStatus status) => status switch
    {
        ThreadTaskStatus.Running => "cyan",
        ThreadTaskStatus.Succeeded => "green",
        ThreadTaskStatus.Failed => "red",
        ThreadTaskStatus.Pending or ThreadTaskStatus.Skipped or ThreadTaskStatus.Cancelled => "yellow",
        _ => "grey"
    };

    public static string FileOf(ThreadTaskDto task) =>
        task.TargetPath is { Length: > 0 } target ? $"{task.FilePath} → {target}" : task.FilePath;

    private static string Seconds(long ms) => ms < 60_000 ? FormattableString.Invariant($"{ms / 1000d:0.0}s") : $"{ms / 60_000}m{ms / 1000 % 60:00}s";

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:\x1B\[|\x9B)[0-?]*[ -/]*[@-~]|[\x00-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F]")]
    private static partial System.Text.RegularExpressions.Regex TerminalControls();

    private static string Clean(string text) => TerminalControls().Replace(text, string.Empty);

    private static string OneLine(string text, int max)
    {
        var line = Clean(text).ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        if (line.Length <= max) return line;
        var cut = max - 1;
        if (cut > 0 && char.IsHighSurrogate(line[cut - 1])) cut--;
        return line[..cut] + "…";
    }
}
