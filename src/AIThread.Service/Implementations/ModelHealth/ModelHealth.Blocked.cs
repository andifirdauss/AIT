using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class ModelHealth
{
    private static NineRouterException Blocked(string model, ModelHealthDto health)
    {
        var message = health.Status switch
        {
            "checking" => Lang.T($"Model '{model}' sedang diperiksa.", $"Model '{model}' is being checked."),
            "login" => Lang.T($"Periksa akses '{model}', lalu jalankan Test di menu Node.", $"Check access to '{model}', then run Test on the Node page."),
            _ => Lang.T($"Model '{model}' dijeda sampai {health.RetryAt:u}.", $"Model '{model}' is paused until {health.RetryAt:u}.")
        };
        return new NineRouterException(message, health.Reason switch
        {
            "routerKey" => 401, "rateLimit" => 429, "timeout" => 408, _ => 503
        }) { IsProviderLoginRequired = health.Reason == "login", IsHealthBlocked = true };
    }
}
