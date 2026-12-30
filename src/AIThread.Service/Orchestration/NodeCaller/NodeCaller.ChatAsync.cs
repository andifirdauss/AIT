using System.Diagnostics;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed partial class NodeCaller
{
    // build creates the request for the node about to be called (the system prompt differs per node).
    // The executor's reservation covers only the first call, never a fallback or a correction.
    public async Task<NodeReply> ChatAsync(
        AiNode node,
        Func<AiNode, Task<ChatCompletionRequest>> build,
        CancellationToken cancellationToken,
        Func<string, Task>? onDelta = null,
        Func<NodeSwitch, Task>? onSwitch = null,
        NodeSlot? initialSlot = null,
        bool isCorrection = false)
    {
        var visited = new HashSet<Guid>();
        var current = node;
        var streamed = false;
        var start = Stopwatch.GetTimestamp();
        var queued = TimeSpan.Zero;
        Func<string, Task>? relay = onDelta is null ? null : delta =>
        {
            streamed = true;
            return onDelta(delta);
        };

        while (true)
        {
            visited.Add(current.Id);
            try
            {
                // Both leases leave scope before the catch, including when building the request fails.
                using var reserved = initialSlot;
                initialSlot = null;
                if (reserved is not null && !reserved.Holds(current))
                    throw new InvalidOperationException(Lang.T("Slot yang dipesan tidak aktif untuk node ini.", "The reserved slot is not active for this node."));

                cancellationToken.ThrowIfCancellationRequested();
                health.ThrowIfBlocked(current.Model);
                var request = await build(current);
                request.TraceNodeId = current.Id;
                var slot = reserved is null ? limiter.AcquireAsync(current, cancellationToken) : null;
                if (slot is { IsCompleted: false }) request.PlannerActivity?.Invoke(Lang.T("Menunggu slot model", "Waiting for a model slot"));
                using var acquired = slot is null ? null : await slot;
                if (acquired is not null)
                {
                    queued += acquired.Queued;
                    if (DispatchTiming.Current is { } taskClock) taskClock.NodeMs += (long)acquired.Queued.TotalMilliseconds;
                    ThreadBenchmark.Current?.Queue(current, acquired.Queued);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (isCorrection && current.Id == node.Id) ThreadBenchmark.Current?.Correction(current);
                using var activity = sidebar.Begin(SidebarArea.Node, SidebarOperation.CallNode);
                request.PlannerActivity?.Invoke(Lang.T("Menunggu respons model", "Waiting for the model"));
                var sent = Stopwatch.GetTimestamp();
                ChatCompletionResult result;
                try { result = await router.ChatAsync(request, relay, cancellationToken); }
                catch (NineRouterException e) when (e.IsRateLimited || e.IsTimeLimit || e.StatusCode is 408 or 503 or 504)
                {
                    if (DispatchTiming.Current is { } load) load.Pressure = true;
                    throw;
                }
                finally
                {
                    if (DispatchTiming.Current is { } generation) generation.ModelMs += DispatchTiming.Elapsed(sent);
                }
                ThreadBenchmark.Current?.Reply(current, result, Stopwatch.GetElapsedTime(sent));
                return new NodeReply(result, current, Stopwatch.GetElapsedTime(start) - queued, queued);
            }
            catch (NineRouterException ex) when (ex.IsModelUnavailable && !streamed && !cancellationToken.IsCancellationRequested
                                                 && current.FallbackNodeId is { } nextId && !visited.Contains(nextId))
            {
                var next = await nodeService.GetNodeAsync(nextId, cancellationToken);
                if (next is null || next.Role != current.Role) throw;
                if (onSwitch is not null) await onSwitch(new NodeSwitch(current, next, ex));
                ThreadBenchmark.Current?.Fallback(current, next);
                current = next;
            }
        }
    }
}
