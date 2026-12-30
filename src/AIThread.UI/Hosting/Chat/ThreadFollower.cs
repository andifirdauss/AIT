using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using AIThread.Common.DTOs;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using Spectre.Console;

namespace AIThread.UI.Hosting.Chat;

// Detail: the thread when it reached a final status (null when the developer detached with Esc).
public sealed record FollowResult(ThreadDetailDto? Detail, bool Detached)
{
    // A command typed across the transition into permission input must never become a one-key approval.
    internal ChatThreadState? CommandInProgress { get; init; }
}

// SSE supplies complete, thread-scoped snapshots. A disconnect falls back to the authoritative detail endpoint.
// All terminal interaction stays on the reader side: a slow connection cannot block Esc or freeze local timers.
public sealed class ThreadFollower(ChatApiClient api, ChatRenderer renderer)
{
    private static readonly TimeSpan CancelWindow = TimeSpan.FromSeconds(3);
    private sealed record Update(ThreadProgressDto? Progress, ThreadDetailDto? Detail = null);

    public volatile bool CancelRequested;

    public Task<FollowResult> FollowAsync(Guid threadId, bool interactive, bool restarted, CancellationToken cancellationToken) =>
        WatchAsync(new ChatThreadState(threadId), interactive, restarted, cancellationToken);

    // The prompt is idle (or a resumed/detached thread is still running). Read-only, even on Ctrl+C.
    public Task HistoryAsync(Guid threadId, CancellationToken cancellationToken) =>
        WatchAsync(new ChatThreadState(threadId, history: true), interactive: true, restarted: false, cancellationToken);

    private async Task<FollowResult> WatchAsync(ChatThreadState state, bool interactive, bool restarted, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var events = Channel.CreateUnbounded<Update>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var feed = MonitorAsync(state.ThreadId, restarted, state.History, events.Writer, stop.Token);
        var treatControlC = interactive && Console.TreatControlCAsInput;
        if (interactive) Console.TreatControlCAsInput = true;
        try
        {
            if (!renderer.Rich) return await LoopAsync(state, interactive, events.Reader, null, stop.Token);
            FollowResult? result = null;
            await AnsiConsole.Live(new Text(string.Empty)).AutoClear(true).Overflow(VerticalOverflow.Ellipsis)
                .Cropping(VerticalOverflowCropping.Top).StartAsync(async context =>
                {
                    result = await LoopAsync(state, interactive, events.Reader, context, stop.Token);
                });
            return result!;
        }
        finally
        {
            if (interactive) Console.TreatControlCAsInput = treatControlC;
            await stop.CancelAsync();
            await feed;
        }
    }

