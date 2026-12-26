using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    // One outcome per logical chat, after the transport's own retry policy. Only a single request can probe a
    // suspended model. A response that was already in flight before suspension cannot undo it or a later reset.
    public async Task<ChatCompletionResult> ExecuteAsync(string model, bool test, Func<Task<ChatCompletionResult>> send,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Entry entry;
        int generation;
        bool probe;
        lock (_gate)
        {
            if (!_models.TryGetValue(model, out entry!)) _models.Add(model, entry = new());
            var state = entry.Health;
            if (entry.Probing) throw Blocked(model, state with { Status = "checking" });
            probe = state.Status is "login" or "cooldown";
            if (probe)
            {
                if (state.RetryAt is null ? !test : state.RetryAt > clock.GetUtcNow()) throw Blocked(model, state);
                entry.Probing = true;
                events?.Publish(AppEvent.Create(AppEventTypes.NodeHealth, new { model, health = state with { Status = "checking" } }));
            }
            generation = entry.Generation;
        }

        NineRouterException? error = null;
        var success = false;
        try
        {
            var reply = await send();
            success = true;
            return reply;
        }
        catch (NineRouterException ex) when (!ex.IsHealthBlocked && !cancellationToken.IsCancellationRequested)
        {
            error = ex;
            throw;
        }
        finally
        {
            lock (_gate)
            {
                if (generation == entry.Generation)
                {
                    entry.Probing = false;
                    var old = entry.Health;
                    if (success)
                    {
                        entry.Health = new("healthy", null, 0, clock.GetUtcNow(), old.LastFailure, null);
                        if (probe) log?.Success("model", Lang.T($"Model '{model}' kembali tersedia.", $"Model '{model}' is available again."));
                    }
                    else if (error is not null) RecordFailure(model, entry, error);
                    if (probe || old != entry.Health)
                        events?.Publish(AppEvent.Create(AppEventTypes.NodeHealth, new { model, health = Get(model) }));
                }
            }
        }
    }
}
