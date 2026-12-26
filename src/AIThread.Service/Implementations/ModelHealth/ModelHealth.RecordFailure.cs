using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    private void RecordFailure(string model, Entry entry, NineRouterException error)
    {
        var reason = error switch
        {
            { IsProviderLoginRequired: true } => "login",
            { StatusCode: 401 or 403 } => "routerKey",
            { StatusCode: 429 } => "rateLimit",
            { StatusCode: 408 } => "timeout",
            { IsEmptyReply: true } => null, // Can depend on the input or the requested output budget.
            { StatusCode: >= 500 } => "unavailable",
            { StatusCode: null, InnerException: HttpRequestException } => "connection",
            _ => null
        };
        if (reason is null) return;

        var old = entry.Health;
        var now = clock.GetUtcNow();
        var failures = old.ConsecutiveFailures + 1;
        // A transient error during a manual login test is not proof that credentials now work.
        if (old.Status == "login" && reason is not ("login" or "routerKey"))
        {
            entry.Health = old with { ConsecutiveFailures = failures, LastFailure = now };
            return;
        }
        var status = reason is "login" or "routerKey" ? "login"
            : reason == "rateLimit" || failures >= 2 || error.RetryAfter > TimeSpan.Zero ? "cooldown" : "degraded";
        DateTimeOffset? retryAt = null;
        if (status == "cooldown")
        {
            var delay = error.RetryAfter is { } wait && wait > TimeSpan.Zero ? wait : DefaultDelay;
            retryAt = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            if (old.RetryAt > retryAt) retryAt = old.RetryAt;
        }
        entry.Health = new(status, reason, failures, old.LastSuccess, now, retryAt);
        if (status == "degraded") return;
        entry.Generation++;
        if (old.Status == status && old.Reason == reason) return;
        var message = reason switch
        {
            "routerKey" => Lang.T($"Akses 9router untuk '{model}' ditolak. Periksa API key di Pengaturan lalu jalankan Test di Node.",
                $"9router denied access to '{model}'. Check the API key in Settings, then run Test on the Node page."),
            "login" => Lang.T($"Periksa login provider atau CLI untuk '{model}', lalu jalankan Test di Node.",
                $"Check the provider or CLI login for '{model}', then run Test on the Node page."),
            _ => Lang.T($"Model '{model}' dijeda sampai {retryAt:u} setelah {failures} kegagalan. Periksa menu Node.",
                $"Model '{model}' paused until {retryAt:u} after {failures} failures. Check the Node page.")
        };
        log?.Warn("model", message);
    }
}