    private async Task MonitorAsync(Guid id, bool restarted, bool history, ChannelWriter<Update> writer, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var terminal = false;
                try
                {
                    await foreach (var progress in api.StreamAsync(id, token))
                    {
                        if (ChatThreadState.IsFinalStatus(progress.Status))
                        {
                            if (history)
                            {
                                writer.TryWrite(new(await HistorySnapshotAsync(progress, token)));
                                return;
                            }
                            terminal = true;
                            break;
                        }
                        restarted = false;
                        failures = 0;
                        writer.TryWrite(new(progress));
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
                {
                    if (token.IsCancellationRequested) return;
                }
                if (!terminal) writer.TryWrite(new(Progress: null));
                try
                {
                    // A terminal event may race an approval/retry in the same thread. Wait for the new run, not
                    // the old answer. Fresh details are also the fallback for servers without the progress stream.
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var detail = await api.GetThreadAsync(id, timeout.Token);
                    var p = ChatThreadState.Snapshot(detail);
                    if (p.ThreadId != id) throw new ChatApiException(Lang.T("ID thread tidak cocok.", "Thread ID mismatch."));
                    failures = 0;
                    if (!ChatThreadState.IsFinalStatus(p.Status))
                    {
                        restarted = false;
                        writer.TryWrite(new(p));
                    }
                    else if (!restarted || p.Status != ThreadStatus.AwaitingInput || clock.Elapsed >= TimeSpan.FromSeconds(15))
                    {
                        writer.TryWrite(history ? new(await HistorySnapshotAsync(p, token)) : new(p, detail));
                        return;
                    }
                }
                catch (Exception ex) when (ex is ChatApiException or HttpRequestException or IOException or OperationCanceledException)
                {
                    if (token.IsCancellationRequested) return;
                    writer.TryWrite(new(Progress: null));
                    if (++failures >= 3)
                    {
                        var message = Lang.T("Pemantau terputus. Status pekerjaan belum dapat dipastikan.", "Monitor disconnected. The work status is unknown.");
                        writer.TryComplete(new ChatApiException($"{message} {api.ThreadUrl(id)}"));
                        return;
                    }
                }
                await Task.Delay(restarted ? 300 : 1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { writer.TryComplete(); }
    }

    // Fetch once at the end of an explicit /progress, never on live updates. Keep the safe snapshot offline.
    private async Task<ThreadProgressDto> HistorySnapshotAsync(ThreadProgressDto snapshot, CancellationToken token)
    {
        if (snapshot.Status == ThreadStatus.AwaitingInput) return snapshot;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var history = await api.GetHistoryAsync(snapshot.ThreadId, timeout.Token);
            if (history.ThreadId == snapshot.ThreadId && history.Status == snapshot.Status && history.CompletedAt == snapshot.CompletedAt)
                return history;
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is ChatApiException or OperationCanceledException or HttpRequestException) { }
        return snapshot;
    }

    private async Task<FollowResult> LoopAsync(ChatThreadState state, bool interactive, ChannelReader<Update> events,
        LiveDisplayContext? live, CancellationToken token)
    {
        string? lastNotice = null;
        DateTime? cancelArmed = null;
        var cancelSent = false;
        var printed = new HashSet<ThreadStatus>();
        var overlay = interactive && live is null ? new ChoiceMenu([], string.Empty, useColor: false) : null;
        var size = (Width: 0, Height: 0);
        try
        {
            while (true)
            {
                while (events.TryRead(out var update))
                {
                    if (update.Progress is not { } progress)
                    {
                        state.Disconnect();
                        continue;
                    }
                    if (!state.Apply(progress, DateTime.UtcNow)) continue;
                    if (!state.History && !state.IsFinal && progress.Enabled && progress.Activity is { Urgent: true } activity)
                    {
                        // A recovered fallback is transient. Do not append it again after the answer.
                        if (live is not null) Draw();
                        else
                        {
                            var notice = activity.Detail is { Length: > 0 } detail ? $"{activity.Text} · {detail}" : activity.Text;
                            if (notice != lastNotice)
                            {
                                overlay?.Close(null);
                                renderer.Warning(notice);
                                lastNotice = notice;
                            }
                        }
                    }
                    if (live is null && !state.History)
                    {
                        var width = Console.IsOutputRedirected ? 78 : Math.Max(1, Console.BufferWidth - 1);
                        foreach (var line in ChatRenderer.StaticProgress(progress, printed, width))
                        {
                            overlay?.Close(null);
                            renderer.Info(line);
                        }
                    }
                    if (!state.History && update.Detail is { } result)
                        return new(result, Detached: false) { CommandInProgress = state.Input.Length > 0 ? state : null };
                }
                if (events.Completion.IsCompleted)
                {
                    await events.Completion;
                    if (!state.History) throw new ChatApiException(ChatRenderer.DisconnectedMessage);
                }
                if (CancelRequested && !cancelSent && !state.History)
                {
                    cancelSent = true;
                    await CancelAsync(state, token);
                }
                if (interactive)
                    while (Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(intercept: true);
                        if (state.HandleKey(key)) continue;
                        if (key.Key == ConsoleKey.Escape) return new(null, Detached: !state.History);
                        if (key.Key != ConsoleKey.C || !key.Modifiers.HasFlag(ConsoleModifiers.Control)) continue;
                        if (state.History) return new(null, Detached: false);
                        if (state.Overlay)
                        {
                            state.CloseOverlay();
                            cancelArmed = null;
                            state.Notice = null;
                            continue;
                        }
                        if (cancelArmed is { } armed && DateTime.UtcNow - armed < CancelWindow)
                        {
                            cancelArmed = null;
                            await CancelAsync(state, token);
                        }
                        else
                        {
                            cancelArmed = DateTime.UtcNow;
                            state.Notice = Lang.T("Tekan Ctrl+C sekali lagi untuk membatalkan thread.", "Press Ctrl+C once more to cancel the thread.");
                            if (live is null) renderer.Info(state.Notice);
                        }
                    }
                if (cancelArmed is { } since && DateTime.UtcNow - since >= CancelWindow)
                {
                    cancelArmed = null;
                    state.Notice = null;
                }
                if (interactive) Draw();
                await Task.Delay(interactive ? 70 : 150, token);
            }
        }
        finally { overlay?.Close(null); }

        void Draw()
        {
            var now = DateTime.UtcNow;
            var width = Math.Max(1, (live is null ? Console.BufferWidth : AnsiConsole.Profile.Width) - 1);
            var height = Math.Max(2, Console.WindowHeight - 1);
            if (!state.ShouldDraw(now) && size == (width, height)) return;
            size = (width, height);
            if (live is not null)
            {
                live.UpdateTarget(renderer.Progress(state, now, width, height));
            }
            else if (state.Overlay || state.Input.Length > 0 || state.Disconnected)
                overlay?.Show(renderer.HistoryLines(state, now, width, height));
            else overlay?.Close(null);
        }
    }

    // What the ended thread waits for the developer to allow, or null. A paused planner is recorded as AwaitingInput
    // just before its request is registered; a commit/push is asked after the thread completed and its memory was
    // written, so a plan with "publish" is waited for a while (Esc stops waiting when interactive).
    public async Task<PendingApprovalDto?> PendingApprovalAsync(ThreadDetailDto detail, bool interactive, CancellationToken cancellationToken,
        ChatThreadState? command = null)
    {
        var publish = detail.Summary.Status == ThreadStatus.Completed && PlanAsksPublish(detail.PlanJson);
        var wait = detail.Summary.Status == ThreadStatus.AwaitingInput ? TimeSpan.FromSeconds(3) : publish ? TimeSpan.FromSeconds(60) : TimeSpan.Zero;
        if (publish) renderer.Info(Lang.T("Menunggu langkah commit/push ... (Esc lewati)", "Waiting for the commit/push step ... (Esc to skip)"));

        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (await api.GetApprovalAsync(detail.Summary.Id, cancellationToken) is { } approval) return approval;
            if (clock.Elapsed >= wait) return null;
            while (interactive && Console.KeyAvailable)
            {
                var key = Console.ReadKey(intercept: true);
                if (command?.HandleKey(key) == true)
                {
                    if (command.Overlay)
                    {
                        await HistoryAsync(detail.Summary.Id, cancellationToken);
                        command.CloseOverlay();
                    }
                    continue;
                }
                if (key.Key == ConsoleKey.Escape) return null;
            }
            await Task.Delay(publish ? 1000 : 300, cancellationToken);
        }
    }

    // The text a commit/push added at the end of the answer.
    public static string? Added(string? before, string? after)
    {
        if (string.IsNullOrWhiteSpace(after)) return null;
        if (string.IsNullOrEmpty(before)) return after.Trim();
        return after.StartsWith(before, StringComparison.Ordinal) ? after[before.Length..].Trim() : after.Trim();
    }

    private static bool PlanAsksPublish(string? planJson)
    {
        if (string.IsNullOrWhiteSpace(planJson)) return false;
        try
        {
            using var plan = JsonDocument.Parse(planJson);
            return plan.RootElement.ValueKind == JsonValueKind.Object
                   && plan.RootElement.EnumerateObject().Any(p => p.Name.Equals("publish", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Object);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task CancelAsync(ChatThreadState state, CancellationToken cancellationToken)
    {
        try
        {
            await api.CancelAsync(state.ThreadId, cancellationToken);
            state.Notice = Lang.T("Pembatalan dikirim; menunggu thread berhenti ...", "Cancellation sent; waiting for the thread to stop ...");
        }
        catch (ChatApiException ex)
        {
            state.Notice = ex.Message;
        }
        if (!renderer.Rich) renderer.Info(state.Notice);
    }
}
