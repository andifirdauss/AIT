using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using AIThread.API.Infrastructure;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Data.Messaging;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AIThread.API.Controllers;

[ApiController, ProgressLocal, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/threads/{id:guid}/progress")]
public sealed class ThreadProgressController(IThreadService threads, IThreadRegistry registry, IEventBus events,
    AdapterEvidence evidence) : ControllerBase
{
    [HttpGet("/api/progress/requests/{requestId:guid}")]
    public ApiResponse<Guid?> Resolve(Guid requestId) => ApiResponse<Guid?>.Ok(registry.ResolveRequest(requestId));

    [HttpGet]
    public async Task<ActionResult<ApiResponse<ThreadProgressDto>>> Get(Guid id, CancellationToken cancellationToken,
        [FromQuery] bool history = false, [FromQuery] string? language = null)
    {
        using var scope = Lang.Use(language is "en" or "id" ? language : Lang.Current);
        return await threads.GetProgressAsync(id, cancellationToken, history) is { } snapshot
            ? ApiResponse<ThreadProgressDto>.Ok(snapshot)
            : NotFound(ApiResponse<ThreadProgressDto>.Fail(Lang.T("Thread tidak ditemukan.", "Thread not found.")));
    }

    [HttpGet("stream")]
    public IResult Stream(Guid id, CancellationToken cancellationToken, [FromHeader(Name = "X-AIThread-Adapter")] string? adapter = null) =>
        TypedResults.ServerSentEvents(Updates(id, adapter, cancellationToken));

    // Subscribe before the first snapshot. A reconnect is a fresh read, not a replay of terminal text.
    private async IAsyncEnumerable<SseItem<object>> Updates(Guid id, string? adapter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var subscription = events.Subscribe(e => e.ThreadId == id && e.Type is
            AppEventTypes.ThreadUpdated or AppEventTypes.TaskUpdated or AppEventTypes.ThreadProgress or AppEventTypes.ApprovalRequested);
        var snapshot = await threads.GetProgressAsync(id, cancellationToken);
        if (snapshot is null) yield break;
        yield return new(snapshot, "progress") { EventId = evidence.Issue(adapter, id) };
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        Task<bool>? pending = null;
        Task<bool>? tick = null;
        while (!ThreadProgress.IsFinal(snapshot.Status))
        {
            pending ??= subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
            tick ??= timer.WaitForNextTickAsync(cancellationToken).AsTask();
            if (await Task.WhenAny(pending, tick) == tick)
            {
                if (!await tick) yield break;
                tick = null;
                yield return new(new { }, "ping");
                continue;
            }
            if (!await pending) yield break;
            pending = null;
            var refresh = false;
            ProgressActivityDto? activity = null;
            while (subscription.Reader.TryRead(out var evt))
            {
                if (evt.Type == AppEventTypes.ThreadProgress && evt.Data is ProgressActivityDto update)
                {
                    if (update.Urgent && (snapshot.Activity is null || snapshot.Activity.At < update.At))
                    {
                        snapshot = snapshot with { Activity = update };
                        yield return new(snapshot, "progress");
                    }
                    activity = update;
                }
                else refresh = true;
            }
            if (refresh)
            {
                snapshot = await threads.GetProgressAsync(id, cancellationToken);
                if (snapshot is null) yield break;
            }
            else if (activity is not null && (snapshot.Activity is null || activity.At > snapshot.Activity.At))
                snapshot = snapshot with { Activity = activity };
            else continue;
            yield return new(snapshot, "progress");
        }
    }
}
