using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using AIThread.API.Controllers;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Images;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using AIThread.UI.Hosting.Chat;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace AIThread.Tests;

public class ChatTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16];
    private static readonly byte[] Bmp = [(byte)'B', (byte)'M', 0, 0, 0, 0];

    private static ChatImage Image(string name = "a.png") => new(name, "image/png", Png);

    // ---- SSE ----

    [Fact]
    public async Task Sse_events_are_read_with_type_payload_and_thread()
    {
        var threadId = Guid.NewGuid();
        var stream = $$"""
            : comment
            event: thread.updated
            data: {"data":{"id":"{{threadId}}","status":"Executing"},"threadId":"{{threadId}}","timestamp":"2026-10-29T10:00:00Z"}

            event: ping
            data: {"data":null,"threadId":null,"timestamp":"2026-10-29T10:00:01Z"}

            event: task.output
            data: {"data":{"text":"a",
            data: "taskId":"x"},"threadId":"{{threadId}}","timestamp":"2026-10-29T10:00:02Z"}
            """;

        var events = new List<AppEvent>();
        await foreach (var evt in ChatApiClient.ReadEventsAsync(new StringReader(stream), CancellationToken.None)) events.Add(evt);

        Assert.Equal(["thread.updated", "ping", "task.output"], events.Select(e => e.Type));
        Assert.Equal(threadId, events[0].ThreadId);
        Assert.Equal("Executing", ((JsonElement)events[0].Data!).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, ((JsonElement)events[1].Data!).ValueKind);
        // Data lines are joined with a newline; the last event needs no blank line before the end.
        Assert.Equal("x", ((JsonElement)events[2].Data!).GetProperty("taskId").GetString());
    }

    [Fact]
    public async Task Sse_data_that_is_not_json_keeps_the_event_without_data()
    {
        var events = new List<AppEvent>();
        await foreach (var evt in ChatApiClient.ReadEventsAsync(new StringReader("event: thread.updated\ndata: not json\n\n"), CancellationToken.None)) events.Add(evt);

        var only = Assert.Single(events);
        Assert.Equal("thread.updated", only.Type);
        Assert.Null(only.Data);
    }

    // ---- Stages and rendering ----

    private static readonly DateTime Start = new(2026, 12, 30, 3, 0, 0, DateTimeKind.Utc);

    private static ThreadProgressDto Progress(ThreadStatus status = ThreadStatus.Planning) =>
        new(Guid.NewGuid(), "repo", status, Start, null, null, null, null, null, null, null, null, [], null, 0, null,
            new(Start, Start, "Reading source", "First.cs"), true);

    private static string Frame(ChatThreadState state, DateTime now, int width = 120, int height = 24) =>
        Render(new ChatRenderer(true).Progress(state, now, width, height), width);

    private static ThreadTaskDto TaskOf(string key, ThreadTaskStatus status, long? ms = null) =>
        new(Guid.NewGuid(), key, int.Parse(key[^1..]), "Change " + key, $"src/{key}.cs", "edit", null, "", null, status, "exec-1", "model-x", 1, "done", null, null, 0, null, null, ms);

    private static ThreadDetailDto Detail(ThreadStatus status, IReadOnlyList<ThreadTaskDto> tasks, string? answer = null, long? planningMs = null,
        long? verificationMs = null, string? verificationJson = null) =>
        new(new ThreadSummaryDto(Guid.NewGuid(), null, "P", ThreadSource.Dashboard, null, "prompt", status, "Change two files", tasks.Count, 0, 0, 45_200, 3_000, 3_000, 23_456,
                DateTime.UtcNow, null),
            null, answer, null, "planner-x", "wrapper-x", 3, 0, 0, 0, planningMs, null, null, tasks,
            VerificationMs: verificationMs, VerificationJson: verificationJson);

    private static string Render(IRenderable renderable, int width = 120)
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),
            Interactive = InteractionSupport.No
        });
        console.Profile.Width = width;
        console.Write(renderable);
        return writer.ToString();
    }

    [Fact]
    public async Task Dedicated_feed_reads_complete_snapshots_and_ignores_ping_for_inactivity()
    {
        using var language = Lang.Use("en");
        var p = Progress();
        var stream = $"event: progress\ndata: {JsonSerializer.Serialize(p, ChatApiClient.Json)}\n\nevent: ping\ndata: {{}}\n\n";
        var state = new ChatThreadState(p.ThreadId);
        await foreach (var evt in ChatApiClient.ReadEventsAsync(new StringReader(stream), CancellationToken.None))
            if (evt.Type == "progress") state.Apply(((JsonElement)evt.Data!).Deserialize<ThreadProgressDto>(ChatApiClient.Json)!, Start.AddSeconds(20));
        Assert.Contains("Last activity 30s ago · First.cs", Frame(state, Start.AddSeconds(30)));
    }

    [Fact]
    public void Short_answer_skips_the_panel_and_an_explicit_history_still_works()
    {
        using var language = Lang.Use("en");
        var p = Progress(ThreadStatus.Completed) with { PlanningMs = 950, CompletedAt = Start.AddMilliseconds(950), Activity = null };
        var live = new ChatThreadState(p.ThreadId);
        live.Apply(p, Start.AddMilliseconds(950));
        Assert.Empty(Frame(live, Start.AddSeconds(3)).Trim());
        var history = new ChatThreadState(p.ThreadId, history: true);
        history.Apply(p, Start.AddDays(1));
        Assert.Contains("Completed", Frame(history, Start.AddDays(1)));
    }

    [Fact]
    public void Live_delay_activity_and_idle_deadlines_use_server_times_not_pings_or_draws()
    {
        using var language = Lang.Use("en");
        var p = Progress();
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start.AddSeconds(1));
        Assert.DoesNotContain("Planner", Frame(state, Start.AddMilliseconds(1999)));
        Assert.True(state.ShouldDraw(Start.AddMilliseconds(1999)));
        Assert.True(state.ShouldDraw(Start.AddSeconds(2)));
        var two = Frame(state, Start.AddSeconds(2));
        Assert.Contains("Planner", two);
        Assert.Contains("Reading source · 2s", two);
        Assert.DoesNotContain("First.cs", Frame(state, Start.AddMilliseconds(4999)));
        Assert.Contains("First.cs", Frame(state, Start.AddSeconds(5)));
        state.Apply(p, Start.AddSeconds(29));
        Assert.DoesNotContain("Last activity", Frame(state, Start.AddMilliseconds(29999)));
        Assert.Contains("Last activity 30s ago", Frame(state, Start.AddSeconds(30)));
        state.Apply(p with { Activity = new(Start, Start.AddSeconds(32), "Reading tests", "Second.cs") }, Start.AddSeconds(32));
        var resumed = Frame(state, Start.AddSeconds(33));
        Assert.DoesNotContain("Last activity", resumed);
        Assert.Contains("Second.cs", resumed);
        Assert.Contains("Reading tests · 33s", resumed);
    }

    [Fact]
    public void Urgent_events_and_transitions_bypass_coalescing_but_same_stage_chatter_does_not()
    {
        using var language = Lang.Use("en");
        var p = Progress();
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start);
        Assert.True(state.ShouldDraw(Start));
        state.Apply(p with { Activity = new(Start, Start, "Reading more") }, Start.AddMilliseconds(100));
        Assert.False(state.ShouldDraw(Start.AddMilliseconds(499)));
        Assert.True(state.ShouldDraw(Start.AddMilliseconds(500)));
        state.Apply(p with { Activity = new(Start, Start, "Switched to fallback", "Busy", true) }, Start.AddMilliseconds(600));
        Assert.True(state.ShouldDraw(Start.AddMilliseconds(600)));
        Assert.Contains("Switched to fallback", Frame(state, Start.AddMilliseconds(600)));
        var next = Start.AddMilliseconds(700);
        state.Apply(p with { Status = ThreadStatus.Verifying, PlanningMs = 700, Activity = new(next, next, "Build") }, next);
        Assert.True(state.ShouldDraw(next));
        Assert.Contains("Build · 2s", Frame(state, next.AddSeconds(2)));
        Assert.DoesNotContain("Testing", Frame(state, next.AddSeconds(2)));
    }

    [Fact]
    public void Detached_or_resumed_history_uses_the_supplied_id_and_total_not_sum_of_stages()
    {
        using var language = Lang.Use("en");
        var p = Progress(ThreadStatus.Completed) with
        {
            CompletedAt = Start.AddSeconds(17), PlanningMs = 12_000, ExecutionMs = 10_000, VerificationMs = 4000,
            Verification = "Build passed", FixRounds = 2, PlannedTasks = 1, Activity = null, Testing = "testing skipped",
            Tasks = [new("T1", "src/[Main].cs", ThreadTaskStatus.Succeeded, Start.AddSeconds(2), Start.AddSeconds(12), false)]
        };
        var state = new ChatThreadState(p.ThreadId, history: true);
        Assert.True(state.Apply(p, Start.AddDays(1)));
        Assert.False(state.Apply(p with { ThreadId = Guid.NewGuid(), Project = "foreign" }, Start.AddDays(1)));
        var text = Frame(state, Start.AddDays(1));
        Assert.Contains(ChatRenderer.Identity(p.Project, p.ThreadId), text);
        Assert.Contains("1 task · 12s", text);
        Assert.Contains("1/1 succeeded · 10s", text);
        Assert.Contains("2 fix rounds", text);
        Assert.Contains("Build passed", text);
        Assert.Contains("testing skipped", text);
        Assert.DoesNotContain("✓  Testing", text);
        Assert.Contains("[Main].cs", text);
        Assert.Contains("Completed · 17s", text);
        Assert.DoesNotContain("foreign", text);
        Assert.DoesNotContain("Reading source", text);
    }

    [Theory]
    [InlineData(ThreadStatus.Failed, "Failed")]
    [InlineData(ThreadStatus.Cancelled, "Cancelled")]
    [InlineData(ThreadStatus.AwaitingInput, "Waiting for the developer")]
    public void Terminal_history_does_not_invent_absent_times_or_animate(ThreadStatus status, string label)
    {
        using var language = Lang.Use("en");
        var p = Progress(status) with { Activity = null };
        var state = new ChatThreadState(p.ThreadId, history: true);
        state.Apply(p, Start);
        Assert.True(state.ShouldDraw(Start));
        Assert.False(state.ShouldDraw(Start.AddSeconds(5)));
        var text = Frame(state, Start.AddSeconds(50));
        Assert.Contains(label, text);
        Assert.DoesNotContain("50s", text);
        Assert.DoesNotContain("Planner", text);
        Assert.DoesNotContain("Last activity", text);
    }

    [Theory]
    [InlineData(ThreadStatus.AwaitingInput)]
    [InlineData(ThreadStatus.Completed)]
    public void Restore_details_wrap_only_in_explicit_history(ThreadStatus status)
    {
        using var language = Lang.Use("en");
        var p = Progress(status) with
        {
            Enabled = false, Activity = null,
            RestoreWarnings = ["4 unit tests not restored", "UT-0001, UT-0002, UT-0003, UT-0004", "Check the original working copy."]
        };
        var history = new ChatThreadState(p.ThreadId, history: true);
        history.Apply(p, Start);
        var text = Frame(history, Start, width: 22);
        Assert.Contains("4 unit tests not restored", string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries)));
        Assert.Contains("UT-0001", text);
        Assert.Contains("UT-0004", text);
        Assert.Contains("copy.", text);
        var live = new ChatThreadState(p.ThreadId);
        live.Apply(p, Start);
        Assert.DoesNotContain("UT-0001", Frame(live, Start));
    }

    [Fact]
    public void Active_progress_and_escape_reuse_the_monitor_and_never_detach_or_reset_time()
    {
        using var language = Lang.Use("en");
        var p = Progress() with { Enabled = false };
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start);
        Assert.DoesNotContain("Planner", Frame(state, Start.AddSeconds(10)));
        foreach (var c in "/progress") Assert.True(state.HandleKey(new(c, ConsoleKey.NoName, false, false, false)));
        Assert.True(state.HandleKey(new('\r', ConsoleKey.Enter, false, false, false)));
        Assert.True(state.Overlay);
        Assert.Contains("Running · 11s", Frame(state, Start.AddSeconds(11)));
        var escape = new ConsoleKeyInfo('\u001b', ConsoleKey.Escape, false, false, false);
        Assert.True(state.HandleKey(escape));
        Assert.False(state.Overlay);
        Assert.False(state.HandleKey(escape));
        state.Apply(p with { Enabled = true }, Start.AddSeconds(12));
        Assert.Contains("Reading source · 13s", Frame(state, Start.AddSeconds(13)));
        Assert.Empty(ChatRenderer.StaticProgress(p with { Status = ThreadStatus.Completed, PlanningMs = 10 }, new HashSet<ThreadStatus>(), 78));
    }

    [Fact]
    public void Typed_progress_consumes_permission_shortcuts_until_the_local_command_ends()
    {
        var state = new ChatThreadState(Guid.NewGuid());
        foreach (var c in "/progress") Assert.True(state.HandleKey(new(c, ConsoleKey.NoName, false, false, false)));
        Assert.True(state.HandleKey(new('\r', ConsoleKey.Enter, false, false, false)));
        Assert.True(state.Overlay);
        Assert.True(state.HandleKey(new('\u001b', ConsoleKey.Escape, false, false, false)));
        Assert.False(state.HandleKey(new('p', ConsoleKey.P, false, false, false)));
    }

    [Fact]
    public void Scrolling_a_tall_history_reveals_the_first_task_without_restarting_the_timer()
    {
        using var language = Lang.Use("en");
        var p = Progress(ThreadStatus.Completed) with
        {
            CompletedAt = Start.AddSeconds(22), PlanningMs = 1000, ExecutionMs = 20000,
            Tasks = Enumerable.Range(1, 12).Select(i => new ProgressTaskDto($"T{i}", $"File{i}.cs", ThreadTaskStatus.Succeeded,
                Start.AddSeconds(i), Start.AddSeconds(i + 2), false)).ToArray()
        };
        var state = new ChatThreadState(p.ThreadId, history: true);
        state.Apply(p, Start.AddDays(1));
        var bottom = Frame(state, Start.AddDays(1), height: 7);
        Assert.Contains("Completed · 22s", bottom);
        Assert.DoesNotContain("File1.cs", bottom);
        for (var i = 0; i < 15; i++) state.HandleKey(new('\0', ConsoleKey.UpArrow, false, false, false));
        var top = Frame(state, Start.AddDays(1), height: 7);
        Assert.Contains("File1.cs", top);
        Assert.Contains("Esc close", top);
        Assert.DoesNotContain("File12.cs", top);
    }

    [Fact]
    public void Disconnection_freezes_the_last_known_snapshot_without_claiming_the_work_failed()
    {
        using var language = Lang.Use("en");
        var p = Progress();
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start.AddSeconds(7));
        state.Disconnect();
        var disconnected = Frame(state, Start.AddSeconds(40));
        Assert.Contains("Monitor disconnected", disconnected);
        Assert.Contains("Reading source · 7s", disconnected);
        Assert.DoesNotContain("Failed", disconnected);
        state.Apply(p, Start.AddSeconds(41));
        var resumed = Frame(state, Start.AddSeconds(42));
        Assert.DoesNotContain("Monitor disconnected", resumed);
        Assert.Contains("Reading source · 42s", resumed);
    }

    [Fact]
    public void Parallel_execution_does_not_complete_the_planner_or_assume_a_total()
    {
        using var language = Lang.Use("en");
        var p = Progress() with { Tasks = [new("T1", "a.cs", ThreadTaskStatus.Running, Start, null, false),
            new("T2", "b.cs", ThreadTaskStatus.Pending, null, null, false)] };
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start);
        var text = Frame(state, Start.AddSeconds(10));
        Assert.Contains("Parallel execution · 1 running", text);
        Assert.Contains("a.cs", text);
        Assert.DoesNotContain("b.cs", text);
        Assert.DoesNotContain("✓", text);
        Assert.DoesNotContain("/2", text);
        Assert.DoesNotContain("First.cs", text);
    }

    [Fact]
    public void Narrow_timeline_keeps_relative_start_offsets_and_disambiguates_duplicate_files()
    {
        using var language = Lang.Use("en");
        var p = Progress(ThreadStatus.Verifying) with { Activity = new(Start.AddSeconds(5), Start.AddSeconds(5), "Review"),
            PlanningMs = 2000, ExecutionMs = 3000, PlannedTasks = 3, Tasks = [
                new("T1", "src/one/Config.cs", ThreadTaskStatus.Succeeded, Start, Start.AddSeconds(4), false),
                new("T2", "src/two/Config.cs", ThreadTaskStatus.Succeeded, Start.AddSeconds(2), Start.AddSeconds(4), false),
                new("T3", "very/long/path/AnExtremelyLongConfigurationFileName.cs", ThreadTaskStatus.Succeeded, Start, Start.AddSeconds(3), false),
                new("V1-1", "src/one/Config.cs", ThreadTaskStatus.Running, Start.AddSeconds(6), null, true)] };
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start);
        var lines = Frame(state, Start.AddSeconds(10), 40).ReplaceLineEndings("\n").Split('\n');
        var first = lines.Single(l => l.Contains("T1"));
        var second = lines.Single(l => l.Contains("T2"));
        Assert.Contains("one/Config.cs", first);
        Assert.Contains("two/Config.cs", second);
        Assert.True(first.IndexOf('─') >= 0 && first.IndexOf('─') < second.IndexOf('─'));
        Assert.Contains(".cs", lines.Single(l => l.Contains("T3")));
        Assert.DoesNotContain(lines, l => l.Contains("V1-1"));
        Assert.All(lines, l => Assert.True(l.Length <= 40, l));
    }

    [Fact]
    public void Fix_round_does_not_reopen_execution_and_missing_stage_times_are_labelled_as_observed()
    {
        using var language = Lang.Use("en");
        var detail = Detail(ThreadStatus.Executing, [TaskOf("T1", ThreadTaskStatus.Succeeded) with { StartedAt = Start, CompletedAt = Start.AddSeconds(2) },
            TaskOf("V1-1", ThreadTaskStatus.Running) with { StartedAt = Start.AddSeconds(4) }]);
        var p = ChatThreadState.Snapshot(detail) with { CreatedAt = Start };
        var state = new ChatThreadState(p.ThreadId);
        state.Apply(p, Start.AddSeconds(8));
        var text = Frame(state, Start.AddSeconds(11));
        Assert.Contains("Verification", text);
        Assert.Contains("observed 3s", text);
        Assert.Contains("Fix round 1", text);
        Assert.Contains("1/1 succeeded", text);
        Assert.DoesNotContain("V1-1", text);
    }

    [Fact]
    public void Static_snapshots_emit_each_finished_stage_once_without_model_tokens_or_deltas()
    {
        using var language = Lang.Use("en");
        var detail = Detail(ThreadStatus.Completed, [TaskOf("T1", ThreadTaskStatus.Succeeded) with { StartedAt = Start, CompletedAt = Start.AddSeconds(3) }],
            planningMs: 1000, verificationMs: 2000, verificationJson: """{"outcome":"passed","command":"dotnet build --long"}""");
        var p = ChatThreadState.Snapshot(detail);
        var printed = new HashSet<ThreadStatus>();
        var lines = ChatRenderer.StaticProgress(p, printed, 78).ToList();
        Assert.Empty(ChatRenderer.StaticProgress(p, printed, 78));
        Assert.Single(lines, line => line.Contains("T1.cs"));
        Assert.Single(lines, line => line.Contains("Planner"));
        Assert.DoesNotContain(lines, line => line.Contains("model-x") || line.Contains("planner-x") || line.Contains("dotnet") || line.Contains("token") || line.Contains('\u001b'));
    }

    [Fact]
    public void Final_problems_preserve_unresolved_findings_and_skipped_checks_not_previous_attempts()
    {
        using var language = Lang.Use("en");
        var detail = Detail(ThreadStatus.Completed, [TaskOf("T2", ThreadTaskStatus.Failed) with { Error = "file locked" }],
            verificationJson: """{"outcome":"failed","command":"dotnet build --long","rounds":[{"build":{"status":"failed","errors":["previous error"]}},{"build":{"status":"failed","errors":["CS0103: missing variable"]},"review":{"approved":false,"issues":[{"file":"A.cs","problem":"null dereference"}]}}]}""")
            with { UnitTestJson = """{"outcome":"skipped","summary":"no test runner"}""", TestingJson = """{"outcome":"blocked","error":"cannot start app"}""" };
        var text = string.Join('\n', ChatRenderer.Problems(detail).Select(x => x.Text));
        Assert.Contains("T2.cs: failed · file locked", text);
        Assert.Contains("Build: failed · CS0103", text);
        Assert.Contains("A.cs · null dereference", text);
        Assert.Contains("Unit tests: skipped · no test runner", text);
        Assert.Contains("Testing: blocked · cannot start app", text);
        Assert.DoesNotContain("previous error", text);
        Assert.DoesNotContain("dotnet build", text);
    }

    [Fact]
    public void Answer_markdown_is_drawn_for_the_terminal()
    {
        const string answer = """
            ## Changes

            - Added **retry** to `Client.cs`
              1. nested step
            > note

            | File | What |
            |---|---|
            | `A.cs` | edit |

            ```csharp
            var x = 1;
            ```
            ---
            See [docs](https://example.com) and *this*.
            """;
        var text = Render(TerminalMarkdown.Render(answer));
        Assert.Contains("Changes", text);
        Assert.DoesNotContain("##", text);
        Assert.Contains("• Added retry to Client.cs", text);
        Assert.Contains("1. nested step", text);
        Assert.Contains("▌ note", text);
        Assert.Contains("│ A.cs │ edit │", text);
        Assert.Contains("var x = 1;", text);
        Assert.Contains("csharp", text);
        Assert.DoesNotContain("```", text);
        Assert.DoesNotContain("|---|", text);
        Assert.Contains("See docs and this.", text);
    }

    // ---- Project resolution ----

    private static ProjectDto Project(string name, string root) =>
        new(Guid.NewGuid(), name, root, [], null, DateTime.UtcNow, DateTime.UtcNow, 0, 0, 0, true, "key", default, null);

    [Fact]
    public void Project_is_found_by_name_by_folder_and_by_the_current_directory()
    {
        using var workspace = new TempWorkspace();
        var outer = Path.Combine(workspace.Root, "repo");
        var inner = Path.Combine(outer, "web");
        var sibling = Path.Combine(workspace.Root, "repo-tools");
        foreach (var folder in new[] { Path.Combine(inner, "src"), sibling }) Directory.CreateDirectory(folder);
        var projects = new[] { Project("Repo", outer), Project("Web", inner), Project("Tools", sibling) };

        Assert.Equal("Web", ProjectResolver.Resolve(projects, "web", workspace.Root).Project!.Name);
        Assert.Equal("Web", ProjectResolver.Resolve(projects, null, Path.Combine(inner, "src")).Project!.Name);
        Assert.Equal("Repo", ProjectResolver.Resolve(projects, outer, workspace.Root).Project!.Name);
        Assert.Equal("Tools", ProjectResolver.Resolve(projects, "repo-tools", workspace.Root).Project!.Name);
        Assert.Null(ProjectResolver.Resolve(projects, null, workspace.Root).Project);
        Assert.Null(ProjectResolver.Resolve(projects, null, workspace.Root).Error);
    }

    [Fact]
    public void Unknown_or_ambiguous_project_is_an_error()
    {
        using var language = Lang.Use("en");
        var projects = new[] { Project("App", @"C:\a"), Project("app", @"C:\b") };

        Assert.Contains("2 projects named", ProjectResolver.Resolve(projects, "APP", @"C:\").Error);
        var missing = ProjectResolver.Resolve(projects, "nothing-here", @"C:\");
        Assert.Null(missing.Project);
        Assert.Contains("was not found", missing.Error);
    }

    [Fact]
    public void Missing_checkout_path_resolves_registered_project_or_reports_unavailable_path()
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        var checkout = Path.Combine(workspace.Root, "company-repo");
        var registered = Project("Repo", checkout) with { Exists = false };

        Assert.Equal(registered, ProjectResolver.Resolve([registered], checkout, workspace.Root).Project);
        var missing = ProjectResolver.Resolve([], checkout, workspace.Root);
        Assert.Null(missing.Project);
        Assert.Contains(checkout, missing.Error);
        Assert.Contains("unavailable on this computer", missing.Error);
    }

    // ---- Image rules ----

    [Fact]
    public void Media_type_comes_from_the_signature()
    {
        Assert.Equal("image/png", PromptImages.DetectMediaType(Png));
        Assert.Equal("image/jpeg", PromptImages.DetectMediaType(Jpeg));
        Assert.Equal("image/gif", PromptImages.DetectMediaType("GIF89a...."u8));
        Assert.Equal("image/webp", PromptImages.DetectMediaType("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.Null(PromptImages.DetectMediaType(Bmp));
        Assert.Null(PromptImages.DetectMediaType("RIFF\0\0\0\0WAVEfmt "u8));
    }

    [Fact]
    public void Api_validation_checks_count_size_base64_signature_and_media_type()
    {
        using var language = Lang.Use("en");
        ImageAttachmentDto Dto(byte[] data, string type = "image/png") => new(type, Convert.ToBase64String(data));

        Assert.Null(PromptImages.Validate(null));
        Assert.Null(PromptImages.Validate([Dto(Png), Dto(Jpeg, "image/jpeg")]));
        Assert.Contains("At most 6", PromptImages.Validate(Enumerable.Repeat(Dto(Png), 7).ToList()));
        Assert.Contains("not valid base64", PromptImages.Validate([new ImageAttachmentDto("image/png", "@@@")]));
        Assert.Contains("not a png", PromptImages.Validate([Dto(Bmp, "image/bmp")]));
        Assert.Contains("does not match", PromptImages.Validate([Dto(Jpeg, "image/png")]));

        var large = new byte[PromptImages.MaxBytes + 1];
        Png.CopyTo(large, 0);
        Assert.Contains("#1 is too large", PromptImages.Validate([Dto(large)]));
    }

    [Fact]
    public async Task Start_refuses_invalid_images_and_passes_valid_ones_in_order()
    {
        using var language = Lang.Use("en");
        var orchestrator = DispatchProxy.Create<IThreadOrchestrator, RecordingOrchestrator>();
        var recorder = (RecordingOrchestrator)(object)orchestrator;
        var controller = new ThreadsController(null!, orchestrator, null!, null!, null!, null!, null!);
        var projectId = Guid.NewGuid();

        var refused = await Assert.ThrowsAsync<AppValidationException>(() => controller.Start(
            new StartThreadRequest(projectId, "look [Image #1]", [new ImageAttachmentDto("image/bmp", Convert.ToBase64String(Bmp))]), CancellationToken.None));
        Assert.Contains("not a png", refused.Message);
        Assert.Null(recorder.Request);

        await controller.Start(new StartThreadRequest(projectId, " [Image #1] then [Image #2] ",
            [new ImageAttachmentDto("image/jpeg", Convert.ToBase64String(Jpeg)), new ImageAttachmentDto("IMAGE/PNG", Convert.ToBase64String(Png))]), CancellationToken.None);
        var request = recorder.Request!;
        Assert.Equal(ThreadSource.Dashboard, request.Source);
        Assert.Equal("[Image #1] then [Image #2]", request.Prompt);
        Assert.Equal(["image/jpeg", "image/png"], request.Images!.Select(i => i.MediaType));

        await controller.Start(new StartThreadRequest(projectId, "no images"), CancellationToken.None);
        Assert.Null(recorder.Request!.Images);
    }

    public class RecordingOrchestrator : DispatchProxy
    {
        public ThreadRequest? Request { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IThreadOrchestrator.StartInBackgroundAsync)) throw new NotSupportedException(targetMethod?.Name);
            Request = (ThreadRequest)args![0]!;
            return Task.FromResult(Guid.NewGuid());
        }
    }

    // ---- Attachments ----

    [Fact]
    public void Markers_are_numbered_again_in_order_of_appearance()
    {
        var (text, order) = ImageAttachments.Renumber("see [Image #3], [Image #1] and [Image #3] or [Image #9]", new HashSet<int> { 1, 3 });

        Assert.Equal("see [Image #1], [Image #2] and [Image #1] or [Image #9]", text);
        Assert.Equal([3, 1], order);
    }

    [Fact]
    public void Deleted_markers_drop_their_image_and_numbers_are_reused()
    {
        var attachments = new ImageAttachments();
        var text = "a " + attachments.Add(Image("one.png"), "a ", out _);
        text += " b " + attachments.Add(Image("two.png"), text + " b ", out _);
        Assert.Equal("a [Image #1] b [Image #2]", text);

        text = text.Replace("[Image #1]", string.Empty);
        Assert.Equal(["two.png"], attachments.Active(text).Select(a => a.Image.Name));
        Assert.Equal("[Image #1]", attachments.Add(Image("three.png"), text, out _));

        var (sent, images) = attachments.Build("x [Image #2] y [Image #1]");
        Assert.Equal("x [Image #1] y [Image #2]", sent);
        Assert.Equal(2, images.Count);
    }

    [Fact]
    public void A_seventh_image_is_refused()
    {
        using var language = Lang.Use("en");
        var attachments = new ImageAttachments();
        var text = string.Empty;
        for (var i = 0; i < PromptImages.MaxCount; i++) text += attachments.Add(Image(), text, out _);

        Assert.Null(attachments.Add(Image(), text, out var problem));
        Assert.Contains("At most 6", problem);
    }

    [Fact]
    public void Marker_under_the_cursor_is_found_as_a_whole()
    {
        const string text = "x [Image #12] y";
        Assert.Equal((2, 11), ImageAttachments.MarkerEndingAt(text, 13));
        Assert.Equal((2, 11), ImageAttachments.MarkerStartingAt(text, 2));
        Assert.Null(ImageAttachments.MarkerEndingAt(text, 12));
    }

    [Fact]
    public void Only_image_path_tokens_become_attachments()
    {
        var tokens = ImageAttachments.FindPathTokens("""fix @src/A.cs like @shots/a.png and @"C:\My Shots\b.JPG" mail@host.png @x.bmp""");

        Assert.Equal(["shots/a.png", @"C:\My Shots\b.JPG", "x.bmp"], tokens.Select(t => t.Path));
        Assert.Equal("@shots/a.png", "fix @src/A.cs like @shots/a.png"[tokens[0].Start..(tokens[0].Start + tokens[0].Length)]);
        Assert.Equal("shots/a.png", ImageAttachments.PathTokenEndingAt("see @shots/a.png", 16)!.Path);
        Assert.Null(ImageAttachments.PathTokenEndingAt("see @shots/a.png", 10));
    }

    [Fact]
    public void Long_paste_becomes_a_marker_that_expands_when_sent()
    {
        var pastes = new PastedTexts();
        var lines = string.Join("\n", Enumerable.Range(1, 30).Select(i => $"line {i}"));
        var chars = new string('x', 1500);

        Assert.False(PastedTexts.IsLarge(string.Join("\n", Enumerable.Repeat("a", 10))));
        Assert.False(PastedTexts.IsLarge(new string('x', 1000)));
        Assert.True(PastedTexts.IsLarge(string.Join("\n", Enumerable.Repeat("a", 11))));
        Assert.True(PastedTexts.IsLarge(new string('x', 1001)));

        var first = pastes.Add(lines);
        var second = pastes.Add(chars);
        Assert.Equal("[Paste #1, +30 lines]", first);
        Assert.Equal("[Paste #2, 1500 chars]", second);

        // The pasted text comes back verbatim, also when it holds something that looks like a marker.
        var tricky = pastes.Add("see [Paste #9, 3 chars] and [Image #1]\n" + chars);
        Assert.Equal($"fix {lines} and {chars}", pastes.Expand($"fix {first} and {second}"));
        Assert.Equal("see [Paste #9, 3 chars] and [Image #1]\n" + chars, pastes.Expand(tricky));
        Assert.Equal("[Paste #7, 5 chars]", pastes.Expand("[Paste #7, 5 chars]"));

        // Deleted as a whole from either side.
        var text = $"a {first} b";
        Assert.Equal((2, first.Length), PastedTexts.MarkerEndingAt(text, 2 + first.Length));
        Assert.Equal((2, first.Length), PastedTexts.MarkerStartingAt(text, 2));
        Assert.Null(PastedTexts.MarkerEndingAt(text, 1));
    }

    [Fact]
    public void Pasted_or_dropped_image_paths_are_found_only_when_that_is_all_the_text()
    {
        using var workspace = new TempWorkspace();
        var shots = Path.Combine(workspace.Root, "My Shots");
        Directory.CreateDirectory(shots);
        var spaced = Path.Combine(shots, "a.png");
        File.WriteAllBytes(spaced, Png);
        File.WriteAllBytes(Path.Combine(workspace.Root, "b.jpg"), [0xFF, 0xD8, 0xFF, 0xE0]);

        Assert.Equal(["b.jpg"], ImageAttachments.PastedImagePaths(" b.jpg ", workspace.Root));
        // Explorer / Windows Terminal quote a path with spaces, PowerShell in VS Code drops it as & 'path'.
        Assert.Equal([spaced, "b.jpg"], ImageAttachments.PastedImagePaths($"\"{spaced}\" b.jpg", workspace.Root));
        Assert.Equal([spaced], ImageAttachments.PastedImagePaths($"& '{spaced}'", workspace.Root));

        Assert.Null(ImageAttachments.PastedImagePaths("look at b.jpg", workspace.Root));
        Assert.Null(ImageAttachments.PastedImagePaths("gone.png", workspace.Root));
        Assert.Null(ImageAttachments.PastedImagePaths("b.jpg notes.txt", workspace.Root));
        Assert.Null(ImageAttachments.PastedImagePaths("   ", workspace.Root));
    }

    [Fact]
    public void Loading_refuses_missing_large_and_unsupported_files()
    {
        using var language = Lang.Use("en");
        using var workspace = new TempWorkspace();
        File.WriteAllBytes(Path.Combine(workspace.Root, "ok.png"), Png);
        File.WriteAllBytes(Path.Combine(workspace.Root, "pic.bmp"), Bmp);
        var large = new byte[8 * 1024 * 1024];
        Png.CopyTo(large, 0);
        File.WriteAllBytes(Path.Combine(workspace.Root, "big.png"), large);

        Assert.Equal("image/png", ImageAttachments.Load("ok.png", workspace.Root, 1, out _)!.MediaType);
        Assert.Null(ImageAttachments.Load("gone.png", workspace.Root, 1, out var missing));
        Assert.Contains("not found", missing);
        Assert.Null(ImageAttachments.Load("big.png", workspace.Root, 1, out var tooLarge));
        Assert.Contains("too large", tooLarge);
        Assert.Null(ImageAttachments.Load("pic.bmp", workspace.Root, 2, out var bmp));
        Assert.Contains("not a png", bmp);
    }

    [Fact]
    public void Text_added_by_a_commit_is_the_tail_of_the_answer()
    {
        Assert.Equal("📤 Committed abc", ThreadFollower.Added("Done.", "Done.\n\n📤 Committed abc"));
        Assert.Equal("all", ThreadFollower.Added(null, " all "));
        Assert.Null(ThreadFollower.Added("x", null));
    }

    [Fact]
    public void Slash_opens_the_command_list_filtered_by_the_word()
    {
        using var language = Lang.Use("en");
        Assert.Equal(SlashCommands.All.Select(c => c.Name), SlashCommands.Matching("/").Select(c => c.Name));
        Assert.Equal(["/project", "/progress"], SlashCommands.Matching("/PR").Select(c => c.Name));
        Assert.Equal(["/exit"], SlashCommands.Matching("/qu").Select(c => c.Name));
        // Names starting with the word come before names containing it.
        Assert.Equal(["/retry", "/resume", "/project", "/progress", "/clear"], SlashCommands.Matching("/r").Select(c => c.Name));
        Assert.Empty(SlashCommands.Matching("/project foo"));
        Assert.Empty(SlashCommands.Matching("/src/app.cs"));
        Assert.Empty(SlashCommands.Matching("hello /help"));
        Assert.Empty(SlashCommands.Matching("/help\nmore"));
    }

    [Fact]
    public void Permission_card_offers_one_key_per_choice_without_the_chat_reply()
    {
        using var language = Lang.Use("en");
        var approval = new PendingApprovalDto(
            [new ApprovalItemDto(ApprovalKind.Command, "git grep -n x", null, "git grep *")],
            "The planner wants to run a command.", AllowAlways: true, Text: "🔐 **AIT asks for permission**\n\n1. ...\nReply with the option number.",
            AfterThread: false, AllowPattern: true, AllowAll: true);

        var options = ChatRenderer.ApprovalOptions(approval);
        Assert.Equal("yapsn", string.Concat(options.Select(o => o.Key)));
        // The numbers of the chat card: 1 once, 2 always, 3 deny, 4 pattern, 5 every command.
        Assert.Equal("12453", string.Concat(options.Select(o => o.Number)));
        Assert.Equal([ApprovalDecision.Once, ApprovalDecision.Always, ApprovalDecision.AlwaysPattern, ApprovalDecision.AlwaysAll, ApprovalDecision.Deny],
            options.Select(o => o.Decision));
        Assert.Contains("`git grep *`", options.Single(o => o.Key == 'p').Text);
        Assert.DoesNotContain(options, o => o.Text.Contains("option number"));

        var once = ChatRenderer.ApprovalOptions(approval with { AllowAlways = false, AllowPattern = false, AllowAll = false });
        Assert.Equal("yn", string.Concat(once.Select(o => o.Key)));
    }

    [Fact]
    public void Inline_markdown_becomes_markup_or_plain_text()
    {
        const string reason = "Run `git grep [x]` because **it reads** only";
        Assert.Equal("Run [cyan]git grep [[x]][/] because [bold]it reads[/] only", ChatRenderer.Inline(reason, markup: true));
        Assert.Equal("Run git grep [x] because it reads only", ChatRenderer.Inline(reason, markup: false));
        Assert.Equal("a [[b]] [italic]c[/] 2 * 3", ChatRenderer.Inline("a [b] *c* 2 * 3", markup: true));
        Assert.Equal("[link=https://x.io]docs[/] · docs (https://x.io)", ChatRenderer.Inline("[docs](https://x.io)", markup: true) + " · " + ChatRenderer.Inline("[docs](https://x.io)", markup: false));
    }

    [Fact]
    public void Command_list_completes_and_describes_every_command()
    {
        using var language = Lang.Use("en");
        var project = SlashCommands.All.Single(c => c.Name == "/project");
        Assert.Equal("/project ", SlashCommands.Complete(project));
        Assert.Equal("/help", SlashCommands.Complete(SlashCommands.All[0]));

        var list = SlashCommands.List();
        Assert.All(SlashCommands.All, c => Assert.Contains(c.Usage, list));
        Assert.Contains("quit (also /quit)", list);
    }
}

[SupportedOSPlatform("windows")]
public class ChatWindowsTests
{
    [Fact]
    public void Prompt_mode_turns_image_paths_into_numbered_markers()
    {
        using var workspace = new TempWorkspace();
        var first = Path.Combine(workspace.Root, "first.png");
        var second = Path.Combine(workspace.Root, "my shot.jpg");
        File.WriteAllBytes(first, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0]);
        File.WriteAllBytes(second, [0xFF, 0xD8, 0xFF, 0xE0]);
        var attachments = new ImageAttachments();

        var text = ChatCommand.AttachPaths($"""compare @{first} with @"{second}" in @src/A.cs""", attachments, out var problem);

        Assert.Null(problem);
        Assert.Equal("compare [Image #1] with [Image #2] in @src/A.cs", text);
        var (_, images) = attachments.Build(text!);
        Assert.Equal(["image/png", "image/jpeg"], images.Select(i => i.MediaType));
    }

    [Fact]
    public void Prompt_mode_stops_at_a_refused_image()
    {
        using var language = Lang.Use("en");
        Assert.Null(ChatCommand.AttachPaths("see @missing-file.png", new ImageAttachments(), out var problem));
        Assert.Contains("not found", problem);
    }

    [Fact]
    public void Clipboard_bitmap_is_encoded_as_png()
    {
        // 2x2 bottom-up 24 bit DIB: rows padded to 8 bytes.
        var dib = new byte[40 + 16];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(2).CopyTo(dib, 4);
        BitConverter.GetBytes(2).CopyTo(dib, 8);
        BitConverter.GetBytes((short)1).CopyTo(dib, 12);
        BitConverter.GetBytes((short)24).CopyTo(dib, 14);
        dib[40] = 255; // bottom-left pixel blue

        var png = ClipboardImage.DibToPng(dib)!;

        Assert.Equal("image/png", PromptImages.DetectMediaType(png));
        Assert.Equal(2, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Null(ClipboardImage.DibToPng(new byte[10]));
    }
}
