using AIThread.Common.Entities;
using AIThread.Common.Enums;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

public sealed record NodeSwitch(AiNode From, AiNode To, NineRouterException? Error)
{
    internal string? CorrectionReason { get; init; }

    public string Reason => Error is null ? CorrectionReason ?? Lang.T("koreksi", "correction")
        : Error.IsHealthBlocked ? Lang.T("model dijeda", "model paused") : Error.StatusCode switch
    {
        429 => "rate limit 429",
        408 => "timeout",
        { } code => $"HTTP {code}",
        null => Lang.T("tidak dapat dihubungi", "cannot be reached")
    };

    // agent: how the developer knows the role ("Planner", "Executor T2", ...).
    public async Task ReportAsync(string agent, ThreadRecorder recorder, ClientProgress progress, CancellationToken cancellationToken)
    {
        if (Error is null)
        {
            var message = Lang.T($"{agent}: {Reason}; koreksi dari '{From.Name}' (`{From.Model}`) dialihkan ke node cadangan '{To.Name}' (`{To.Model}`).",
                $"{agent}: {Reason}; correction switched from '{From.Name}' (`{From.Model}`) to fallback node '{To.Name}' (`{To.Model}`).");
            recorder.Log(ActivityLevel.Warning, message);
        }
        else recorder.Log(ActivityLevel.Warning, Lang.T($"{agent} `{From.Model}` gagal ({Error.Message}); dialihkan ke node cadangan '{To.Name}' (`{To.Model}`).", $"{agent} `{From.Model}` failed ({Error.Message}); switched to the fallback node '{To.Name}' (`{To.Model}`)."));
        var action = Lang.T("Beralih ke model cadangan", "Switching to a fallback model");
        var why = Error switch
        {
            null => Lang.T("Koreksi", "Correction"),
            { IsRateLimited: true } => Lang.T("Batas penggunaan tercapai", "Usage limit reached"),
            { IsTimeLimit: true } => Lang.T("Batas waktu tercapai", "Time limit reached"),
            _ => Lang.T("Model sebelumnya tidak tersedia", "Previous model unavailable")
        };
        recorder.Activity(action, why, urgent: true);
        await progress.TransientAsync($"{action} · {why}", cancellationToken);
    }
}

// Elapsed: the model's answer time; Queued: the wait for a MaxConcurrency slot. Both cover the whole fallback chain.
public sealed record NodeReply(ChatCompletionResult Result, AiNode Node, TimeSpan Elapsed = default, TimeSpan Queued = default);

// One model call for an agent, with the node's fallback chain (AiNode.FallbackNodeId): when the node stays unavailable
// after 9router's own retries (429, 408, 5xx), the same call goes to its fallback, then to that one's fallback, and so
// on. A call that already streamed text to the client is never repeated, and a chain is never walked twice.
public sealed partial class NodeCaller(INineRouterService router, INodeConcurrencyLimiter limiter, INodeService nodeService,
    IModelHealth health, ISidebarActivity sidebar) : INodeCaller
{
}
